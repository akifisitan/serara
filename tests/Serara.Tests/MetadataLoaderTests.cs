using Hex1b;
using Hex1b.Automation;
using Hex1b.Input;
using Microsoft.Extensions.Logging.Abstractions;
using Serara.Console;
using Serara.Core.Authentication;
using Serara.Infra.Confluence;
using Serara.Module.WinServer;
using Serara.Module.WinServer.Console;

namespace Serara.Tests;

internal static class MetadataLoaderTests
{
    private sealed class EmptyLoader : IWinApplicationMetadataLoader
    {
        public Task<IReadOnlyList<WinApplicationMetadata>> Load(
            CancellationToken cancellationToken
        ) => Task.FromResult<IReadOnlyList<WinApplicationMetadata>>([]);
    }

    private sealed class ScriptedRemoteLoader : IWinApplicationMetadataLoader
    {
        private readonly Queue<Func<IReadOnlyList<WinApplicationMetadata>>> _steps;

        public ScriptedRemoteLoader(params Func<IReadOnlyList<WinApplicationMetadata>>[] steps)
        {
            _steps = new Queue<Func<IReadOnlyList<WinApplicationMetadata>>>(steps);
        }

        public int Calls { get; private set; }

        public Task<IReadOnlyList<WinApplicationMetadata>> Load(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_steps.Dequeue()());
        }
    }

    private sealed class StubAuthHandler : IAuthenticationHandler<BasicAuthCredential>
    {
        public List<string?> Messages { get; } = [];

        public Task<BasicAuthCredential> RequestCredentials(
            CancellationToken cancellationToken,
            string? errorMessage = null
        )
        {
            Messages.Add(errorMessage);
            return Task.FromResult(new BasicAuthCredential("user", $"pass-{Messages.Count}"));
        }
    }

    private sealed class StubCredentialProvider : IConfluenceUserCredentialProvider
    {
        private ConfluenceUserCredential? _credential;

        public ConfluenceUserCredential Get() =>
            _credential ?? throw new InvalidOperationException();

        public void Set(ConfluenceUserCredential confluenceUserCredential) =>
            _credential = confluenceUserCredential;
    }

    public static async Task Run()
    {
        var expected = new[] { FormModelTests.App("Payments", ["web-01"]) };

        // 1. Retries on 401 and succeeds on attempt 2 with inline retry message.
        var auth = new StubAuthHandler();
        var remote = new ScriptedRemoteLoader(
            () => throw new ConfluenceInvalidCredentialError(),
            () => expected
        );
        var cached = false;
        var loader = new WinServerMetadataLoader(
            NullLogger<WinServerMetadataLoader>.Instance,
            new EmptyLoader(),
            new EmptyLoader(),
            remote,
            (_, _) =>
            {
                cached = true;
                return Task.CompletedTask;
            },
            auth,
            new StubCredentialProvider()
        );
        var loaded = await loader.Load(CancellationToken.None);
        if (
            loaded.Count != 1
            || remote.Calls != 2
            || auth.Messages.Count != 2
            || auth.Messages[0] is not null
            || auth.Messages[1]?.Contains("attempt 2 of 3", StringComparison.Ordinal) != true
            || !cached
        )
        {
            throw new InvalidOperationException(
                "Metadata loader did not retry 401 with expected feedback and caching."
            );
        }

        // 2. Stops after 3 failed 401 attempts.
        var exhaustingAuth = new StubAuthHandler();
        var alwaysInvalid = new ScriptedRemoteLoader(
            () => throw new ConfluenceInvalidCredentialError(),
            () => throw new ConfluenceInvalidCredentialError(),
            () => throw new ConfluenceInvalidCredentialError()
        );
        var exhaustingLoader = new WinServerMetadataLoader(
            NullLogger<WinServerMetadataLoader>.Instance,
            new EmptyLoader(),
            new EmptyLoader(),
            alwaysInvalid,
            (_, _) => Task.CompletedTask,
            exhaustingAuth,
            new StubCredentialProvider()
        );
        var threwInvalid = false;
        try
        {
            await exhaustingLoader.Load(CancellationToken.None);
        }
        catch (ConfluenceInvalidCredentialError)
        {
            threwInvalid = true;
        }
        if (!threwInvalid || alwaysInvalid.Calls != 3 || exhaustingAuth.Messages.Count != 3)
        {
            throw new InvalidOperationException(
                "Metadata loader should stop after 3 invalid-credential attempts."
            );
        }

        // 3. Fails immediately on 403 without retrying.
        var forbiddenAuth = new StubAuthHandler();
        var forbiddenRemote = new ScriptedRemoteLoader(() =>
            throw new ConfluenceUnauthorizedError()
        );
        var forbiddenLoader = new WinServerMetadataLoader(
            NullLogger<WinServerMetadataLoader>.Instance,
            new EmptyLoader(),
            new EmptyLoader(),
            forbiddenRemote,
            (_, _) => Task.CompletedTask,
            forbiddenAuth,
            new StubCredentialProvider()
        );
        var threwForbidden = false;
        try
        {
            await forbiddenLoader.Load(CancellationToken.None);
        }
        catch (ConfluenceUnauthorizedError)
        {
            threwForbidden = true;
        }
        if (!threwForbidden || forbiddenRemote.Calls != 1 || forbiddenAuth.Messages.Count != 1)
        {
            throw new InvalidOperationException(
                "Metadata loader should not retry HTTP 403 unauthorized errors."
            );
        }

        // 4. MetadataProvider stops after 3 invalid-credential attempts instead of 3x3=9.
        var providerAuth = new StubAuthHandler();
        var providerRemote = new ScriptedRemoteLoader(
            () => throw new ConfluenceInvalidCredentialError(),
            () => throw new ConfluenceInvalidCredentialError(),
            () => throw new ConfluenceInvalidCredentialError(),
            () => throw new InvalidOperationException("Unexpected 4th attempt")
        );
        var providerLoader = new WinServerMetadataLoader(
            NullLogger<WinServerMetadataLoader>.Instance,
            new EmptyLoader(),
            new EmptyLoader(),
            providerRemote,
            (_, _) => Task.CompletedTask,
            providerAuth,
            new StubCredentialProvider()
        );
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()));
        var credentials = new CredentialWorkflow(ui);
        var metadataProvider = new MetadataProvider(
            NullLogger<MetadataProvider>.Instance,
            new WinApplicationMetadataProvider(
                providerLoader,
                new WinApplicationMetadataMemoryCache()
            ),
            credentials
        );
        var threwProviderInvalid = false;
        try
        {
            await metadataProvider.GetMetadata(CancellationToken.None);
        }
        catch (ConfluenceInvalidCredentialError)
        {
            threwProviderInvalid = true;
        }
        if (!threwProviderInvalid || providerRemote.Calls != 3 || providerAuth.Messages.Count != 3)
        {
            throw new InvalidOperationException(
                $"MetadataProvider should stop after 3 invalid-credential attempts (remote={providerRemote.Calls}, auth={providerAuth.Messages.Count})."
            );
        }

        // 5. Outer timeout retry preserves retry reason and last username through AuthenticationHandler.
        await TimeoutRetryPreservesReasonAndUsername(expected);

        System.Console.WriteLine("Passed WinServerMetadataLoader retry tests.");
    }

    private static async Task TimeoutRetryPreservesReasonAndUsername(
        IReadOnlyList<WinApplicationMetadata> expected
    )
    {
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()));
        var credentials = new CredentialWorkflow(ui);
        var authHandler = new AuthenticationHandler(credentials);
        var remote = new ScriptedRemoteLoader(
            () => throw new ConfluenceTimeoutException(),
            () => expected
        );
        var loader = new WinServerMetadataLoader(
            NullLogger<WinServerMetadataLoader>.Instance,
            new EmptyLoader(),
            new EmptyLoader(),
            remote,
            (_, _) => Task.CompletedTask,
            authHandler,
            new StubCredentialProvider()
        );
        var provider = new MetadataProvider(
            NullLogger<MetadataProvider>.Instance,
            new WinApplicationMetadataProvider(loader, new WinApplicationMetadataMemoryCache()),
            credentials
        );

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var terminal = Hex1bTerminal
            .CreateBuilder()
            .WithHex1bApp(
                _ => { },
                (Hex1bApp app) =>
                {
                    ui.Wake = app.Invalidate;
                    return ctx =>
                    {
                        ui.Drain();
                        ui.ShowCredentials();
                        return
                            ui.Dialogs.TryPeek(ui.ActiveWorkspace, out var dialog)
                            && dialog is not null
                            ? ctx.Border(dialog.Content()).FixedWidth(78).FixedHeight(20)
                            : ctx.Text("Idle");
                    };
                }
            )
            .WithHeadless()
            .WithDimensions(100, 30)
            .Build();
        var running = terminal.RunAsync(timeout.Token);
        try
        {
            var loading = provider.GetMetadata(timeout.Token);

            // First prompt: enter username and password.
            await new Hex1bTerminalInputSequenceBuilder()
                .WaitUntil(
                    s => s.ContainsText("Authentication required"),
                    TimeSpan.FromSeconds(4),
                    "initial credential prompt"
                )
                .Type("alice")
                .Key(Hex1bKey.Enter)
                .Type("secret")
                .Key(Hex1bKey.Enter)
                .WaitUntil(
                    s =>
                        s.ContainsText("The request timed out, try again")
                        && s.ContainsText("alice"),
                    TimeSpan.FromSeconds(4),
                    "timeout retry prompt with preserved username and reason"
                )
                .Key(Hex1bKey.Tab)
                .Type("secret")
                .Key(Hex1bKey.Enter)
                .Build()
                .ApplyAsync(terminal, timeout.Token);

            var loaded = await loading.WaitAsync(timeout.Token);
            if (loaded.Count != 1 || remote.Calls != 2)
            {
                throw new InvalidOperationException(
                    "Timeout retry did not complete on second attempt."
                );
            }
        }
        finally
        {
            ui.Wake = null;
            await timeout.CancelAsync();
            try
            {
                await running;
            }
            catch (OperationCanceledException) { }
        }
    }
}
