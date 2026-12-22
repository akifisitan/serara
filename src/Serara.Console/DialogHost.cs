using Hex1b;
using Hex1b.Widgets;

namespace Serara.Console;

internal sealed record Dialog(
    Func<Hex1bWidget> Content,
    Action Cancel,
    bool Blocking,
    bool IsCredential = false,
    CancellationToken Cancellation = default
)
{
    internal bool OwnsLayout { get; init; }
    internal Func<bool>? ClearFilter { get; init; }
    internal IReadOnlyList<string>? KeyboardHelp { get; init; }
    internal int? FocusIndex { get; set; }
    internal Func<Hex1bNode, bool>? InitialFocus { get; init; }
}

public sealed class DialogHost
{
    private readonly Dictionary<WorkspaceId, Stack<Dialog>> _dialogs =
        WorkspaceExtensions.All.ToDictionary(workspace => workspace, _ => new Stack<Dialog>());
    private readonly Queue<Dialog> _credentials = [];

    internal bool Waiting => _credentials.Count > 0;

    internal int CredentialCount =>
        _credentials.Count
        + _dialogs.Values.Sum(dialogs => dialogs.Count(dialog => dialog.IsCredential));

    internal bool TryPeek(WorkspaceId workspace, out Dialog? dialog) =>
        _dialogs[workspace].TryPeek(out dialog);

    internal void Push(WorkspaceId workspace, Dialog dialog) => _dialogs[workspace].Push(dialog);

    internal void Pop(WorkspaceId workspace) => _dialogs[workspace].TryPop(out _);

    internal bool TryDismiss(WorkspaceId workspace)
    {
        if (_dialogs[workspace].TryPop(out var dialog))
        {
            dialog.Cancel();
            return true;
        }
        return false;
    }

    internal bool Escape(WorkspaceId workspace)
    {
        if (_dialogs[workspace].TryPeek(out var dialog) && dialog.ClearFilter?.Invoke() == true)
        {
            return true;
        }
        return TryDismiss(workspace);
    }

    internal bool RequestCredentials(WorkspaceId activeWorkspace, bool ready, Dialog dialog)
    {
        if (dialog.Cancellation.IsCancellationRequested)
        {
            dialog.Cancel();
            return true;
        }
        if (
            (!ready || activeWorkspace == WorkspaceId.Activity)
            && _dialogs[activeWorkspace].Count == 0
        )
        {
            _dialogs[activeWorkspace].Push(dialog);
            return true;
        }
        _credentials.Enqueue(dialog);
        return false;
    }

    internal void ShowCredentials(WorkspaceId activeWorkspace, bool ready)
    {
        foreach (var stack in _dialogs.Values)
        {
            PruneMatching(stack, dialog => dialog.Cancellation.IsCancellationRequested);
        }
        PruneMatching(_credentials, dialog => dialog.Cancellation.IsCancellationRequested);
        var active = _dialogs[activeWorkspace];
        if (
            (!ready || activeWorkspace == WorkspaceId.Activity)
            && active.Count == 0
            && _credentials.TryDequeue(out var prompt)
        )
        {
            active.Push(prompt);
        }
    }

    internal void DismissAll()
    {
        foreach (var stack in _dialogs.Values)
        {
            while (stack.TryPop(out var dialog))
            {
                dialog.Cancel();
            }
        }
        while (_credentials.TryDequeue(out var queued))
        {
            queued.Cancel();
        }
    }

    internal void DismissCredentials()
    {
        foreach (var stack in _dialogs.Values)
        {
            PruneMatching(stack, dialog => dialog.IsCredential);
        }
        while (_credentials.TryDequeue(out var queued))
        {
            queued.Cancel();
        }
    }

    private static void PruneMatching(Stack<Dialog> stack, Func<Dialog, bool> shouldDismiss)
    {
        if (stack.Count == 0)
        {
            return;
        }
        var kept = new List<Dialog>(stack.Count);
        while (stack.TryPop(out var dialog))
        {
            if (shouldDismiss(dialog))
            {
                dialog.Cancel();
            }
            else
            {
                kept.Add(dialog);
            }
        }
        for (var i = kept.Count - 1; i >= 0; i--)
        {
            stack.Push(kept[i]);
        }
    }

    private static void PruneMatching(Queue<Dialog> queue, Func<Dialog, bool> shouldDismiss)
    {
        var count = queue.Count;
        for (var i = 0; i < count; i++)
        {
            var dialog = queue.Dequeue();
            if (shouldDismiss(dialog))
            {
                dialog.Cancel();
            }
            else
            {
                queue.Enqueue(dialog);
            }
        }
    }
}
