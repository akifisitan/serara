namespace Serara.Verification;

internal static class ControlScenarios
{
    public static Scenario[] All { get; } =
    [
        new("CTL-001", "Wrong result count", "controls", WrongCount, SearchScenarios.Prepare),
        new("CTL-002", "Corrupt fixture configuration", "controls", CorruptFixture, fixture =>
            File.WriteAllText(Path.Combine(fixture.DirectoryPath, "config.json"), "{")
        ),
        new("CTL-003", "Unexpected process exit", "controls", UnexpectedExit),
        new("CTL-004", "Missing checkpoint artifact", "controls", MissingArtifact),
        new("CTL-005", "Impossible screen deadline", "controls", Timeout),
        new("CTL-006", "Reject placeholder operator evidence", "controls", PlaceholderImport),
        new(
            "CTL-007",
            "Missing second-process playback",
            "controls",
            MissingRestartPlayback,
            SearchScenarios.Restart.Prepare
        ),
        new(
            "CTL-008",
            "Reject an incomplete dispatch receipt",
            "controls",
            IncompleteDispatchReceipt,
            ActivityScenarios.ArchiveEntry.Prepare
        ),
        new(
            "CTL-009",
            "Reject incomplete cancellation measurements",
            "controls",
            IncompleteMeasurements,
            CancellationScenarios.Repeat.Prepare,
            RequiresNtfs: true
        ),
        new(
            "CTL-010",
            "Reject observations reused across operator steps",
            "controls",
            ReusedObservations
        ),
        new("CTL-011", "Reject a truncated terminal cast", "controls", TruncatedCast),
        new(
            "CTL-012",
            "Reject an unrelated dispatch path",
            "controls",
            WrongDispatchPath,
            ActivityScenarios.ArchiveEntry.Prepare
        ),
        new(
            "CTL-013",
            "Reject a false measurement distribution",
            "controls",
            WrongDistribution,
            StressScenarios.Repeated.Prepare
        ),
        new("CTL-014", "Reject an unrelated Explorer checkpoint", "controls", WrongExplorerScreen),
    ];

    public static string? ExpectedFailure(string id) =>
        id switch
        {
            "CTL-001" => "Intentional wrong result count",
            "CTL-002" => "Invalid configuration rejects startup",
            "CTL-003" or "CTL-005" => "Scenario execution",
            "CTL-004"
            or "CTL-007"
            or "CTL-008"
            or "CTL-009"
            or "CTL-011"
            or "CTL-012"
            or "CTL-013"
            or "CTL-014" => "Evidence validation",
            "CTL-006" => "Placeholder import rejected",
            "CTL-010" => "Reused observations rejected",
            _ => null,
        };

    private static async Task WrongCount(ScenarioContext context)
    {
        await SearchScenarios.StartSearch(context.Terminal);
        var screen = await context.Terminal.WaitForText("4 of 4");
        context.Check(
            "Intentional wrong result count",
            "Five results",
            screen.Text.Contains("5 of 5", StringComparison.Ordinal),
            "Four results",
            screen
        );
        await context.ExitCleanly();
    }

    private static async Task CorruptFixture(ScenarioContext context)
    {
        var code = await context.Terminal.WaitForExit();
        var screen = context.Terminal.Capture();
        if (
            code != 1
            || screen.Text.Contains("New search", StringComparison.Ordinal)
            || !screen.Text.Contains("config.json", StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new InvalidOperationException(
                $"Corrupt configuration produced unexpected exit {code} and output."
            );
        }
        context.Check(
            "Invalid configuration rejects startup",
            "Application reaches the landing screen",
            false,
            $"Exit {code}. {screen.Text}",
            screen
        );
    }

    private static async Task UnexpectedExit(ScenarioContext context)
    {
        await context.ExitCleanly();
        await context.Terminal.WaitForText("more work after process exit");
    }

    private static async Task MissingArtifact(ScenarioContext context)
    {
        await context.ExitCleanly();
        File.Delete(Path.Combine(context.EvidenceDirectory, context.Checks[0].Screen));
    }

    private static async Task PlaceholderImport(ScenarioContext context)
    {
        await context.ExitCleanly();
        var run = Path.Combine(context.EvidenceDirectory, "run-placeholder");
        Directory.CreateDirectory(Path.Combine(run, "operator-evidence"));
        await File.WriteAllTextAsync(
            Path.Combine(run, ".serara-verification-run"),
            "run-placeholder"
        );
        const string artifact = "operator-evidence/placeholder.txt";
        await File.WriteAllTextAsync(Path.Combine(run, artifact), "placeholder");
        var items = new[] { "keys", "resize", "editor", "restoration" };
        Evidence.WriteJson(
            Path.Combine(run, "results.json"),
            new { Profile = "desktop", Checklist = items }
        );
        var import = Path.Combine(run, "observations.json");
        Evidence.WriteJson(
            import,
            items.Select(item => new
            {
                Item = item,
                Verdict = "PASS",
                Expected = "expected",
                Observed = "observed",
                Artifact = artifact,
            })
        );
        try
        {
            ExternalVerification.Review(run, import);
        }
        catch (InvalidDataException ex)
            when (ex.Message == "A recorded operator launch is required.")
        {
            context.Check(
                "Placeholder import rejected",
                "Operator import accepts a marker and placeholder alone",
                false,
                ex.Message
            );
        }
    }

    private static async Task MissingRestartPlayback(ScenarioContext context)
    {
        await SearchScenarios.Restart.Execute(context);
        var playback = Path.Combine(context.EvidenceDirectory, "restart", "playback.html");
        if (!File.Exists(playback))
        {
            throw new InvalidOperationException(
                "The restart failed to produce playback before the control removed it."
            );
        }
        File.Delete(playback);
    }

    private static async Task Timeout(ScenarioContext context)
    {
        await context.Terminal.WaitForText("New search");
        await context.Terminal.WaitFor(
            "an impossible control checkpoint",
            _ => false,
            TimeSpan.FromMilliseconds(250)
        );
    }

    private static async Task IncompleteDispatchReceipt(ScenarioContext context)
    {
        await ActivityScenarios.ArchiveEntry.Execute(context);
        var dispatch = Path.Combine(context.Fixture.DirectoryPath, "dispatch");
        var receipt = Directory.GetFiles(dispatch, "*.json").Single();
        await File.WriteAllTextAsync(receipt, """{"Kind":"editor"}""");
    }

    private static async Task IncompleteMeasurements(ScenarioContext context)
    {
        await CancellationScenarios.Repeat.Execute(context);
        var measurements = Path.Combine(context.EvidenceDirectory, "measurements.json");
        if (!File.Exists(measurements))
        {
            throw new InvalidOperationException(
                "The cancellation scenario did not produce measurements."
            );
        }
        await File.WriteAllTextAsync(measurements, """[{"Iteration":1}]""");
    }

    private static async Task TruncatedCast(ScenarioContext context)
    {
        await context.ExitCleanly();
        context.AlterEvidenceAfterRecording = () =>
        {
            var cast = Path.Combine(context.EvidenceDirectory, "terminal.cast");
            var lines = File.ReadAllLines(cast);
            File.WriteAllLines(cast, lines.Take(2));
        };
    }

    private static async Task WrongDispatchPath(ScenarioContext context)
    {
        await ActivityScenarios.ArchiveEntry.Execute(context);
        var dispatch = Path.Combine(context.Fixture.DirectoryPath, "dispatch");
        var receipt = Directory.GetFiles(dispatch, "*.json").Single();
        var call = RecordingEditor.Read(context.Fixture).Single() with
        {
            File = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot, "worker.log"),
        };
        Evidence.WriteJson(receipt, call);
        Evidence.WriteJson(
            Path.Combine(context.EvidenceDirectory, "dispatch.json"),
            new[] { call }
        );
    }

    private static async Task WrongDistribution(ScenarioContext context)
    {
        await StressScenarios.Repeated.Execute(context);
        var path = Path.Combine(context.EvidenceDirectory, "measurements.json");
        var data = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        var summary = data["LimitMilliseconds"]!;
        foreach (var key in new[] { "Min", "Median", "Max" })
        {
            summary[key] = summary[key]!.GetValue<long>() + 1;
        }
        await File.WriteAllTextAsync(path, data.ToJsonString());
    }

    private static async Task WrongExplorerScreen(ScenarioContext context)
    {
        await ExplorerScenarios.Escape.Execute(context);
        var picker = context.Checks.Single(check => check.Name == "Choose application");
        var escape = context.Checks.Single(check => check.Name == "Escape with details open");
        File.Copy(
            Path.Combine(context.EvidenceDirectory, picker.Screen),
            Path.Combine(context.EvidenceDirectory, escape.Screen),
            overwrite: true
        );
    }

    private static async Task ReusedObservations(ScenarioContext context)
    {
        await context.ExitCleanly();
        const string name = "run-reused-observations";
        var run = Path.Combine(context.EvidenceDirectory, name);
        var workspace = Path.Combine(run, "operator-workspace");
        var fixture = new Fixture(workspace, context.Fixture.Executable, 1);
        var id = Guid.NewGuid();
        var title = $"Serara verification {id:N}";
        var executableHash = Evidence.Hash(fixture.Executable);
        var configurationHash = Evidence.Hash(Path.Combine(workspace, "config.json"));
        await File.WriteAllTextAsync(Path.Combine(run, ".serara-verification-run"), name);
        await File.WriteAllTextAsync(Path.Combine(workspace, "launch.receipt"), id.ToString("N"));
        Evidence.WriteJson(
            Path.Combine(run, "operator-launch.json"),
            new
            {
                RunId = id,
                Profile = "live",
                Started = DateTimeOffset.UtcNow,
                Title = title,
                Terminal = new
                {
                    Handle = 1,
                    ProcessId = 1,
                    StartedUtcTicks = 1,
                    Title = title,
                },
                Build = new
                {
                    Head = new string('0', 40),
                    Dirty = true,
                    Provenance = "Synthetic control with no operator process",
                    OriginalExecutable = context.Fixture.Executable,
                    Executable = Path.GetRelativePath(run, fixture.Executable),
                    BinaryHashes = Directory
                        .EnumerateFiles(Path.GetDirectoryName(fixture.Executable)!)
                        .ToDictionary(path => Path.GetFileName(path), Evidence.Hash),
                    ConfigurationHash = configurationHash,
                },
            }
        );
        var steps = new[] { "dataset", "metadata", "search", "explorer" };
        foreach (var step in steps)
        {
            var directory = Directory.CreateDirectory(Path.Combine(run, "operator-evidence", step));
            Evidence.WriteJson(
                Path.Combine(directory.FullName, "observation.json"),
                new
                {
                    RunId = id,
                    Step = step,
                    Evidence = $"Synthetic control note for {step}",
                }
            );
        }
        var import = Path.Combine(run, "observations.json");
        Evidence.WriteJson(
            import,
            new
            {
                RunId = id,
                ExecutableHash = executableHash,
                ConfigurationHash = configurationHash,
                Observations = steps.Select(
                    (step, index) =>
                        new
                        {
                            Id = step,
                            Verdict = "PASS",
                            Expected = $"Expected {step}",
                            Observed = index == 0
                                ? "Repeated observation"
                                : " REPEATED  observation ",
                        }
                ),
            }
        );
        try
        {
            ExternalVerification.Review(run, import);
        }
        catch (InvalidDataException ex)
            when (ex.Message == "Missing or reused observation for metadata.")
        {
            context.Check(
                "Reused observations rejected",
                "Operator import accepts reused observations",
                false,
                ex.Message
            );
        }
    }
}
