using Serara.Core.Authentication;

namespace Serara.Module.WinServer.Console;

internal sealed class AuthenticationHandler : IAuthenticationHandler<BasicAuthCredential>
{
    private readonly CredentialWorkflow _credentials;

    public AuthenticationHandler(CredentialWorkflow credentials)
    {
        _credentials = credentials;
    }

    public async Task<BasicAuthCredential> RequestCredentials(
        CancellationToken cancellationToken,
        string? errorMessage = null
    )
    {
        if (errorMessage is not null)
        {
            _credentials.Retry(errorMessage);
        }

        return await _credentials.Run(cancellationToken).ConfigureAwait(false);
    }
}
