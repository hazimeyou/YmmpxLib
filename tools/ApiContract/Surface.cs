using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

// Decode handle references by name. Raw signatures contain module-local row numbers
// and would change when private implementation details move.
internal sealed class Surface(MetadataReader reader) : ISignatureTypeProvider<string, object?>
{
    public static string[] Read(string file)
    {
        using var stream = File.OpenRead(file);
        using var pe = new PEReader(stream);
        var rows = new Surface(pe.GetMetadataReader()).Rows().ToArray();
        Array.Sort(rows, StringComparer.Ordinal);
        return rows;
    }

    private IEnumerable<string> Rows()
    {
        var assembly = reader.GetAssemblyDefinition();
        yield return $"Assembly {Name(assembly.Name)} {assembly.Version} culture={Name(assembly.Culture)} key={Hex(assembly.PublicKey)} {assembly.Flags}{Attributes(assembly.GetCustomAttributes())}";
        foreach (var handle in reader.TypeDefinitions)
        {
            if (!Exported(handle)) continue;
            var type = reader.GetTypeDefinition(handle);
            var name = Resolve(handle);
            var interfaces = type.GetInterfaceImplementations().Select(h =>
            {
                var entry = reader.GetInterfaceImplementation(h);
                return Resolve(entry.Interface) + Attributes(entry.GetCustomAttributes());
            });
            yield return $"Type {name}{Generics(type.GetGenericParameters())} {type.Attributes} : {Resolve(type.BaseType)} [{Join(interfaces)}]{Attributes(type.GetCustomAttributes())}";

            foreach (var fieldHandle in type.GetFields())
            {
                var field = reader.GetFieldDefinition(fieldHandle);
                if ((field.Attributes & FieldAttributes.FieldAccessMask) is not
                    (FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem)) continue;
                yield return $"Field {name}.{Name(field.Name)} {field.Attributes} {field.DecodeSignature(this, null)}{Default(field.GetDefaultValue())}{Attributes(field.GetCustomAttributes())}";
            }
            foreach (var methodHandle in type.GetMethods())
            {
                if (!Visible(methodHandle)) continue;
                var method = reader.GetMethodDefinition(methodHandle);
                var parameters = method.GetParameters().Select(h =>
                {
                    var p = reader.GetParameter(h);
                    return $"{p.SequenceNumber}:{Name(p.Name)} {p.Attributes}{Default(p.GetDefaultValue())}{Attributes(p.GetCustomAttributes())}";
                });
                yield return $"Method {name}.{Name(method.Name)}{Generics(method.GetGenericParameters())} {method.Attributes} {Signature(method.DecodeSignature(this, null))} [{string.Join("; ", parameters)}]{Attributes(method.GetCustomAttributes())}";
            }
            foreach (var propertyHandle in type.GetProperties())
            {
                var property = reader.GetPropertyDefinition(propertyHandle);
                var access = property.GetAccessors();
                if (!Visible(access.Getter) && !Visible(access.Setter)) continue;
                yield return $"Property {name}.{Name(property.Name)} {property.Attributes} {Signature(property.DecodeSignature(this, null))}{Default(property.GetDefaultValue())}{Attributes(property.GetCustomAttributes())}";
            }
            foreach (var eventHandle in type.GetEvents())
            {
                var item = reader.GetEventDefinition(eventHandle);
                var access = item.GetAccessors();
                if (!Visible(access.Adder) && !Visible(access.Remover)) continue;
                yield return $"Event {name}.{Name(item.Name)} {item.Attributes} {Resolve(item.Type)}{Attributes(item.GetCustomAttributes())}";
            }
        }
    }

    private bool Exported(TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        return (type.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem =>
                Exported(type.GetDeclaringType()),
            _ => false
        };
    }

    private bool Visible(MethodDefinitionHandle handle) => !handle.IsNil &&
        (reader.GetMethodDefinition(handle).Attributes & MethodAttributes.MemberAccessMask) is
            MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;

    private string Generics(GenericParameterHandleCollection list)
    {
        if (list.Count == 0) return "";
        return "<" + string.Join(", ", list.Select(h =>
        {
            var item = reader.GetGenericParameter(h);
            var constraints = item.GetConstraints().Select(c =>
            {
                var constraint = reader.GetGenericParameterConstraint(c);
                return Resolve(constraint.Type) + Attributes(constraint.GetCustomAttributes());
            });
            return $"{Name(item.Name)} {item.Attributes} [{Join(constraints)}]{Attributes(item.GetCustomAttributes())}";
        })) + ">";
    }

    private string Default(ConstantHandle handle)
    {
        if (handle.IsNil) return "";
        var c = reader.GetConstant(handle);
        var value = reader.GetBlobReader(c.Value).ReadConstant(c.TypeCode);
        return $" = {c.TypeCode} {JsonSerializer.Serialize(value, JsonSerializerOptions.Default)}";
    }

    private string Attributes(CustomAttributeHandleCollection list)
    {
        var items = new List<string>();
        foreach (var h in list)
        {
            var attribute = reader.GetCustomAttribute(h);
            string type, signature;
            if (attribute.Constructor.Kind == HandleKind.MethodDefinition)
            {
                var method = reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
                type = Resolve(method.GetDeclaringType());
                signature = Signature(method.DecodeSignature(this, null));
            }
            else
            {
                var member = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                type = Resolve(member.Parent);
                signature = Signature(member.DecodeMethodSignature(this, null));
            }
            // File/product versions, build IDs and compiler-generated state machine names are volatile.
            if (type is "[System.Runtime]System.Reflection.AssemblyFileVersionAttribute"
                or "[System.Runtime]System.Reflection.AssemblyInformationalVersionAttribute"
                or "[System.Runtime]System.Runtime.CompilerServices.AsyncStateMachineAttribute"
                or "[System.Runtime]System.Runtime.CompilerServices.IteratorStateMachineAttribute"
                or "[System.Runtime]System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute")
                continue;
            items.Add($" @{type}{signature}={Hex(attribute.Value)}");
        }
        return string.Concat(items.Order(StringComparer.Ordinal));
    }

    private string Resolve(EntityHandle h) => h.IsNil ? "-" : h.Kind switch
    {
        HandleKind.TypeDefinition => GetTypeFromDefinition(reader, (TypeDefinitionHandle)h, 0),
        HandleKind.TypeReference => GetTypeFromReference(reader, (TypeReferenceHandle)h, 0),
        HandleKind.TypeSpecification => GetTypeFromSpecification(reader, null, (TypeSpecificationHandle)h, 0),
        _ => throw new BadImageFormatException($"Unexpected handle {h.Kind}")
    };

    private static string Signature(MethodSignature<string> method) =>
        $"({string.Join(", ", method.ParameterTypes)}) -> {method.ReturnType} [{method.Header.RawValue}/{method.RequiredParameterCount}]";
    private static string Join(IEnumerable<string> items) => string.Join(", ", items.Order(StringComparer.Ordinal));
    private string Name(StringHandle h) => reader.GetString(h);
    private string Hex(BlobHandle h) => Convert.ToHexString(reader.GetBlobBytes(h));
    private string Prefix(StringHandle ns) => ns.IsNil ? "" : Name(ns) + ".";

    public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte kind)
    {
        var t = r.GetTypeDefinition(h);
        return (t.IsNested ? Resolve(t.GetDeclaringType()) + "+" : Prefix(t.Namespace)) + Name(t.Name);
    }
    public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte kind)
    {
        var t = r.GetTypeReference(h);
        var scope = t.ResolutionScope;
        if (scope.Kind == HandleKind.TypeReference) return Resolve(scope) + "+" + Name(t.Name);
        var assembly = scope.Kind == HandleKind.AssemblyReference
            ? "[" + Name(r.GetAssemblyReference((AssemblyReferenceHandle)scope).Name) + "]" : "";
        return assembly + Prefix(t.Namespace) + Name(t.Name);
    }
    public string GetTypeFromSpecification(MetadataReader r, object? context, TypeSpecificationHandle h, byte kind) =>
        r.GetTypeSpecification(h).DecodeSignature(this, context);
    public string GetArrayType(string type, ArrayShape shape) => $"{type}[{shape.Rank}:{string.Join(",", shape.Sizes)}:{string.Join(",", shape.LowerBounds)}]";
    public string GetByReferenceType(string type) => type + "&";
    public string GetFunctionPointerType(MethodSignature<string> sig) => "fn" + Signature(sig);
    public string GetGenericInstantiation(string type, ImmutableArray<string> args) => $"{type}<{string.Join(",", args)}>";
    public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
    public string GetGenericTypeParameter(object? context, int index) => "!" + index;
    public string GetModifiedType(string modifier, string type, bool required) => $"{type} mod{(required ? "req" : "opt")}({modifier})";
    public string GetPinnedType(string type) => type + " pinned";
    public string GetPointerType(string type) => type + "*";
    public string GetPrimitiveType(PrimitiveTypeCode type) => type.ToString();
    public string GetSZArrayType(string type) => type + "[]";
}
