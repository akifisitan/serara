using Hex1b.Widgets;
using Serara.Core.Search;

namespace Serara.Console;

public sealed record SearchWorkflowSelection(ISearchRequest Request, string Display);

public interface ISearchWorkflow
{
    string Id { get; }
    string DisplayName { get; }
    Type RequestType { get; }
    IReadOnlyList<SearchWorkflowSelection> History { get; }
    Task Remember(SearchWorkflowSelection selection, CancellationToken token);
    void Edit(SearchWorkflowSelection? selection);
    Hex1bWidget Form(UiContext ui, Action<SearchWorkflowSelection> start);
    (string Application, string? Path) Describe(ModuleSearchResult result);
}
