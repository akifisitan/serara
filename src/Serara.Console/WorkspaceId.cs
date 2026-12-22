namespace Serara.Console;

public enum WorkspaceId
{
    Search = 0,
    Explorer = 1,
    Activity = 2,
}

internal static class WorkspaceExtensions
{
    public static readonly WorkspaceId[] All =
    [
        WorkspaceId.Search,
        WorkspaceId.Explorer,
        WorkspaceId.Activity,
    ];

    public static string CommandId(this WorkspaceId workspace) =>
        workspace switch
        {
            WorkspaceId.Search => "Search",
            WorkspaceId.Explorer => "Explorer",
            WorkspaceId.Activity => "Activity",
            _ => throw new ArgumentOutOfRangeException(nameof(workspace), workspace, null),
        };

    public static WorkspaceId Previous(this WorkspaceId workspace) =>
        (WorkspaceId)(((int)workspace + All.Length - 1) % All.Length);

    public static WorkspaceId Next(this WorkspaceId workspace) =>
        (WorkspaceId)(((int)workspace + 1) % All.Length);
}
