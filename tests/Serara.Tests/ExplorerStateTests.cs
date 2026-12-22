using Serara.Module.WinServer;
using Serara.Module.WinServer.Console;

namespace Serara.Tests;

internal static class ExplorerStateTests
{
    public static void Run()
    {
        StartsInChoosingApplication();
        BackClosesDetailsBeforeNavigatingParent();
        BackFromChildNavigatesToParentDirectory();
        BackFromRootWithArchiveStepsThroughSourceServerAndApplication();
        BackFromRootWithoutArchiveSkipsSourceChoice();
        BrowsingLoadFailureShowsStaleErrorAndCancelReturnsToIdle();
        InitialLoadFailureAndCancelAllowRetry();
        BackFromInitialLoadStatesReturnsToSelection();
        FailSourceSelectionHandlesArchiveAndNonArchiveApps();
        ToggleDetailsFlipsBrowsingDetails();
        InvalidTransitionsThrowInvalidOperationException();

        System.Console.WriteLine("Passed ExplorerState tests.");
    }

    private static void StartsInChoosingApplication()
    {
        var state = new ExplorerState();
        Check(
            state.Current is ExplorerStep.ChoosingApplication,
            "Initial explorer step must be ChoosingApplication."
        );
    }

    private static void BackClosesDetailsBeforeNavigatingParent()
    {
        var (state, _, _, _) = CreateBrowsingChildState();
        state.SetDetails(true);

        Check(
            state.StepBack(hasArchive: true, out _) == ExplorerBackOutcome.ClosedDetails
                && state.Current is ExplorerStep.Browsing { Details: false },
            "First back step should close details."
        );
    }

    private static void BackFromChildNavigatesToParentDirectory()
    {
        var (state, _, normalizedRoot, _) = CreateBrowsingChildState();

        Check(
            state.StepBack(hasArchive: true, out var parent) == ExplorerBackOutcome.NavigateParent
                && string.Equals(parent, normalizedRoot, StringComparison.OrdinalIgnoreCase),
            "Back from child directory should navigate to root."
        );
    }

    private static void BackFromRootWithArchiveStepsThroughSourceServerAndApplication()
    {
        var (state, app, normalizedRoot, _) = CreateBrowsingChildState();
        state.CompleteLoad(normalizedRoot);

        Check(
            state.StepBack(hasArchive: true, out _) == ExplorerBackOutcome.ResetSelection
                && state.Current is ExplorerStep.ChoosingSource { Server: "web-01" },
            "Back from root with archive support should return to ChoosingSource."
        );
        Check(
            state.StepBack(hasArchive: true, out _) == ExplorerBackOutcome.ResetSelection
                && state.Current is ExplorerStep.ChoosingServer { Application: var backApp }
                && backApp == app,
            "Next back should return to ChoosingServer."
        );
        Check(
            state.StepBack(hasArchive: true, out _) == ExplorerBackOutcome.ResetSelection
                && state.Current is ExplorerStep.ChoosingApplication,
            "Final back should return to ChoosingApplication."
        );
    }

    private static void BackFromRootWithoutArchiveSkipsSourceChoice()
    {
        var app = FormModelTests.App("Billing", ["srv-01"], "");
        var root = Path.GetFullPath("Logs");
        var state = new ExplorerState();
        state.SelectApplication(app);
        state.SelectServer("srv-01");
        var normalizedRoot = state.BeginSource(archive: false, root);
        state.CompleteLoad(normalizedRoot);

        Check(
            state.StepBack(hasArchive: false, out _) == ExplorerBackOutcome.ResetSelection
                && state.Current is ExplorerStep.ChoosingServer { Application: var backApp }
                && backApp == app,
            "Back from root without archive support should return directly to ChoosingServer."
        );
    }

    private static void BrowsingLoadFailureShowsStaleErrorAndCancelReturnsToIdle()
    {
        var (state, _, _, child) = CreateBrowsingChildState();
        var failingChild = Path.Combine(child, "denied");

        state.BeginLoad(failingChild);
        Check(
            state.Current is ExplorerStep.Browsing { Overlay: BrowsingOverlay.Loading },
            "BeginLoad while browsing should enter Loading overlay."
        );

        state.FailLoad("Access denied");
        Check(
            state.Current
                is ExplorerStep.Browsing
                {
                    Overlay: BrowsingOverlay.StaleError { Error: "Access denied" },
                },
            "FailLoad while browsing should enter StaleError overlay."
        );

        state.BeginLoad(failingChild);
        state.CancelLoad();
        Check(
            state.Current is ExplorerStep.Browsing { Overlay: BrowsingOverlay.Idle },
            "CancelLoad while browsing should return overlay to Idle."
        );
    }

    private static void InitialLoadFailureAndCancelAllowRetry()
    {
        var app = FormModelTests.App("Payments", ["web-01"], "archive");
        var root = Path.GetFullPath("Logs");

        var cancelled = new ExplorerState();
        cancelled.SelectApplication(app);
        cancelled.SelectServer("web-01");
        cancelled.BeginSource(archive: false, root);
        cancelled.CancelLoad();
        Check(
            cancelled.Current is ExplorerStep.InitialLoadFailed { Error: null },
            "Cancelling initial load should transition to InitialLoadFailed with null error."
        );
        cancelled.BeginLoad(root);
        Check(
            cancelled.Current is ExplorerStep.LoadingInitial,
            "BeginLoad should retry from InitialLoadFailed."
        );

        var failed = new ExplorerState();
        failed.SelectApplication(app);
        failed.SelectServer("web-01");
        failed.BeginSource(archive: true, root);
        failed.FailLoad("Network unreachable");
        Check(
            failed.Current is ExplorerStep.InitialLoadFailed { Error: "Network unreachable" },
            "FailLoad during initial load should transition to InitialLoadFailed with the error."
        );
        failed.BeginSource(archive: true, root);
        Check(
            failed.Current is ExplorerStep.LoadingInitial { Archive: true },
            "BeginSource should retry from InitialLoadFailed."
        );
    }

    private static void BackFromInitialLoadStatesReturnsToSelection()
    {
        var app = FormModelTests.App("Payments", ["web-01"], "archive");
        var root = Path.GetFullPath("Logs");

        var loading = new ExplorerState();
        loading.SelectApplication(app);
        loading.SelectServer("web-01");
        loading.BeginSource(archive: true, root);
        Check(
            loading.StepBack(hasArchive: true, out _) == ExplorerBackOutcome.ResetSelection
                && loading.Current is ExplorerStep.ChoosingSource { Server: "web-01" },
            "Back from LoadingInitial with archive support should return to ChoosingSource."
        );

        var failed = new ExplorerState();
        failed.SelectApplication(app);
        failed.SelectServer("web-01");
        failed.BeginSource(archive: false, root);
        failed.FailLoad("Offline");
        Check(
            failed.StepBack(hasArchive: false, out _) == ExplorerBackOutcome.ResetSelection
                && failed.Current is ExplorerStep.ChoosingServer { Application: var backApp }
                && backApp == app,
            "Back from InitialLoadFailed without archive support should return to ChoosingServer."
        );
    }

    private static void FailSourceSelectionHandlesArchiveAndNonArchiveApps()
    {
        var noArchiveApp = FormModelTests.App("Billing", ["srv-01"], "");
        var archiveApp = FormModelTests.App("Payments", ["web-01"], "archive");
        var root = Path.GetFullPath("Logs");

        var nonArchive = new ExplorerState();
        nonArchive.SelectApplication(noArchiveApp);
        nonArchive.SelectServer("srv-01");
        nonArchive.FailSourceSelection(hasArchive: false);
        Check(
            nonArchive.Current is ExplorerStep.ChoosingServer { Application: var billingApp }
                && billingApp == noArchiveApp,
            "Failed source selection without archive support should return to ChoosingServer."
        );

        var archive = new ExplorerState();
        archive.SelectApplication(archiveApp);
        archive.SelectServer("web-01");
        archive.FailSourceSelection(hasArchive: true);
        Check(
            archive.Current is ExplorerStep.ChoosingSource { Server: "web-01" },
            "Failed source selection with archive support should retain ChoosingSource."
        );

        var fromLoading = new ExplorerState();
        fromLoading.SelectApplication(archiveApp);
        fromLoading.SelectServer("web-01");
        fromLoading.BeginSource(archive: true, root);
        fromLoading.FailSourceSelection(hasArchive: true);
        Check(
            fromLoading.Current is ExplorerStep.ChoosingSource { Server: "web-01" },
            "Failed source selection from LoadingInitial should return to ChoosingSource."
        );

        var fromFailed = new ExplorerState();
        fromFailed.SelectApplication(noArchiveApp);
        fromFailed.SelectServer("srv-01");
        fromFailed.BeginSource(archive: false, root);
        fromFailed.FailLoad("Missing");
        fromFailed.FailSourceSelection(hasArchive: false);
        Check(
            fromFailed.Current is ExplorerStep.ChoosingServer { Application: var backApp }
                && backApp == noArchiveApp,
            "Failed source selection from InitialLoadFailed without archive should return to ChoosingServer."
        );
    }

    private static void ToggleDetailsFlipsBrowsingDetails()
    {
        var (state, _, _, _) = CreateBrowsingChildState();
        state.ToggleDetails();
        Check(
            state.Current is ExplorerStep.Browsing { Details: true },
            "ToggleDetails should enable details while browsing."
        );
        state.ToggleDetails();
        Check(
            state.Current is ExplorerStep.Browsing { Details: false },
            "ToggleDetails should disable details on second toggle."
        );
    }

    private static void InvalidTransitionsThrowInvalidOperationException()
    {
        var root = Path.GetFullPath("Logs");
        var app = FormModelTests.App("Payments", ["web-01"], "archive");

        var atStart = new ExplorerState();
        ExpectInvalidOperation(
            () => atStart.SelectServer("web-01"),
            "SelectServer should throw before an application is chosen."
        );
        ExpectInvalidOperation(
            () => atStart.BeginSource(false, root),
            "BeginSource should throw before a server is chosen."
        );
        ExpectInvalidOperation(
            () => atStart.BeginLoad(root),
            "BeginLoad should throw before a source is chosen."
        );

        atStart.SelectApplication(app);
        ExpectInvalidOperation(
            () => atStart.BeginSource(false, root),
            "BeginSource should throw from ChoosingServer."
        );
    }

    private static (
        ExplorerState State,
        WinApplicationMetadata App,
        string NormalizedRoot,
        string Child
    ) CreateBrowsingChildState()
    {
        var state = new ExplorerState();
        var app = FormModelTests.App("Payments", ["web-01"], "archive");
        var root = Path.GetFullPath("Logs");
        var child = Path.Combine(root, "sub");
        state.SelectApplication(app);
        state.SelectServer("web-01");
        var normalizedRoot = state.BeginSource(archive: true, root);
        state.BeginLoad(child);
        state.CompleteLoad(child);
        return (state, app, normalizedRoot, child);
    }

    private static void ExpectInvalidOperation(Action action, string message)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        throw new InvalidOperationException(message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
