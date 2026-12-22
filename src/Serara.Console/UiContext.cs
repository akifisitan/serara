using System.Collections.Concurrent;
using Hex1b;
using Hex1b.Input;
using Hex1b.Widgets;

namespace Serara.Console;

public sealed class UiContext
{
    private readonly ConcurrentQueue<Action> _pending = new();
    private readonly HashSet<WorkspaceId> _unread = [];
    private int _messageVersion;

    internal DialogHost Dialogs { get; }
    internal CommandFrame Frame { get; }
    internal IReadOnlyDictionary<string, ResolvedCommand> Commands => Frame.Commands;
    internal Action? Wake;
    internal Func<bool>? ReadyProvider;
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;
    internal List<(Task Completion, Action Cancel)> DirectoryLoads { get; } = [];
    internal WorkspaceId ActiveWorkspace { get; set; } = WorkspaceId.Search;
    internal string Message = "";
    internal bool Ready
    {
        get => ReadyProvider?.Invoke() ?? field;
        set;
    }
    internal bool FocusRequested;
    internal Func<Hex1bNode, bool>? FocusTarget;

    public Hex1bNode? FocusedNode { get; internal set; }
    public UiOptions Options { get; }
    public CancellationToken Token { get; internal set; }

    public UiContext(IOptions<UiOptions> options, DialogHost dialogs)
    {
        Options = options.Value;
        Dialogs = dialogs;
        Frame = new CommandFrame(Options.ResolveCommands());
    }

    internal UiContext(IOptions<UiOptions> options)
        : this(options, new DialogHost()) { }

    internal bool IsUnread(WorkspaceId workspace) => _unread.Contains(workspace);

    internal void MarkRead(WorkspaceId workspace) => _unread.Remove(workspace);

    internal void Finished(WorkspaceId workspace, string message)
    {
        if (ActiveWorkspace != workspace)
        {
            _unread.Add(workspace);
        }
        Notify(message);
    }

    public void DirectoryLoadFinished(string message)
    {
        if (ActiveWorkspace != WorkspaceId.Explorer)
        {
            Finished(WorkspaceId.Explorer, message);
        }
    }

    public void FocusContent(Func<Hex1bNode, bool>? target = null)
    {
        FocusTarget = target;
        FocusRequested = true;
    }

    public void TrackDirectoryLoad(Task completion, Action cancel)
    {
        var load = (completion, cancel);
        DirectoryLoads.Add(load);
        _ = UntrackDirectoryLoad(load);
    }

    private async Task UntrackDirectoryLoad((Task Completion, Action Cancel) load)
    {
        try
        {
            await load.Completion.ConfigureAwait(false);
        }
        finally
        {
            Post(() => DirectoryLoads.Remove(load));
        }
    }

    public void Post(Action work)
    {
        if (!Token.IsCancellationRequested)
        {
            _pending.Enqueue(work);
            Wake?.Invoke();
        }
    }

    internal void Drain()
    {
        while (_pending.TryDequeue(out var work))
        {
            work();
        }
    }

    public void Notify(string message)
    {
        Message = message;
        var version = ++_messageVersion;
        _ = Expire(version);
    }

    private async Task Expire(int version)
    {
        try
        {
            await Delay(TimeSpan.FromMilliseconds(4500), Token).ConfigureAwait(false);
            Post(() =>
            {
                if (_messageVersion == version)
                {
                    Message = "";
                }
            });
        }
        catch (OperationCanceledException) { }
    }

    public void Command(string id, Action action) => Frame.Register(id, action);

    public void Back(Action action, string label = "Go back") => Frame.SetBack(action, label);

    public void SetKeyboardHelp(IReadOnlyList<string> lines) => Frame.SetKeyboardHelp(lines);

    public void SetCopy(Func<(string Text, string Label)?> provider) => Frame.SetCopy(provider);

    public void Modal(Func<Hex1bWidget> render, Action close, bool blocking = false) =>
        Dialogs.Push(ActiveWorkspace, new Dialog(render, close, blocking));

    public void PickerModal(
        Func<Hex1bWidget> render,
        Func<bool> clearFilter,
        IReadOnlyList<string> keyboardHelp
    ) =>
        Dialogs.Push(
            ActiveWorkspace,
            new Dialog(render, () => { }, false)
            {
                OwnsLayout = true,
                ClearFilter = clearFilter,
                KeyboardHelp = keyboardHelp,
                InitialFocus = node => node is TextBoxNode,
            }
        );

    internal void Escape()
    {
        if (!Dialogs.Escape(ActiveWorkspace))
        {
            Frame.Back?.Invoke();
        }
    }

    public void CloseModal() => Dialogs.Pop(ActiveWorkspace);

    internal void Dismiss()
    {
        if (!Dialogs.TryDismiss(ActiveWorkspace))
        {
            Frame.Back?.Invoke();
        }
    }

    public void RequestCredentials(
        Func<Hex1bWidget> render,
        Action close,
        CancellationToken cancellationToken = default
    ) => RequestCredentials(render, close, null, cancellationToken);

    public void RequestCredentials(
        Func<Hex1bWidget> render,
        Action close,
        Func<Hex1bNode, bool>? initialFocus,
        CancellationToken cancellationToken = default
    )
    {
        var dialog = new Dialog(
            render,
            close,
            true,
            IsCredential: true,
            Cancellation: cancellationToken
        )
        {
            InitialFocus = initialFocus,
        };
        if (!Dialogs.RequestCredentials(ActiveWorkspace, Ready, dialog))
        {
            Notify("Authentication required in Activity");
        }
    }

    internal void ShowCredentials() => Dialogs.ShowCredentials(ActiveWorkspace, Ready);

    public void Confirm(
        string message,
        Action accept,
        Action? cancel = null,
        string cancelLabel = "Cancel",
        string acceptLabel = "Confirm"
    )
    {
        var ctx = new RootContext();
        var lines = message.Split('\n');
        Modal(
            () =>
                ctx.Center(
                    ctx.VStack(v =>
                        [
                            .. lines.Select(line =>
                                v.Align(Alignment.HCenter, v.Text(line).Wrap())
                            ),
                            v.Text(""),
                            v.Align(
                                Alignment.HCenter,
                                v.HStack(h =>
                                        [
                                            h.Button(cancelLabel).OnClick(_ => Dismiss()),
                                            h.Button(acceptLabel)
                                                .OnClick(_ =>
                                                {
                                                    CloseModal();
                                                    accept();
                                                }),
                                        ]
                                    )
                                    .InputBindings(b =>
                                    {
                                        b.Key(Hex1bKey.LeftArrow).Action(e => e.FocusPrevious());
                                        b.Key(Hex1bKey.RightArrow).Action(e => e.FocusNext());
                                    })
                            ),
                        ]
                    )
                ),
            cancel ?? (() => { }),
            true
        );
    }
}
