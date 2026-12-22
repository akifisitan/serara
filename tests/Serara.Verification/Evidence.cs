using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Serara.Verification;

internal sealed record Frame(long Milliseconds, int Width, int Height, string Text);

internal sealed record Check(
    string Name,
    string Verdict,
    string Expected,
    string Observed,
    long Milliseconds,
    string Screen,
    string? Screenshot = null,
    int Width = 0,
    int Height = 0
);

internal sealed record Scenario(
    string Id,
    string Title,
    string Profile,
    Func<ScenarioContext, Task> Execute,
    Action<Fixture>? Prepare = null,
    Func<Fixture, IDisposable>? StartDependency = null,
    bool Shell = false,
    string Term = "xterm-256color",
    bool RequiresNtfs = false,
    bool DirectoryContract = false
);

internal sealed record ScenarioResult(
    string Id,
    string Title,
    string Verdict,
    IReadOnlyList<Check> Checks
);

internal sealed class Evidence
{
    public static JsonSerializerOptions Json { get; } = new() { WriteIndented = true };

    public static void WriteJson<T>(string path, T value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, Json));

    public static void Playback(
        string directory,
        IReadOnlyList<Frame> frames,
        IReadOnlyList<Check> checks
    )
    {
        var template = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "playback.html"));
        var cast = new FileInfo(Path.Combine(directory, "terminal.cast"));
        var data = JsonSerializer.Serialize(
            new
            {
                Frames = frames,
                Checks = checks,
                CastBytes = cast.Exists ? cast.Length : 0,
            }
        );
        File.WriteAllText(
            Path.Combine(directory, "playback.html"),
            template.Replace("/* RECORDING */", data, StringComparison.Ordinal)
        );
    }

    public static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static bool SafePath(string root, string relative, out string path)
    {
        path = Path.GetFullPath(root);
        if (
            Path.IsPathRooted(relative)
            || relative
                .Split('/', '\\')
                .Any(segment =>
                    segment is "" or "." or ".."
                    || segment.Contains(':')
                    || segment.EndsWith('.')
                    || segment.EndsWith(' ')
                )
        )
        {
            return false;
        }
        for (
            var directory = new DirectoryInfo(path);
            directory is not null;
            directory = directory.Parent
        )
        {
            if (IsReparsePoint(directory.FullName))
            {
                return false;
            }
        }
        foreach (var segment in relative.Split('/', '\\'))
        {
            path = Path.Combine(path, segment);
            if (IsReparsePoint(path))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsReparsePoint(string path) =>
        (File.Exists(path) || Directory.Exists(path))
        && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    public static string Html(string text) => HtmlEncoder.Default.Encode(text);
}
