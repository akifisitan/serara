using System.Text.Json;

namespace Serara.Verification;

internal sealed record AssessmentArtifact(string Path, string Sha256);

internal sealed record AssessmentClaim(
    string Id,
    string Verdict,
    string Reason,
    AssessmentArtifact[] Artifacts
);

internal sealed record AssessmentSubmission(
    string Kind,
    string Author,
    Dictionary<string, string> BinaryHashes,
    AssessmentClaim[] Claims
);

internal sealed record OperatorApproval(
    string Reviewer,
    string Verdict,
    string Reason,
    AssessmentArtifact[] Artifacts,
    AssessmentClaim[]? Claims = null
);

internal sealed record OperatorSource(string Run, OperatorApproval? Review);

internal sealed record AssessmentManifest(
    string? Local,
    string? Controls,
    AssessmentArtifact[]? Submissions,
    OperatorSource? Desktop,
    OperatorSource? Live
);

internal sealed record AssessmentFinding(
    string Id,
    string Verdict,
    string Reason,
    string Source,
    string[] Artifacts
);

internal sealed record AssessmentResult(
    string Acceptance,
    AssessmentFinding[] Gates,
    AssessmentFinding[] Coverage
);

internal sealed class AcceptanceAssessment
{
    private sealed record RunReport(
        string Profile,
        string RunDirectory,
        string Executable,
        string Head,
        bool Dirty,
        string Provenance,
        string Local,
        string Controls,
        string Selected,
        Dictionary<string, string> BinaryHashes,
        ScenarioResult[] Results
    );

    public int Run(string manifestPath, string destination)
    {
        manifestPath = Path.GetFullPath(manifestPath);
        var root = Path.GetDirectoryName(manifestPath)!;
        var manifest = Read<AssessmentManifest>(manifestPath);
        var catalog = AcceptanceCatalog.Read();
        var gates = new List<AssessmentFinding>();
        var claims = new List<AssessmentFinding>();
        var mappedPrerequisites = new List<AssessmentFinding>();
        RunReport? local = null;
        var sources = new Dictionary<string, JsonElement>();
        var sourceHashes = new Dictionary<string, string>();

        Capture("local", manifest.Local, () =>
        {
            var report = LoadRun(root, manifest.Local!, "all", sources, sourceHashes);
            var run = Path.Combine(root, manifest.Local!);
            var status = ValidateLocal(run, report, claims, mappedPrerequisites, catalog);
            local = report;
            return Finding(
                "local",
                status,
                "All registered local scenarios and retained evidence.",
                manifest.Local!
            );
        });
        Capture("controls", manifest.Controls, () =>
        {
            var report = LoadRun(root, manifest.Controls!, "controls", sources, sourceHashes);
            var run = Path.Combine(root, manifest.Controls!);
            var valid =
                SameIds(
                    report.Results.Select(result => result.Id),
                    ControlScenarios.All.Select(control => control.Id)
                )
                && report.Results.All(result =>
                    VerificationRunner.ControlDetected(result)
                    && result
                        .Checks.Where(check => check.Verdict == "FAIL")
                        .All(check =>
                            check.Name == "Evidence validation" || check.Screen == "diagnostics.txt"
                                ? RequiredFile(run, $"{result.Id}/diagnostics.txt").Length > 0
                                : RequiredFile(run, $"{result.Id}/{check.Screen}").Length > 0
                        )
                )
                && report.Controls == "PASS"
                && report.Selected == "PASS";
            var finding = Finding(
                "controls",
                valid ? "PASS" : "FAIL",
                "Every registered control must fail for its assigned reason.",
                manifest.Controls!
            );
            if (valid && local is null)
            {
                finding = finding with
                {
                    Verdict = "BLOCKED",
                    Reason = "Controls passed. Supply a validated local build for comparison.",
                };
            }
            else if (valid)
            {
                MatchBuild(local?.BinaryHashes, report.BinaryHashes);
            }
            claims.Add(finding with { Id = "VER-04" });
            return finding;
        });

        var contractPassed = false;
        foreach (var reference in manifest.Submissions ?? [])
        {
            Capture("submission", reference.Path, () =>
            {
                var submission = Read<AssessmentSubmission>(VerifyArtifact(root, reference));
                if (
                    submission.Kind is not ("contract" or "inspection" or "review")
                    || string.IsNullOrWhiteSpace(submission.Author)
                    || submission.Claims.Length == 0
                    || !SameIds(
                        submission.Claims.Select(claim => claim.Id),
                        submission.Claims.Select(claim => claim.Id).Distinct()
                    )
                )
                {
                    throw new InvalidDataException("Invalid or duplicate submission claims.");
                }
                var submittedClaims = new List<AssessmentFinding>();
                foreach (var claim in submission.Claims)
                {
                    if (SubmissionKind(claim.Id) != submission.Kind)
                    {
                        throw new InvalidDataException(
                            $"Invalid scope for {claim.Id} in {submission.Kind} evidence."
                        );
                    }
                    ValidateStatement(claim.Verdict, claim.Reason);
                    var artifacts = VerifyArtifacts(root, claim.Artifacts, claim.Verdict);
                    if (claim.Verdict == "PASS" && local is null)
                    {
                        submittedClaims.Add(
                            new AssessmentFinding(
                                claim.Id,
                                "BLOCKED",
                                "Supply a validated local build for comparison.",
                                reference.Path,
                                artifacts
                            )
                        );
                        continue;
                    }
                    if (claim.Verdict == "PASS")
                    {
                        MatchBuild(local?.BinaryHashes, submission.BinaryHashes);
                        if (claim.Id == "VER-05")
                        {
                            ValidateZip(root, manifest.Local!, artifacts);
                            if (manifest.Controls is null)
                            {
                                submittedClaims.Add(
                                    new AssessmentFinding(
                                        claim.Id,
                                        "BLOCKED",
                                        "Supply the controls ZIP for negative evidence.",
                                        reference.Path,
                                        artifacts
                                    )
                                );
                                continue;
                            }
                            ValidateZip(root, manifest.Controls, artifacts);
                        }
                    }
                    submittedClaims.Add(
                        new AssessmentFinding(
                            claim.Id,
                            claim.Verdict,
                            claim.Reason,
                            reference.Path,
                            artifacts
                        )
                    );
                }
                contractPassed |=
                    submission.Kind == "contract"
                    && submittedClaims.Any(claim => claim.Verdict == "PASS");
                claims.AddRange(submittedClaims);
                return Finding(
                    "submission",
                    "PASS",
                    $"{submission.Kind} evidence by {submission.Author}.",
                    reference.Path
                );
            });
        }

        AddOperator("desktop", "VER-06", manifest.Desktop);
        AddOperator("live", "VER-07", manifest.Live);
        claims.AddRange(mappedPrerequisites);

        if (!contractPassed)
        {
            gates.Add(
                Finding(
                    "contract",
                    "NOT RUN",
                    "Supply build-matched nonvisual contract execution.",
                    ""
                )
            );
        }

        var result = Combine(catalog, gates, claims);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            throw new IOException("Assessment output must be a new directory.");
        }
        Directory.CreateDirectory(destination);
        Evidence.WriteJson(
            Path.Combine(destination, "results.json"),
            new
            {
                result.Acceptance,
                result.Gates,
                result.Coverage,
                Findings = claims,
                Manifest = manifest,
                ManifestPath = manifestPath,
                Sources = sources,
                SourceReportHashes = sourceHashes,
            }
        );
        var rows = result
            .Gates.Concat(result.Coverage)
            .Select(item =>
                $"<li>{Evidence.Html(item.Id)} {Evidence.Html(item.Verdict)}. {Evidence.Html(item.Reason)} {Evidence.Html(item.Source)}</li>"
            );
        File.WriteAllText(
            Path.Combine(destination, "report.html"),
            $"<!doctype html><meta charset=utf-8><title>Serara acceptance</title><h1>Acceptance {result.Acceptance}</h1><ul>{string.Concat(rows)}</ul><p><a href='results.json'>Results and source provenance</a></p>"
        );
        System.Console.WriteLine(
            $"Acceptance {result.Acceptance}. {Path.GetFullPath(destination)}"
        );
        return ExitCode(result.Acceptance);

        void Capture(string id, string? source, Func<AssessmentFinding> inspect)
        {
            try
            {
                gates.Add(
                    source is null ? Finding(id, "NOT RUN", "Source absent.", "") : inspect()
                );
            }
            catch (Exception ex)
                when (ex
                        is IOException
                            or InvalidDataException
                            or JsonException
                            or ArgumentException
                            or InvalidOperationException
                            or UnauthorizedAccessException
                            or KeyNotFoundException
                            or NullReferenceException
                )
            {
                gates.Add(Finding(id, "FAIL", ex.Message, source ?? ""));
            }
        }

        void AddOperator(string profile, string requirement, OperatorSource? source)
        {
            Capture(profile, source?.Run, () =>
            {
                var report = RequiredFile(root, $"{source!.Run}/results.json");
                var original = Read<JsonElement>(report);
                sources.Add(profile, original);
                var hash = Evidence.Hash(report);
                sourceHashes.Add(profile, hash);
                var (observed, hashes, reviewedFiles) = ExternalVerification.Assess(
                    Path.Combine(root, source.Run),
                    profile,
                    hash
                );
                if (observed == "FAIL")
                {
                    claims.Add(
                        Finding(requirement, "FAIL", "Operator reported a failure.", source.Run)
                    );
                    return Finding(profile, "FAIL", "Operator reported a failure.", source.Run);
                }
                if (local is null)
                {
                    return Finding(
                        profile,
                        "BLOCKED",
                        "Supply a validated local build for comparison.",
                        source.Run
                    );
                }
                MatchBuild(local.BinaryHashes, hashes);
                var review = source.Review;
                var verdict = "BLOCKED";
                var reason =
                    "Independent review of the original operator report and artifacts is required.";
                string[] evidence = [];
                if (review is not null)
                {
                    ValidateStatement(review.Verdict, review.Reason);
                    evidence = VerifyArtifacts(root, review.Artifacts, review.Verdict);
                    var pinned = evidence
                        .Select(path => Path.GetFullPath(Path.Combine(root, path)))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (
                        string.IsNullOrWhiteSpace(review.Reviewer)
                        || !pinned.Contains(report)
                        || (
                            review.Verdict == "PASS"
                            && reviewedFiles.Any(path => !pinned.Contains(path))
                        )
                    )
                    {
                        throw new InvalidDataException(
                            "Review must identify the reviewer and pin the original operator report and required evidence."
                        );
                    }
                    verdict = ReviewedOperatorVerdict(observed, review.Verdict);
                    reason = review.Reason;
                    var reviewedClaims = new List<AssessmentFinding>();
                    foreach (var claim in review.Claims ?? [])
                    {
                        if (
                            claim.Id == requirement
                            || !catalog.Any(row =>
                                row.Id == claim.Id
                                && (
                                    row.Profile == profile
                                    || row.Id == "VER-02" && profile == "live"
                                )
                            )
                            || reviewedClaims.Any(item => item.Id == claim.Id)
                        )
                        {
                            throw new InvalidDataException(
                                $"Invalid {profile} review claim {claim.Id}."
                            );
                        }
                        ValidateStatement(claim.Verdict, claim.Reason);
                        var linked = VerifyArtifacts(root, claim.Artifacts, claim.Verdict);
                        if (
                            claim.Id == "VER-02"
                            && claim.Verdict == "PASS"
                            && verdict == "PASS"
                            && !linked.Any(path =>
                                string.Equals(
                                    Path.GetFullPath(Path.Combine(root, path)),
                                    Path.GetFullPath(
                                        Path.Combine(
                                            root,
                                            source.Run,
                                            "operator-evidence/dataset/observation.json"
                                        )
                                    ),
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                        )
                        {
                            throw new InvalidDataException(
                                "VER-02 requires the approved live dataset observation."
                            );
                        }
                        reviewedClaims.Add(
                            new AssessmentFinding(
                                claim.Id,
                                claim.Verdict == "PASS" ? verdict : claim.Verdict,
                                claim.Reason,
                                source.Run,
                                linked
                            )
                        );
                    }
                    claims.AddRange(reviewedClaims);
                }
                claims.Add(
                    new AssessmentFinding(requirement, verdict, reason, source.Run, evidence)
                );
                return new AssessmentFinding(profile, verdict, reason, source.Run, evidence);
            });
        }
    }

    private static string? SubmissionKind(string id) =>
        id switch
        {
            "SRCH-05"
            or "SRCH-10"
            or "SRCH-11"
            or "SRCH-13"
            or "SEL-03"
            or "KEY-02"
            or "OPEN-05"
            or "OPEN-06"
            or "OPEN-08" => "contract",
            "SHELL-01" or "AUTH-03" or "VER-01" or "VER-03" or "VER-05" => "inspection",
            "VER-08" => "review",
            _ => null,
        };

    private static RunReport LoadRun(
        string root,
        string relative,
        string profile,
        Dictionary<string, JsonElement> sources,
        Dictionary<string, string> sourceHashes
    )
    {
        var path = RequiredFile(root, $"{relative}/results.json");
        var original = Read<JsonElement>(path);
        sourceHashes.Add(profile, Evidence.Hash(path));
        sources.Add(profile, original);
        var report = original.Deserialize<RunReport>()!;
        var run = Path.Combine(root, relative);
        if (
            report.Profile != profile
            || !Path.IsPathFullyQualified(report.RunDirectory)
            || !Path.IsPathFullyQualified(report.Executable)
            || File.ReadAllText(RequiredFile(run, ".serara-verification-run"))
                != Path.GetFileName(report.RunDirectory)
        )
        {
            throw new InvalidDataException(
                $"Supply an original {profile} report with its run artifacts."
            );
        }
        var executable = RequiredFile(run, $"build/{Path.GetFileName(report.Executable)}");
        var actual = Directory
            .EnumerateFiles(Path.GetDirectoryName(executable)!)
            .Where(file => Fixture.IsApplicationFile(file, executable))
            .Select(Path.GetFileName)
            .ToArray();
        if (!SameIds(actual, report.BinaryHashes.Keys))
        {
            throw new InvalidDataException("Retained build file list differs from the report.");
        }
        foreach (var (name, hash) in report.BinaryHashes)
        {
            VerifyArtifact(run, new AssessmentArtifact($"build/{name}", hash));
        }
        RequiredFile(run, "report.html");
        RequiredFile(run, "summary.md");
        return report;
    }

    private static string ValidateLocal(
        string run,
        RunReport report,
        List<AssessmentFinding> claims,
        List<AssessmentFinding> mappedPrerequisites,
        Requirement[] catalog
    )
    {
        var failed =
            report.Results.Any(result => result.Verdict == "FAIL")
            || report.Selected == "FAIL"
            || report.Local == "FAIL";
        var ids = report.Results.Select(result => result.Id).ToArray();
        if (
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length
            || ids.Except(VerificationRunner.LocalScenarioIds, StringComparer.Ordinal).Any()
            || !failed && !SameIds(ids, VerificationRunner.LocalScenarioIds)
        )
        {
            throw new InvalidDataException(
                "The local report must contain every registered local scenario exactly once."
            );
        }
        foreach (var result in report.Results.Where(result => result.Verdict == "PASS"))
        {
            if (result.Checks.Count == 0 || result.Checks.Any(check => check.Verdict != "PASS"))
            {
                throw new InvalidDataException(
                    $"{result.Id} contradicts its passed scenario verdict."
                );
            }
            var directory = Path.Combine(run, result.Id);
            var issues = ScenarioEvidence.Validate(
                result.Id,
                directory,
                directory,
                result.Checks,
                Path.Combine(report.RunDirectory, result.Id, "workspace")
            );
            if (issues.Count > 0)
            {
                throw new InvalidDataException($"{result.Id}: {string.Join(", ", issues)}");
            }
        }
        var recordedReferences = AcceptanceCatalog
            .Read(RequiredFile(run, "acceptance.json"))
            .SelectMany(requirement => requirement.Evidence)
            .ToHashSet();
        foreach (var requirement in catalog.Where(requirement => requirement.Profile != "controls"))
        {
            var coverage = AcceptanceCatalog.Evaluate(
                requirement,
                report.Results,
                recordedReferences
            );
            failed |= coverage.Verdict == "FAIL";
            claims.Add(
                new AssessmentFinding(
                    requirement.Id,
                    coverage.Verdict,
                    coverage.Reason,
                    run,
                    coverage.Artifacts
                )
            );
            if (requirement.Evidence.Length > 0)
            {
                var mapped = AcceptanceCatalog.Evaluate(
                    requirement with
                    {
                        Gap = null,
                    },
                    report.Results,
                    recordedReferences
                );
                if (mapped.Verdict != "PASS")
                {
                    mappedPrerequisites.Add(
                        new AssessmentFinding(
                            requirement.Id,
                            mapped.Verdict == "NOT RUN" ? "BLOCKED" : mapped.Verdict,
                            "A mapped checkpoint has not passed.",
                            run,
                            mapped.Artifacts
                        )
                    );
                }
            }
        }
        if (failed)
        {
            return "FAIL";
        }
        return
            report.Selected == "PASS"
            && report.Local == "PASS"
            && report.Results.All(result => result.Verdict == "PASS")
            ? "PASS"
            : "BLOCKED";
    }

    internal static AssessmentResult Combine(
        Requirement[] catalog,
        List<AssessmentFinding> gates,
        List<AssessmentFinding> claims
    )
    {
        var coverage = catalog
            .Select(requirement =>
            {
                var found = claims.Where(claim => claim.Id == requirement.Id).ToArray();
                return found.FirstOrDefault(claim => claim.Verdict == "FAIL")
                    ?? found.FirstOrDefault(claim => claim.Verdict == "BLOCKED")
                    ?? found.FirstOrDefault(claim => claim.Verdict == "PASS")
                    ?? found.FirstOrDefault()
                    ?? Finding(
                        requirement.Id,
                        "NOT RUN",
                        requirement.Gap ?? "Required evidence missing.",
                        ""
                    );
            })
            .ToArray();
        var all = gates.Concat(coverage).ToArray();
        return new AssessmentResult(
            all.Any(item => item.Verdict == "FAIL") ? "FAIL"
                : all.All(item => item.Verdict == "PASS") ? "PASS"
                : "INCOMPLETE",
            gates.ToArray(),
            coverage
        );
    }

    internal static string ReviewedOperatorVerdict(string observed, string? reviewed) =>
        observed == "FAIL" || reviewed == "FAIL" ? "FAIL"
        : reviewed == "PASS" && observed == "PASS" ? "PASS"
        : "BLOCKED";

    internal static int ExitCode(string verdict) =>
        verdict switch
        {
            "PASS" => 0,
            "FAIL" => 1,
            _ => 2,
        };

    internal static void MatchBuild(
        IReadOnlyDictionary<string, string>? expected,
        IReadOnlyDictionary<string, string> actual
    )
    {
        if (expected is null)
        {
            throw new InvalidDataException(
                "A validated local build is required for matching evidence."
            );
        }
        if (
            expected.Count == 0
            || expected.Count != actual.Count
            || expected.Any(entry =>
                !actual.TryGetValue(entry.Key, out var hash) || hash != entry.Value
            )
        )
        {
            throw new InvalidDataException("Evidence binary hashes differ from the local build.");
        }
    }

    private static void ValidateZip(string root, string local, string[] artifacts)
    {
        var zip = artifacts.SingleOrDefault(path =>
            string.Equals(
                Path.GetFullPath(Path.Combine(root, path)),
                Path.GetFullPath(Path.Combine(root, local)) + ".zip",
                StringComparison.OrdinalIgnoreCase
            )
        ) ?? throw new InvalidDataException($"VER-05 requires the original ZIP for {local}.");
        using var archive = System.IO.Compression.ZipFile.OpenRead(Path.Combine(root, zip));
        var entries = archive.Entries.Select(entry => entry.FullName.Replace('\\', '/')).ToArray();
        if (
            !SameIds(entries, entries.Distinct())
            || entries.Any(name =>
                !Evidence.SafePath(Path.Combine(root, local), name.TrimEnd('/'), out _)
            )
        )
        {
            throw new InvalidDataException("ZIP has invalid or duplicate entry paths.");
        }
        foreach (
            var file in Directory.EnumerateFiles(
                Path.Combine(root, local),
                "*",
                SearchOption.AllDirectories
            )
        )
        {
            var relative = Path.GetRelativePath(Path.Combine(root, local), file).Replace('\\', '/');
            var entry = archive.Entries.SingleOrDefault(item =>
                item.FullName.Replace('\\', '/') == relative
            );
            if (entry is null || entry.Length != new FileInfo(file).Length)
            {
                throw new InvalidDataException($"ZIP entry missing or truncated: {relative}.");
            }
            using var contents = entry.Open();
            if (
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(contents))
                != Evidence.Hash(file)
            )
            {
                throw new InvalidDataException($"ZIP entry differs from original: {relative}.");
            }
        }
    }

    private static bool SameIds(IEnumerable<string?> actual, IEnumerable<string> expected) =>
        actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal));

    private static AssessmentFinding Finding(
        string id,
        string verdict,
        string reason,
        string source
    ) => new(id, verdict, reason, source, []);

    private static void ValidateStatement(string verdict, string reason)
    {
        if (
            verdict is not ("PASS" or "FAIL" or "BLOCKED" or "NOT RUN")
            || string.IsNullOrWhiteSpace(reason)
        )
        {
            throw new InvalidDataException(
                "Each assertion requires a recognized verdict and reason."
            );
        }
    }

    private static string[] VerifyArtifacts(
        string root,
        AssessmentArtifact[] artifacts,
        string verdict
    )
    {
        if (artifacts.Length == 0 && verdict is "PASS" or "FAIL")
        {
            throw new InvalidDataException("A PASS or FAIL claim requires evidence files.");
        }
        return artifacts
            .Select(artifact =>
            {
                VerifyArtifact(root, artifact);
                return artifact.Path;
            })
            .ToArray();
    }

    private static string VerifyArtifact(string root, AssessmentArtifact artifact)
    {
        var path = RequiredFile(root, artifact.Path);
        if (Evidence.Hash(path) != artifact.Sha256)
        {
            throw new InvalidDataException($"Evidence hash differs: {artifact.Path}.");
        }
        return path;
    }

    private static string RequiredFile(string root, string relative) =>
        Evidence.SafePath(root, relative, out var path)
        && File.Exists(path)
        && new FileInfo(path).Length > 0
            ? path
            : throw new InvalidDataException($"Required file missing or empty: {relative}.");

    private static T Read<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path))
        ?? throw new InvalidDataException($"Empty evidence file: {path}.");
}
