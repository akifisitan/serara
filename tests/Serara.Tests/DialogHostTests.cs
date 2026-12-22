using Hex1b;
using Serara.Console;

namespace Serara.Tests;

internal static class DialogHostTests
{
    public static void Run()
    {
        PrunesCancelledCredentialsBehindLiveHeadAndOnOtherWorkspaces();
        DismissAllClearsNonExitModalsAndQueuedCredentials();
        DismissCredentialsPreservesNonCredentialDialogs();
        System.Console.WriteLine("Passed DialogHost tests.");
    }

    private static void PrunesCancelledCredentialsBehindLiveHeadAndOnOtherWorkspaces()
    {
        var host = new DialogHost();
        using var firstToken = new CancellationTokenSource();
        using var secondToken = new CancellationTokenSource();
        using var otherWorkspaceToken = new CancellationTokenSource();
        var cancelled = new List<string>();

        var first = CredentialDialog("first", () => cancelled.Add("first"), firstToken.Token);
        var second = CredentialDialog("second", () => cancelled.Add("second"), secondToken.Token);
        var onActivity = CredentialDialog(
            "activity",
            () => cancelled.Add("activity"),
            otherWorkspaceToken.Token
        );

        host.Push(WorkspaceId.Activity, onActivity);
        // Active workspace is Search with Ready=true, so both credentials queue.
        host.RequestCredentials(WorkspaceId.Search, ready: true, first);
        host.RequestCredentials(WorkspaceId.Search, ready: true, second);

        if (host.CredentialCount != 3)
        {
            throw new InvalidOperationException(
                $"Expected 3 credentials, found {host.CredentialCount}."
            );
        }

        // Cancel the second queued entry (behind live first) and the one on Activity.
        secondToken.Cancel();
        otherWorkspaceToken.Cancel();

        host.ShowCredentials(WorkspaceId.Search, ready: true);

        if (
            host.CredentialCount != 1
            || !host.Waiting
            || !cancelled.Contains("second")
            || !cancelled.Contains("activity")
            || cancelled.Contains("first")
        )
        {
            throw new InvalidOperationException(
                $"ShowCredentials failed to prune cancelled credentials across queue and workspaces (count={host.CredentialCount}, cancelled={string.Join(',', cancelled)})."
            );
        }

        // Switching to Activity promotes the still-live first credential in order.
        host.ShowCredentials(WorkspaceId.Activity, ready: true);
        if (
            host.Waiting
            || !host.TryPeek(WorkspaceId.Activity, out var active)
            || !ReferenceEquals(active, first)
        )
        {
            throw new InvalidOperationException(
                "Expected the remaining live credential to promote on Activity."
            );
        }
    }

    private static void DismissAllClearsNonExitModalsAndQueuedCredentials()
    {
        var host = new DialogHost();
        var cancelled = new List<string>();
        host.Push(WorkspaceId.Search, PlainDialog("picker", () => cancelled.Add("picker")));
        host.Push(WorkspaceId.Explorer, PlainDialog("help", () => cancelled.Add("help")));
        host.RequestCredentials(
            WorkspaceId.Search,
            ready: true,
            CredentialDialog("cred", () => cancelled.Add("cred"), CancellationToken.None)
        );

        host.DismissAll();

        if (
            host.TryPeek(WorkspaceId.Search, out _)
            || host.TryPeek(WorkspaceId.Explorer, out _)
            || host.CredentialCount != 0
            || host.Waiting
            || !cancelled.SetEquals(["picker", "help", "cred"])
        )
        {
            throw new InvalidOperationException(
                "DismissAll should clear and cancel all open dialogs and queued credentials."
            );
        }
    }

    private static void DismissCredentialsPreservesNonCredentialDialogs()
    {
        var host = new DialogHost();
        var cancelled = new List<string>();
        var forceExit = PlainDialog("force-exit", () => cancelled.Add("force-exit"));
        var activeCred = CredentialDialog(
            "active-cred",
            () => cancelled.Add("active-cred"),
            CancellationToken.None
        );
        var queuedCred = CredentialDialog(
            "queued-cred",
            () => cancelled.Add("queued-cred"),
            CancellationToken.None
        );

        host.Push(WorkspaceId.Search, activeCred);
        host.Push(WorkspaceId.Search, forceExit);
        host.RequestCredentials(WorkspaceId.Search, ready: true, queuedCred);

        host.DismissCredentials();

        if (
            !host.TryPeek(WorkspaceId.Search, out var top)
            || !ReferenceEquals(top, forceExit)
            || host.CredentialCount != 0
            || !cancelled.SetEquals(["active-cred", "queued-cred"])
        )
        {
            throw new InvalidOperationException(
                "DismissCredentials should cancel only credential dialogs and preserve force-exit confirm."
            );
        }
    }

    private static Dialog PlainDialog(string label, Action cancel) =>
        new(() => new RootContext().Text(label), cancel, Blocking: false);

    private static Dialog CredentialDialog(
        string label,
        Action cancel,
        CancellationToken cancellation
    ) =>
        new(
            () => new RootContext().Text(label),
            cancel,
            Blocking: true,
            IsCredential: true,
            Cancellation: cancellation
        );

    private static bool SetEquals(this List<string> actual, string[] expected) =>
        actual.Count == expected.Length && actual.ToHashSet().SetEquals(expected);
}
