using Serara.Core.Authentication;
using Serara.Files;
using Serara.History;

namespace Serara.Module.WinServer.Console;

public static class WinServerConsoleRegistrations
{
    public static IServiceCollection AddWinServerConsole(this IServiceCollection services)
    {
        services.AddSingleton<MetadataProvider>();
        services.AddSingleton<WinApplicationCatalog>();
        services.AddSingleton<WinServerSearchWorkflow>(sp => new WinServerSearchWorkflow(
            sp.GetRequiredService<WinApplicationCatalog>(),
            sp.GetRequiredService<WinServerSearchRequestPreparation>(),
            CreateSearchHistory(sp),
            sp.GetRequiredService<ILogger<WinServerSearchWorkflow>>()
        ));
        services.AddSingleton<ISearchWorkflow>(sp =>
            sp.GetRequiredService<WinServerSearchWorkflow>()
        );
        services.AddSingleton<IConsoleInitializer>(sp =>
            sp.GetRequiredService<WinServerSearchWorkflow>()
        );
        services.AddSingleton<IInteractiveAction, WinServerFileExplorerAction>();
        services.AddSingleton<CredentialWorkflow>();
        services.AddSingleton<IAuthenticationHandler<BasicAuthCredential>, AuthenticationHandler>();

        return services;
    }

    private static SearchHistory? CreateSearchHistory(IServiceProvider serviceProvider)
    {
        var store = serviceProvider.GetService<ISearchHistoryStore>();
        return store is null
            ? null
            : new SearchHistory(store, serviceProvider.GetRequiredService<ITimeProvider>());
    }
}
