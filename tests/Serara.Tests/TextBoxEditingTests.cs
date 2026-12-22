using Hex1b;
using Hex1b.Input;
using Hex1b.Widgets;
using Serara.Tui;

namespace Serara.Tests;

internal static class TextBoxEditingTests
{
    public static async Task Run()
    {
        var state = new TextBoxState("2026-12-16 17:52:07");
        string? copied = null;
        string? notice = null;
        var ctx = CreateContext(text => copied = text);

        var node = new TextBoxNode();
        var widget = new TextBoxWidget()
            .State(state)
            .FixedHeight(1)
            .WithEditing(state, message => notice = message);
        node.SourceWidget = widget;
        typeof(TextBoxNode)
            .GetProperty(
                "State",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
            )!
            .SetValue(node, state);

        var bindings = new InputBindingsBuilder();
        node.ConfigureDefaultBindings(bindings);
        TextBoxEditing.Bind(bindings, state, message => notice = message);

        // Plain Backspace (\u007f) deletes one character.
        await DispatchCharacter(bindings, "\u007f", ctx);
        if (state.Text != "2026-12-16 17:52:0")
        {
            throw new InvalidOperationException($"Plain backspace failed: got '{state.Text}'.");
        }

        // Ctrl+Backspace (\b) deletes the previous word.
        await DispatchCharacter(bindings, "\b", ctx);
        if (state.Text != "2026-12-16 17:52:")
        {
            throw new InvalidOperationException(
                $"Ctrl+Backspace (\\b) failed: got '{state.Text}'."
            );
        }

        // Copy with no selection returns false.
        if (TextBoxEditing.TryCopySelection(node, ctx) || copied is not null)
        {
            throw new InvalidOperationException("Copy should return false without a selection.");
        }

        // Copy with selection copies the highlighted slice via OSC 52.
        state.SelectionAnchor = 5;
        state.CursorPosition = 10;
        if (!TextBoxEditing.TryCopySelection(node, ctx) || copied != "12-16")
        {
            throw new InvalidOperationException($"Copy selection failed: got '{copied}'.");
        }

        // Cut with selection copies and deletes the slice.
        copied = null;
        notice = null;
        var cut = bindings.Bindings.First(binding =>
            binding.FirstStep.Key == Hex1bKey.X
            && binding.FirstStep.Modifiers == Hex1bModifiers.Control
        );
        await cut.ExecuteAsync(ctx);
        if (copied != "12-16" || notice != "Cut selection" || state.Text != "2026- 17:52:")
        {
            throw new InvalidOperationException(
                $"Cut selection failed: copied='{copied}', notice='{notice}', text='{state.Text}'."
            );
        }

        // Unconfigured TextBoxNode (such as MaskedPassword) refuses copy.
        var plainNode = new TextBoxNode();
        if (TextBoxEditing.TryCopySelection(plainNode, ctx))
        {
            throw new InvalidOperationException(
                "Unconfigured text box should not allow selection copy."
            );
        }
    }

    private static async Task DispatchCharacter(
        InputBindingsBuilder bindings,
        string text,
        InputBindingActionContext ctx
    )
    {
        var binding = bindings.CharacterBindings.First(item => item.Matches(text));
        await binding.ExecuteAsync(text, ctx);
    }

    private static InputBindingActionContext CreateContext(Action<string> onCopy)
    {
        var ctor = typeof(InputBindingActionContext)
            .GetConstructors(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
            )
            .Single();
        return (InputBindingActionContext)
            ctor.Invoke([
                new FocusRing(),
                null,
                CancellationToken.None,
                -1,
                -1,
                onCopy,
                null,
                null,
                null,
            ]);
    }
}
