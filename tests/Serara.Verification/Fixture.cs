using System.IO.Compression;
using System.Text.Json;

namespace Serara.Verification;

internal sealed class Fixture
{
    public const string LiveRoot = @"live\alpha-01\logs\Atlas";
    public const string FirstEntry = "00-focus.log";
    private static readonly DateTimeOffset FileDate = new(2025, 2, 3, 12, 0, 0, TimeSpan.Zero);

    public string DirectoryPath { get; }
    public string Executable { get; }

    public Fixture(string directory, string executable, int seed)
    {
        Directory.CreateDirectory(directory);
        DirectoryPath = directory;
        var bin = Directory.CreateDirectory(Path.Combine(directory, "app")).FullName;
        foreach (var source in Directory.EnumerateFiles(Path.GetDirectoryName(executable)!))
        {
            var name = Path.GetFileName(source);
            if (IsApplicationFile(source, executable))
            {
                File.Copy(source, Path.Combine(bin, name));
            }
        }

        Executable = Path.Combine(bin, Path.GetFileName(executable));
        WriteJson(
            "config.json",
            new
            {
                Debug = new { IsEnabled = true },
                Logging = new { LogLevel = new { Default = "Trace" } },
                SeraraHistoryOptions = new { Enabled = true, FilePath = "search-history-v2.json" },
                Ui = new { MouseEnabled = false },
                WinServerModuleOptions = new
                {
                    LiveServerBasePath = Path.Combine(directory, "live"),
                    ArchiveServerBasePath = Path.Combine(directory, "archive"),
                    LogPathPrefix = "logs",
                },
                SearchOptions = new
                {
                    SearchExecutionOptions = new
                    {
                        NumConcurrentSearchOperations = 4,
                        QueueCapacityMultiplier = 2,
                    },
                },
                ConfluenceOptions = new
                {
                    ConfluenceHttpClientFactoryOptions = new
                    {
                        BaseUrl = "http://127.0.0.1:1",
                        TimeoutMs = 1000,
                    },
                    ConfluenceMetadataLoaderOptions = new
                    {
                        PageId = 1,
                        UK = "UK",
                        TeamName = "TeamName",
                        ACI = "ACI",
                        ApplicationName = "ApplicationName",
                        Servers = "Servers",
                        LogPath = "LogPath",
                        ArchiveDirectoryName = "ArchiveDirectoryName",
                    },
                },
            }
        );
        WriteJson(
            "local-metadata.json",
            new[]
            {
                Metadata("Atlas", "Team One", ["alpha-01", "alpha-02"]),
                Metadata("Boreal", "Team Two", ["beta-01"]),
            }
        );

        Write(Path.Combine(LiveRoot, FirstEntry), $"known-match\nseed {seed}\n");
        Write(Path.Combine(LiveRoot, "İzmir 日志.log"), "known-match\nknown-match\n");
        Write(Path.Combine(LiveRoot, "service logs", FirstEntry), "unrelated line\n");
        Write(Path.Combine(LiveRoot, "service logs", "empty.log"), "");
        Write(@"live\alpha-02\logs\Atlas\worker.log", "known-match\n");
        Write(@"live\beta-01\logs\Boreal\worker.log", "unrelated line\n");
        Write(@"archive\Atlas\ALPHA-01\logs\Atlas\historical.log", "known-match\n");
        var zipPath = Path.Combine(directory, LiveRoot, "bundle.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("service logs/archived.log");
            entry.LastWriteTime = FileDate;
            using var writer = new StreamWriter(entry.Open()) { NewLine = "\n" };
            writer.WriteLine("known-match");
        }
        File.SetLastWriteTimeUtc(zipPath, FileDate.UtcDateTime);
    }

    public static bool IsApplicationFile(string path, string executable) =>
        path.Equals(executable, StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path) is ".dll" or ".so"
        || path.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase);

    private void WriteJson<T>(string path, T value) =>
        Write(path, JsonSerializer.Serialize(value, Evidence.Json));

    private void Write(string path, string contents)
    {
        var fullPath = Path.Combine(DirectoryPath, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, contents);
        File.SetLastWriteTimeUtc(fullPath, FileDate.UtcDateTime);
    }

    private static object Metadata(string name, string team, string[] servers) =>
        new
        {
            Name = name,
            TeamName = team,
            UK = name,
            ACI = name,
            LogPath = name,
            SearchTerm = "known-match",
            Servers = servers,
            LogSearchPattern = "*.log",
            ArchiveDirectoryName = name,
        };
}
