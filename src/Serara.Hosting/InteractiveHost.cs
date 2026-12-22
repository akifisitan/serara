using Microsoft.Extensions.Hosting;
using Serara.Console;

namespace Serara.Hosting;

public static class InteractiveHost
{
    public static int Run(Func<IHost> createHost)
    {
        if (
            System.Console.IsInputRedirected
            || System.Console.IsOutputRedirected
            || string.Equals(
                Environment.GetEnvironmentVariable("TERM"),
                "dumb",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            System.Console.Error.WriteLine(
                "Serara requires an interactive terminal. Run it in Windows Terminal without redirection."
            );
            return 1;
        }
        var failure = new ApplicationFailure();
        try
        {
            using var host = createHost();
            failure = host.Services.GetRequiredService<ApplicationFailure>();
            host.Run();
        }
        catch (Exception ex)
        {
            failure.MarkFailed(ex);
        }

        if (!failure.HasFailed)
        {
            return 0;
        }

        if (failure.Exception is { } exception)
        {
            System.Console.Error.WriteLine($"Serara could not continue: {exception.Message}");
            if (exception.InnerException is not null)
            {
                System.Console.Error.WriteLine(exception.GetBaseException().Message);
            }
        }

        return failure.Exception is ForcedExitException ? 2 : 1;
    }
}
