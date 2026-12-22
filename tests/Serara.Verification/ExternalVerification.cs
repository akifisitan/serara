using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Serara.Verification;

internal static partial class ExternalVerification
{
    public static async Task<int> Start(
        string profile,
        string run,
        string executable,
        int seed,
        string? approvedConfig,
        string head,
        string status,
        IReadOnlyDictionary<string, string> hashes,
        string provenance
    )
    {
        var workspace = Path.Combine(run, "operator-workspace");
        var fixture = new Fixture(workspace, executable, seed);
        var runId = Guid.NewGuid();
        var title = $"Serara verification {runId:N}";
        var executableName = Path.GetFileName(fixture.Executable);
        if (executableName.Contains('%'))
        {
            throw new ArgumentException(
                "The executable filename must avoid percent signs when launched through cmd.exe."
            );
        }
        if (profile == "live")
        {
            var configuration = JsonNode
                .Parse(await File.ReadAllTextAsync(approvedConfig!))
                ?.AsObject()
                ?? throw new InvalidDataException(
                    "Provide the approved live test configuration as a JSON object."
                );
            var provider = configuration["WinServerModuleOptions"]?.AsObject();
            var endpoint = configuration["ConfluenceOptions"]
                ?["ConfluenceHttpClientFactoryOptions"]?["BaseUrl"]?.GetValue<string>();
            if (
                provider is null
                || string.IsNullOrWhiteSpace(provider["LiveServerBasePath"]?.GetValue<string>())
                || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || uri.UserInfo.Length != 0
            )
            {
                throw new InvalidDataException(
                    "The approved config requires an explicit read-only live root and HTTPS metadata endpoint without embedded credentials."
                );
            }
            configuration["Debug"] = new JsonObject { ["IsEnabled"] = false };
            configuration["Logging"] = new JsonObject
            {
                ["LogLevel"] = new JsonObject { ["Default"] = "Warning" },
            };
            configuration["SeraraHistoryOptions"] = new JsonObject { ["Enabled"] = false };
            Evidence.WriteJson(Path.Combine(workspace, "config.json"), configuration);
        }
        else
        {
            var settings = JsonNode
                .Parse(await File.ReadAllTextAsync(Path.Combine(workspace, "config.json")))!
                .AsObject();
            var editor = Path.Combine(workspace, "Open-OperatorDocument.ps1");
            File.Copy(SupportScript("Open-OperatorDocument.ps1"), editor);
            settings["FileOpening"] = new JsonObject
            {
                ["Editor"] = new JsonObject
                {
                    ["Executable"] = PowerShell,
                    ["Arguments"] = new JsonArray(
                        "-NoProfile",
                        "-NonInteractive",
                        "-ExecutionPolicy",
                        "Bypass",
                        "-STA",
                        "-WindowStyle",
                        "Hidden",
                        "-File",
                        editor,
                        title + " editor",
                        "{file}"
                    ),
                },
            };
            Evidence.WriteJson(Path.Combine(workspace, "config.json"), settings);
        }

        var checklist = Checklist(profile);
        var identity = new OperatorBuild(
            head,
            status.Length > 0,
            provenance,
            executable,
            Path.GetRelativePath(run, fixture.Executable),
            hashes,
            Evidence.Hash(Path.Combine(workspace, "config.json"))
        );
        ValidateBuild(run, identity);
        var started = DateTimeOffset.UtcNow;
        var markdown = new List<string>
        {
            "# Serara operator verification",
            "",
            $"Profile `{profile}`. Acceptance INCOMPLETE. Operator evidence pending.",
            "",
            $"Identify the owned terminal by the title `{title}`. Record the expected outcome, observed outcome and verdict for each step. Run ID: {runId}.",
            "",
        };
        markdown.AddRange(
            checklist.Select(step =>
                $"- [ ] {step.Id}: {step.Item} ({string.Join(", ", step.Captures)})"
            )
        );
        markdown.AddRange([
            "",
            "Capture only this terminal and any editor window that you opened for the fixture. Use external-close after collecting evidence. Keep credentials, unrelated windows and corporate contents out of captures.",
        ]);
        await File.WriteAllLinesAsync(Path.Combine(run, "summary.md"), markdown);
        await File.WriteAllTextAsync(
            Path.Combine(run, "report.html"),
            "<!doctype html><meta charset=utf-8><title>Serara operator verification</title><h1>Operator evidence pending</h1><p><a href='summary.md'>Checklist</a> · <a href='results.json'>Run identity and verdict</a></p>"
        );

        var commandFile = Path.Combine(workspace, "operator.cmd");
        await File.WriteAllTextAsync(
            commandFile,
            $"@echo off\r\ntitle {title}\r\nset \"USERPROFILE=%CD%\\profile\"\r\nset \"APPDATA=%CD%\\profile\"\r\nset \"LOCALAPPDATA=%CD%\\profile\"\r\nset \"TEMP=%CD%\\profile\"\r\nset \"TMP=%TEMP%\"\r\n>launch.receipt echo {runId:N}\r\necho SERARA SHELL BEFORE\r\n\"app\\{executableName}\"\r\necho SERARA EXIT %ERRORLEVEL%\r\n"
        );
        Directory.CreateDirectory(Path.Combine(workspace, "profile"));
        var start = new ProcessStartInfo("wt.exe") { UseShellExecute = false };
        foreach (
            var arg in new[]
            {
                "-w",
                title,
                "new-tab",
                "--suppressApplicationTitle",
                "--title",
                title,
                "--startingDirectory",
                workspace,
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/d",
                "/k",
                "operator.cmd",
            }
        )
        {
            start.ArgumentList.Add(arg);
        }
        using var launcher = Process.Start(start)
            ?? throw new InvalidOperationException(
                "Install Windows Terminal and enable the wt.exe app execution alias."
            );
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var pending = new OperatorLaunch(runId, profile, started, identity, title, null);
        Evidence.WriteJson(Path.Combine(run, LaunchFile), pending);
        do
        {
            var window = OperatorWindow.Find(title, "WindowsTerminal");
            if (window is not null && ShellReceiptExists(run, runId))
            {
                var launch = pending with { Terminal = window };
                Evidence.WriteJson(Path.Combine(run, LaunchFile), launch);
                WriteResult(run, launch, []);
                System.Console.WriteLine(
                    "Operator evidence pending. The checklist is in summary.md."
                );
                return 2;
            }
        } while (await timer.WaitForNextTickAsync(deadline.Token));
        return 2;
    }
}
