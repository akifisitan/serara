using Hex1b;
using Hex1b.Input;
using Hex1b.Nodes;
using Hex1b.Widgets;
using Serara.Tui;

namespace Serara.Console;

public sealed class SeraraConsoleApplication
{
    private readonly UiContext _ui;
    private readonly SearchWorkspace _search;
    private readonly ActivityWorkspace _activity;
    private readonly IInteractiveAction[] _explorers;
    private readonly IEnumerable<IConsoleInitializer> _initializers;
    private readonly AppLifecycle _lifecycle = new();
    private Action _stop = null!;
    private int _explorer;
    private Exception? _shutdownFailure;
    private CancellationTokenSource _initializeCancellation = null!;
    private Task _initializing = Task.CompletedTask;
    private Hex1bApp _app = null!;
    private (WorkspaceId Page, Dialog? Dialog, bool Ready, bool Fits, Type Widget)? _screen;
    private readonly Dictionary<
        (WorkspaceId Page, Type Widget),
        (int Focus, int? Scroll)
    > _contentFocus = [];
    private int? _restoreScroll;

    internal SeraraConsoleApplication(
        UiContext ui,
        SearchWorkspace search,
        ActivityWorkspace activity,
        IEnumerable<IInteractiveAction> explorers,
        IEnumerable<IConsoleInitializer> initializers
    )
    {
        _ui = ui;
        _ui.ReadyProvider = () => _lifecycle.IsReady;
        _search = search;
        _activity = activity;
        _explorers = explorers.ToArray();
        _initializers = initializers;
    }

    public async Task Run(CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var initialization = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _initializeCancellation = initialization;
        _ui.Token = lifetime.Token;
        var builder = Hex1bTerminal
            .CreateBuilder()
            .WithMouse(_ui.Options.MouseEnabled)
            .WithHex1bApp(
                o =>
                {
                    o.EnableDefaultCtrlCExit = false;
                    o.EnableMouse = _ui.Options.MouseEnabled;
                },
                (Hex1bApp app) =>
                {
                    _app = app;
                    _ui.Wake = app.Invalidate;
                    _stop = app.RequestStop;
                    return Render;
                }
            );
        if (OperatingSystem.IsWindows() && !_ui.Options.MouseEnabled)
        {
            builder.WithPresentation(new WindowsKeyboardPresentation());
        }
        var terminal = builder.Build();
        await using var terminalScope = terminal.ConfigureAwait(false);
        try
        {
            await terminal.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ui.Wake = null;
            var cancellation = lifetime.CancelAsync();
            if (!_lifecycle.IsForced)
            {
                await cancellation.ConfigureAwait(false);
            }
        }
        if (_lifecycle.IsForced)
        {
            throw new ForcedExitException();
        }
        if (_shutdownFailure is { } failure)
        {
            throw new InvalidOperationException("An operation failed during shutdown.", failure);
        }
    }

    private void StartInitialization() =>
        _initializing = Task.Run(() => Initialize(_initializeCancellation.Token));

    private async Task Initialize(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var initializer in _initializers)
            {
                await initializer.Initialize(cancellationToken).ConfigureAwait(false);
            }
            _ui.Post(() => _lifecycle.MarkReady());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _ui.Post(() => _lifecycle.FailInitialization(ex.Message));
        }
    }

    private void CopyOrQuit(InputBindingActionContext ctx)
    {
        if (ctx.FocusedNode is TextBoxNode textBox && TextBoxEditing.TryCopySelection(textBox, ctx))
        {
            _ui.Notify("Copied selection");
            return;
        }
        if (_ui.Frame.TryCopy() is { } copied && copied.Text.Length > 0)
        {
            ctx.CopyToClipboard(copied.Text);
            _ui.Notify(copied.Label);
            return;
        }
        Quit();
    }

    private void Quit()
    {
        switch (_lifecycle.RequestQuit())
        {
            case ExitPrompt.ConfirmForceExit:
                ShowForceExitPrompt();
                return;
            case ExitPrompt.ConfirmExit:
                break;
            default:
                return;
        }
        var outstanding =
            _search.Running
            || _activity.Running
            || !_initializing.IsCompleted
            || _ui.Dialogs.CredentialCount > 0
            || _ui.DirectoryLoads.Count > 0;
        _ui.Confirm(
            outstanding ? $"Exit Serara?\n{OutstandingWork()}" : "Exit Serara?",
            () =>
            {
                if (!_lifecycle.ConfirmExit())
                {
                    return;
                }
                _ui.Dialogs.DismissAll();
                _search.Stop();
                _activity.Stop();
                var loads = _ui.DirectoryLoads.ToArray();
                var cancelInitialization = _initializeCancellation.CancelAsync();
                foreach (var load in loads)
                {
                    load.Cancel();
                }
                _ = StopWhenReady(
                    Task.WhenAll([
                        _search.Completion,
                        _activity.Completion,
                        _initializing,
                        cancelInitialization,
                        .. loads.Select(load => load.Completion),
                    ])
                );
            },
            _lifecycle.DismissExitPrompt,
            "Stay",
            outstanding ? "Cancel work and exit" : "Exit"
        );
    }

    private void ConfirmForceExit()
    {
        if (!_lifecycle.RequestForceExitPrompt())
        {
            return;
        }
        ShowForceExitPrompt();
    }

    private void ShowForceExitPrompt()
    {
        _ui.Confirm(
            $"Operations are still stopping.\n{OutstandingWork()}",
            () =>
            {
                if (_lifecycle.ConfirmForceExit())
                {
                    _stop();
                }
            },
            _lifecycle.DismissExitPrompt,
            "Continue waiting",
            "Force exit"
        );
    }

    private string OutstandingWork() =>
        $"Searches {(_search.Running ? 1 : 0)} · Directory loads {_ui.DirectoryLoads.Count} · Authentication {_ui.Dialogs.CredentialCount}\n{_activity.Status}";

    private async Task StopWhenReady(Task work)
    {
        try
        {
            while (
                await Task.WhenAny(work, Task.Delay(5000, _ui.Token)).ConfigureAwait(false) != work
                && !_ui.Token.IsCancellationRequested
            )
            {
                _ui.Post(() =>
                {
                    if (!work.IsCompleted)
                    {
                        ConfirmForceExit();
                    }
                });
            }
            await work.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _ui.Post(() => _shutdownFailure = ex);
        }
        finally
        {
            _ui.Post(_stop);
        }
    }

    private void Help(RootContext ctx)
    {
        var available = _ui.Frame.AvailableCommands.ToArray();
        var lines = available
            .Select(entry => entry.Command)
            .Where(command => command.Shortcut != null)
            .Select(command =>
            {
                var keys = string.Join(" / ", command.Shortcuts);
                return $"{keys, -16} {command.Definition.Description}";
            })
            .ToArray();
        var contextual = _ui.Dialogs.TryPeek(_ui.ActiveWorkspace, out var dialog)
            ? dialog!.KeyboardHelp
            : _ui.Frame.KeyboardHelp;
        var table = _ui.Frame.Contains("ToggleAll");
        var back = _ui.Frame.Back == null ? null : _ui.Frame.BackLabel;
        _ui.Modal(
            () =>
                ctx.VStack(v =>
                    [
                        v.Text("Keyboard shortcuts"),
                        v.List(lines).FillHeight(),
                        .. back == null ? [] : new Hex1bWidget[] { v.Text($"Esc   {back}") },
                        .. table
                            ? new Hex1bWidget[]
                            {
                                v.Text("Tab / Shift+Tab select, Shift+arrows extend"),
                                v.Text(
                                    "Ctrl+C copies selected text or highlighted/checked path(s)"
                                ),
                            }
                            : [],
                        .. contextual?.Select(line => v.Text(line).Wrap()) ?? [],
                        v.Text("F6 / Shift+F6   Move focus between controls"),
                        v.Button("Close").OnClick(_ => _ui.CloseModal()),
                        .. available
                            .Where(entry =>
                                entry.Command.Definition.Id is "Cancel" or "CancelBatch"
                            )
                            .Select(entry =>
                                v.Button(entry.Command.Definition.Label)
                                    .OnClick(_ =>
                                    {
                                        _ui.CloseModal();
                                        entry.Run();
                                    })
                            ),
                    ]
                ),
            () => { }
        );
        _ui.FocusContent(node => node is ButtonNode { SourceWidget.Label: "Close" });
    }

    private Hex1bWidget Render(RootContext ctx)
    {
        if (_lifecycle.BeginInitialization())
        {
            StartInitialization();
        }
        _ui.Drain();
        if (_lifecycle.IsClosing)
        {
            _ui.Dialogs.DismissCredentials();
        }
        else
        {
            _ui.ShowCredentials();
        }
        _ui.Frame.Reset();
        _ui.FocusedNode = _app.FocusedNode;
        var width = System.Console.WindowWidth;
        var height = System.Console.WindowHeight;
        var theme = _ui.Options.Theme;
        var modal = _ui.Dialogs.TryPeek(_ui.ActiveWorkspace, out var dialog);
        var locked = dialog?.Blocking == true || _lifecycle.IsClosing;
        Hex1bWidget body;
        if (width < 50 || height < 14)
        {
            body = ctx.Center(ctx.Text("Resize to at least 50 × 14"));
        }
        else if (dialog is { OwnsLayout: true })
        {
            body = dialog.Content();
        }
        else if (dialog != null)
        {
            body = ctx.Center(
                ctx.Border(dialog.Content())
                    .FixedWidth(Math.Min(78, width - 2))
                    .FixedHeight(Math.Min(20, height - 4))
            );
        }
        else
        {
            body = _lifecycle.Phase switch
            {
                AppPhase.Closing or AppPhase.ForcedExit => ctx.Center(
                    ctx.Text($"Stopping operations…\n{OutstandingWork()}").Wrap()
                ),
                AppPhase.InitFailed(var failure) => ctx.Center(
                    ctx.VStack(v =>
                        [
                            theme.Label(failure, theme.Error),
                            v.Button("Try again")
                                .OnClick(_ =>
                                {
                                    if (_lifecycle.BeginInitialization())
                                    {
                                        StartInitialization();
                                    }
                                }),
                        ]
                    )
                ),
                AppPhase.Ready => _ui.ActiveWorkspace switch
                {
                    WorkspaceId.Search => _search.Render(_ui),
                    WorkspaceId.Explorer => Explorer(ctx),
                    _ => _activity.Render(_ui, width),
                },
                _ => ctx.Center(ctx.Text("Loading providers…")),
            };
        }
        var fits = width >= 50 && height >= 14;
        var screen = (_ui.ActiveWorkspace, dialog, _ui.Ready, fits, body.GetType());
        if (_restoreScroll is { } offset && _screen == screen && !_ui.FocusRequested)
        {
            if (FindScrollPanel(_app.FocusedNode) is { } panel)
            {
                panel.Offset = offset;
            }
            _restoreScroll = null;
        }
        if (_screen != screen || _ui.FocusRequested)
        {
            _restoreScroll = null;
            if (_screen is { Fits: true } previous && _app.FocusedNode is { } focused)
            {
                var index = _app.Focusables.ToList().IndexOf(focused);
                if (index >= 0)
                {
                    if (previous.Dialog is { } previousDialog)
                    {
                        previousDialog.FocusIndex = index;
                    }
                    else if (previous.Ready)
                    {
                        _contentFocus[(previous.Page, previous.Widget)] = (
                            index,
                            FindScrollPanel(focused)?.Offset
                        );
                    }
                }
            }
            var target = _ui.FocusTarget;
            var defaultFocus = _ui.FocusRequested;
            _ui.FocusTarget = null;
            _ui.FocusRequested = false;
            _screen = screen;
            var skip = !locked && _ui.Options.MouseEnabled ? WorkspaceExtensions.All.Length : 0;
            if (fits)
            {
                var restored = false;
                if (!defaultFocus)
                {
                    if (dialog is not null)
                    {
                        skip = dialog.FocusIndex ?? skip;
                        restored = dialog.FocusIndex.HasValue;
                        target ??= dialog.FocusIndex is null ? dialog.InitialFocus : null;
                    }
                    else if (_ui.Ready)
                    {
                        if (
                            _contentFocus.TryGetValue(
                                (_ui.ActiveWorkspace, body.GetType()),
                                out var content
                            )
                        )
                        {
                            skip = content.Focus;
                            restored = true;
                            _restoreScroll = content.Scroll;
                        }
                    }
                }
                _app.RequestFocus(
                    target ?? (node => (restored || node is not ScrollPanelNode) && skip-- <= 0)
                );
                if (_restoreScroll.HasValue)
                {
                    _app.Invalidate();
                }
            }
        }
        if (!locked)
        {
            foreach (var workspace in WorkspaceExtensions.All)
            {
                _ui.Command(workspace.CommandId(), () => _ui.ActiveWorkspace = workspace);
            }
            _ui.Command("Previous", () => _ui.ActiveWorkspace = _ui.ActiveWorkspace.Previous());
            _ui.Command("Next", () => _ui.ActiveWorkspace = _ui.ActiveWorkspace.Next());
            if (!modal || dialog?.KeyboardHelp is not null)
            {
                _ui.Command("Help", () => Help(ctx));
            }
        }
        _ui.Command("Quit", Quit);
        var commands = _ui.Frame.AvailableCommands.ToArray();
        var hints = Footer(commands.Select(entry => entry.Command), width - 1);
        var status =
            _ui.Dialogs.Waiting ? "Authentication required · Activity"
            : _ui.DirectoryLoads.Count > 0
                ? $"Loading directory · {_ui.DirectoryLoads.Count} active"
            : _ui.Message.Length > 0 ? _ui.Message
            : _search.Running ? _search.Status
            : _activity.Running ? _activity.Status
            : "Ready";
        _ui.MarkRead(_ui.ActiveWorkspace);
        var nav = ctx.HStack(h =>
            [
                theme.Label(" SERARA   ", theme.Success),
                .. WorkspaceExtensions.All.Select(workspace =>
                {
                    var name = workspace.CommandId();
                    var active = _ui.ActiveWorkspace == workspace;
                    var hasIndicator =
                        _ui.IsUnread(workspace)
                        || (workspace == WorkspaceId.Search && _search.Running)
                        || (workspace == WorkspaceId.Explorer && _ui.DirectoryLoads.Count > 0)
                        || (
                            workspace == WorkspaceId.Activity
                            && (_activity.Running || _ui.Dialogs.Waiting)
                        );
                    var label =
                        (active ? "› " : "  ")
                        + name
                        + (hasIndicator ? " •" : "")
                        + (width >= 78 ? " " + _ui.Commands[name].Shortcut : "")
                        + "  ";
                    return !locked && _ui.Options.MouseEnabled
                        ? (Hex1bWidget)h.Button(label).OnClick(_ => _ui.ActiveWorkspace = workspace)
                        : theme.Label(label, active ? theme.Accent : theme.Secondary);
                }),
            ]
        );
        return ctx.ThemePanel(
                theme.Apply,
                ctx.VStack(v =>
                    [
                        nav.FixedHeight(1),
                        v.Text(new string('─', width)).FixedHeight(1),
                        body.FillHeight(),
                        theme
                            .Label(
                                " " + status,
                                _ui.Dialogs.Waiting ? theme.Warning : theme.Secondary
                            )
                            .FixedHeight(1),
                        theme.Label($" {hints}", theme.Accent).FixedHeight(1),
                    ]
                )
            )
            .InputBindings(b =>
            {
                foreach (var (command, run) in commands)
                {
                    foreach (var shortcut in command.Shortcuts)
                    {
                        if (
                            command.Definition.Id == "Quit"
                            && shortcut == CommandCatalog.ExitShortcut
                        )
                        {
                            shortcut.Bind(b, CopyOrQuit, command.Definition.Label);
                        }
                        else
                        {
                            shortcut.Bind(b, run, command.Definition.Label);
                        }
                    }
                }
                if (locked)
                {
                    foreach (
                        var id in WorkspaceExtensions
                            .All.Select(workspace => workspace.CommandId())
                            .Concat(["Previous", "Next"])
                    )
                    {
                        _ui.Commands[id].Shortcut?.Bind(b, () => { }, "Workspace switching locked");
                    }
                }
                b.Key(Hex1bKey.F6).Global().Action(e => e.FocusNext());
                b.Key(Hex1bKey.F6).Shift().Global().Action(e => e.FocusPrevious());
                b.Key(Hex1bKey.Escape).Global().OverridesCapture().Action(_ui.Escape);
            });
    }

    private static ScrollPanelNode? FindScrollPanel(Hex1bNode? node)
    {
        while (node is not null)
        {
            if (node is ScrollPanelNode panel)
            {
                return panel;
            }
            node = node.Parent;
        }
        return null;
    }

    private static string Footer(IEnumerable<ResolvedCommand> commands, int width)
    {
        var footer = "";
        foreach (
            var command in commands.Where(command =>
                command.Definition.ShowInFooter && command.Shortcut != null
            )
        )
        {
            var hint = command.Hint;
            var separator = footer.Length == 0 ? "" : "   ";
            if (footer.Length + separator.Length + hint.Length <= width)
            {
                footer += separator + hint;
            }
        }
        return footer;
    }

    private Hex1bWidget Explorer(RootContext ctx)
    {
        if (_explorers.Length == 0)
        {
            return ctx.Center(ctx.Text("No explorer available"));
        }
        if (_explorers.Length == 1)
        {
            return _explorers[0].Render(_ui);
        }
        return ctx.VStack(v =>
            [
                v.HStack(h =>
                    _explorers
                        .Select(
                            (x, i) =>
                                (Hex1bWidget)h.Button(x.DisplayName).OnClick(_ => _explorer = i)
                        )
                        .ToArray()
                ),
                _explorers[_explorer].Render(_ui),
            ]
        );
    }
}

public sealed class ForcedExitException : Exception
{
    public ForcedExitException()
        : base("Serara stopped waiting for outstanding operations.") { }
}
