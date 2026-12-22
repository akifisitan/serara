using System.Globalization;

namespace Serara.Module.WinServer.Console;

internal enum WinServerSearchFormField
{
    Application,
    Servers,
    Source,
    TimePresets,
    From,
    To,
    Pattern,
    Start,
}

internal sealed record UnavailableWinServerHistory(WinServerSearchHistoryPayload Entry)
    : ISearchRequest;

internal sealed record WinServerSearchFormValidation(
    string?[] Errors,
    DateTimeOffset StartDate,
    DateTimeOffset EndDate
)
{
    public string? ErrorFor(WinServerSearchFormField field) => Errors[(int)field];

    public int FirstInvalidIndex => Array.FindIndex(Errors, error => error is not null);
}

internal sealed class WinServerSearchFormModel
{
    private readonly WinServerSearchRequestPreparation _preparation;
    private readonly HashSet<string> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<WinServerSearchFormField> _shownErrors = [];

    public WinServerSearchFormModel(WinServerSearchRequestPreparation preparation)
    {
        _preparation = preparation;
    }

    public WinApplicationMetadata? Application { get; private set; }
    public IReadOnlySet<string> Servers => _servers;
    public WinServerSearchStrategy Strategy { get; private set; }
    public string FromText { get; set; } = "";
    public string ToText { get; set; } = "";
    public string PatternText { get; set; } = "";
    public string Error { get; set; } = "";
    public string? MissingApplication { get; private set; }
    public string[] MissingServers { get; private set; } = [];
    public bool ValidateHistoryPending { get; private set; }
    public WinServerSearchFormField? FocusedField { get; private set; }
    public int MinimumSearchPatternLength => _preparation.MinimumSearchPatternLength;

    public static SearchWorkflowSelection CreateSelection(WinServerSearchRequest request) =>
        new(
            request,
            $"{request.SelectedData.Name} · {request.SearchPattern} · {request.StartTime:yyyy-MM-dd HH:mm}"
        );

    public IReadOnlyList<SearchWorkflowSelection> HydrateHistory(
        IReadOnlyList<WinApplicationMetadata> applications,
        IEnumerable<WinServerSearchHistoryEntry> records
    )
    {
        var recent = new List<SearchWorkflowSelection>();
        foreach (var record in records.OrderByDescending(x => x.CreatedAt))
        {
            var entry = record.Payload;
            var app = applications.FirstOrDefault(a =>
                StringComparer.OrdinalIgnoreCase.Equals(a.Name, entry.ApplicationName)
            );
            var prepared = _preparation.Prepare(
                app,
                entry.SelectedServers,
                entry.StartTime,
                entry.EndTime,
                entry.SearchPattern,
                entry.ServerSearchStrategy
            );
            if (prepared.Request is { } request)
            {
                recent.Add(CreateSelection(request));
            }
            else
            {
                recent.Add(
                    new(
                        new UnavailableWinServerHistory(entry),
                        $"{entry.ApplicationName} · {entry.SearchPattern} · {entry.StartTime:yyyy-MM-dd HH:mm} · Needs correction"
                    )
                );
            }
        }
        return recent;
    }

    public void LoadSelection(
        IReadOnlyList<WinApplicationMetadata> applications,
        SearchWorkflowSelection? selection
    )
    {
        var request = selection?.Request as WinServerSearchRequest;
        var saved = (selection?.Request as UnavailableWinServerHistory)?.Entry;
        Application = request?.SelectedData;
        MissingApplication = null;
        MissingServers = [];
        _servers.Clear();
        if (request is not null)
        {
            _servers.UnionWith(request.SelectedServers);
        }
        if (saved is not null)
        {
            Application = applications.FirstOrDefault(a =>
                StringComparer.OrdinalIgnoreCase.Equals(a.Name, saved.ApplicationName)
            );
            if (Application is null)
            {
                MissingApplication = saved.ApplicationName;
            }
            else
            {
                var available = Application.Servers.ToHashSet(StringComparer.OrdinalIgnoreCase);
                _servers.UnionWith(saved.SelectedServers.Where(available.Contains));
                MissingServers = saved
                    .SelectedServers.Where(server => !available.Contains(server))
                    .ToArray();
            }
        }
        Strategy = request?.SearchStrategy
            ?? saved?.ServerSearchStrategy
            ?? WinServerSearchStrategy.LiveServersOnly;
        ApplyInterval(60);
        if (request is not null)
        {
            FromText = Format(request.StartTime);
            ToText = Format(request.EndTime);
        }
        else if (saved is not null)
        {
            FromText = Format(saved.StartTime);
            ToText = Format(saved.EndTime);
        }
        PatternText = request?.SearchPattern ?? saved?.SearchPattern ?? "";
        Error = "";
        ValidateHistoryPending = saved is not null;
        _shownErrors.Clear();
        FocusedField = WinServerSearchFormField.Application;
    }

    public void ApplyInterval(int minutes)
    {
        var end = _preparation.CaptureTimeBoundary().LatestSearchTime.AddTicks(-1);
        FromText = Format(end.AddMinutes(-minutes));
        ToText = Format(end);
    }

    public void SelectApplication(WinApplicationMetadata application)
    {
        if (Application != application)
        {
            Application = application;
            MissingApplication = null;
            MissingServers = [];
            _servers.Clear();
            _servers.UnionWith(application.Servers);
            Strategy = WinServerSearchStrategy.LiveServersOnly;
        }
        Error = "";
    }

    public void SetServers(IEnumerable<string> servers)
    {
        _servers.Clear();
        _servers.UnionWith(servers);
        MissingServers = [];
    }

    public void SetStrategy(WinServerSearchStrategy strategy)
    {
        Strategy = strategy;
        Error = "";
    }

    public bool CanSearchArchive() =>
        Application is not null && _preparation.CanSearchArchive(Application);

    public WinServerSearchFormValidation Validate()
    {
        var boundary = _preparation.CaptureTimeBoundary();
        var fromError = !Parse(FromText, out var startDate)
            ? "Use yyyy-MM-dd HH:mm:ss"
            : _preparation.GetStartTimeValidationError(startDate, boundary);
        var toError = !Parse(ToText, out var endDate)
            ? "Use yyyy-MM-dd HH:mm:ss"
            : _preparation.GetEndTimeValidationError(startDate, endDate, boundary);
        var patternError = _preparation.GetSearchPatternValidationError(PatternText);
        var applicationError =
            MissingApplication is not null
                ? $"Application {MissingApplication} is unavailable. Choose an application."
            : Application is null ? "An application must be selected"
            : null;
        var serversError =
            MissingServers.Length > 0
                ? $"Unavailable servers: {string.Join(", ", MissingServers)}. Apply the corrected selection."
            : Application is not null && _servers.Count == 0
                ? "At least one server must be selected"
            : null;
        var strategyError =
            Application is not null
            && Strategy != WinServerSearchStrategy.LiveServersOnly
            && !_preparation.CanSearchArchive(Application)
                ? "Archive search is not available for the selected application"
                : null;

        var errors = new[]
        {
            applicationError,
            serversError,
            strategyError,
            null,
            fromError,
            toError,
            patternError,
            null,
        };

        return new WinServerSearchFormValidation(errors, startDate, endDate);
    }

    public void RevealErrors(WinServerSearchFormValidation validation)
    {
        for (var field = 0; field < validation.Errors.Length; field++)
        {
            if (validation.Errors[field] is not null)
            {
                _shownErrors.Add((WinServerSearchFormField)field);
            }
        }
    }

    public void ShowError(WinServerSearchFormField field) => _shownErrors.Add(field);

    public string? VisibleError(
        WinServerSearchFormField field,
        WinServerSearchFormValidation validation
    ) => _shownErrors.Contains(field) ? validation.ErrorFor(field) : null;

    public void UpdateFocus(
        WinServerSearchFormField? focused,
        WinServerSearchFormValidation validation
    )
    {
        if (ValidateHistoryPending)
        {
            RevealErrors(validation);
            ValidateHistoryPending = false;
        }
        if (focused is { } current)
        {
            if (
                FocusedField is { } previous
                && current != previous
                && validation.ErrorFor(previous) is not null
            )
            {
                _shownErrors.Add(previous);
            }
            FocusedField = current;
        }
        _shownErrors.RemoveWhere(field => validation.ErrorFor(field) is null);
    }

    public bool TrySubmit(
        WinServerSearchFormValidation validation,
        out WinServerSearchRequest? request,
        out WinServerSearchFormField? firstInvalidField
    )
    {
        RevealErrors(validation);
        var firstInvalid = validation.FirstInvalidIndex;
        if (firstInvalid >= 0)
        {
            request = null;
            firstInvalidField = (WinServerSearchFormField)firstInvalid;
            return false;
        }

        var prepared = _preparation.Prepare(
            Application,
            _servers,
            validation.StartDate,
            validation.EndDate,
            PatternText,
            Strategy
        );
        if (prepared.Request is not { } validRequest)
        {
            Error = prepared.Errors.First().Message;
            request = null;
            firstInvalidField = null;
            return false;
        }

        Error = "";
        request = validRequest;
        firstInvalidField = null;
        return true;
    }

    private static string Format(DateTimeOffset date) =>
        date.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static bool Parse(string value, out DateTimeOffset date) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out date
        );
}
