namespace Serara.Module.WinServer.Console;

internal enum ExplorerBackOutcome
{
    ClosedDetails,
    NavigateParent,
    ResetSelection,
}

internal abstract record BrowsingOverlay
{
    private BrowsingOverlay() { }

    public sealed record Idle : BrowsingOverlay;

    public sealed record Loading(string Destination) : BrowsingOverlay;

    public sealed record StaleError(string Destination, string Error) : BrowsingOverlay;
}

internal abstract record ExplorerStep
{
    private ExplorerStep() { }

    public sealed record ChoosingApplication : ExplorerStep;

    public sealed record ChoosingServer(WinApplicationMetadata Application) : ExplorerStep;

    public sealed record ChoosingSource(WinApplicationMetadata Application, string Server)
        : ExplorerStep;

    public sealed record LoadingInitial(
        WinApplicationMetadata Application,
        string Server,
        bool Archive,
        string Root,
        string Destination
    ) : ExplorerStep;

    public sealed record InitialLoadFailed(
        WinApplicationMetadata Application,
        string Server,
        bool Archive,
        string Root,
        string Destination,
        string? Error
    ) : ExplorerStep;

    public sealed record Browsing(
        WinApplicationMetadata Application,
        string Server,
        bool Archive,
        string Root,
        string Directory,
        bool Details,
        BrowsingOverlay Overlay
    ) : ExplorerStep;
}

internal sealed class ExplorerState
{
    public ExplorerStep Current { get; private set; } = new ExplorerStep.ChoosingApplication();

    public void SelectApplication(WinApplicationMetadata application) =>
        Current = new ExplorerStep.ChoosingServer(application);

    public void SelectServer(string server)
    {
        var application = Current switch
        {
            ExplorerStep.ChoosingServer choosing => choosing.Application,
            ExplorerStep.ChoosingSource choosing => choosing.Application,
            _ => throw new InvalidOperationException(
                $"Cannot select server from explorer step {Current.GetType().Name}."
            ),
        };
        Current = new ExplorerStep.ChoosingSource(application, server);
    }

    public string BeginSource(bool archive, string rootPath)
    {
        var (application, server) = Current switch
        {
            ExplorerStep.ChoosingSource choosing => (choosing.Application, choosing.Server),
            ExplorerStep.InitialLoadFailed failed => (failed.Application, failed.Server),
            ExplorerStep.LoadingInitial loading => (loading.Application, loading.Server),
            _ => throw new InvalidOperationException(
                $"Cannot select source from explorer step {Current.GetType().Name}."
            ),
        };
        var root = Normalize(rootPath);
        Current = new ExplorerStep.LoadingInitial(application, server, archive, root, root);
        return root;
    }

    public void FailSourceSelection(bool hasArchive)
    {
        Current = Current switch
        {
            ExplorerStep.ChoosingSource source => hasArchive
                ? source
                : new ExplorerStep.ChoosingServer(source.Application),
            ExplorerStep.LoadingInitial loading => hasArchive
                ? new ExplorerStep.ChoosingSource(loading.Application, loading.Server)
                : new ExplorerStep.ChoosingServer(loading.Application),
            ExplorerStep.InitialLoadFailed failed => hasArchive
                ? new ExplorerStep.ChoosingSource(failed.Application, failed.Server)
                : new ExplorerStep.ChoosingServer(failed.Application),
            _ => Current,
        };
    }

    public string BeginLoad(string destination)
    {
        var normalized = Normalize(destination);
        Current = Current switch
        {
            ExplorerStep.LoadingInitial loading => loading with { Destination = normalized },
            ExplorerStep.InitialLoadFailed failed => new ExplorerStep.LoadingInitial(
                failed.Application,
                failed.Server,
                failed.Archive,
                failed.Root,
                normalized
            ),
            ExplorerStep.Browsing browsing => browsing with
            {
                Overlay = new BrowsingOverlay.Loading(normalized),
            },
            _ => throw new InvalidOperationException(
                $"Cannot load directory from explorer step {Current.GetType().Name}."
            ),
        };
        return normalized;
    }

    public void CompleteLoad(string destination)
    {
        var normalized = Normalize(destination);
        Current = Current switch
        {
            ExplorerStep.LoadingInitial loading => new ExplorerStep.Browsing(
                loading.Application,
                loading.Server,
                loading.Archive,
                loading.Root,
                normalized,
                false,
                new BrowsingOverlay.Idle()
            ),
            ExplorerStep.Browsing browsing => browsing with
            {
                Directory = normalized,
                Overlay = new BrowsingOverlay.Idle(),
            },
            _ => Current,
        };
    }

    public void CancelLoad()
    {
        Current = Current switch
        {
            ExplorerStep.LoadingInitial loading => new ExplorerStep.InitialLoadFailed(
                loading.Application,
                loading.Server,
                loading.Archive,
                loading.Root,
                loading.Destination,
                null
            ),
            ExplorerStep.Browsing { Overlay: BrowsingOverlay.Loading } browsing => browsing with
            {
                Overlay = new BrowsingOverlay.Idle(),
            },
            _ => Current,
        };
    }

    public void FailLoad(string error)
    {
        Current = Current switch
        {
            ExplorerStep.LoadingInitial loading => new ExplorerStep.InitialLoadFailed(
                loading.Application,
                loading.Server,
                loading.Archive,
                loading.Root,
                loading.Destination,
                error
            ),
            ExplorerStep.Browsing { Overlay: BrowsingOverlay.Loading loading } browsing =>
                browsing with
                {
                    Overlay = new BrowsingOverlay.StaleError(loading.Destination, error),
                },
            ExplorerStep.Browsing browsing => browsing with
            {
                Overlay = new BrowsingOverlay.StaleError(browsing.Directory, error),
            },
            _ => Current,
        };
    }

    public void SetDetails(bool details)
    {
        if (Current is ExplorerStep.Browsing browsing)
        {
            Current = browsing with { Details = details };
        }
    }

    public void ToggleDetails()
    {
        if (Current is ExplorerStep.Browsing browsing)
        {
            Current = browsing with { Details = !browsing.Details };
        }
    }

    public ExplorerBackOutcome StepBack(bool hasArchive, out string? parentDirectory)
    {
        parentDirectory = null;
        switch (Current)
        {
            case ExplorerStep.Browsing { Details: true } browsing:
                Current = browsing with { Details = false };
                return ExplorerBackOutcome.ClosedDetails;
            case ExplorerStep.Browsing browsing
                when ParentWithinRoot(browsing.Directory, browsing.Root) is { } parent:
                parentDirectory = parent;
                return ExplorerBackOutcome.NavigateParent;
            case ExplorerStep.Browsing browsing:
                Current = hasArchive
                    ? new ExplorerStep.ChoosingSource(browsing.Application, browsing.Server)
                    : new ExplorerStep.ChoosingServer(browsing.Application);
                return ExplorerBackOutcome.ResetSelection;
            case ExplorerStep.LoadingInitial loading:
                Current = hasArchive
                    ? new ExplorerStep.ChoosingSource(loading.Application, loading.Server)
                    : new ExplorerStep.ChoosingServer(loading.Application);
                return ExplorerBackOutcome.ResetSelection;
            case ExplorerStep.InitialLoadFailed failed:
                Current = hasArchive
                    ? new ExplorerStep.ChoosingSource(failed.Application, failed.Server)
                    : new ExplorerStep.ChoosingServer(failed.Application);
                return ExplorerBackOutcome.ResetSelection;
            case ExplorerStep.ChoosingSource source:
                Current = new ExplorerStep.ChoosingServer(source.Application);
                return ExplorerBackOutcome.ResetSelection;
            case ExplorerStep.ChoosingServer:
                Current = new ExplorerStep.ChoosingApplication();
                return ExplorerBackOutcome.ResetSelection;
            default:
                return ExplorerBackOutcome.ResetSelection;
        }
    }

    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal static string? ParentWithinRoot(string directory, string root)
    {
        directory = Normalize(directory);
        root = Normalize(root);
        var prefix = Path.EndsInDirectorySeparator(root)
            ? root
            : root + Path.DirectorySeparatorChar;
        return
            !string.Equals(directory, root, StringComparison.OrdinalIgnoreCase)
            && directory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(directory)
            : null;
    }
}
