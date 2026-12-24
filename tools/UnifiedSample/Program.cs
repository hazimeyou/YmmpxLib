using System.Runtime.CompilerServices;
using YmmpxLibV2;

// Keep the entry point free of optional dependency types, including async state-machine fields.
Console.WriteLine("Ready");
try
{
    return await RunAsync(args);
}
catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException
    or TypeLoadException or MissingMethodException or NotSupportedException)
{
    Console.Error.WriteLine("入力ファイルと統合版 YmmpxLibPlugin の導入・対応版を確認してください。" + ex.Message);
    return 2;
}

catch (OperationCanceledException)
{
    Console.Error.WriteLine("中止しました。");
    return 4;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

[MethodImpl(MethodImplOptions.NoInlining)]
static async Task<int> RunAsync(string[] args)
{
    if (args is [var package, var directory])
    {
        var restored = await Ymmpx.ExtractAsync(package, directory);
        Console.WriteLine(restored.Detection.ReaderRoute);
        Console.WriteLine(restored.ProjectFilePath);
        return restored.Package.Sources.Error is null && restored.Package.Sources.Links.Count == 0
            && restored.Unverified.Count == 0 ? 0 : 3;
    }
    if (args is [var project, var output, var data, .. var exactReferences])
    {
        var store = new SharedDataStore(Path.GetFullPath(data));
        var choices = exactReferences.Select(path => new SourceChoice(path, SourceMode.File));
        await Ymmpx.PackAsync(project, output, store, choices, preview =>
        {
            Console.WriteLine(preview.ProjectJson);
            Console.WriteLine(preview.SourcesJson);
            foreach (var path in preview.IncludedFiles) Console.WriteLine(path);
            Console.WriteLine("公開内容と許諾を確認後、作成する場合は YES を入力してください。");
            return Console.ReadLine() == "YES";
        });
        return 0;
    }
    Console.Error.WriteLine("package.ymmpx outputFolder | project.ymmp output.ymmpx localData [FilePath ...]");
    return 1;
}
