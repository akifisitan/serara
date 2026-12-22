using Serara.Core.Search;

namespace Serara.Console;

public interface IFileOpenService
{
    void Open(
        IReadOnlyList<ModuleSearchResult> items,
        Action<ModuleSearchResult> onSuccess,
        int hiddenCount = 0
    );
}
