using Hex1b;
using Hex1b.Input;
using Hex1b.Widgets;

namespace Serara.Tui;

public sealed class SearchablePicker<T>
{
    private readonly string _title;
    private readonly IReadOnlyList<T> _items;
    private readonly Func<T, string> _label;
    private readonly Func<T, bool>? _isChecked;
    private readonly TextBoxState _filter = new();
    private int _index;

    public SearchablePicker(
        string title,
        IReadOnlyList<T> items,
        Func<T, string> label,
        Func<T, bool>? isChecked = null
    )
    {
        _title = title;
        _items = items;
        _label = label;
        _isChecked = isChecked;
    }

    public IReadOnlyList<string> Help =>
        [
            "Type to filter. Left/Right, Home/End, Backspace and Ctrl+Backspace edit the filter.",
            "Ctrl+C copies and Ctrl+X cuts selected filter text.",
            "Up/Down moves through matches and wraps at either end.",
            _isChecked is null
                ? "Enter accepts the highlighted match."
                : "Tab toggles a match. Enter applies the selection.",
            "Esc clears the filter, then goes back.",
        ];

    public bool ClearFilter()
    {
        if (_filter.Text.Length == 0)
        {
            return false;
        }
        _filter.Text = "";
        _index = 0;
        return true;
    }

    public Hex1bWidget Render(
        Palette theme,
        int width,
        int height,
        Action<T> select,
        Action? apply = null,
        Action<string>? onCopied = null
    )
    {
        var ctx = new RootContext();
        var query = _filter.Text;
        var matches = _items
            .Where(item => _label(item).Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        _index = Math.Clamp(_index, 0, Math.Max(0, matches.Length - 1));

        void Move(int direction)
        {
            if (matches.Length > 0)
            {
                _index = (_index + direction + matches.Length) % matches.Length;
            }
        }

        void Accept()
        {
            if (apply is not null)
            {
                apply();
            }
            else if (matches.Length > 0)
            {
                select(matches[_index]);
            }
        }

        void Toggle(int direction)
        {
            if (matches.Length > 0)
            {
                select(matches[_index]);
                Move(direction);
            }
        }

        var visibleRows = Math.Clamp(height - (apply is null ? 12 : 13), 1, 12);
        var content = ctx.VStack(v =>
                [
                    theme.Label(_title, theme.Accent).FixedHeight(1),
                    v.Text("Filter:").FixedHeight(1),
                    v.TextBox()
                        .State(_filter)
                        .OnTextChanged(_ => _index = 0)
                        .FixedHeight(1)
                        .WithEditing(_filter, onCopied),
                    theme
                        .Label($"{matches.Length} of {_items.Count} choices", theme.Secondary)
                        .FixedHeight(1),
                    v.List(matches)
                        .FocusedIndex(_index)
                        .OnFocusChanged(e => _index = e.FocusedIndex)
                        .OnItemActivated(e =>
                        {
                            select(e.ActivatedItem);
                            if (apply is not null)
                            {
                                e.Context.FocusWhere(node => node is TextBoxNode);
                            }
                        })
                        .ItemTemplate(row => RenderMatch(row, query, theme))
                        .Empty(empty => theme.Label("No matches.", theme.Secondary))
                        .FixedHeight(visibleRows),
                    theme
                        .Label(
                            apply is null
                                ? "↑/↓ Move   Enter Choose   Esc Clear/back"
                                : "↑/↓ Move   Tab Toggle   Enter Apply   Esc Clear/back",
                            theme.Secondary
                        )
                        .FixedHeight(1),
                    .. apply is null
                        ? []
                        : new Hex1bWidget[] { v.Button("Apply selection").OnClick(_ => apply()) },
                ]
            )
            .InputBindings(bindings =>
            {
                bindings.Key(Hex1bKey.UpArrow).Global().Action(() => Move(-1));
                bindings.Key(Hex1bKey.DownArrow).Global().Action(() => Move(1));
                bindings.Key(Hex1bKey.Enter).Global().Action(Accept);
                bindings
                    .Key(Hex1bKey.Tab)
                    .Global()
                    .Action(() =>
                    {
                        if (apply is not null)
                        {
                            Toggle(1);
                        }
                    });
                bindings
                    .Key(Hex1bKey.Tab)
                    .Shift()
                    .Global()
                    .Action(() =>
                    {
                        if (apply is not null)
                        {
                            Toggle(-1);
                        }
                    });
            });
        return CenteredPane.Create(content, width);
    }

    private Hex1bWidget RenderMatch(ListItemContext<T> row, string query, Palette theme)
    {
        var label = _label(row.Item);
        var prefix = row.IsFocused ? "› " : "  ";
        if (_isChecked is not null)
        {
            prefix += _isChecked(row.Item) ? "[x] " : "[ ] ";
        }
        var match =
            query.Length == 0 ? -1 : label.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        var foreground = row.IsFocused ? theme.Accent : theme.Primary;
        if (match < 0)
        {
            return theme.Label(prefix + label, foreground);
        }
        return row.HStack(h =>
            [
                theme.Label(prefix + label[..match], foreground),
                theme.Label(label.Substring(match, query.Length), theme.Warning),
                theme.Label(label[(match + query.Length)..], foreground),
            ]
        );
    }
}
