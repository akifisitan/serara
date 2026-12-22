using System.Globalization;
using System.Text.Json;

namespace Serara.Verification;

internal static partial class ExternalVerification
{
    private const string LaunchFile = "operator-launch.json";
    private const string Workspace = "operator-workspace";
    private const string OperatorEvidence = "operator-evidence";

    private static string PowerShell =>
        Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    private static string SupportScript(string name) =>
        Path.GetFullPath(Path.Combine("tests", "Serara.Verification", name));

    private static OperatorStep[] Checklist(string profile) =>
        profile switch
        {
            "desktop" =>
            [
                new("keys", "Default key forwarding and intercepted alternatives", ["keys"]),
                new("resize", "Resizing and actual rendering", ["expanded", "compact"]),
                new("editor", "Owned editor displays the fixture document", ["document"]),
                new(
                    "restoration",
                    "Parent shell restoration after normal, cancelled, failed and forced shutdown",
                    ["normal", "cancelled", "failed", "forced"]
                ),
            ],
            "live" =>
            [
                new("dataset", "Approved read-only dataset and identity", []),
                new("metadata", "Approved metadata endpoint and authentication", []),
                new("search", "Search of approved files and independently expected results", []),
                new("explorer", "Explorer reads approved paths", []),
            ],
            _ => throw new ArgumentException("Supply a desktop or live operator run."),
        };

    public static int Review(string run, string observations)
    {
        run = Path.GetFullPath(run);
        var launch = RequireLaunch(run);
        var import = ReadJson<OperatorImport>(observations);
        ValidateObservations(run, launch, import);
        var original = ReportPath(run, "results.json");
        if (File.Exists(original) && ReadJson<OperatorResult>(original).OperatorReported == "FAIL")
        {
            throw new InvalidDataException(
                "An operator failure is already recorded. Preserve this run and use a new run for another attempt."
            );
        }
        WriteResult(run, launch, import.Observations);
        return import.Observations.Any(check => check.Verdict == "FAIL") ? 1 : 2;
    }

    internal static (
        string Verdict,
        IReadOnlyDictionary<string, string> Hashes,
        string[] Artifacts
    ) Assess(string run, string profile, string expectedReportHash)
    {
        var launch = RequireLaunch(run);
        var report = ReportPath(run, "results.json");
        if (launch.Profile != profile || Evidence.Hash(report) != expectedReportHash)
        {
            throw new InvalidDataException(
                "Operator review refers to a different original report."
            );
        }
        var original = ReadJson<OperatorResult>(report);
        if (
            original.RunId != launch.RunId
            || original.Profile != profile
            || original.Build is null
            || JsonSerializer.Serialize(original.Build, Evidence.Json)
                != JsonSerializer.Serialize(launch.Build, Evidence.Json)
            || original.IndependentReview != "REQUIRED"
        )
        {
            throw new InvalidDataException("Operator result differs from the original launch.");
        }
        if (original.Observations.Length == 0 && original.OperatorReported == "BLOCKED")
        {
            return ("BLOCKED", launch.Build.BinaryHashes, [report]);
        }
        ValidateObservations(
            run,
            launch,
            new OperatorImport(
                launch.RunId,
                launch.Build.BinaryHashes[Path.GetFileName(launch.Build.Executable)],
                launch.Build.ConfigurationHash,
                original.Observations
            )
        );
        var verdict = ObservationVerdict(original.Observations);
        if (verdict != original.OperatorReported)
        {
            throw new InvalidDataException(
                "Operator-reported verdict contradicts the observations."
            );
        }
        var artifacts = new List<string> { report, ReportPath(run, LaunchFile) };
        foreach (var step in Checklist(profile))
        {
            var check = original.Observations.Single(item => item.Id == step.Id);
            if (check.Verdict is not ("PASS" or "FAIL"))
            {
                continue;
            }
            if (profile == "live")
            {
                artifacts.Add(Artifact(run, step.Id, "observation.json"));
                continue;
            }
            foreach (var sample in check.Verdict == "FAIL" ? ["failure"] : step.Captures)
            {
                artifacts.Add(Artifact(run, step.Id, sample + ".png"));
                artifacts.Add(Artifact(run, step.Id, sample + ".json"));
            }
            if (check.Verdict == "PASS" && step.Id is "keys" or "restoration")
            {
                artifacts.Add(Artifact(run, step.Id, "journey.mp4"));
            }
        }
        return (verdict, launch.Build.BinaryHashes, artifacts.ToArray());
    }

    private static void ValidateObservations(
        string run,
        OperatorLaunch launch,
        OperatorImport import
    )
    {
        var checklist = Checklist(launch.Profile);
        if (
            import.RunId != launch.RunId
            || import.ExecutableHash
                != launch.Build.BinaryHashes[Path.GetFileName(launch.Build.Executable)]
            || import.ConfigurationHash != launch.Build.ConfigurationHash
            || import.Observations is null
            || import.Observations.Length != checklist.Length
            || checklist.Any(step => import.Observations.Count(check => check?.Id == step.Id) != 1)
        )
        {
            throw new InvalidDataException(
                "Supply the recorded run ID, executable and configuration hashes, and one observation per step."
            );
        }

        var digests = new HashSet<string>(StringComparer.Ordinal);
        var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveNotes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in checklist)
        {
            var check = import.Observations.Single(check => check.Id == step.Id);
            if (
                check.Verdict is not ("PASS" or "FAIL" or "BLOCKED" or "NOT RUN")
                || string.IsNullOrWhiteSpace(check.Expected)
                || string.IsNullOrWhiteSpace(check.Observed)
            )
            {
                throw new InvalidDataException($"Invalid observation for {step.Id}.");
            }
            if (check.Verdict is "BLOCKED" or "NOT RUN")
            {
                continue;
            }
            if (
                !observed.Add(Normalize(check.Observed)) || !expected.Add(Normalize(check.Expected))
            )
            {
                throw new InvalidDataException($"Missing or reused observation for {step.Id}.");
            }

            if (launch.Profile == "live")
            {
                var note = Artifact(run, step.Id, "observation.json");
                var evidence = ReadJson<OperatorNote>(note);
                if (
                    evidence.RunId != launch.RunId
                    || evidence.Step != step.Id
                    || string.IsNullOrWhiteSpace(evidence.Evidence)
                    || !liveNotes.Add(Normalize(evidence.Evidence))
                )
                {
                    throw new InvalidDataException(
                        $"Invalid step-specific live evidence for {step.Id}."
                    );
                }
                continue;
            }

            foreach (var sample in check.Verdict == "FAIL" ? ["failure"] : step.Captures)
            {
                ValidateCapture(run, launch, step, sample, digests);
            }
            if (check.Verdict == "PASS" && step.Id is "keys" or "restoration")
            {
                using var clip = File.OpenRead(Artifact(run, step.Id, "journey.mp4"));
                var header = new byte[12];
                if (
                    clip.Read(header) != header.Length
                    || !header.AsSpan(4, 4).SequenceEqual("ftyp"u8)
                    || !digests.Add(
                        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(clip))
                    )
                )
                {
                    throw new InvalidDataException(
                        $"Invalid or repeated desktop video for {step.Id}."
                    );
                }
            }
        }
    }

    private static string Normalize(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static async Task<int> Capture(string run, string stepId, string sample)
    {
        run = Path.GetFullPath(run);
        var launch = RequireLaunch(run);
        if (launch.Profile != "desktop")
        {
            throw new ArgumentException(
                "Owned-window captures are available for synthetic desktop data."
            );
        }
        var step = Checklist(launch.Profile).SingleOrDefault(item => item.Id == stepId);
        if (step is null || (sample != "failure" && !step.Captures.Contains(sample)))
        {
            throw new ArgumentException("Choose a step and capture name from summary.md.");
        }
        var editor = stepId == "editor" && sample != "failure";
        var window = editor ? FindEditors(run, launch).SingleOrDefault() : launch.Terminal;
        var processName = editor ? "powershell" : "WindowsTerminal";
        if (window is null || !window.IsCurrent(processName))
        {
            throw new InvalidOperationException("The requested owned window is unavailable.");
        }

        var image = Artifact(run, stepId, sample + ".png", mustExist: false);
        var metadata = Artifact(run, stepId, sample + ".json", mustExist: false);
        if (File.Exists(image) || File.Exists(metadata))
        {
            throw new IOException("The capture already exists. Keep the original evidence.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        var temp = image + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await VerificationRunner.Command(
                PowerShell,
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-File",
                    SupportScript("Capture-OperatorWindow.ps1"),
                    window.Handle.ToString(CultureInfo.InvariantCulture),
                    window.ProcessId.ToString(CultureInfo.InvariantCulture),
                    window.StartedUtcTicks.ToString(CultureInfo.InvariantCulture),
                    window.Title,
                    temp,
                ]
            );
            var hash = Evidence.Hash(temp);
            File.Move(temp, image);
            Evidence.WriteJson(
                metadata,
                new OperatorCapture(
                    launch.RunId,
                    stepId,
                    sample,
                    DateTimeOffset.UtcNow,
                    window,
                    hash
                )
            );
        }
        finally
        {
            File.Delete(temp);
        }
        System.Console.WriteLine(image);
        return 0;
    }

    public static int Close(string run)
    {
        run = Path.GetFullPath(run);
        var launch = RequireLaunch(run, validateBuild: false);
        var editors = launch.Profile == "desktop" ? FindEditors(run, launch).ToArray() : [];
        foreach (var editor in editors)
        {
            editor.Close("powershell");
        }
        launch.Terminal!.Close("WindowsTerminal");
        return 0;
    }

    private static IEnumerable<OperatorWindow> FindEditors(string run, OperatorLaunch launch)
    {
        foreach (
            var receipt in Directory.EnumerateFiles(
                Path.Combine(run, Workspace),
                "editor-*.receipt"
            )
        )
        {
            if (
                int.TryParse(
                    Path.GetFileNameWithoutExtension(receipt).AsSpan("editor-".Length),
                    out var pid
                )
                && long.TryParse(File.ReadAllText(receipt), out var ticks)
                && OperatorWindow.Find(launch.Title + " editor", "powershell", pid) is { } window
                && window.StartedUtcTicks == ticks
                && ticks >= launch.Started.UtcTicks
            )
            {
                yield return window;
            }
        }
    }

    public static void RequireClosed(string run)
    {
        if (!Evidence.SafePath(run, LaunchFile, out var path))
        {
            throw new InvalidDataException("Invalid operator launch path.");
        }
        if (!File.Exists(path))
        {
            return;
        }
        var launch = ReadJson<OperatorLaunch>(path);
        if (
            launch.Terminal?.IsCurrent("WindowsTerminal") == true
            || launch.Profile == "desktop" && FindEditors(run, launch).Any()
        )
        {
            throw new InvalidOperationException(
                "Close the owned operator windows with external-close before cleanup."
            );
        }
    }

    private static OperatorLaunch RequireLaunch(string run, bool validateBuild = true)
    {
        if (
            !Evidence.SafePath(run, ".serara-verification-run", out var marker)
            || !File.Exists(marker)
            || File.ReadAllText(marker) != Path.GetFileName(run)
            || !Evidence.SafePath(run, LaunchFile, out var receipt)
            || !File.Exists(receipt)
        )
        {
            throw new InvalidDataException("A recorded operator launch is required.");
        }
        var launch = ReadJson<OperatorLaunch>(receipt);
        if (
            launch.RunId == Guid.Empty
            || launch.Profile is not ("desktop" or "live")
            || launch.Build is null
            || launch.Terminal is null
            || launch.Terminal.Handle == 0
            || launch.Terminal.ProcessId <= 0
            || launch.Terminal.Title != launch.Title
            || launch.Title != $"Serara verification {launch.RunId:N}"
            || launch.Started == default
            || launch.Started > DateTimeOffset.UtcNow
            || !ShellReceiptExists(run, launch.RunId)
        )
        {
            throw new InvalidDataException("Invalid or incomplete operator launch record.");
        }
        if (validateBuild)
        {
            ValidateBuild(run, launch.Build);
        }
        return launch;
    }

    private static bool ShellReceiptExists(string run, Guid id) =>
        Evidence.SafePath(run, Path.Combine(Workspace, "launch.receipt"), out var path)
        && File.Exists(path)
        && File.ReadAllText(path).Trim() == id.ToString("N");

    private static void ValidateBuild(string run, OperatorBuild build)
    {
        if (
            build.Head is not { Length: 40 }
            || !build.Head.All(Uri.IsHexDigit)
            || build.BinaryHashes is null
            || !Path.IsPathFullyQualified(build.OriginalExecutable)
            || build.Executable
                != Path.Combine(Workspace, "app", Path.GetFileName(build.OriginalExecutable))
            || !build.BinaryHashes.ContainsKey(Path.GetFileName(build.Executable))
            || !Evidence.SafePath(run, Path.Combine(Workspace, "config.json"), out var config)
            || !File.Exists(config)
            || Evidence.Hash(config) != build.ConfigurationHash
        )
        {
            throw new InvalidDataException("Invalid operator run build or configuration identity.");
        }
        var directory = Path.Combine(run, Workspace, "app");
        if (
            !Directory.Exists(directory)
            || !build
                .BinaryHashes.Keys.ToHashSet(StringComparer.Ordinal)
                .SetEquals(
                    Directory.EnumerateFiles(directory).Select(path => Path.GetFileName(path))
                )
        )
        {
            throw new InvalidDataException(
                "The operator run binary list differs from the recorded build."
            );
        }
        foreach (var (name, hash) in build.BinaryHashes)
        {
            if (
                name != Path.GetFileName(name)
                || !Evidence.SafePath(run, Path.Combine(Workspace, "app", name), out var path)
                || Evidence.Hash(path) != hash
            )
            {
                throw new InvalidDataException($"Operator build identity mismatch for {name}.");
            }
        }
    }

    private static string Artifact(string run, string step, string filename, bool mustExist = true)
    {
        var relative = Path.Combine(OperatorEvidence, step, filename);
        if (
            !Evidence.SafePath(run, relative, out var path)
            || mustExist && (!File.Exists(path) || new FileInfo(path).Length == 0)
        )
        {
            throw new InvalidDataException($"Missing or invalid operator evidence: {relative}.");
        }
        return path;
    }

    private static void ValidateCapture(
        string run,
        OperatorLaunch launch,
        OperatorStep step,
        string sample,
        HashSet<string> digests
    )
    {
        var receipt = ReadJson<OperatorCapture>(Artifact(run, step.Id, sample + ".json"));
        var image = Artifact(run, step.Id, sample + ".png");
        var digest = Evidence.Hash(image);
        using var stream = File.OpenRead(image);
        Span<byte> signature = stackalloc byte[8];
        if (
            stream.Read(signature) != signature.Length
            || !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || receipt.RunId != launch.RunId
            || receipt.Step != step.Id
            || receipt.Sample != sample
            || receipt.Captured < launch.Started
            || receipt.Captured > DateTimeOffset.UtcNow
            || receipt.Window is null
            || receipt.Hash != digest
            || !digests.Add(digest)
            || (
                step.Id == "editor" && sample != "failure"
                    ? receipt.Window.Title != launch.Title + " editor"
                        || receipt.Window.StartedUtcTicks < launch.Started.UtcTicks
                    : receipt.Window != launch.Terminal
            )
        )
        {
            throw new InvalidDataException(
                $"Invalid or repeated owned capture for {step.Id}/{sample}."
            );
        }
    }

    private static T ReadJson<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path))
        ?? throw new InvalidDataException($"Invalid JSON evidence: {Path.GetFileName(path)}.");

    private static string ObservationVerdict(OperatorCheck[] checks) =>
        checks.Any(check => check.Verdict == "FAIL") ? "FAIL"
        : checks.Length > 0 && checks.All(check => check.Verdict == "PASS") ? "PASS"
        : "BLOCKED";

    private static void WriteResult(string run, OperatorLaunch launch, OperatorCheck[] checks)
    {
        var verdict = ObservationVerdict(checks);
        var acceptance = verdict == "FAIL" ? "FAIL" : "INCOMPLETE";
        Evidence.WriteJson(
            ReportPath(run, "results.json"),
            new
            {
                Acceptance = acceptance,
                Local = "NOT RUN",
                Desktop = launch.Profile == "desktop"
                    ? verdict == "FAIL"
                        ? "FAIL"
                        : "BLOCKED"
                    : "NOT RUN",
                Live = launch.Profile == "live"
                    ? verdict == "FAIL"
                        ? "FAIL"
                        : "BLOCKED"
                    : "NOT RUN",
                launch.Profile,
                launch.RunId,
                launch.Started,
                launch.Build,
                Checklist = Checklist(launch.Profile),
                OperatorReported = verdict,
                IndependentReview = "REQUIRED",
                Observations = checks,
            }
        );
        var steps = Checklist(launch.Profile);
        var rows = checks.Select(check =>
        {
            var step = steps.Single(step => step.Id == check.Id);
            var links =
                launch.Profile == "live" ? ["observation.json"]
                : check.Verdict == "FAIL" ? ["failure.png"]
                : step
                    .Captures.Select(sample => sample + ".png")
                    .Concat(step.Id is "keys" or "restoration" ? ["journey.mp4"] : [])
                    .ToArray();
            var evidence = check.Verdict is "PASS" or "FAIL"
                ? string.Join(
                    " ",
                    links.Select(file => $"<a href='operator-evidence/{step.Id}/{file}'>{file}</a>")
                )
                : "";
            return $"<li>{Evidence.Html(check.Verdict)} {Evidence.Html(step.Item)}. Expected {Evidence.Html(check.Expected)}. Observed {Evidence.Html(check.Observed)}. {evidence}</li>";
        });
        File.WriteAllText(
            ReportPath(run, "report.html"),
            $"<!doctype html><meta charset=utf-8><title>Serara operator verification</title><h1>{launch.Profile} operator-reported {verdict}</h1><p>Acceptance {acceptance}. Independent review required.</p><ul>{string.Concat(rows)}</ul><p><a href='summary.md'>Checklist</a> · <a href='results.json'>Results and build identity</a></p>"
        );
    }

    private static string ReportPath(string run, string name)
    {
        if (!Evidence.SafePath(run, name, out var path))
        {
            throw new InvalidDataException($"Invalid report path for {name}.");
        }
        return path;
    }

    private sealed record OperatorBuild(
        string Head,
        bool Dirty,
        string Provenance,
        string OriginalExecutable,
        string Executable,
        IReadOnlyDictionary<string, string> BinaryHashes,
        string ConfigurationHash
    );

    private sealed record OperatorLaunch(
        Guid RunId,
        string Profile,
        DateTimeOffset Started,
        OperatorBuild Build,
        string Title,
        OperatorWindow? Terminal
    );

    private sealed record OperatorResult(
        Guid RunId,
        string Profile,
        OperatorBuild Build,
        string IndependentReview,
        string OperatorReported,
        OperatorCheck[] Observations
    );

    private sealed record OperatorStep(string Id, string Item, string[] Captures);

    private sealed record OperatorImport(
        Guid RunId,
        string ExecutableHash,
        string ConfigurationHash,
        OperatorCheck[] Observations
    );

    private sealed record OperatorCheck(
        string Id,
        string Verdict,
        string Expected,
        string Observed
    );

    private sealed record OperatorNote(Guid RunId, string Step, string Evidence);

    private sealed record OperatorCapture(
        Guid RunId,
        string Step,
        string Sample,
        DateTimeOffset Captured,
        OperatorWindow Window,
        string Hash
    );
}
