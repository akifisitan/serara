using Serara.Files;
using Serara.Tui;

namespace Serara.Module.WinServer.Console;

internal sealed class WinServerFileExplorerAction : IInteractiveAction
{
    private readonly WinApplicationCatalog _catalog;
    private readonly IWinApplicationPathProvider _paths;
    private readonly FileSystemEnumerator _files;
    private readonly IFileOpenService _openService;
    private readonly ExplorerState _state = new();
    private readonly Dictionary<string, ResultTable<Entry>> _tables = new(
        StringComparer.OrdinalIgnoreCase
    );
    private SearchablePicker<WinApplicationMetadata>? _applicationPicker;
    private SearchablePicker<string>? _serverPicker;
    private LoadCancellation? _load;

    private sealed record Entry(string Path, string Name, bool Directory);

    public WinServerFileExplorerAction(
        WinApplicationCatalog catalog,
        IWinApplicationPathProvider paths,
        FileSystemEnumerator files,
        IFileOpenService openService
    )
    {
        _catalog = catalog;
        _paths = paths;
        _files = files;
        _openService = openService;
    }

    public string Id => "win-server-explorer";
    public string DisplayName => "Windows server logs";

    public Hex1bWidget Render(UiContext ui)
    {
        var ctx = new RootContext();

        void Back()
        {
            if (_load is not null)
            {
                _load.Cancel();
                return;
            }
            if (_state.Current is ExplorerStep.Browsing { Details: true })
            {
                _state.SetDetails(false);
                return;
            }
            if (
                _state.Current is ExplorerStep.Browsing { Directory: var current }
                && _tables[current].Filter.Length > 0
            )
            {
                _tables[current].Filter = "";
                return;
            }
            ui.FocusContent();
            var hasArchive = CurrentApplication(_state.Current) is { } app && HasArchive(app);
            if (
                _state.StepBack(hasArchive, out var parent) == ExplorerBackOutcome.NavigateParent
                && parent is not null
            )
            {
                Load(ui, parent);
            }
        }

        void Start(WinApplicationMetadata app, string server, bool archive)
        {
            try
            {
                var rootPath = archive
                    ? _paths.GetArchiveServerLogPath(app, server)
                    : _paths.GetLiveServerLogPath(app, server);
                var root = _state.BeginSource(archive, rootPath);
                Load(ui, root);
            }
            catch (Exception ex)
            {
                _state.FailSourceSelection(HasArchive(app));
                ui.Notify(ex.Message);
            }
        }

        if (_state.Current is not ExplorerStep.ChoosingApplication)
        {
            ui.Back(Back);
        }
        if (_load is not null)
        {
            ui.Command("Cancel", _load.Cancel);
        }

        return _state.Current switch
        {
            ExplorerStep.ChoosingApplication => RenderApplicationPicker(ui),
            ExplorerStep.ChoosingServer(var app) => RenderServerPicker(ui, app, Back, Start),
            ExplorerStep.ChoosingSource(var app, var server) => RenderSourceChoice(
                ctx,
                app,
                server,
                Start
            ),
            ExplorerStep.LoadingInitial(_, _, _, _, var destination) => ctx.Center(
                ctx.Text($"Loading {destination}…").Wrap()
            ),
            ExplorerStep.InitialLoadFailed(
                var app,
                var server,
                var archive,
                _,
                var destination,
                var error
            ) => RenderInitialLoadFailed(ctx, ui, app, server, archive, destination, error, Start),
            ExplorerStep.Browsing browsing => RenderBrowsing(ctx, ui, browsing, Back),
            _ => throw new InvalidOperationException(
                $"Unexpected explorer step: {_state.Current.GetType().Name}"
            ),
        };
    }

    private Hex1bWidget RenderApplicationPicker(UiContext ui)
    {
        var picker = _applicationPicker ??= new SearchablePicker<WinApplicationMetadata>(
            "Explorer · Choose application",
            _catalog.Applications,
            application => application.Name
        );
        ui.SetKeyboardHelp(picker.Help);
        ui.Back(() => picker.ClearFilter(), "Clear application filter");
        return picker.Render(
            ui.Options.Theme,
            System.Console.WindowWidth,
            System.Console.WindowHeight,
            selected =>
            {
                _state.SelectApplication(selected);
                _applicationPicker = null;
                _serverPicker = null;
                ui.FocusContent(node => node is TextBoxNode);
            },
            onCopied: ui.Notify
        );
    }

    private Hex1bWidget RenderServerPicker(
        UiContext ui,
        WinApplicationMetadata app,
        Action back,
        Action<WinApplicationMetadata, string, bool> start
    )
    {
        var picker = _serverPicker ??= new SearchablePicker<string>(
            $"{app.Name}  ›  Choose server",
            app.Servers,
            name => name
        );
        ui.SetKeyboardHelp(picker.Help);
        ui.Back(
            () =>
            {
                if (!picker.ClearFilter())
                {
                    back();
                }
            },
            "Clear filter or choose another application"
        );
        return picker.Render(
            ui.Options.Theme,
            System.Console.WindowWidth,
            System.Console.WindowHeight,
            selected =>
            {
                _state.SelectServer(selected);
                _serverPicker = null;
                ui.FocusContent();
                if (!HasArchive(app))
                {
                    start(app, selected, false);
                }
            },
            onCopied: ui.Notify
        );
    }

    private static Hex1bWidget RenderSourceChoice(
        RootContext ctx,
        WinApplicationMetadata app,
        string server,
        Action<WinApplicationMetadata, string, bool> start
    ) =>
        ctx.Center(
            ctx.VStack(v =>
                    [
                        v.Text($"{app.Name}  ›  {server}"),
                        v.Button("Live").OnClick(_ => start(app, server, false)),
                        v.Button("Archive").OnClick(_ => start(app, server, true)),
                    ]
                )
                .FixedWidth(58)
                .FixedHeight(4)
        );

    private static Hex1bWidget RenderInitialLoadFailed(
        RootContext ctx,
        UiContext ui,
        WinApplicationMetadata app,
        string server,
        bool archive,
        string destination,
        string? error,
        Action<WinApplicationMetadata, string, bool> start
    )
    {
        void Retry() => start(app, server, archive);
        ui.Command("Refresh", Retry);
        return ctx.Center(
            ctx.VStack(v =>
                [
                    v.Text(destination).Wrap(),
                    v.Text(error ?? "Directory load cancelled").Wrap(),
                    v.Button("Retry loading directory").OnClick(_ => Retry()),
                ]
            )
        );
    }

    private Hex1bWidget RenderBrowsing(
        RootContext ctx,
        UiContext ui,
        ExplorerStep.Browsing browsing,
        Action back
    )
    {
        var directory = browsing.Directory;
        var table = _tables[directory];
        ui.SetCopy(() =>
        {
            if (table.SelectedCount > 0)
            {
                var paths = table
                    .SelectedItems.Select(item => item.Path)
                    .Where(item => !string.IsNullOrEmpty(item))
                    .ToArray();
                if (paths.Length > 0)
                {
                    return (
                        string.Join(Environment.NewLine, paths),
                        paths.Length == 1 ? "Copied path" : $"Copied {paths.Length} paths"
                    );
                }
            }
            if (table.Current is not { } entry)
            {
                return null;
            }
            var target = entry.Name == ".." ? directory : entry.Path;
            return string.IsNullOrEmpty(target) ? null : (target, "Copied path");
        });
        ui.Command("Details", _state.ToggleDetails);
        if (_load is null)
        {
            var refreshTarget = browsing.Overlay is BrowsingOverlay.StaleError stale
                ? stale.Destination
                : directory;
            ui.Command("Refresh", () => Load(ui, refreshTarget));
        }
        ui.Command("OpenInExplorer", () =>
        {
            try
            {
                Utils.OpenInFileExplorer(directory);
            }
            catch (Exception ex)
            {
                ui.Notify(ex.Message);
            }
        });
        void Open(IReadOnlyList<Entry> rows)
        {
            if (_load is not null || rows.Count == 0)
            {
                return;
            }
            if (rows[0].Directory)
            {
                if (rows[0].Name == "..")
                {
                    if (ExplorerState.ParentWithinRoot(directory, browsing.Root) is { } parent)
                    {
                        Load(ui, parent);
                    }
                }
                else
                {
                    Load(ui, rows[0].Path);
                }
                return;
            }
            var selected = rows.ToDictionary(row => new ModuleSearchResult(
                row.Name,
                new ExplorerSource(row.Path)
            ));
            _openService.Open(
                selected.Keys.ToArray(),
                item => table.Opened(selected[item]),
                table.HiddenCount
            );
        }
        var content = table.Render(ui, Open, back);
        ui.Back(
            back,
            _load is not null ? "Cancel directory load"
                : browsing.Details ? "Close details"
                : table.Filter.Length > 0 ? "Clear filter"
                : "Go back"
        );
        return ctx.VStack(v =>
            [
                v.Text(
                    $"{browsing.Application.Name}  ›  {browsing.Server}  ›  {(browsing.Archive ? "Archive" : "Live")}  ›  {Path.GetRelativePath(browsing.Root, directory)}"
                ),
                browsing.Overlay is BrowsingOverlay.Loading loading
                    ? v.Text($"Loading {loading.Destination}…").Wrap()
                    : v.Text(directory),
                .. browsing.Overlay is BrowsingOverlay.StaleError error
                    ? new Hex1bWidget[]
                    {
                        v.Text($"Stale listing · Could not load {error.Destination}: {error.Error}")
                            .Wrap(),
                    }
                    : [],
                content.FillHeight(),
                .. browsing.Details
                    ? new Hex1bWidget[]
                    {
                        v.Text("File path"),
                        v.Text(table.Current?.Path ?? "").Wrap(),
                    }
                    : [v.Text("Enter browse/open   Tab select   Esc parent")],
            ]
        );
    }

    private static WinApplicationMetadata? CurrentApplication(ExplorerStep step) =>
        step switch
        {
            ExplorerStep.ChoosingServer s => s.Application,
            ExplorerStep.ChoosingSource s => s.Application,
            ExplorerStep.LoadingInitial s => s.Application,
            ExplorerStep.InitialLoadFailed s => s.Application,
            ExplorerStep.Browsing s => s.Application,
            _ => null,
        };

    private static string? CurrentRoot(ExplorerStep step) =>
        step switch
        {
            ExplorerStep.LoadingInitial s => s.Root,
            ExplorerStep.InitialLoadFailed s => s.Root,
            ExplorerStep.Browsing s => s.Root,
            _ => null,
        };

    private bool HasArchive(WinApplicationMetadata app) =>
        _paths.SupportsArchiveSearch && _paths.SupportsArchive(app);

    internal static string? ParentWithinRoot(string directory, string root) =>
        ExplorerState.ParentWithinRoot(directory, root);

    private void Load(UiContext ui, string destination)
    {
        if (_load is not null || ui.Token.IsCancellationRequested)
        {
            return;
        }
        var normalized = _state.BeginLoad(destination);
        var source = new LoadCancellation(ui.Token);
        _load = source;
        ui.TrackDirectoryLoad(ReadDirectory(ui, normalized, source), source.Cancel);
    }

    private async Task ReadDirectory(UiContext ui, string destination, LoadCancellation source)
    {
        Entry[] entries = [];
        string? error = null;
        try
        {
            entries = await Task.Run(
                    () =>
                        _files
                            .EnumerateFilesToFileSystemInfo(
                                destination,
                                new LogFileExploreFilter(),
                                source.Token,
                                ignoreInaccessible: false
                            )
                            .Select(f => new Entry(f.FullName, f.Name, f is DirectoryInfo))
                            .ToArray(),
                    source.Token
                )
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (source.Token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        source.Dispose();
        ui.Post(() =>
        {
            _load = null;
            if (source.Cancelled)
            {
                _state.CancelLoad();
                return;
            }
            if (error is not null)
            {
                _state.FailLoad(error);
                ui.DirectoryLoadFinished($"Directory load failed · {destination}");
                return;
            }
            if (!_tables.TryGetValue(destination, out var table))
            {
                table = new ResultTable<Entry>(
                    x => x.Name,
                    x => x.Directory ? "Directory" : Path.GetExtension(x.Name),
                    "Type",
                    x => !x.Directory,
                    (x, q) =>
                        x.Name == ".." || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                );
                _tables.Add(destination, table);
            }
            if (
                CurrentRoot(_state.Current) is { } root
                && ExplorerState.ParentWithinRoot(destination, root) is not null
            )
            {
                entries = [new Entry(destination, "..", true), .. entries];
            }
            table.Replace(entries);
            _state.CompleteLoad(destination);
            ui.DirectoryLoadFinished($"Directory loaded · {destination}");
        });
    }

    private sealed class LoadCancellation : IDisposable
    {
        private readonly Lock _gate = new();
        private CancellationTokenSource? _source;
        private volatile bool _cancelled;

        public LoadCancellation(CancellationToken lifetime)
        {
            _source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            Token = _source.Token;
        }

        public CancellationToken Token { get; }
        public bool Cancelled => _cancelled || Token.IsCancellationRequested;

        public void Cancel()
        {
            lock (_gate)
            {
                _cancelled = true;
                _source?.Cancel();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _source?.Dispose();
                _source = null;
            }
        }
    }
}
