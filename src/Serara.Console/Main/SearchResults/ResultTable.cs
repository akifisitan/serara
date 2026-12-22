using System.Collections.Specialized;
using Hex1b;
using Hex1b.Data;
using Hex1b.Input;
using Hex1b.Layout;
using Hex1b.Widgets;
using Serara.Tui;

namespace Serara.Console;

public sealed class ResultTable<T>
    where T : class
{
    private readonly Func<T, string> _summary;
    private readonly Func<T, string> _column;
    private readonly string _title;
    private readonly Func<T, bool> _selectable;
    private readonly Func<T, string, bool> _matches;
    private readonly List<T> _items = [];
    private readonly HashSet<T> _selected = [];
    private readonly HashSet<T> _opened = [];
    private readonly VisibleRows _visible = new();
    private readonly TextBoxState _filterState = new();

    private int _cursor;
    private int? _hiddenCount;
    private int? _renderedIndex;
    private bool _projectionChanged;
    private T? _beforeFilter;
    private int? _rangeAnchor;
    private readonly HashSet<T> _rangeSelection = [];

    public ResultTable(
        Func<T, string> summary,
        Func<T, string> column,
        string columnTitle,
        Func<T, bool>? selectable = null,
        Func<T, string, bool>? matches = null
    )
    {
        _summary = summary;
        _column = column;
        _title = columnTitle;
        _selectable = selectable ?? (_ => true);
        _matches = matches
            ?? ((item, query) => summary(item).Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    public string Filter
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }
            var previous = Current;
            field = value;
            if (_filterState.Text != value)
            {
                _filterState.Text = value;
                _filterState.ClearSelection();
                _filterState.CursorPosition = value.Length;
            }
            EndRange();
            if (value.Length == 0)
            {
                Rebuild(_beforeFilter ?? previous);
                _beforeFilter = null;
            }
            else
            {
                if (previous != null && !_matches(previous, value))
                {
                    _beforeFilter ??= previous;
                }
                Rebuild(previous);
            }
        }
    } = "";
    public T? Current => _visible.Count == 0 ? null : _visible[_cursor];
    public int HiddenCount =>
        Filter.Length == 0 ? 0 : _hiddenCount ??= _selected.Count(item => !_matches(item, Filter));
    public int SelectedCount => _selected.Count;
    public IReadOnlyList<T> SelectedItems => _items.Where(_selected.Contains).ToArray();

    public void Replace(IEnumerable<T> items)
    {
        var previous = Current;
        EndRange();
        _items.Clear();
        _items.AddRange(items);
        _selected.IntersectWith(_items);
        _opened.IntersectWith(_items);
        Rebuild(previous);
    }

    private void Rebuild(T? previous)
    {
        _visible.Clear();
        foreach (var item in _items)
        {
            if (Filter.Length == 0 || _matches(item, Filter))
            {
                _visible.Add(item);
            }
        }
        _cursor = previous == null ? 0 : Math.Max(0, _visible.IndexOf(previous));
        _hiddenCount = null;
        _projectionChanged = true;
        _visible.NotifyChanged();
    }

    public void Append(IEnumerable<T> items)
    {
        var count = _visible.Count;
        foreach (var item in items)
        {
            _items.Add(item);
            if (Filter.Length == 0 || _matches(item, Filter))
            {
                _visible.Add(item);
            }
        }
        if (_visible.Count != count)
        {
            _visible.NotifyChanged();
        }
    }

    public void Move(int delta, bool extend = false)
    {
        _beforeFilter = null;
        if (!extend)
        {
            EndRange();
        }
        if (_visible.Count == 0)
        {
            return;
        }
        var previous = _cursor;
        _cursor = Math.Clamp(_cursor + delta, 0, _visible.Count - 1);
        if (extend)
        {
            var anchor = _rangeAnchor ??= previous;
            _selected.ExceptWith(_rangeSelection);
            _rangeSelection.Clear();
            for (var i = Math.Min(anchor, _cursor); i <= Math.Max(anchor, _cursor); i++)
            {
                var item = _visible[i];
                if (_selectable(item) && _selected.Add(item))
                {
                    _rangeSelection.Add(item);
                }
            }
        }
    }

    private void EndRange()
    {
        _rangeAnchor = null;
        _rangeSelection.Clear();
    }

    public void ToggleAll()
    {
        EndRange();
        var eligible = _visible.Items.Where(_selectable);
        if (eligible.All(_selected.Contains))
        {
            _selected.ExceptWith(eligible);
        }
        else
        {
            _selected.UnionWith(eligible);
        }
    }

    public void ClearSelection()
    {
        EndRange();
        _selected.Clear();
        _hiddenCount = 0;
    }

    public void Toggle(int delta)
    {
        if (Current is { } item && _selectable(item) && !_selected.Add(item))
        {
            _selected.Remove(item);
        }
        Move(delta);
    }

    public void Opened(T item)
    {
        _rangeSelection.Remove(item);
        if (
            _selected.Remove(item)
            && _hiddenCount is int hidden
            && Filter.Length > 0
            && !_matches(item, Filter)
        )
        {
            _hiddenCount = hidden - 1;
        }
        _opened.Add(item);
    }

    public Hex1bWidget Render(UiContext ui, Action<IReadOnlyList<T>> open, Action back) =>
        Render(ui, open, back, System.Console.WindowWidth, System.Console.WindowHeight);

    internal Hex1bWidget Render(
        UiContext ui,
        Action<IReadOnlyList<T>> open,
        Action back,
        int width,
        int height
    )
    {
        var ctx = new RootContext();
        var wide = width >= 100;
        var nameWidth = Math.Max(1, width - (wide ? 36 : 12));
        // After a filter change, let Hex1b measure the new row count before
        // asking it to scroll to the retained item.
        var focusedIndex = _projectionChanged || Current == null ? (int?)null : _cursor;
        if (_projectionChanged || _renderedIndex != focusedIndex)
        {
            _projectionChanged = false;
            _renderedIndex = focusedIndex;
            // Hex1b 0.176 lays out a new viewport after fetching its row slice.
            // Give it one follow-up frame to fetch the settled range.
            ui.Wake?.Invoke();
        }
        if (Filter.Length > 0)
        {
            ui.Back(() => Filter = "", "Clear filter");
        }
        else
        {
            ui.Back(back);
        }
        ui.Command("ToggleAll", ToggleAll);
        ui.Command("ClearSelection", ClearSelection);

        bool Focus(T item)
        {
            var index = _visible.IndexOf(item);
            if (index < 0)
            {
                return false;
            }
            if (index != _cursor)
            {
                Move(index - _cursor);
            }
            return true;
        }

        void Activate(T? row)
        {
            if (row != null && (!_selectable(row) || _selected.Count == 0))
            {
                open([row]);
            }
            else if (_selected.Count != 0)
            {
                open(_items.Where(_selected.Contains).ToArray());
            }
        }

        void BindNavigation(InputBindingsBuilder b)
        {
            var page = Math.Max(1, height - 12);
            b.Key(Hex1bKey.Tab).Action(() => Toggle(1));
            b.Shift().Key(Hex1bKey.Tab).Action(() => Toggle(-1));
            foreach (
                var (key, delta) in new[]
                {
                    (Hex1bKey.UpArrow, -1),
                    (Hex1bKey.DownArrow, 1),
                    (Hex1bKey.PageUp, -page),
                    (Hex1bKey.PageDown, page),
                }
            )
            {
                b.Key(key).Action(() => Move(delta));
                b.Shift().Key(key).Action(() => Move(delta, true));
            }
        }

        var input = ctx.TextBox()
            .State(_filterState)
            .OnTextChanged(e => Filter = e.NewText)
            .OnSubmit(_ => Activate(Current))
            .WithEditing(_filterState, ui.Notify, BindNavigation);
        var table = ctx.Table(_visible)
            .Header(h =>
                wide
                    ?
                    [
                        h.Cell("File").Width(SizeHint.Fill),
                        h.Cell(_title).Width(SizeHint.Fixed(23)),
                    ]
                    : [h.Cell("File").Width(SizeHint.Fill)]
            )
            .Row(
                (r, item, state) =>
                {
                    var mark =
                        _selected.Contains(item) ? "[x]"
                        : _opened.Contains(item) ? " ✓ "
                        : _selectable(item) ? "[ ]"
                        : "   ";
                    var name = _summary(item);
                    if (!wide && !_selectable(item))
                    {
                        name += "/";
                    }
                    var cell = r.Cell(
                        $"{(state.RowIndex == _cursor ? "›" : " ")} {mark} {TableFileName.Fit(name, nameWidth)}"
                    );
                    return wide ? [cell, r.Cell(_column(item))] : [cell];
                }
            )
            .Focus(focusedIndex)
            .OnFocusChanged(key =>
            {
                if (focusedIndex.HasValue && key is int index && index != _cursor)
                {
                    Move(index - _cursor);
                }
            })
            .OnRowActivated(
                (_, item) =>
                {
                    if (Focus(item))
                    {
                        Activate(item);
                    }
                }
            )
            .Empty(e => e.Text(" No matching entries"))
            .Compact()
            .InputBindings(b =>
            {
                BindNavigation(b);
                b.Key(Hex1bKey.Enter).Action(() => Activate(Current));
            })
            .FillWidth()
            .FillHeight();
        return ctx.VStack(v =>
            [
                v.HStack(h => [h.Text("Filter  "), input.FillWidth()]).FixedHeight(1),
                table,
                v.Text(
                    $"{_visible.Count:N0} of {_items.Count:N0}   ·   {_selected.Count:N0} selected   ·   {HiddenCount:N0} hidden    Tab select   Enter open"
                ),
            ]
        );
    }

    private sealed class VisibleRows : ITableDataSource<T>
    {
        private readonly List<T> _items = [];

        public int Count => _items.Count;
        public IReadOnlyList<T> Items => _items;
        public T this[int index] => _items[index];
        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public void Clear() => _items.Clear();

        public void Add(T item) => _items.Add(item);

        public int IndexOf(T item) => _items.IndexOf(item);

        public void NotifyChanged() =>
            CollectionChanged?.Invoke(
                this,
                new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset)
            );

        public ValueTask<int> GetItemCountAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Count);

        public ValueTask<IReadOnlyList<T>> GetItemsAsync(
            int startIndex,
            int count,
            CancellationToken cancellationToken = default
        ) =>
            ValueTask.FromResult<IReadOnlyList<T>>(
                startIndex >= Count
                    ? []
                    : _items.GetRange(startIndex, Math.Min(count, Count - startIndex))
            );

        public ValueTask<int?> GetIndexForKeyAsync(
            object? key,
            CancellationToken cancellationToken = default
        ) =>
            ValueTask.FromResult<int?>(
                key is int index && index >= 0 && index < Count ? index : null
            );
    }
}
