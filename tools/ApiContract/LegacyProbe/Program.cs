using YmmpxLib;

// Compiled against the frozen official v1 binary, with no v2 references.
var project = Path.GetFullPath("old.ymmp");
File.WriteAllText("sample.wav", "synthetic");
File.WriteAllText(project, """{"FilePath":"sample.wav"}""");
var archive = Path.ChangeExtension(project, ".ymmpx");
await YmmpxPackageService.CreatePackageAsync(project, archive);
var result = YmmpxPackageService.ExtractAndRestoreProject(archive, Path.GetFullPath("old-output"));
if (result.ReplacedPathCount != 1 || !File.Exists(result.ProjectFilePath))
    throw new InvalidDataException("Legacy client failed.");

namespace Fixtures
{
#if BREAK
    public enum Mode { Off = 2 }
    public class Client
    {
        protected long Run(string path = "changed") => 0;
        internal string State => "";
    }
#else
    public enum Mode { Off = 0 }
    public class Client
    {
        [Obsolete("preview")]
        public int Run(string path = "original") => 0;
        public string State => "";
    }
#endif
}
