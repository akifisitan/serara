namespace Serara.Console;

internal abstract record AppPhase
{
    private AppPhase() { }

    public sealed record NotStarted : AppPhase;

    public sealed record Initializing : AppPhase;

    public sealed record InitFailed(string Message) : AppPhase;

    public sealed record Ready : AppPhase;

    public sealed record Closing : AppPhase;

    public sealed record ForcedExit : AppPhase;
}

internal enum ExitPrompt
{
    None,
    ConfirmExit,
    ConfirmForceExit,
}

internal sealed class AppLifecycle
{
    public AppPhase Phase { get; private set; } = new AppPhase.NotStarted();
    public ExitPrompt ExitPrompt { get; private set; } = ExitPrompt.None;

    public bool IsReady => Phase is AppPhase.Ready;
    public bool IsClosing => Phase is AppPhase.Closing or AppPhase.ForcedExit;
    public bool IsForced => Phase is AppPhase.ForcedExit;

    public bool BeginInitialization()
    {
        if (Phase is not (AppPhase.NotStarted or AppPhase.InitFailed))
        {
            return false;
        }
        Phase = new AppPhase.Initializing();
        return true;
    }

    public bool MarkReady()
    {
        if (Phase is not AppPhase.Initializing)
        {
            return false;
        }
        Phase = new AppPhase.Ready();
        return true;
    }

    public bool FailInitialization(string message)
    {
        if (Phase is not AppPhase.Initializing)
        {
            return false;
        }
        Phase = new AppPhase.InitFailed(message);
        return true;
    }

    public ExitPrompt? RequestQuit()
    {
        if (ExitPrompt != ExitPrompt.None || Phase is AppPhase.ForcedExit)
        {
            return null;
        }
        ExitPrompt =
            Phase is AppPhase.Closing ? ExitPrompt.ConfirmForceExit : ExitPrompt.ConfirmExit;
        return ExitPrompt;
    }

    public bool RequestForceExitPrompt()
    {
        if (Phase is not AppPhase.Closing || ExitPrompt != ExitPrompt.None)
        {
            return false;
        }
        ExitPrompt = ExitPrompt.ConfirmForceExit;
        return true;
    }

    public void DismissExitPrompt() => ExitPrompt = ExitPrompt.None;

    public bool ConfirmExit()
    {
        if (Phase is AppPhase.Closing or AppPhase.ForcedExit)
        {
            return false;
        }
        ExitPrompt = ExitPrompt.None;
        Phase = new AppPhase.Closing();
        return true;
    }

    public bool ConfirmForceExit()
    {
        if (Phase is not AppPhase.Closing)
        {
            return false;
        }
        ExitPrompt = ExitPrompt.None;
        Phase = new AppPhase.ForcedExit();
        return true;
    }
}
