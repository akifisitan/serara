using System.Runtime.CompilerServices;
using Hex1b;
using Hex1b.Input;
using Hex1b.Widgets;

namespace Serara.Tui;

public static class TextBoxEditing
{
    private static readonly ConditionalWeakTable<TextBoxWidget, TextBoxState> States = new();

    public static TextBoxWidget WithEditing(
        this TextBoxWidget widget,
        TextBoxState state,
        Action<string>? onCopied = null,
        Action<InputBindingsBuilder>? additionalBindings = null
    )
    {
        var configured = widget.InputBindings(bindings =>
        {
            Bind(bindings, state, onCopied);
            additionalBindings?.Invoke(bindings);
        });
        States.AddOrUpdate(configured, state);
        return configured;
    }

    public static bool TryCopySelection(TextBoxNode node, InputBindingActionContext ctx)
    {
        if (
            node.SourceWidget is { } widget
            && States.TryGetValue(widget, out var state)
            && state.HasSelection
            && state.SelectedText is { Length: > 0 } selected
        )
        {
            ctx.CopyToClipboard(selected);
            return true;
        }
        return false;
    }

    public static void Bind(
        InputBindingsBuilder bindings,
        TextBoxState state,
        Action<string>? onCopied = null
    )
    {
        var deleteBackward = bindings.Bindings.FirstOrDefault(binding =>
            binding.ActionId == TextBoxWidget.DeleteBackward
        );
        var deleteWordBackward = bindings.Bindings.FirstOrDefault(binding =>
            binding.ActionId == TextBoxWidget.DeleteWordBackward
        );
        if (deleteBackward is not null && deleteWordBackward is not null)
        {
            bindings.Remove(TextBoxWidget.DeleteBackward);
            bindings.Add(
                new CharacterBinding(
                    text => text == "\b",
                    (_, ctx) => deleteWordBackward.ExecuteAsync(ctx),
                    "Delete previous word"
                )
            );
            bindings.Add(
                new CharacterBinding(
                    text => text == "\u007f",
                    (_, ctx) => deleteBackward.ExecuteAsync(ctx),
                    "Delete backward"
                )
            );
        }

        bindings
            .Ctrl()
            .Key(Hex1bKey.X)
            .Action(
                async ctx =>
                {
                    if (!state.HasSelection)
                    {
                        return;
                    }
                    var selected = state.SelectedText;
                    if (selected.Length == 0)
                    {
                        return;
                    }
                    ctx.CopyToClipboard(selected);
                    onCopied?.Invoke("Cut selection");
                    if (deleteBackward is not null)
                    {
                        await deleteBackward.ExecuteAsync(ctx).ConfigureAwait(false);
                    }
                },
                "Cut selection"
            );
    }
}
