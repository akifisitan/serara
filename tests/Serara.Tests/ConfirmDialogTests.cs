using Hex1b;
using Hex1b.Automation;
using Hex1b.Input;
using Serara.Console;

namespace Serara.Tests;

internal static class ConfirmDialogTests
{
    public static async Task Run()
    {
        await CentersSingleLineAndAcceptsWithRightArrow();
        await CentersMultiLineAndWrapsLongLine();
    }

    private static async Task CentersSingleLineAndAcceptsWithRightArrow()
    {
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()));
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Confirm("Exit Serara?", () => accepted.TrySetResult(), null, "Stay", "Exit");
        var dialog = RequireDialog(ui);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var terminal = Hex1bTerminal
            .CreateBuilder()
            .WithHex1bApp(
                _ => { },
                (Hex1bApp _) =>
                    ctx => ctx.Center(ctx.Border(dialog.Content()).FixedWidth(78).FixedHeight(20))
            )
            .WithHeadless()
            .WithDimensions(100, 30)
            .Build();
        var running = terminal.RunAsync(timeout.Token);
        try
        {
            await new Hex1bTerminalInputSequenceBuilder()
                .WaitUntil(
                    s => s.ContainsText("Exit Serara?") && s.ContainsText("Stay"),
                    TimeSpan.FromSeconds(4),
                    "confirmation dialog"
                )
                .Build()
                .ApplyAsync(terminal, timeout.Token);

            var snapshot = terminal.CreateSnapshot();
            var lines = snapshot.GetText().Replace("\r", "").Split('\n');
            var topBorder = Array.FindIndex(lines, line => line.Contains('┌'));
            var bottomBorder = Array.FindIndex(lines, line => line.Contains('└'));
            var messageRow = Array.FindIndex(lines, line =>
                line.Contains("Exit Serara?", StringComparison.Ordinal)
            );
            var buttonsRow = Array.FindIndex(lines, line =>
                line.Contains("Stay", StringComparison.Ordinal)
                && line.Contains("Exit", StringComparison.Ordinal)
            );

            Check(topBorder >= 0 && bottomBorder > topBorder, "Border not found");
            Check(
                messageRow > topBorder + 1 && buttonsRow < bottomBorder - 1,
                $"Confirmation content should be vertically centered inside border (top={topBorder}, message={messageRow}, buttons={buttonsRow}, bottom={bottomBorder})"
            );

            var expectedCenterRow = (topBorder + bottomBorder) / 2;
            Check(
                Math.Abs(messageRow - expectedCenterRow) <= 2,
                $"Message row {messageRow} is not near vertical center {expectedCenterRow}"
            );

            AssertHorizontallyCentered(lines[messageRow], "Exit Serara?");
            AssertHorizontallyCentered(lines[buttonsRow], "Stay", "Exit");

            await new Hex1bTerminalInputSequenceBuilder()
                .Key(Hex1bKey.RightArrow)
                .Key(Hex1bKey.Enter)
                .Build()
                .ApplyAsync(terminal, timeout.Token);

            await accepted.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await timeout.CancelAsync();
            try
            {
                await running;
            }
            catch (OperationCanceledException) { }
        }
    }

    private static async Task CentersMultiLineAndWrapsLongLine()
    {
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()));
        ui.Confirm(
            "Exit Serara?\nSearches 1 · Directory loads 0 · Authentication 0",
            () => { },
            null,
            "Stay",
            "Cancel work and exit"
        );
        var dialog = RequireDialog(ui);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var terminal = Hex1bTerminal
            .CreateBuilder()
            .WithHex1bApp(
                _ => { },
                (Hex1bApp _) =>
                    ctx => ctx.Center(ctx.Border(dialog.Content()).FixedWidth(48).FixedHeight(16))
            )
            .WithHeadless()
            .WithDimensions(60, 20)
            .Build();
        var running = terminal.RunAsync(timeout.Token);
        try
        {
            await new Hex1bTerminalInputSequenceBuilder()
                .WaitUntil(
                    s => s.ContainsText("Exit Serara?") && s.ContainsText("Cancel work and exit"),
                    TimeSpan.FromSeconds(4),
                    "multi-line confirmation dialog"
                )
                .Build()
                .ApplyAsync(terminal, timeout.Token);

            var snapshot = terminal.CreateSnapshot();
            var lines = snapshot.GetText().Replace("\r", "").Split('\n');
            var messageRow = Array.FindIndex(lines, line =>
                line.Contains("Exit Serara?", StringComparison.Ordinal)
            );
            var buttonsRow = Array.FindIndex(lines, line =>
                line.Contains("Stay", StringComparison.Ordinal)
                && line.Contains("Cancel work and exit", StringComparison.Ordinal)
            );
            Check(messageRow >= 0 && buttonsRow > messageRow, "Multi-line dialog rows missing");
            AssertHorizontallyCentered(lines[messageRow], "Exit Serara?");
            AssertHorizontallyCentered(lines[buttonsRow], "Stay", "Cancel work and exit");
        }
        finally
        {
            await timeout.CancelAsync();
            try
            {
                await running;
            }
            catch (OperationCanceledException) { }
        }
    }

    private static Dialog RequireDialog(UiContext ui)
    {
        if (!ui.Dialogs.TryPeek(ui.ActiveWorkspace, out var dialog) || dialog == null)
        {
            throw new InvalidOperationException("Expected confirmation dialog to be pushed");
        }
        return dialog;
    }

    private static void AssertHorizontallyCentered(string line, string first, string? last = null)
    {
        var leftBorder = line.IndexOf('│');
        var rightBorder = line.LastIndexOf('│');
        Check(leftBorder >= 0 && rightBorder > leftBorder, $"Missing borders on line: '{line}'");
        var start = line.IndexOf(first, leftBorder + 1, StringComparison.Ordinal);
        var endToken = last ?? first;
        var endStart = line.IndexOf(endToken, start, StringComparison.Ordinal);
        var end = endStart + endToken.Length;
        Check(start > leftBorder && end < rightBorder, $"Content not inside border: '{line}'");
        var leftPad = start - (leftBorder + 1);
        var rightPad = rightBorder - end;
        Check(
            Math.Abs(leftPad - rightPad) <= 2,
            $"Content not horizontally centered (leftPad={leftPad}, rightPad={rightPad}): '{line}'"
        );
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
