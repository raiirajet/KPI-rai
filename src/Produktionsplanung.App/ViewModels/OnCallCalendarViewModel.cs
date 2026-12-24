using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

public sealed record OnCallLookupOption(int Id, string DisplayText);

/// <summary>
/// Pikett-Kalender (V9, Spital): Monatskalender mit Pikett/Bereitschaft,
/// Lücken rot, heute hervorgehoben, Zuweisen direkt aus dem Kalender,
/// Fairness-Zählung und Ruhezeit-Warnungen. Nutzt PlanningAssignment.
/// </summary>
public partial class OnCallCalendarViewModel : ObservableObject
{
    public ObservableCollection<OnCallDay> Days { get; } = new();
    public ObservableCollection<OnCallLookupOption> EmployeeOptions { get; } = new();
    public ObservableCollection<OnCallLookupOption> OnCallShiftOptions { get; } = new();
    public ObservableCollection<OnCallLookupOption> WorkstationOptions { get; } = new();
    public ObservableCollection<OnCallLookupOption> StationFilterOptions { get; } = new();
    public ObservableCollection<OnCallCount> Fairness { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();
    public IReadOnlyList<string> WeekdayHeaders { get; } =
        new[] { "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So" };

    [ObservableProperty] private DateTime monthAnchor = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    [ObservableProperty] private OnCallDay? selectedDay;
    [ObservableProperty] private OnCallEntry? selectedEntry;
    [ObservableProperty] private OnCallLookupOption? selectedEmployee;
    [ObservableProperty] private OnCallLookupOption? selectedShift;
    [ObservableProperty] private OnCallLookupOption? selectedWorkstation;
    [ObservableProperty] private OnCallLookupOption? selectedStationFilter;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string monthSummary = string.Empty;

    public string MonthTitle => MonthAnchor.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("de-CH"));
    public string SelectedDayTitle => SelectedDay is null
        ? "Kein Tag ausgewählt"
        : SelectedDay.Date.ToString("dddd, dd. MMMM yyyy", CultureInfo.GetCultureInfo("de-CH"));
    public string SelectedDayCoverage => SelectedDay is null
        ? string.Empty
        : $"Besetzung (ohne Pikett): {SelectedDay.Coverage.SummaryText}";
    public bool HasOnCallShifts => OnCallShiftOptions.Count > 0;
    public string SetupHint => HasOnCallShifts
        ? string.Empty
        : "Keine Pikett-/Bereitschafts-Schicht vorhanden. Spital-Vorlagen in den " +
          "Einstellungen übernehmen (legt „Pikett Nacht“ an) oder Schicht manuell erstellen.";

    public OnCallCalendarViewModel() => Load();

    partial void OnMonthAnchorChanged(DateTime value)
    {
        OnPropertyChanged(nameof(MonthTitle));
        Load();
    }

    partial void OnSelectedStationFilterChanged(OnCallLookupOption? value) => Load();

    partial void OnSelectedDayChanged(OnCallDay? value)
    {
        OnPropertyChanged(nameof(SelectedDayTitle));
        OnPropertyChanged(nameof(SelectedDayCoverage));
        SelectedEntry = value?.Entries.FirstOrDefault();
    }

    partial void OnSelectedEntryChanged(OnCallEntry? value)
    {
        if (value is null) return;
        SelectedEmployee = EmployeeOptions.FirstOrDefault(x => x.Id == value.EmployeeId)
                           ?? SelectedEmployee;
        SelectedShift = OnCallShiftOptions.FirstOrDefault(x => x.DisplayText == value.ShiftName)
                        ?? SelectedShift;
        SelectedWorkstation = WorkstationOptions.FirstOrDefault(x => x.DisplayText == value.WorkstationName)
                              ?? SelectedWorkstation;
    }

    [RelayCommand] private void PreviousMonth() => MonthAnchor = IndustryScope.AddMonthsSafe(MonthAnchor, -1);
    [RelayCommand] private void NextMonth() => MonthAnchor = IndustryScope.AddMonthsSafe(MonthAnchor, 1);
    [RelayCommand]
    private void CurrentMonth() =>
        MonthAnchor = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
    [RelayCommand] private void Refresh() => Load();
    [RelayCommand] private void SelectDay(OnCallDay? day) { if (day is not null) SelectedDay = day; }
    [RelayCommand] private void NewEntry() => SelectedEntry = null;

    /// <summary>V13: faire Pikett-Rotation – nächste Person vorschlagen und auswählen.</summary>
    [ObservableProperty] private string rotationSuggestion = string.Empty;

    [RelayCommand]
    private void SuggestRotation()
    {
        var forDate = SelectedDay?.Date.Date ?? DateTime.Today;
        using var db = new AppDbContext();
        var employees = db.Employees.AsNoTracking()
            .Where(x => x.IsActive && !x.IsDeleted).ToList();
        var visibleStationIds = IndustryScope.Visible(db.Workstations)
            .Select(x => x.Id).ToHashSet();
        var onCall = db.PlanningAssignments.AsNoTracking().Include(x => x.Shift)
            .Where(x => x.Date.Date <= forDate)
            .AsEnumerable()
            .Where(x => visibleStationIds.Contains(x.WorkstationId)
                        && IndustryScope.IsVisible(x.Shift)
                        && IndustryRules.IsOnCallShift(x.Shift?.Name))
            .ToList();
        var absences = db.Absences.AsNoTracking()
            .Where(x => x.StartDate.Date <= forDate && x.EndDate.Date >= forDate)
            .Select(x => x.EmployeeId).ToHashSet();
        var candidates = employees.Select(e => new OnCallRotation.Candidate(
            e.Id, $"{e.FirstName} {e.LastName}".Trim(),
            onCall.Count(x => x.EmployeeId == e.Id),
            onCall.Where(x => x.EmployeeId == e.Id).Select(x => (DateTime?)x.Date.Date).Max(),
            absences.Contains(e.Id))).ToList();
        var suggestion = OnCallRotation.Suggest(candidates, forDate);
        if (suggestion is null)
        {
            RotationSuggestion = "Keine verfügbare Person für die Rotation (alle abwesend?).";
            return;
        }
        SelectedEmployee = EmployeeOptions.FirstOrDefault(x => x.Id == suggestion.EmployeeId)
                           ?? SelectedEmployee;
        SelectedEntry = null;
        RotationSuggestion = "Vorschlag Rotation: " + OnCallRotation.ReasonText(suggestion, forDate) +
                             " Person ist ausgewählt – mit „Speichern“ übernehmen.";
        StatusMessage = RotationSuggestion;
    }

    [RelayCommand]
    private void Save()
    {
        if (SelectedDay is null) { StatusMessage = "Bitte zuerst einen Tag im Kalender wählen."; return; }
        if (SelectedEmployee is null) { StatusMessage = "Bitte eine Person für das Pikett wählen."; return; }
        if (SelectedShift is null) { StatusMessage = SetupHint; return; }
        if (SelectedWorkstation is null)
        {
            StatusMessage = "Bitte eine Station/einen Arbeitsplatz wählen (ggf. zuerst anlegen).";
            return;
        }

        var date = SelectedDay.Date.Date;
        using var db = new AppDbContext();
        var shift = IndustryScope.Visible(db.Shifts).AsNoTracking().FirstOrDefault(x => x.Id == SelectedShift.Id);
        if (shift is null) { Load(); StatusMessage = "Die gewählte Schicht existiert nicht mehr."; return; }

        var start = date + shift.StartTime;
        var end = date + shift.EndTime +
                  (shift.EndTime <= shift.StartTime ? TimeSpan.FromDays(1) : TimeSpan.Zero);

        if (db.Absences.AsNoTracking().Any(x =>
                x.EmployeeId == SelectedEmployee.Id &&
                x.StartDate.Date <= end.Date && x.EndDate.Date >= date))
        {
            StatusMessage = $"{SelectedEmployee.DisplayText} ist in diesem Zeitraum als abwesend erfasst.";
            return;
        }

        var editingId = SelectedEntry?.AssignmentId;
        var overlaps = db.PlanningAssignments.AsNoTracking()
            .Where(x => x.EmployeeId == SelectedEmployee.Id &&
                        (!editingId.HasValue || x.Id != editingId.Value) &&
                        x.Date.Date >= date.AddDays(-1) && x.Date.Date <= date.AddDays(1))
            .ToList()
            .Any(x =>
            {
                var otherStart = x.Date.Date + x.StartTime;
                var otherEnd = x.Date.Date + x.EndTime +
                               (x.EndTime <= x.StartTime ? TimeSpan.FromDays(1) : TimeSpan.Zero);
                return start < otherEnd && otherStart < end;
            });
        if (overlaps)
        {
            StatusMessage = $"Doppelbelegung: {SelectedEmployee.DisplayText} ist in diesem Zeitraum bereits eingeplant.";
            return;
        }

        PlanningAssignment entity;
        if (editingId.HasValue &&
            db.PlanningAssignments.FirstOrDefault(x => x.Id == editingId.Value) is { } existing)
        {
            entity = existing;
        }
        else
        {
            entity = new PlanningAssignment();
            db.PlanningAssignments.Add(entity);
        }
        entity.EmployeeId = SelectedEmployee.Id;
        entity.WorkstationId = SelectedWorkstation.Id;
        entity.ShiftId = shift.Id;
        entity.Date = date;
        entity.StartTime = shift.StartTime;
        entity.EndTime = shift.EndTime;
        entity.BreakMinutes = shift.BreakMinutes;
        entity.Comment = "Pikett (Pikett-Kalender)";
        db.SaveChanges();

        StatusMessage = $"Pikett gespeichert: {SelectedEmployee.DisplayText} · {shift.Name} · {date:dd.MM.yyyy}.";
        Load(date);
    }

    [RelayCommand]
    private void Delete()
    {
        if (SelectedEntry is null) { StatusMessage = "Bitte zuerst einen Pikett-Eintrag auswählen."; return; }
        using var db = new AppDbContext();
        var entity = db.PlanningAssignments.FirstOrDefault(x => x.Id == SelectedEntry.AssignmentId);
        if (entity is null) { Load(); return; }
        var label = $"{SelectedEntry.EmployeeName} · {SelectedEntry.ShiftName} · {SelectedEntry.Date:dd.MM.yyyy}";
        RecycleBinService.ArchiveDeletion(db, entity, entity.Id.ToString(), label);
        db.PlanningAssignments.Remove(entity);
        db.SaveChanges();
        StatusMessage = "Pikett-Eintrag entfernt und im Papierkorb archiviert.";
        Load(SelectedEntry.Date);
    }

    private void Load(DateTime? keepSelectedDate = null)
    {
        var selectedDate = keepSelectedDate?.Date ?? SelectedDay?.Date.Date ?? DateTime.Today;
        using var db = new AppDbContext();

        var employees = db.Employees.AsNoTracking()
            .Where(x => x.IsActive && !x.IsDeleted)
            .OrderBy(x => x.LastName).ThenBy(x => x.FirstName)
            .ToList();
        var shifts = IndustryScope.Visible(db.Shifts).AsNoTracking().OrderBy(x => x.Name).ToList();
        var workstations = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Where(x => x.IsActive).ToList();
        var sortedWorkstations = WorkstationHierarchy.SortTree(workstations);
        WorkstationHierarchy.Annotate(sortedWorkstations);
        var roots = sortedWorkstations.Where(x => x.ParentWorkstationId is null).ToList();

        ReplaceOptions(EmployeeOptions,
            employees.Select(x => new OnCallLookupOption(x.Id, $"{x.FirstName} {x.LastName}".Trim())));
        ReplaceOptions(OnCallShiftOptions,
            shifts.Where(x => IndustryRules.IsOnCallShift(x.Name))
                .Select(x => new OnCallLookupOption(x.Id, x.Name)));
        ReplaceOptions(WorkstationOptions,
            sortedWorkstations.Select(x => new OnCallLookupOption(x.Id,
                string.IsNullOrWhiteSpace(x.HierarchyPath) ? x.Name : x.HierarchyPath)));

        var filterId = SelectedStationFilter?.Id;
        ReplaceOptions(StationFilterOptions,
            new[] { new OnCallLookupOption(0, "Alle Stationen") }
                .Concat(roots.Select(x => new OnCallLookupOption(x.Id, x.Name))));
        SelectedStationFilter = StationFilterOptions.FirstOrDefault(x => x.Id == (filterId ?? 0))
                                ?? StationFilterOptions.FirstOrDefault();

        SelectedEmployee ??= EmployeeOptions.FirstOrDefault();
        SelectedShift ??= OnCallShiftOptions.FirstOrDefault();
        SelectedWorkstation ??= WorkstationOptions.FirstOrDefault();
        OnPropertyChanged(nameof(HasOnCallShifts));
        OnPropertyChanged(nameof(SetupHint));

        // Station-Filter wirkt inkl. Unterebenen (Zimmer/Betten der Station).
        HashSet<int>? allowedWorkstations = null;
        if (SelectedStationFilter is { Id: > 0 } filter)
        {
            allowedWorkstations = WorkstationHierarchy.GetDescendantIds(workstations, filter.Id);
            allowedWorkstations.Add(filter.Id);
        }

        var gridStart = OnCallCalendar.GridStart(MonthAnchor.Year, MonthAnchor.Month);
        var rangeStart = gridStart.AddDays(-2);
        var rangeEnd = gridStart.AddDays(44);
        var assignments = db.PlanningAssignments.AsNoTracking()
            .Include(x => x.Employee).Include(x => x.Shift).Include(x => x.Workstation)
            .Where(x => x.Date.Date >= rangeStart.Date && x.Date.Date <= rangeEnd.Date)
            .ToList()
            .Where(x => workstations.Any(w => w.Id == x.WorkstationId)
                        && IndustryScope.IsVisible(x.Shift)
                        && (allowedWorkstations is null || allowedWorkstations.Contains(x.WorkstationId)))
            .ToList();

        var entries = assignments
            .Where(x => IndustryRules.IsOnCallShift(x.Shift?.Name))
            .Select(x => new OnCallEntry(
                x.Id, x.EmployeeId,
                $"{x.Employee.FirstName} {x.Employee.LastName}".Trim(),
                x.Date.Date, x.Shift!.Name, x.StartTime, x.EndTime, x.Workstation.Name))
            .ToList();
        var ruleAssignments = assignments.Select(x => new IndustryRuleAssignment(
            x.EmployeeId, $"{x.Employee.FirstName} {x.Employee.LastName}".Trim(),
            x.Date.Date, x.StartTime, x.EndTime, x.Shift?.Name,
            x.WorkstationId, x.Workstation.Type)).ToList();

        var days = OnCallCalendar.BuildMonth(
            MonthAnchor.Year, MonthAnchor.Month, DateTime.Today, entries,
            OnCallCalendar.CoverageByDate(ruleAssignments));
        Days.Clear();
        foreach (var day in days) Days.Add(day);

        var gaps = OnCallCalendar.GapDates(days);
        MonthSummary = gaps.Count == 0
            ? $"Pikett im {MonthTitle} vollständig besetzt ✓"
            : $"{gaps.Count} Tag(e) ohne Pikett im {MonthTitle}: " +
              string.Join(", ", gaps.Take(8).Select(x => x.ToString("dd.MM."))) +
              (gaps.Count > 8 ? " …" : string.Empty);

        Fairness.Clear();
        foreach (var count in OnCallCalendar.CountPerPerson(entries, MonthAnchor.Year,
                     MonthAnchor.Month,
                     employees.Select(x => (x.Id, $"{x.FirstName} {x.LastName}".Trim())).ToList()))
            Fairness.Add(count);

        Warnings.Clear();
        var today = DateTime.Today;
        if (!entries.Any(x => x.Date.Date == today || x.Date.Date == today.AddDays(1)))
            Warnings.Add("Kein Pikett geplant: Für heute und die kommende Nacht ist kein " +
                         "Pikett-/Bereitschaftsdienst eingeplant.");
        foreach (var warning in OnCallCalendar.RestWarningsAfterOnCall(entries, ruleAssignments))
            Warnings.Add(warning);
        var settings = AppSettingsService.Load();
        foreach (var day in days.Where(x => x.IsInMonth))
        {
            var holiday = HolidayCalendar.On(settings.HolidayRegion, settings.CustomHolidays, day.Date);
            if (holiday is not null)
                Warnings.Add($"🎉 {day.Date:dd.MM.} {holiday.Name}" +
                             (day.HasGap ? " – Feiertag ohne Pikett!" : " (Feiertag)."));
        }
        if (Warnings.Count == 0)
            Warnings.Add("Keine Pikett-Warnungen ✓");

        SelectedDay = Days.FirstOrDefault(x => x.Date.Date == selectedDate)
                      ?? Days.FirstOrDefault(x => x.IsToday)
                      ?? Days.FirstOrDefault(x => x.IsInMonth);
    }

    private static void ReplaceOptions(
        ObservableCollection<OnCallLookupOption> target, IEnumerable<OnCallLookupOption> options)
    {
        target.Clear();
        foreach (var option in options) target.Add(option);
    }
}
