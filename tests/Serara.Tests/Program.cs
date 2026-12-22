using Serara.Console;
using Serara.Tests;
using Serara.Tui;

SearchTests.Run();
await SearchTests.ActivateFocusedRow();
await ActivityTests.Run();
await ActivityTests.CancelMiddleBatch();
WinServerTests.Run();
await TextBoxEditingTests.Run();
await ConfirmDialogTests.Run();
DialogHostTests.Run();
await AppLifecycleTests.Run();
FormModelTests.Run();
SearchSessionStoreTests.Run();
ExplorerStateTests.Run();
await MetadataLoaderTests.Run();
FileEnumeratorTests.StopsAfterCancellation();
var defaults = new UiOptions().Resolve();
if (defaults["Refresh"] != Shortcut.Parse("Alt+R") || defaults.ContainsKey("Rerun"))
{
    throw new InvalidOperationException("Wrong refresh command");
}
await Reject("Search", "Alt+2", "Search", "Explorer", "Alt+2");
foreach (var command in new[] { "Search", "Explorer", "Activity", "Help", "Quit" })
{
    await Reject(command, "", command, "requires a shortcut");
}
foreach (
    var binding in new[]
    {
        "Escape",
        "Shift+Tab",
        "Shift+F6",
        "Ctrl+C",
        "F10",
        "Ctrl+V",
        "Ctrl+LeftArrow",
        "Ctrl+Enter",
        "A",
    }
)
{
    await Reject("Refresh", binding, "Refresh", binding);
}

var customized = new UiOptions
{
    Bindings =
    {
        ["Quit"] = "Alt+Q",
        ["NewSearch"] = "",
        ["CloseSession"] = "Alt+R",
    },
}.ResolveCommands();
if (
    customized["NewSearch"].Shortcut != null
    || customized["CloseSession"].Shortcut != customized["Refresh"].Shortcut
    || !customized["Quit"]
        .Shortcuts.ToHashSet()
        .SetEquals(
            new[] { Shortcut.Parse("Alt+Q"), Shortcut.Parse("F10"), Shortcut.Parse("Ctrl+C") }
        )
)
{
    throw new InvalidOperationException(
        "Optional unbinding, exclusive reuse or fixed exit bindings failed"
    );
}
Console.WriteLine(
    "Passed shortcut essentials, reserved keys, named conflicts, exclusive reuse and optional unbinding."
);

static async Task Reject(string command, string binding, params string[] expected)
{
    var options = new UiOptions { Bindings = { [command] = binding } };
    var result = await new UiOptionsValidator().ValidateAsync(options);
    if (
        !result.Errors.Any(error =>
            expected.All(part => error.ErrorMessage.Contains(part, StringComparison.Ordinal))
        )
    )
    {
        throw new InvalidOperationException(
            $"Missing validation for {command} '{binding}': {result}"
        );
    }
}
Console.WriteLine("Passed search, activity, Windows Server and shortcut checks.");
