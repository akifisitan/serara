namespace Serara.Verification;

internal sealed record Requirement(
    string Id,
    string Profile,
    string PassCondition,
    EvidenceReference[] Evidence,
    string? Gap
);

internal sealed record EvidenceReference(string Scenario, string Check);

internal sealed record CoverageEntry(
    Requirement Requirement,
    string Verdict,
    string Reason,
    string[] Artifacts
);

internal sealed class AcceptanceCatalog
{
    public static Requirement[] Read(string? path = null)
    {
        path ??= Path.Combine(AppContext.BaseDirectory, "acceptance.json");
        var requirements = System.Text.Json.JsonSerializer.Deserialize<Requirement[]>(
            File.ReadAllText(path)
        ) ?? throw new InvalidDataException("The acceptance catalog is empty.");
        if (
            requirements.Length == 0
            || requirements.Select(requirement => requirement.Id).Distinct().Count()
                != requirements.Length
            || requirements.Any(requirement =>
                requirement.Evidence.Length == 0 && string.IsNullOrWhiteSpace(requirement.Gap)
            )
        )
        {
            throw new InvalidDataException(
                "Acceptance requires unique IDs and a reason for every coverage gap."
            );
        }
        return requirements;
    }

    public static CoverageEntry Evaluate(
        Requirement requirement,
        IReadOnlyList<ScenarioResult> results,
        IReadOnlySet<EvidenceReference>? recordedReferences = null
    )
    {
        var artifacts = new List<string>();
        var statuses = new List<string>();
        foreach (var reference in requirement.Evidence)
        {
            var scenario = results.SingleOrDefault(result => result.Id == reference.Scenario);
            var checks = scenario?.Checks.Where(check => check.Name == reference.Check).ToArray()
                ?? [];
            if (checks.Length == 0)
            {
                statuses.Add(
                    scenario?.Verdict switch
                    {
                        null => "NOT RUN",
                        _ when recordedReferences is not null
                                && !recordedReferences.Contains(reference) => "NOT RUN",
                        "BLOCKED" => "BLOCKED",
                        _ => "FAIL",
                    }
                );
            }
            foreach (var check in checks)
            {
                statuses.Add(check.Verdict);
                artifacts.Add($"{reference.Scenario}/{check.Screen}");
            }
            if (
                scenario?.Verdict == "FAIL"
                && scenario.Checks.Any(check => check.Name == "Evidence validation")
            )
            {
                statuses.Add("FAIL");
            }
        }

        if (statuses.Contains("FAIL"))
        {
            return new CoverageEntry(
                requirement,
                "FAIL",
                "A mapped check or its evidence failed.",
                artifacts.ToArray()
            );
        }
        if (statuses.Contains("BLOCKED"))
        {
            return new CoverageEntry(
                requirement,
                "BLOCKED",
                "A mapped scenario could not produce the required check.",
                artifacts.ToArray()
            );
        }
        if (requirement.Gap is { } gap)
        {
            return new CoverageEntry(requirement, "NOT RUN", gap, artifacts.ToArray());
        }
        if (statuses.Count == 0 || statuses.Contains("NOT RUN"))
        {
            return new CoverageEntry(
                requirement,
                "NOT RUN",
                "Run the required profile or scenario.",
                artifacts.ToArray()
            );
        }
        return new CoverageEntry(
            requirement,
            "PASS",
            "All mapped checks passed.",
            artifacts.ToArray()
        );
    }
}
