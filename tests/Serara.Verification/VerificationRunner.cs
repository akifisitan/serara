using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Serara.Verification;

internal sealed class VerificationRunner
{
    private const string Project = "tests/Serara.Verification";
    private const string OwnershipFile = ".serara-verification-run";
    private static readonly Scenario[] Scenarios =
    [
        SearchScenarios.Filter,
        SearchScenarios.Limit,
        SearchScenarios.Restart,
        SearchScenarios.Failure,
        SearchScenarios.Retention,
        SearchScenarios.Replacement,
        SearchScenarios.AcceptedReplacement,
        SearchScenarios.Streaming,
        SearchScenarios.Compact,
        ExplorerScenarios.Escape,
        ExplorerScenarios.RefreshRecovery,
        ExplorerScenarios.AdaptiveDetails,
        ExplorerScenarios.DirectoryNavigation,
        ExplorerScenarios.DirectoryViewport,
        DirectoryLoadScenarios.Controlled,
        ActivityScenarios.Dispatch,
        ActivityScenarios.ArchiveEntry,
        ActivityScenarios.ConfirmationAndRetention,
        ActivityScenarios.FailureReasons,
        FormsScenarios.Validation,
        FormsScenarios.Authentication,
        FormsScenarios.DraftPicker,
        FormsScenarios.MetadataCache,
        FormsScenarios.DateValidation,
        FormsScenarios.MetadataFailures,
        FormsScenarios.MetadataCancellation,
        FormsScenarios.MetadataRefusal,
        FormsScenarios.MetadataHttpError,
        FormsScenarios.DeferredCredentialRetry,
        StableInputScenarios.Form,
        StableInputScenarios.Picker,
        StableInputScenarios.PickerLayouts,
        LifecycleScenarios.SafeExit,
        LifecycleScenarios.Resize,
        LifecycleScenarios.CancelAuthenticationAndExit,
        LifecycleScenarios.OverlappingShutdown,
        LifecycleScenarios.DefaultCancellation,
        ForceExitScenarios.Stalled,
        StartupScenarios.Redirected,
        StartupScenarios.Unsupported,
        StartupScenarios.InvalidSettings,
        RestorationScenarios.Normal,
        RestorationScenarios.MouseEnabled,
        RestorationScenarios.Cancelled,
        RestorationScenarios.Recovered,
        StressScenarios.Repeated,
        StressScenarios.Rare,
        StressScenarios.Zero,
        ConcurrentOpenScenarios.Saturate,
        CancellationScenarios.Repeat,
        CancellationScenarios.Activity,
        CancellationScenarios.EditorSurvival,
    ];

    public async Task<int> Run(string[] args)
    {
        try
        {
            if (!File.Exists("Serara.slnx"))
            {
                throw new InvalidOperationException(
                    "Run the verifier from the Serara repository root."
                );
            }
            if (args is ["doctor"])
            {
                System.Console.WriteLine(
                    $"{RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}"
                );
                var hex1b = typeof(Hex1b.Hex1bTerminal).Assembly;
                System.Console.WriteLine(
                    $"Hex1b {hex1b.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}"
                );
                System.Console.WriteLine($"SDK {await Command("dotnet", ["--version"])}");
                System.Console.WriteLine($"HEAD {await Command("git", ["rev-parse", "HEAD"])}");
                CheckPlatform();
                System.Console.WriteLine(
                    "Prerequisites available. Run EXP-001 to exercise ConPTY."
                );
                return 0;
            }
            if (args is ["cleanup", var target])
            {
                var cleanupPath = Path.GetFullPath(target);
                var folder = new DirectoryInfo(cleanupPath);
                if (
                    !folder.Name.StartsWith("run-", StringComparison.Ordinal)
                    || !Evidence.SafePath(cleanupPath, OwnershipFile, out var marker)
                    || !File.Exists(marker)
                    || await File.ReadAllTextAsync(marker) != folder.Name
                )
                {
                    throw new InvalidOperationException(
                        "Cleanup requires a verifier-owned run directory."
                    );
                }
                ExternalVerification.RequireClosed(cleanupPath);
                CheckCleanupTree(folder);
                Directory.Delete(cleanupPath, recursive: true);
                return 0;
            }
            if (args is ["assess", var manifest, var destination])
            {
                return new AcceptanceAssessment().Run(manifest, destination);
            }
            if (args is ["assessment-controls", var controlOutput])
            {
                return await AssessmentControls.Run(controlOutput);
            }
            if (args is ["external-review", var run, var observations])
            {
                return ExternalVerification.Review(run, observations);
            }
            if (args is ["external-capture", var captureRun, var step, var sample])
            {
                return await ExternalVerification.Capture(captureRun, step, sample);
            }
            if (args is ["external-close", var closeRun])
            {
                return ExternalVerification.Close(closeRun);
            }
            if (args.FirstOrDefault() is not ("run" or "controls"))
            {
                throw new ArgumentException(
                    "Use assess <manifest.json> <new-output-directory>, assessment-controls <new-output-directory>, doctor, run --scenario EXP-001, run --profile all, controls, external-review <run-directory> <observations.json>, external-capture <run-directory> <step> <capture>, external-close <run-directory>, or cleanup <run-directory>."
                );
            }

            CheckPlatform();
            return await Execute(args);
        }
        catch (Exception ex)
        {
            await System.Console.Error.WriteLineAsync(ex.Message);
            return 2;
        }
    }

    private static void CheckCleanupTree(DirectoryInfo root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException(
                        $"Cleanup refuses reparse points inside a run: {entry.FullName}"
                    );
                }
                if (entry is DirectoryInfo child)
                {
                    pending.Push(child);
                }
            }
        }
    }

    private async Task<int> Execute(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var authorizations = new HashSet<string>(StringComparer.Ordinal);
        var zip = false;
        for (var index = 1; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--zip" && !zip)
            {
                zip = true;
                continue;
            }
            if (option is "--authorize-desktop" or "--authorize-live" && authorizations.Add(option))
            {
                continue;
            }
            if (
                option
                    is not (
                        "--profile"
                        or "--scenario"
                        or "--output"
                        or "--seed"
                        or "--executable"
                        or "--approved-config"
                    )
                || index + 1 == args.Length
                || string.IsNullOrWhiteSpace(args[index + 1])
                || args[index + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(option, args[++index])
            )
            {
                throw new ArgumentException($"Invalid option {option}.");
            }
        }

        var controls = args[0] == "controls";
        var scenarioId = options.GetValueOrDefault("--scenario");
        if (controls && (scenarioId is not null || options.ContainsKey("--profile")))
        {
            throw new ArgumentException(
                "The controls command requires the full control suite. Use run --scenario for one control."
            );
        }
        var profile = options.GetValueOrDefault("--profile", "all");
        var external = profile is "desktop" or "live";
        var approvedConfig = options.GetValueOrDefault("--approved-config");
        if (external)
        {
            if (
                controls
                || scenarioId is not null
                || zip
                || authorizations.Count != 1
                || !authorizations.Contains($"--authorize-{profile}")
                || (
                    profile == "live"
                    && (
                        approvedConfig is null
                        || !Path.IsPathFullyQualified(approvedConfig)
                        || !File.Exists(approvedConfig)
                    )
                )
                || (profile == "desktop" && approvedConfig is not null)
            )
            {
                throw new ArgumentException(
                    $"Use run --profile {profile} --authorize-{profile}. Live also requires --approved-config with an absolute path to a read-only test configuration. Bundle reviewed operator evidence separately."
                );
            }
        }
        else if (authorizations.Count > 0 || approvedConfig is not null)
        {
            throw new ArgumentException(
                "Authorization and approved configuration options apply to desktop and live profiles."
            );
        }
        if (scenarioId is not null && options.ContainsKey("--profile"))
        {
            throw new ArgumentException("Choose either a scenario or a profile.");
        }
        if (!external && profile is not ("all" or "full" or "smoke" or "stress"))
        {
            throw new ArgumentException(
                $"Profile {profile} is unavailable. Use all, full, smoke or stress for local verification."
            );
        }
        var selected = (controls ? ControlScenarios.All : Scenarios.Concat(ControlScenarios.All))
            .Where(scenario =>
                scenarioId is not null
                    ? scenario.Id == scenarioId
                    : controls
                        || scenario.Profile == profile
                        || profile == "all" && scenario.Profile != "controls"
            )
            .ToArray();
        if (
            !external
            && (
                selected.Length == 0
                || controls && (options.ContainsKey("--profile") || scenarioId is not null)
            )
        )
        {
            throw new ArgumentException(
                scenarioId is null
                    ? $"No scenarios have been implemented for {profile}."
                    : $"Unknown scenario {scenarioId}."
            );
        }
        if (!int.TryParse(options.GetValueOrDefault("--seed", "20261222"), out var seed))
        {
            throw new ArgumentException("--seed requires a 32-bit integer.");
        }
        var requestedExecutable = options.GetValueOrDefault("--executable");
        var supplied =
            requestedExecutable is not null && Path.IsPathFullyQualified(requestedExecutable)
                ? Path.GetFullPath(requestedExecutable)
                : null;
        if (requestedExecutable is not null && !File.Exists(supplied))
        {
            throw new ArgumentException(
                "--executable requires an absolute path to an existing executable."
            );
        }

        var elapsed = Stopwatch.StartNew();
        var started = DateTimeOffset.UtcNow;
        var head = await Command("git", ["rev-parse", "HEAD"]);
        var status = await Command("git", ["status", "--porcelain=v1"]);
        var runName = $"run-{started:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..32];
        var run = Directory
            .CreateDirectory(
                Path.GetFullPath(
                    Path.Combine(
                        options.GetValueOrDefault("--output", "artifacts/verification"),
                        runName
                    )
                )
            )
            .FullName;
        await File.WriteAllTextAsync(Path.Combine(run, OwnershipFile), runName);
        System.Console.WriteLine(run);
        string? executable = null;
        string? suppliedHash = null;
        if (supplied is not null)
        {
            suppliedHash = Evidence.Hash(supplied);
            var build = Directory.CreateDirectory(Path.Combine(run, "build")).FullName;
            executable = Path.Combine(build, Path.GetFileName(supplied));
            foreach (var source in Directory.EnumerateFiles(Path.GetDirectoryName(supplied)!))
            {
                if (Fixture.IsApplicationFile(source, supplied))
                {
                    File.Copy(source, Path.Combine(build, Path.GetFileName(source)));
                }
            }
        }
        if (executable is null)
        {
            var build = Path.Combine(run, "build");
            executable = Path.Combine(build, "Serara.exe");
            try
            {
                var buildLog = await Command(
                    "dotnet",
                    ["build", "src/Serara.ConsoleApp", "-c", "Release", "-o", build]
                );
                await File.WriteAllTextAsync(Path.Combine(run, "build.txt"), buildLog);
            }
            catch (Exception ex)
            {
                await File.WriteAllTextAsync(Path.Combine(run, "build.txt"), ex.Message);
                throw;
            }
        }
        var binaryHashes = Directory
            .EnumerateFiles(Path.GetDirectoryName(executable)!)
            .Where(path => Fixture.IsApplicationFile(path, executable))
            .Order(StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetFileName(path),
                Evidence.Hash,
                StringComparer.OrdinalIgnoreCase
            );
        if (!binaryHashes.TryGetValue(Path.GetFileName(executable), out var retainedHash))
        {
            throw new InvalidDataException(
                $"Retained build is missing its executable: {executable}"
            );
        }
        if (suppliedHash is not null && retainedHash != suppliedHash)
        {
            throw new InvalidDataException(
                $"Retained executable differs from the supplied executable: {supplied}"
            );
        }
        if (external)
        {
            return await ExternalVerification.Start(
                profile,
                run,
                executable,
                seed,
                approvedConfig,
                head,
                status,
                binaryHashes,
                supplied is null ? "Release build" : "Supplied binary, unknown provenance"
            );
        }
        var catalog = AcceptanceCatalog.Read();
        var scenarioIds = Scenarios
            .Concat(ControlScenarios.All)
            .Select(scenario => scenario.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (
            scenarioIds.Count != Scenarios.Length + ControlScenarios.All.Length
            || catalog
                .SelectMany(requirement => requirement.Evidence)
                .Any(reference => !scenarioIds.Contains(reference.Scenario))
        )
        {
            throw new InvalidDataException(
                "Scenario IDs must be unique, and every acceptance catalog reference must be registered."
            );
        }
        var results = new List<ScenarioResult>();
        foreach (var scenario in selected)
        {
            var result = await RunScenario(scenario, run, executable, seed);
            results.Add(result);
            System.Console.WriteLine($"{result.Id} {result.Verdict} {result.Title}");
        }
        var controlRun = selected.All(scenario => scenario.Profile == "controls");
        var controlsDetected =
            controlRun && results.All(ControlDetected) && (!controls || scenarioId is null);
        var failed = results.Any(result => result.Verdict == "FAIL");
        var blocked = results.Any(result => result.Verdict == "BLOCKED");
        var controlVerdict = controls
            ? controlsDetected
                ? "PASS"
                : "FAIL"
            : "NOT RUN";
        var coverage = catalog
            .Select(requirement =>
                requirement.Id == "VER-04"
                    ? new CoverageEntry(
                        requirement,
                        controls ? controlVerdict : "NOT RUN",
                        controls
                            ? "Every control must fail for its assigned reason."
                            : "Run the separate controls command.",
                        controls
                            ? results
                                .SelectMany(result =>
                                    result
                                        .Checks.Where(check => check.Verdict == "FAIL")
                                        .Select(check =>
                                            $"{result.Id}/playback.html#t={check.Milliseconds}"
                                        )
                                )
                                .ToArray()
                            : []
                    )
                    : AcceptanceCatalog.Evaluate(requirement, results)
            )
            .ToArray();
        failed |= !controlRun && coverage.Any(entry => entry.Verdict == "FAIL");
        var selectedVerdict =
            controls ? controlVerdict
            : failed ? "FAIL"
            : blocked ? "BLOCKED"
            : "PASS";
        var local =
            controlRun ? "NOT RUN"
            : selectedVerdict != "PASS" ? selectedVerdict
            : profile == "all" && scenarioId is null ? "PASS"
            : "NOT RUN";
        var acceptance =
            (!controlRun && failed)
            || (controls && !controlsDetected)
            || coverage.Any(entry => entry.Verdict == "FAIL")
                ? "FAIL"
            : coverage.All(entry => entry.Verdict == "PASS") ? "PASS"
            : "INCOMPLETE";
        var command =
            $"dotnet run --project {Project} -- {string.Join(" ", args.Select(argument => argument.Any(char.IsWhiteSpace) ? $"\"{argument}\"" : argument))}";
        var counts = coverage
            .GroupBy(entry => entry.Verdict)
            .ToDictionary(group => group.Key, group => group.Count());
        var coverageSummary = string.Join(
            ", ",
            counts.OrderBy(pair => pair.Key).Select(pair => $"{pair.Value} {pair.Key}")
        );
        var measurements = results
            .Where(result => File.Exists(Path.Combine(run, result.Id, "measurements.json")))
            .Select(result => $"{result.Id}/measurements.json")
            .ToArray();
        var headline =
            $"Selected {selectedVerdict}. Local {local}. Controls {controlVerdict}. Acceptance {acceptance}. Desktop and live NOT RUN.";
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "acceptance.json"),
            Path.Combine(run, "acceptance.json")
        );
        Evidence.WriteJson(
            Path.Combine(run, "results.json"),
            new
            {
                Acceptance = acceptance,
                Selected = selectedVerdict,
                Local = local,
                Controls = controlVerdict,
                ControlOutcomes = results
                    .Where(result => ControlScenarios.ExpectedFailure(result.Id) is not null)
                    .ToDictionary(result => result.Id, ControlDetected),
                Desktop = "NOT RUN",
                Live = "NOT RUN",
                Profile = controls ? "controls"
                : scenarioId is null ? profile
                : "scenario",
                RunDirectory = run,
                Started = started,
                ElapsedMs = elapsed.ElapsedMilliseconds,
                Head = head,
                Dirty = status.Length != 0,
                WorkingTree = status,
                Executable = executable,
                Provenance = supplied is null
                    ? "Release build"
                    : "Supplied binary, unknown provenance",
                BinaryHashes = binaryHashes,
                Seed = seed,
                Os = RuntimeInformation.OSDescription,
                Runtime = RuntimeInformation.FrameworkDescription,
                VerifierVersion = GetType().Assembly.GetName().Version?.ToString(),
                VerifierHash = Evidence.Hash(GetType().Assembly.Location),
                ProcessorCount = Environment.ProcessorCount,
                Command = command,
                CoverageCounts = counts,
                Coverage = coverage,
                Measurements = measurements,
                Results = results,
            }
        );
        var summary = new List<string>
        {
            "# Serara verification",
            "",
            headline,
            "",
            $"HEAD `{head}`. {(status.Length == 0 ? "Clean" : "Dirty")} tree. Seed `{seed}`.",
            "",
            $"Coverage: {coverageSummary}. See [results.json](results.json) and the [catalog](acceptance.json).",
            "",
            $"`{command}`",
            "",
        };
        var report = new List<string>
        {
            "<!doctype html><meta charset=utf-8><title>Serara verification</title><h1>Serara verification</h1>",
            $"<p>{Evidence.Html(headline)}</p>",
            $"<p>HEAD <code>{Evidence.Html(head)}</code>. {(status.Length == 0 ? "Clean" : "Dirty")} tree. Seed {seed}.</p>",
            $"<p>{started:u}. {elapsed.Elapsed.TotalSeconds:F1} s. {Evidence.Html(RuntimeInformation.OSDescription)}. {Evidence.Html(RuntimeInformation.FrameworkDescription)}.</p>",
            $"<p>{Evidence.Html(executable)}. {(supplied is null ? "Release build" : "Supplied binary, unknown source provenance")}.</p>",
            $"<p><code>{Evidence.Html(command)}</code></p>",
            "<p><a href='results.json'>Machine-readable results</a> · <a href='acceptance.json'>Acceptance catalog</a></p>",
            "<details><summary>Executable and application assembly hashes</summary><ul>",
        };
        report.AddRange(
            binaryHashes.Select(pair =>
                $"<li>{Evidence.Html(pair.Key)} <code>{pair.Value}</code></li>"
            )
        );
        report.Add("</ul></details>");
        report.Add(
            $"<h2>Requirement coverage</h2><p>{Evidence.Html(coverageSummary)}</p><table><thead><tr><th>ID</th><th>Profile</th><th>Verdict</th><th>Pass condition</th><th>Reason and evidence</th></tr></thead><tbody>"
        );
        foreach (var entry in coverage)
        {
            var links = string.Join(
                " ",
                entry.Artifacts.Select(path =>
                    $"<a href='{Evidence.Html(path)}'>{Evidence.Html(path)}</a>"
                )
            );
            report.Add(
                $"<tr><td>{entry.Requirement.Id}</td><td>{entry.Requirement.Profile}</td><td>{entry.Verdict}</td><td>{Evidence.Html(entry.Requirement.PassCondition)}</td><td>{Evidence.Html(entry.Reason)} {links}</td></tr>"
            );
        }
        report.Add("</tbody></table>");
        foreach (var measurement in measurements)
        {
            report.Add($"<p><a href='{measurement}'>Stress measurements</a></p>");
            summary.Add($"[Stress measurements]({measurement})");
        }
        foreach (var result in results)
        {
            var reproduce =
                $"dotnet run --project {Project} -- run --scenario {result.Id} --seed {seed}"
                + (supplied is null ? "" : $" --executable \"{supplied}\"");
            summary.Add(
                $"## {result.Id} {result.Verdict}\n\n`{reproduce}`\n\n[Reconstructed terminal playback]({result.Id}/playback.html)\n"
            );
            report.Add(
                $"<h2>{result.Id} {result.Verdict}</h2><p><code>{Evidence.Html(reproduce)}</code></p><p><a href='{result.Id}/playback.html'>Reconstructed terminal playback</a></p><ul>"
            );
            foreach (
                var artifact in new[]
                {
                    "config.json",
                    "diagnostics.txt",
                    "redirected.json",
                    "terminal.cast",
                    "dispatch.json",
                    "cached-metadata.json",
                    "search-history-v2.json",
                    "search-history.json",
                    "restart/playback.html",
                    "restart/checks.json",
                    "restart/terminal.cast",
                }
            )
            {
                var relative = $"{result.Id}/{artifact}";
                if (File.Exists(Path.Combine(run, relative)))
                {
                    report.Add($"<li><a href='{relative}'>{artifact}</a></li>");
                }
            }
            foreach (var check in result.Checks)
            {
                summary.Add(
                    $"- {check.Verdict} {check.Name}. Expected {check.Expected}. Observed {check.Observed}. [{check.Milliseconds} ms]({result.Id}/playback.html#t={check.Milliseconds})"
                );
                report.Add(
                    $"<li><a href='{result.Id}/playback.html#t={check.Milliseconds}'>{check.Milliseconds} ms</a> {check.Verdict} {Evidence.Html(check.Name)}. Expected {Evidence.Html(check.Expected)}. Observed {Evidence.Html(check.Observed)}.</li>"
                );
            }
            report.Add("</ul>");
        }
        await File.WriteAllLinesAsync(Path.Combine(run, "summary.md"), summary);
        await File.WriteAllLinesAsync(Path.Combine(run, "report.html"), report);
        if (zip)
        {
            await ZipFile.CreateFromDirectoryAsync(run, $"{run}.zip");
        }
        return controls ? (controlsDetected ? 0 : 1)
            : failed ? 1
            : blocked ? 2
            : 0;
    }

    internal static string[] LocalScenarioIds =>
        Scenarios.Select(scenario => scenario.Id).ToArray();

    internal static bool ControlDetected(ScenarioResult result)
    {
        var failure = result.Checks.Where(check => check.Verdict == "FAIL").ToArray();
        return result.Verdict == "FAIL"
            && result.Checks.All(check => check.Verdict is "PASS" or "FAIL")
            && failure.Length == 1
            && failure[0].Name == ControlScenarios.ExpectedFailure(result.Id)
            && (
                result.Id switch
                {
                    "CTL-003" => failure[0]
                        .Observed.Contains("Process exited (0)", StringComparison.Ordinal),
                    "CTL-004" => failure[0]
                        .Observed.Contains("screen-01.txt", StringComparison.Ordinal),
                    "CTL-006" => failure[0].Observed == "A recorded operator launch is required.",
                    "CTL-007" => failure[0]
                        .Observed.Contains("restart/playback.html", StringComparison.Ordinal),
                    "CTL-008" => failure[0]
                        .Observed.Contains("invalid workspace/dispatch/", StringComparison.Ordinal),
                    "CTL-009" => failure[0].Observed
                        == "Evidence validation failed: invalid measurements.json",
                    "CTL-010" => failure[0].Observed
                        == "Missing or reused observation for metadata.",
                    "CTL-011" => failure[0]
                        .Observed.Contains("invalid terminal.cast", StringComparison.Ordinal),
                    "CTL-012" => failure[0]
                        .Observed.Contains("invalid workspace/dispatch/", StringComparison.Ordinal),
                    "CTL-013" => failure[0].Observed
                        == "Evidence validation failed: invalid measurements.json",
                    "CTL-014" => failure[0].Observed
                        == "Evidence validation failed: invalid screen-06.txt",
                    "CTL-005" => failure[0]
                        .Observed.Contains(
                            "Timed out waiting for an impossible control checkpoint",
                            StringComparison.Ordinal
                        ),
                    _ => true,
                }
            );
    }

    private static async Task<ScenarioResult> RunScenario(
        Scenario scenario,
        string run,
        string executable,
        int seed
    )
    {
        var directory = Directory.CreateDirectory(Path.Combine(run, scenario.Id)).FullName;
        var workspace = Path.Combine(directory, "workspace");
        var checks = new List<Check>();
        try
        {
            if (
                scenario.RequiresNtfs
                && !string.Equals(
                    new DriveInfo(Path.GetPathRoot(directory)!).DriveFormat,
                    "NTFS",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                throw new PlatformNotSupportedException(
                    "Use a local NTFS --output directory for the fixture oplock."
                );
            }
            var fixture = new Fixture(workspace, executable, seed);
            scenario.Prepare?.Invoke(fixture);
            using var dependency = scenario.StartDependency?.Invoke(fixture);
            File.Copy(
                Path.Combine(workspace, "config.json"),
                Path.Combine(directory, "config.json")
            );
            var terminal = new TerminalSession(
                fixture,
                directory,
                shell: scenario.Shell,
                term: scenario.Term,
                directoryContract: scenario.DirectoryContract
            );
            var context = new ScenarioContext(fixture, terminal, directory);
            try
            {
                await scenario.Execute(context);
            }
            catch (Exception ex)
            {
                context.Check(
                    "Scenario execution",
                    "Scenario reaches its last checkpoint",
                    false,
                    ex.Message
                );
                await File.WriteAllTextAsync(
                    Path.Combine(directory, "diagnostics.txt"),
                    ex.ToString()
                );
            }
            finally
            {
                await terminal.DisposeAsync();
                checks.AddRange(context.Checks);
                var frames = terminal
                    .Frames.Concat(context.CheckpointFrames)
                    .OrderBy(frame => frame.Milliseconds)
                    .ToArray();
                Evidence.Playback(directory, frames, checks);
                context.AlterEvidenceAfterRecording?.Invoke();
            }
        }
        catch (Exception ex)
        {
            await File.AppendAllTextAsync(
                Path.Combine(directory, "diagnostics.txt"),
                ex + Environment.NewLine
            );
            checks.Add(
                new Check(
                    "Verification infrastructure",
                    "BLOCKED",
                    "Fixture and terminal evidence available",
                    ex.Message,
                    0,
                    "diagnostics.txt"
                )
            );
        }
        var issues = checks.Any(check => check.Verdict == "BLOCKED")
            ? []
            : ScenarioEvidence.Validate(scenario.Id, directory, workspace, checks);
        if (issues.Count > 0)
        {
            var message = $"Evidence validation failed: {string.Join(", ", issues)}";
            await File.AppendAllTextAsync(
                Path.Combine(directory, "diagnostics.txt"),
                message + Environment.NewLine
            );
            checks.Add(
                new Check(
                    "Evidence validation",
                    "FAIL",
                    "All required evidence exists",
                    message,
                    0,
                    "diagnostics.txt"
                )
            );
        }
        var verdict =
            checks.Any(check => check.Verdict == "FAIL") ? "FAIL"
            : checks.Count == 0 || checks.Any(check => check.Verdict == "BLOCKED") ? "BLOCKED"
            : "PASS";
        if (verdict == "PASS")
        {
            foreach (var name in new[] { "Logs", "dispatch", "SearchResults" })
            {
                var source = Path.Combine(workspace, name);
                if (Directory.Exists(source))
                {
                    Directory.Move(source, Path.Combine(directory, name));
                }
            }
            foreach (var name in new[] { "search-history-v2.json", "search-history.json" })
            {
                var source = Path.Combine(workspace, name);
                if (File.Exists(source))
                {
                    File.Move(source, Path.Combine(directory, name));
                }
            }
            Directory.Delete(workspace, recursive: true);
        }
        return new ScenarioResult(scenario.Id, scenario.Title, verdict, checks);
    }

    private static void CheckPlatform()
    {
        if (
            !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
            || RuntimeInformation.ProcessArchitecture != Architecture.X64
        )
        {
            throw new PlatformNotSupportedException(
                "Use Windows x64 build 17763 or later with the x64 .NET 10 SDK and runtime."
            );
        }
    }

    internal static async Task<string> Command(string file, string[] args)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Could not start {file}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{file} exceeded the command timeout.");
        }
        var stdout = (await output).Trim();
        var stderr = (await error).Trim();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"{file} exited {process.ExitCode}.\n{stdout}\n{stderr}"
            );
        }
        return stdout;
    }
}
