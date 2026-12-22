using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Serara.Verification;

internal static class StartupScenarios
{
    public static Scenario Redirected { get; } =
        new("LIF-005", "Reject redirected startup", "full", VerifyRedirected);
    public static Scenario InvalidSettings { get; } =
        new(
            "LIF-013",
            "Reject invalid option values before startup",
            "full",
            context => ExpectStartupFailure(context, "Invalid option rejected", "MaxSearchResults"),
            fixture =>
            {
                var path = Path.Combine(fixture.DirectoryPath, "config.json");
                var json = JsonNode.Parse(File.ReadAllText(path))!;
                json["SearchOptions"]!["SearchExecutionOptions"]!["MaxSearchResults"] = 0;
                Evidence.WriteJson(path, json);
            }
        );

    public static Scenario Unsupported { get; } =
        new(
            "LIF-008",
            "Reject TERM=dumb despite a ConPTY connection",
            "full",
            context =>
                ExpectStartupFailure(
                    context,
                    "Unsupported terminal rejected",
                    "requires an interactive terminal"
                ),
            Term: "dumb"
        );

    private static async Task ExpectStartupFailure(
        ScenarioContext context,
        string name,
        string message
    )
    {
        var code = await context.Terminal.WaitForExit();
        using var state = context.Terminal.Snapshot();
        var screen = state.GetScreenText();
        context.Check(
            name,
            $"Exit 1 without UI and a diagnostic containing {message}",
            code == 1
                && !state.InAlternateScreen
                && !screen.Contains("New search", StringComparison.Ordinal)
                && screen.Contains(message, StringComparison.Ordinal),
            $"Exit {code}. {screen}"
        );
    }

    private static async Task VerifyRedirected(ScenarioContext context)
    {
        var start = new ProcessStartInfo(context.Fixture.Executable)
        {
            WorkingDirectory = context.Fixture.DirectoryPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start redirected Serara.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        var stdout = await output;
        var stderr = await error;
        Evidence.WriteJson(
            Path.Combine(context.EvidenceDirectory, "redirected.json"),
            new
            {
                process.ExitCode,
                Stdout = stdout,
                Stderr = stderr,
            }
        );
        context.Check(
            "Redirected startup rejected",
            "Exit 1, empty stdout and actionable stderr",
            process.ExitCode == 1
                && stdout.Length == 0
                && stderr.Contains(
                    "Windows Terminal without redirection",
                    StringComparison.Ordinal
                ),
            $"Exit {process.ExitCode}. Stdout: {stdout}. Stderr: {stderr}"
        );
        await context.ExitCleanly();
    }
}
