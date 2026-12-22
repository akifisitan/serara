using Serara.Files;
using Serara.Module.WinServer;
using Serara.Module.WinServer.Console;

namespace Serara.Tests;

internal static class FormModelTests
{
    private sealed class FixedTimeProvider : ITimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now)
        {
            _now = now;
        }

        public DateTimeOffset LocalNow() => _now;

        public DateTimeOffset UtcNow() => _now.ToUniversalTime();
    }

    private sealed class StubPathProvider : IWinApplicationPathProvider
    {
        public bool SupportsArchiveSearch => true;

        public bool SupportsArchive(WinApplicationMetadata metadata) =>
            !string.IsNullOrWhiteSpace(metadata.ArchiveDirectoryName);

        public string GetLiveServerLogPath(WinApplicationMetadata metadata, string serverName) =>
            $"\\\\{serverName}\\{metadata.LogPath}";

        public string GetArchiveServerLogPath(WinApplicationMetadata metadata, string serverName) =>
            $"\\\\archive\\{serverName}\\{metadata.ArchiveDirectoryName}";
    }

    internal static WinApplicationMetadata App(
        string name,
        string[] servers,
        string archiveDirectoryName = ""
    ) =>
        new()
        {
            Name = name,
            TeamName = "Platform",
            UK = "UK",
            ACI = "ACI",
            LogPath = "logs",
            SearchTerm = name,
            Servers = [.. servers],
            LogSearchPattern = "*.log",
            ArchiveDirectoryName = archiveDirectoryName,
        };

    public static void Run()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var preparation = new WinServerSearchRequestPreparation(
            new StubPathProvider(),
            new FixedTimeProvider(now),
            Microsoft.Extensions.Options.Options.Create(
                new WinServerSearchOptions { MinimumSearchPatternLength = 3 }
            )
        );
        var model = new WinServerSearchFormModel(preparation);

        var liveOnlyApp = App("Billing", ["web-01", "web-02"]);
        var archiveApp = App("Payments", ["pay-01"], "archive-logs");
        WinApplicationMetadata[] apps = [liveOnlyApp, archiveApp];

        var records = new[]
        {
            new WinServerSearchHistoryEntry(
                Guid.NewGuid().ToString(),
                now.AddMinutes(-5),
                new WinServerSearchHistoryPayload(
                    "DeletedApp",
                    ["web-01"],
                    now.AddHours(-1),
                    now.AddMinutes(-15),
                    "error",
                    WinServerSearchStrategy.LiveServersOnly
                )
            ),
            new WinServerSearchHistoryEntry(
                Guid.NewGuid().ToString(),
                now.AddMinutes(-1),
                new WinServerSearchHistoryPayload(
                    "Payments",
                    ["pay-01"],
                    now.AddHours(-1),
                    now.AddMinutes(-15),
                    "timeout",
                    WinServerSearchStrategy.ArchiveServersOnly
                )
            ),
        };
        var hydrated = model.HydrateHistory(apps, records);
        if (hydrated.Count != 2)
        {
            throw new InvalidOperationException("Expected 2 hydrated history entries.");
        }
        if (hydrated[0].Request is not WinServerSearchRequest)
        {
            throw new InvalidOperationException(
                "Newest valid history record should stay runnable."
            );
        }
        if (hydrated[1].Request is not UnavailableWinServerHistory)
        {
            throw new InvalidOperationException(
                "History record for deleted app should require correction."
            );
        }

        model.LoadSelection(apps, hydrated[1]);
        var validation = model.Validate();
        model.UpdateFocus(WinServerSearchFormField.Application, validation);
        if (model.VisibleError(WinServerSearchFormField.Application, validation) is null)
        {
            throw new InvalidOperationException(
                "Unavailable history should reveal missing application error."
            );
        }

        model.SelectApplication(liveOnlyApp);
        if (model.Servers.Count != 2 || model.MissingApplication is not null)
        {
            throw new InvalidOperationException(
                "Selecting an application should populate its servers and clear missing state."
            );
        }

        model.PatternText = "ab";
        var shortPatternValidation = model.Validate();
        if (
            model.TrySubmit(shortPatternValidation, out _, out var invalidField)
            || invalidField != WinServerSearchFormField.Pattern
        )
        {
            throw new InvalidOperationException(
                "Submitting a short pattern should fail at the Pattern field."
            );
        }

        model.PatternText = "heartbeat";
        var validValidation = model.Validate();
        if (!model.TrySubmit(validValidation, out var request, out _) || request is null)
        {
            throw new InvalidOperationException("Valid form submission should produce a request.");
        }
        if (request.SelectedData.Name != "Billing" || request.SearchPattern != "heartbeat")
        {
            throw new InvalidOperationException("Prepared request did not match form values.");
        }

        System.Console.WriteLine("Passed WinServerSearchFormModel tests.");
    }
}
