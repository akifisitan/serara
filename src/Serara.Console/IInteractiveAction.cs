using Hex1b.Widgets;
using Serara.Core.Search;

namespace Serara.Console;

public sealed record ExplorerSource(string Path) : SearchSourceReference;

public interface IInteractiveAction
{
    string Id { get; }
    string DisplayName { get; }
    Hex1bWidget Render(UiContext ui);
}
