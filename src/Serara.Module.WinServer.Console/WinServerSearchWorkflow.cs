using Hex1b.Input;
using Hex1b.Nodes;
using Serara.Tui;

namespace Serara.Module.WinServer.Console;

internal sealed class WinServerSearchWorkflow : ISearchWorkflow, IConsoleInitializer
{
    private readonly WinApplicationCatalog _catalog;
    private readonly WinServerSearchFormModel _form;
    private readonly SearchHistory? _store;
    private readonly ILogger<WinServerSearchWorkflow> _logger;

    private TextBoxState _from = new();
    private TextBoxState _to = new();
    private TextBoxState _pattern = new();

    private static readonly string[] FormHelp =
    [
        "Tab / Shift+Tab or Up/Down moves between fields.",
        "Enter opens a choice, advances from an input or starts the search.",
        "Space opens buttons. Left/Right changes the source.",
        "Ctrl+C copies, Ctrl+X cuts and Ctrl+Backspace deletes the previous word.",
        "Ctrl+Enter submits from anywhere in the form.",
    ];

    public WinServerSearchWorkflow(
        WinApplicationCatalog catalog,
        WinServerSearchRequestPreparation preparation,
        SearchHistory? store,
        ILogger<WinServerSearchWorkflow> logger
    )
    {
        _catalog = catalog;
        _form = new WinServerSearchFormModel(preparation);
        _store = store;
        _logger = logger;
    }

    public IReadOnlyList<WinApplicationMetadata> Applications => _catalog.Applications;
    public string Id => "win-server-search";
    public string DisplayName => "Windows server logs";
    public Type RequestType => typeof(WinServerSearchRequest);
    public IReadOnlyList<SearchWorkflowSelection> History { get; private set; } = [];

    public (string Application, string? Path) Describe(ModuleSearchResult result) =>
        result.Source switch
        {
            WinServerLogSearchSource log => (log.ApplicationName, log.Entry.FilePath),
            WinServerZipSearchSource zip => (zip.ApplicationName, zip.Entry.FilePath),
            _ => ("", null),
        };

    public async Task Initialize(CancellationToken cancellationToken)
    {
        await _catalog.Load(cancellationToken).ConfigureAwait(false);
        if (_store is null)
        {
            return;
        }
        try
        {
            await _store.EnsureInitialized(cancellationToken).ConfigureAwait(false);
            var records = await _store.RetrieveAll(cancellationToken).ConfigureAwait(false);
            History = _form.HydrateHistory(Applications, records);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.ZLogWarning(ex, $"Failed to load search history");
        }
    }

    public async Task Remember(SearchWorkflowSelection selection, CancellationToken token)
    {
        if (_store is null || selection.Request is not WinServerSearchRequest request)
        {
            return;
        }
        try
        {
            await _store.Add(request, token).ConfigureAwait(false);
            History = [selection, .. History];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.ZLogWarning(ex, $"Failed to save search history");
        }
    }

    public void Edit(SearchWorkflowSelection? selection)
    {
        _form.LoadSelection(Applications, selection);
        SyncTextBoxesFromModel();
    }

    private void SyncTextBoxesFromModel()
    {
        _from = new TextBoxState(_form.FromText);
        _to = new TextBoxState(_form.ToText);
        _pattern = new TextBoxState(_form.PatternText);
    }

    private void SyncModelFromTextBoxes()
    {
        _form.FromText = _from.Text;
        _form.ToText = _to.Text;
        _form.PatternText = _pattern.Text;
    }

    private static WinServerSearchFormField? FieldFor(Hex1bNode? node) =>
        node switch
        {
            ButtonNode { SourceWidget.Label: var label }
                when label.StartsWith("Application ", StringComparison.Ordinal) =>
                WinServerSearchFormField.Application,
            ButtonNode { SourceWidget.Label: var label }
                when label.StartsWith("Servers ", StringComparison.Ordinal) =>
                WinServerSearchFormField.Servers,
            ButtonNode { SourceWidget.Label: "Time presets" } =>
                WinServerSearchFormField.TimePresets,
            ButtonNode { SourceWidget.Label: "Start search" } => WinServerSearchFormField.Start,
            ToggleSwitchNode => WinServerSearchFormField.Source,
            TextBoxNode input => input
                .Parent?.GetChildren()
                .FirstOrDefault()
                ?.GetChildren()
                .OfType<TextBlockNode>()
                .FirstOrDefault()
                ?.Text switch
            {
                "From" => WinServerSearchFormField.From,
                "To" => WinServerSearchFormField.To,
                "Pattern" => WinServerSearchFormField.Pattern,
                _ => null,
            },
            _ => null,
        };

    private static void KeepFieldVisible(Hex1bNode? control)
    {
        if (control?.Parent is not { } field)
        {
            return;
        }
        for (var ancestor = field.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is ScrollPanelNode panel)
            {
                var bounds = field.Bounds;
                var viewport = panel.Bounds;
                if (bounds.Y < viewport.Y)
                {
                    panel.Offset += bounds.Y - viewport.Y;
                }
                else if (bounds.Bottom > viewport.Bottom)
                {
                    panel.Offset += bounds.Bottom - viewport.Bottom;
                }
                return;
            }
        }
    }

    public Hex1bWidget Form(UiContext ui, Action<SearchWorkflowSelection> start)
    {
        var ctx = new RootContext();
        var theme = ui.Options.Theme;
        ui.SetKeyboardHelp(FormHelp);
        SyncModelFromTextBoxes();
        var validation = _form.Validate();
        _form.UpdateFocus(FieldFor(ui.FocusedNode), validation);

        void Submit(InputBindingActionContext context)
        {
            SyncModelFromTextBoxes();
            var currentValidation = _form.Validate();
            if (!_form.TrySubmit(currentValidation, out var request, out var firstInvalid))
            {
                if (firstInvalid is { } invalidField)
                {
                    context.FocusWhere(node => FieldFor(node) == invalidField);
                    KeepFieldVisible(context.FocusedNode);
                }
                return;
            }
            start(WinServerSearchFormModel.CreateSelection(request!));
        }

        void SelectApplication()
        {
            ShowPicker(
                ui,
                "Choose application",
                Applications,
                app => app.Name,
                _form.SelectApplication
            );
        }

        void SelectServers()
        {
            if (_form.Application is null)
            {
                _form.ShowError(WinServerSearchFormField.Application);
                ui.FocusContent(node => FieldFor(node) == WinServerSearchFormField.Application);
                return;
            }
            var selected = new HashSet<string>(_form.Servers, StringComparer.OrdinalIgnoreCase);
            ShowPicker(
                ui,
                "Select servers",
                _form.Application.Servers,
                server => server,
                server =>
                {
                    if (!selected.Add(server))
                    {
                        selected.Remove(server);
                    }
                },
                selected.Contains,
                () => _form.SetServers(selected)
            );
        }

        void SelectInterval() =>
            ShowPicker<int>(
                ui,
                "Time presets",
                [15, 60, 120, 180, 360, 720, 1440, 2880, 7200, 10080],
                minutes => minutes < 60 ? $"Last {minutes} minutes" : $"Last {minutes / 60} hours",
                minutes =>
                {
                    _form.ApplyInterval(minutes);
                    _from = new TextBoxState(_form.FromText);
                    _to = new TextBoxState(_form.ToText);
                }
            );

        var archiveAvailable =
            validation.ErrorFor(WinServerSearchFormField.Source) is not null
            || _form.CanSearchArchive();
        var strategies = archiveAvailable
            ? new[]
            {
                WinServerSearchStrategy.LiveServersOnly,
                WinServerSearchStrategy.ArchiveServersOnly,
                WinServerSearchStrategy.LiveAndArchiveServers,
            }
            : [WinServerSearchStrategy.LiveServersOnly];
        var strategyLabels = (archiveAvailable ? new[] { "Live", "Archive", "Both" } : ["Live"])
            .Select(
                (label, index) => (strategies[index] == _form.Strategy ? "[x] " : "[ ] ") + label
            )
            .ToArray();

        void Move(InputBindingActionContext context, int direction)
        {
            if (FieldFor(context.FocusedNode) is { } current)
            {
                var next = (int)current + direction;
                if (next >= 0 && next < validation.Errors.Length)
                {
                    context.FocusWhere(node => FieldFor(node) == (WinServerSearchFormField)next);
                    KeepFieldVisible(context.FocusedNode);
                }
            }
            else if (direction > 0)
            {
                context.FocusWhere(node => FieldFor(node) == WinServerSearchFormField.Application);
            }
        }

        Hex1bWidget Row(WinServerSearchFormField field, Hex1bWidget control) =>
            ctx.HStack(h =>
                    [
                        theme
                            .Label(_form.FocusedField == field ? "› " : "  ", theme.Accent)
                            .FixedWidth(2),
                        control,
                    ]
                )
                .FixedHeight(1);

        Hex1bWidget Note(WinServerSearchFormField field, string hint = "")
        {
            var error = _form.VisibleError(field, validation);
            return theme
                .Label(
                    error is null ? hint : "! " + error,
                    error is null ? theme.Secondary : theme.Error
                )
                .FixedHeight(1);
        }

        Hex1bWidget TextField(WinServerSearchFormField field, TextBoxState state, string hint) =>
            ctx.VStack(v =>
                [
                    Row(field, v.Text(field.ToString())),
                    v.TextBox()
                        .State(state)
                        .OnSubmit(e => Move(e.Context, 1))
                        .FixedHeight(1)
                        .WithEditing(state, ui.Notify),
                    Note(field, hint),
                ]
            );

        var form = ctx.VStack(v =>
            [
                Row(
                    WinServerSearchFormField.Application,
                    v.Button($"Application   {_form.Application?.Name ?? "Choose..."}")
                        .OnClick(_ => SelectApplication())
                ),
                Note(WinServerSearchFormField.Application, "Choose an application"),
                Row(
                    WinServerSearchFormField.Servers,
                    v.Button($"Servers       {_form.Servers.Count} selected")
                        .OnClick(_ => SelectServers())
                ),
                Note(WinServerSearchFormField.Servers, "Select at least one server"),
                Row(
                    WinServerSearchFormField.Source,
                    v.ToggleSwitch(
                            strategyLabels,
                            Math.Max(0, Array.IndexOf(strategies, _form.Strategy))
                        )
                        .OnSelectionChanged(e => _form.SetStrategy(strategies[e.SelectedIndex]))
                        .InputBindings(bindings =>
                            bindings.Key(Hex1bKey.Enter).Action(e => Move(e, 1))
                        )
                ),
                Note(WinServerSearchFormField.Source),
                Row(
                    WinServerSearchFormField.TimePresets,
                    v.Button("Time presets").OnClick(_ => SelectInterval())
                ),
                TextField(
                    WinServerSearchFormField.From,
                    _from,
                    "Format: yyyy-MM-dd HH:mm:ss [±hh:mm]"
                ),
                TextField(WinServerSearchFormField.To, _to, "Format: yyyy-MM-dd HH:mm:ss [±hh:mm]"),
                TextField(
                    WinServerSearchFormField.Pattern,
                    _pattern,
                    $"At least {_form.MinimumSearchPatternLength} characters"
                ),
                theme
                    .Label(_form.Error.Length == 0 ? "" : "! " + _form.Error, theme.Error)
                    .FixedHeight(1),
                Row(
                    WinServerSearchFormField.Start,
                    v.Button("Start search").OnClick(e => Submit(e.Context))
                ),
            ]
        );

        var content = ctx.VStack(v =>
                [
                    theme.Label("Windows server logs", theme.Accent).FixedHeight(1),
                    theme
                        .Label("Tab / Shift+Tab or ↑/↓  Move fields", theme.Secondary)
                        .FixedHeight(1),
                    theme
                        .Label("Enter  Open/advance   Space  Open   ←/→  Source", theme.Secondary)
                        .FixedHeight(1),
                    v.VScrollPanel(form, showScrollbar: false).FillHeight(),
                ]
            )
            .InputBindings(bindings =>
            {
                bindings.Key(Hex1bKey.Tab).Global().Action(e => Move(e, 1));
                bindings.Key(Hex1bKey.Tab).Shift().Global().Action(e => Move(e, -1));
                bindings.Key(Hex1bKey.UpArrow).Global().Action(e => Move(e, -1));
                bindings.Key(Hex1bKey.DownArrow).Global().Action(e => Move(e, 1));
                bindings.Key(Hex1bKey.Enter).Ctrl().Global().Action(Submit);
            });
        return CenteredPane.Create(content, System.Console.WindowWidth);
    }

    private static void ShowPicker<T>(
        UiContext ui,
        string title,
        IReadOnlyList<T> items,
        Func<T, string> label,
        Action<T> select,
        Func<T, bool>? isChecked = null,
        Action? apply = null
    )
    {
        var picker = new SearchablePicker<T>(title, items, label, isChecked);
        ui.PickerModal(
            () =>
                picker.Render(
                    ui.Options.Theme,
                    System.Console.WindowWidth,
                    System.Console.WindowHeight,
                    item =>
                    {
                        select(item);
                        if (apply is null)
                        {
                            ui.CloseModal();
                        }
                    },
                    apply is null
                        ? null
                        : () =>
                        {
                            apply();
                            ui.CloseModal();
                        },
                    ui.Notify
                ),
            picker.ClearFilter,
            picker.Help
        );
    }
}
