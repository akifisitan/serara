using System.Text.Json;
using System.Text.Json.Nodes;

namespace Serara.Verification;

internal static class RecordingEditor
{
    public const string LiteralArgument = "literal with \"quotes\" and spaces";

    internal sealed record Invocation(
        string Kind,
        string File,
        string Literal,
        string Directory,
        DateTimeOffset Timestamp,
        int ProcessId = 0
    );

    public static void Configure(Fixture fixture, bool hold = false)
    {
        var directory = fixture.DirectoryPath;
        var recorder = Path.Combine(directory, "record editor.ps1");
        var output = Directory.CreateDirectory(Path.Combine(directory, "dispatch")).FullName;
        File.WriteAllText(
            recorder,
            """
            param([string] $Destination, [string] $Kind, [string] $Literal, [string] $File)
            $ErrorActionPreference = 'Stop'
            $entry = @{
                Kind = $Kind
                File = $File
                Literal = $Literal
                Directory = [Environment]::CurrentDirectory
                Timestamp = [DateTimeOffset]::UtcNow.ToString('O')
                ProcessId = $PID
            }
            $path = [IO.Path]::Combine($Destination, [Guid]::NewGuid().ToString('N'))
            [IO.File]::WriteAllText("$path.tmp", ($entry | ConvertTo-Json -Compress))
            [IO.File]::Move("$path.tmp", "$path.json")
            """
        );
        if (hold)
        {
            File.AppendAllText(
                recorder,
                """

                $deadline = [DateTime]::UtcNow.AddSeconds(40)
                $release = Join-Path $Destination 'release-editor'
                while (![IO.File]::Exists($release) -and [DateTime]::UtcNow -lt $deadline) {
                    Start-Sleep -Milliseconds 25
                }
                """
            );
        }

        var executable = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"System32\WindowsPowerShell\v1.0\powershell.exe"
        );
        object Application(string kind) =>
            new
            {
                Executable = executable,
                Arguments = new[]
                {
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-File",
                    recorder,
                    output,
                    kind,
                    LiteralArgument,
                    "{file}",
                },
            };
        var configPath = Path.Combine(directory, "config.json");
        var config = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        config["FileOpening"] = JsonSerializer.SerializeToNode(
            new { Editor = Application("editor"), ArchiveViewer = Application("archive") }
        );
        File.WriteAllText(configPath, config.ToJsonString(Evidence.Json));
    }

    public static async Task<Invocation[]> WaitFor(Fixture fixture, int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        try
        {
            do
            {
                try
                {
                    var calls = Read(fixture);
                    if (calls.Length >= count)
                    {
                        return calls;
                    }
                }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
                {
                    // Windows can expose the new name while the move still owns a handle.
                }
            } while (await timer.WaitForNextTickAsync(deadline.Token));
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        throw new TimeoutException($"Recording editor did not write {count} dispatch records.");
    }

    public static Invocation[] Read(Fixture fixture) =>
        Directory
            .EnumerateFiles(Path.Combine(fixture.DirectoryPath, "dispatch"), "*.json")
            .Select(path =>
                JsonSerializer.Deserialize<Invocation>(File.ReadAllText(path), Evidence.Json)!
            )
            .OrderBy(call => call.Timestamp)
            .ToArray();
}
