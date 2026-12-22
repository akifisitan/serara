using Serara.Console;

namespace Serara.Tests;

internal static class AppLifecycleTests
{
    public static async Task Run()
    {
        StartsNotStartedAndTransitionsToInitializingOnce();
        FailedInitializationCanRetry();
        ReadyPreservesOpenExitConfirmationPrompt();
        LateInitializationResultsAreIgnoredAfterClosing();
        BeginInitializationIsIgnoredOnceReadyOrClosing();
        ConfirmExitEntersClosingFromAnyPreClosingPhaseAndRejectsDuplicates();
        ForceExitPromptRequiresClosingPhase();
        RequestForceExitPromptSucceedsDuringClosing();
        QuitDuringClosingPromptsAndConfirmsForceExit();
        UiContextReadyDelegatesToProviderWithFallback();
        await UiContextNotifyIgnoresStaleExpiryOfRepeatedMessage();

        System.Console.WriteLine("Passed AppLifecycle tests.");
    }

    private static void StartsNotStartedAndTransitionsToInitializingOnce()
    {
        var lifecycle = new AppLifecycle();
        Check(
            lifecycle.Phase is AppPhase.NotStarted && !lifecycle.IsReady && !lifecycle.IsClosing,
            "Lifecycle must start in NotStarted."
        );
        Check(
            lifecycle.BeginInitialization() && lifecycle.Phase is AppPhase.Initializing,
            "BeginInitialization should move to Initializing."
        );
        Check(
            !lifecycle.BeginInitialization(),
            "BeginInitialization must be ignored while already Initializing."
        );
    }

    private static void FailedInitializationCanRetry()
    {
        var lifecycle = new AppLifecycle();
        lifecycle.BeginInitialization();
        Check(
            lifecycle.FailInitialization("boom")
                && lifecycle.Phase is AppPhase.InitFailed { Message: "boom" },
            "FailInitialization should move to InitFailed."
        );
        Check(
            lifecycle.BeginInitialization() && lifecycle.Phase is AppPhase.Initializing,
            "BeginInitialization should retry from InitFailed."
        );
    }

    private static void ReadyPreservesOpenExitConfirmationPrompt()
    {
        var lifecycle = new AppLifecycle();
        lifecycle.BeginInitialization();
        Check(
            lifecycle.RequestQuit() == ExitPrompt.ConfirmExit,
            "RequestQuit should open ConfirmExit prompt."
        );
        Check(
            lifecycle.RequestQuit() is null,
            "RequestQuit must be ignored while a prompt is already open."
        );
        Check(
            lifecycle.MarkReady()
                && lifecycle.IsReady
                && lifecycle.ExitPrompt == ExitPrompt.ConfirmExit,
            "MarkReady should transition to Ready without clearing an open ExitPrompt."
        );
    }

    private static void LateInitializationResultsAreIgnoredAfterClosing()
    {
        var closing = new AppLifecycle();
        closing.BeginInitialization();
        closing.ConfirmExit();
        Check(
            !closing.MarkReady() && !closing.FailInitialization("late"),
            "Late init results must be ignored once Closing."
        );

        closing.ConfirmForceExit();
        Check(
            !closing.MarkReady() && !closing.FailInitialization("late"),
            "Late init results must be ignored once ForcedExit."
        );
    }

    private static void BeginInitializationIsIgnoredOnceReadyOrClosing()
    {
        var lifecycle = new AppLifecycle();
        lifecycle.BeginInitialization();
        lifecycle.MarkReady();
        Check(!lifecycle.BeginInitialization(), "BeginInitialization must be ignored when Ready.");

        lifecycle.ConfirmExit();
        Check(
            !lifecycle.BeginInitialization(),
            "BeginInitialization must be ignored when Closing."
        );

        lifecycle.ConfirmForceExit();
        Check(
            !lifecycle.BeginInitialization(),
            "BeginInitialization must be ignored when ForcedExit."
        );
    }

    private static void ConfirmExitEntersClosingFromAnyPreClosingPhaseAndRejectsDuplicates()
    {
        var fromNotStarted = new AppLifecycle();
        Check(
            fromNotStarted.ConfirmExit() && fromNotStarted.IsClosing,
            "ConfirmExit should succeed from NotStarted."
        );
        Check(!fromNotStarted.ConfirmExit(), "ConfirmExit must be rejected when already Closing.");
        fromNotStarted.ConfirmForceExit();
        Check(
            !fromNotStarted.ConfirmExit(),
            "ConfirmExit must be rejected when already ForcedExit."
        );

        var fromInitializing = new AppLifecycle();
        fromInitializing.BeginInitialization();
        Check(
            fromInitializing.ConfirmExit() && fromInitializing.IsClosing,
            "ConfirmExit should succeed from Initializing."
        );

        var fromInitFailed = new AppLifecycle();
        fromInitFailed.BeginInitialization();
        fromInitFailed.FailInitialization("offline");
        Check(
            fromInitFailed.ConfirmExit() && fromInitFailed.IsClosing,
            "ConfirmExit should succeed from InitFailed."
        );
    }

    private static void ForceExitPromptRequiresClosingPhase()
    {
        var lifecycle = new AppLifecycle();
        lifecycle.BeginInitialization();
        lifecycle.MarkReady();
        Check(
            !lifecycle.RequestForceExitPrompt() && !lifecycle.ConfirmForceExit(),
            "Force exit must not be allowed before Closing."
        );
    }

    private static void RequestForceExitPromptSucceedsDuringClosing()
    {
        var lifecycle = new AppLifecycle();
        lifecycle.BeginInitialization();
        lifecycle.ConfirmExit();
        Check(
            lifecycle.RequestForceExitPrompt()
                && lifecycle.ExitPrompt == ExitPrompt.ConfirmForceExit,
            "RequestForceExitPrompt should open ConfirmForceExit during Closing."
        );
        Check(
            !lifecycle.RequestForceExitPrompt(),
            "RequestForceExitPrompt must be ignored while a prompt is already open."
        );
        lifecycle.DismissExitPrompt();
        Check(
            lifecycle.ExitPrompt == ExitPrompt.None,
            "DismissExitPrompt should clear the active prompt."
        );
    }

    private static void QuitDuringClosingPromptsAndConfirmsForceExit()
    {
        var lifecycle = new AppLifecycle();
        lifecycle.BeginInitialization();
        lifecycle.MarkReady();
        Check(
            lifecycle.RequestQuit() == ExitPrompt.ConfirmExit && lifecycle.ConfirmExit(),
            "ConfirmExit should move to Closing."
        );
        Check(
            lifecycle.IsClosing && !lifecycle.IsReady && lifecycle.ExitPrompt == ExitPrompt.None,
            "Closing phase flags are inconsistent."
        );
        Check(
            lifecycle.RequestQuit() == ExitPrompt.ConfirmForceExit,
            "Quit while Closing should open ConfirmForceExit."
        );
        Check(
            lifecycle.ConfirmForceExit() && lifecycle.IsForced,
            "ConfirmForceExit should move to ForcedExit."
        );
        Check(lifecycle.RequestQuit() is null, "Quit after ForcedExit must be ignored.");
    }

    private static void UiContextReadyDelegatesToProviderWithFallback()
    {
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()));
        Check(!ui.Ready, "UiContext should default to not ready.");
        ui.Ready = true;
        Check(ui.Ready, "UiContext.Ready should use its backing field without a provider.");

        var lifecycle = new AppLifecycle();
        ui.ReadyProvider = () => lifecycle.IsReady;
        Check(!ui.Ready, "UiContext.Ready should delegate to ReadyProvider when set.");

        lifecycle.BeginInitialization();
        lifecycle.MarkReady();
        Check(ui.Ready, "UiContext.Ready should reflect AppLifecycle.IsReady.");
    }

    private static async Task UiContextNotifyIgnoresStaleExpiryOfRepeatedMessage()
    {
        var gates = new List<TaskCompletionSource>();
        var woke = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()))
        {
            Wake = () => woke.TrySetResult(),
            Delay = (_, _) =>
            {
                var gate = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                gates.Add(gate);
                return gate.Task;
            },
        };

        ui.Notify("Copied path");
        ui.Notify("Copied path");
        Check(gates.Count == 2, "Each notification should schedule its own expiry.");

        gates[0].SetResult();
        await woke.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        Check(
            ui.Message == "Copied path",
            "An earlier expiry timer must not clear a newer identical notification."
        );

        woke = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gates[1].SetResult();
        await woke.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        Check(ui.Message == "", "The latest notification expiry timer should clear the message.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
