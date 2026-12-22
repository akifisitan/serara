namespace Serara.Verification;

internal static class AssessmentControls
{
    public static async Task<int> Run(string output)
    {
        if (Directory.Exists(output) || File.Exists(output))
        {
            throw new IOException("Assessment control output must be a new directory.");
        }
        Directory.CreateDirectory(output);
        var catalog = AcceptanceCatalog.Read();
        var gates = new[]
        {
            "local",
            "controls",
            "desktop",
            "live",
            "contract",
            "review",
            "inspection",
        }
            .Select(id => Synthetic(id, "PASS"))
            .ToList();
        var claims = catalog.Select(row => Synthetic(row.Id, "PASS")).ToList();
        var full = AcceptanceAssessment.Combine(catalog, gates, claims);
        var missing = AcceptanceAssessment.Combine(
            catalog,
            gates,
            claims.Where(row => row.Id != "VER-08").ToList()
        );
        var failure = AcceptanceAssessment.Combine(
            catalog,
            gates,
            [.. claims, Synthetic("VER-04", "FAIL")]
        );
        var unreviewed = AcceptanceAssessment.Combine(
            catalog,
            gates
                .Select(gate =>
                    gate.Id == "desktop"
                        ? gate with
                        {
                            Verdict = AcceptanceAssessment.ReviewedOperatorVerdict("PASS", null),
                        }
                        : gate
                )
                .ToList(),
            claims
        );
        var build = new Dictionary<string, string>
        {
            ["Serara.exe"] = new('A', 64),
            ["Serara.dll"] = new('B', 64),
        };
        string? mismatch = null;
        try
        {
            AcceptanceAssessment.MatchBuild(
                build,
                new Dictionary<string, string>(build) { ["Serara.dll"] = new('C', 64) }
            );
        }
        catch (InvalidDataException ex)
        {
            mismatch = ex.Message;
        }
        var mismatchResult = AcceptanceAssessment.Combine(
            catalog,
            [
                .. gates,
                new AssessmentFinding(
                    "build",
                    mismatch is null ? "PASS" : "FAIL",
                    mismatch ?? "",
                    "",
                    []
                ),
            ],
            claims
        );

        var cli = await CheckCli(output);
        var failedCompact = new ScenarioResult(
            "SRCH-009",
            "Compact Search",
            "FAIL",
            [
                new(
                    "Apply semantic overrides with mouse off and visible focus",
                    "FAIL",
                    "",
                    "",
                    0,
                    "screen-01.txt"
                ),
                new("Compact Search details retain full path", "PASS", "", "", 0, "screen-02.txt"),
            ]
        );
        var mouseFailure = AcceptanceCatalog.Evaluate(
            catalog.Single(row => row.Id == "SHELL-02"),
            [failedCompact],
            new HashSet<EvidenceReference>()
        );
        var otherCheckpoint = new Requirement(
            "control-pass",
            "full",
            "Compact details retain the path",
            [new("SRCH-009", "Compact Search details retain full path")],
            null
        );
        var independent = AcceptanceCatalog.Evaluate(otherCheckpoint, [failedCompact]);
        var outstanding = AcceptanceCatalog.Evaluate(
            otherCheckpoint with
            {
                Gap = "A separate condition needs evidence.",
            },
            [failedCompact]
        );
        var newCheckpoint = AcceptanceCatalog.Evaluate(
            otherCheckpoint with
            {
                Evidence = [new("SRCH-009", "A newly added checkpoint")],
            },
            [failedCompact],
            otherCheckpoint.Evidence.ToHashSet()
        );
        var passed =
            (
                full.Acceptance,
                missing.Acceptance,
                failure.Acceptance,
                unreviewed.Acceptance,
                mismatchResult.Acceptance
            ) == ("PASS", "INCOMPLETE", "FAIL", "INCOMPLETE", "FAIL")
            && cli.All(check => check.Passed)
            && (
                mouseFailure.Verdict,
                independent.Verdict,
                outstanding.Verdict,
                newCheckpoint.Verdict
            ) == ("FAIL", "PASS", "NOT RUN", "NOT RUN");
        Evidence.WriteJson(
            Path.Combine(output, "results.json"),
            new
            {
                Synthetic = true,
                Verdict = passed ? "PASS" : "FAIL",
                Full = full.Acceptance,
                MissingReview = missing.Acceptance,
                PreservedFailure = failure.Acceptance,
                UnreviewedOperator = unreviewed.Acceptance,
                MismatchedBuild = mismatchResult.Acceptance,
                MismatchReason = mismatch,
                PartialScenarioCoverage = new
                {
                    mouseFailure,
                    independent,
                    outstanding,
                    newCheckpoint,
                },
                Cli = cli,
            }
        );
        System.Console.WriteLine(
            $"Synthetic assessment controls {(passed ? "PASS" : "FAIL")}. {Path.GetFullPath(output)}"
        );
        return passed ? 0 : 1;
    }

    private static AssessmentFinding Synthetic(string id, string verdict) =>
        new(id, verdict, "Synthetic assessment control.", "", []);

    private static async Task<CliCheck[]> CheckCli(string output)
    {
        var owned = Directory.CreateDirectory(Path.Combine(output, "run-owned-control")).FullName;
        var unowned = Directory
            .CreateDirectory(Path.Combine(output, "run-unowned-control"))
            .FullName;
        var marker = Path.Combine(owned, ".serara-verification-run");
        await File.WriteAllTextAsync(marker, "run-owned-control");
        var mismatched = Path.Combine(unowned, ".serara-verification-run");
        await File.WriteAllTextAsync(mismatched, "wrong-marker");
        var checks = new List<CliCheck>();
        await Invoke(["cleanup", owned], 0, "", () => !Directory.Exists(owned));
        await Invoke(["cleanup", unowned], 2, "verifier-owned", () => File.Exists(mismatched));
        await Invoke(["cleanup", Path.Combine(output, "missing")], 2, "verifier-owned");
        await Invoke(["run", "--profile"], 2, "Invalid option");
        await Invoke(["run", "--profile", "smoke", "--scenario", "EXP-001"], 2, "either");
        await Invoke(["run", "--profile", "unknown"], 2, "unavailable");
        await Invoke(["run", "--scenario", "unknown"], 2, "Unknown scenario");
        await Invoke(["run", "--seed", "2147483648"], 2, "32-bit");
        await Invoke(["run", "--executable", "Serara.exe"], 2, "absolute path");
        await Invoke(["controls", "--scenario", "CTL-001"], 2, "requires");
        await Invoke(["run", "--profile", "desktop"], 2, "--authorize-desktop");
        var missing = Path.Combine(output, "missing-sources.json");
        await File.WriteAllTextAsync(missing, "{}");
        var assessment = Path.Combine(output, "missing-sources-assessment");
        await Invoke(["assess", missing, assessment], 2, "Acceptance INCOMPLETE");
        foreach (
            var (id, kind) in new[]
            {
                ("VER-02", "inspection"),
                ("VER-02", "contract"),
                ("VER-06", "inspection"),
                ("VER-07", "contract"),
                ("KEY-03", "review"),
                ("EXP-05", "inspection"),
                ("AUTH-03", "contract"),
                ("KEY-02", "inspection"),
            }
        )
        {
            var name = $"{id}-{kind}";
            var submission = Path.Combine(output, $"{name}-submission.json");
            Evidence.WriteJson(
                submission,
                new AssessmentSubmission(
                    kind,
                    "Synthetic control",
                    [],
                    [
                        new(
                            id,
                            "PASS",
                            "Unrelated local evidence.",
                            [new("missing-sources.json", Evidence.Hash(missing))]
                        ),
                    ]
                )
            );
            var manifest = Path.Combine(output, $"{name}-manifest.json");
            Evidence.WriteJson(
                manifest,
                new AssessmentManifest(
                    null,
                    null,
                    [new(Path.GetFileName(submission), Evidence.Hash(submission))],
                    null,
                    null
                )
            );
            var result = Path.Combine(output, name);
            await Invoke(["assess", manifest, result], 1, "Acceptance FAIL", () =>
            {
                using var data = System.Text.Json.JsonDocument.Parse(
                    File.ReadAllText(Path.Combine(result, "results.json"))
                );
                return data.RootElement.GetProperty("Gates")
                        .EnumerateArray()
                        .Any(gate =>
                            gate.GetProperty("Reason").GetString()
                            == $"Invalid scope for {id} in {kind} evidence."
                        )
                    && data.RootElement.GetProperty("Findings").GetArrayLength() == 0;
            });
        }
        return checks.ToArray();

        async Task Invoke(string[] args, int expected, string message, Func<bool>? verify = null)
        {
            var start = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            start.ArgumentList.Add(typeof(AssessmentControls).Assembly.Location);
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }
            using var process = System.Diagnostics.Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var observed = (await stdout) + (await stderr);
            checks.Add(
                new(
                    args,
                    process.ExitCode,
                    observed,
                    process.ExitCode == expected
                        && observed.Contains(message, StringComparison.Ordinal)
                        && (verify?.Invoke() ?? true)
                )
            );
        }
    }

    private sealed record CliCheck(string[] Arguments, int ExitCode, string Output, bool Passed);
}
