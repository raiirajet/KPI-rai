using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

public partial class DayPlanningViewModel : ObservableObject
{
    /// <summary>Auftragsabdeckung/Auto-Besetzen Auftrag nur Produktion (V16).</summary>
    public bool ShowProductionModules =>
        IndustryProfiles.Current.Id == IndustryProfiles.ProductionId;
    public string PlanningTitle => NavigationStructure.DayPlanningLabel(IndustryProfiles.Current.Id);
    public string StaffingHint => IndustryProfiles.Current.Id switch
    {
        IndustryProfiles.HospitalId => "Mitarbeiter auf Station/Zimmer ziehen oder unten Einsatz erfassen.",
        IndustryProfiles.OfficeId => "Mitarbeiter auf Team/Arbeitsplatz ziehen oder unten Einsatz erfassen.",
        _ => "Mitarbeiter auf Linie/Maschine ziehen oder unten Einsatz erfassen."
    };

    public ObservableCollection<EmployeeOption> Employees { get; } = new();
    public ObservableCollection<WorkstationOption> Workstations { get; } = new();
    public ObservableCollection<ShiftOption> Shifts { get; } = new();
    public ObservableCollection<DayAssignmentRow> Assignments { get; } = new();
    public ObservableCollection<StaffingRow> Staffing { get; } = new();

    /// <summary>Anzeige-Liste nach „Nur Probleme“- und Bereichsfilter; Staffing bleibt vollständig für Hinweise.</summary>
    public ObservableCollection<StaffingRow> VisibleStaffing { get; } = new();

    /// <summary>Anzeige-Liste der Einsätze nach Bereichsfilter; Assignments bleibt vollständig.</summary>
    public ObservableCollection<DayAssignmentRow> VisibleAssignments { get; } = new();

    /// <summary>
    /// Bereichsfilter (V6): oberste Ebene (Station/Linie/Team) für
    /// Besetzungsliste und Einsätze. Erster Eintrag „Alle Bereiche“.
    /// </summary>
    public ObservableCollection<WorkstationRootOption> RootOptions { get; } = new();
    [ObservableProperty] private WorkstationRootOption? selectedRootOption;

    public string AlertSummaryText => Alerts.Count == 0
        ? "Keine Hinweise für diesen Tag."
        : $"⚠ {Alerts.Count} Hinweis(e) – Details im Reiter „Hinweise“.";

    /// <summary>„Nur Probleme“ in der Besetzungsliste; in der Planung standardmässig aus.</summary>
    [ObservableProperty] private bool onlyProblems;
    private bool onlyProblemsInitialized;

    public bool ShowStaffingNoProblems =>
        OnlyProblems && Staffing.Count > 0 && VisibleStaffing.Count == 0;
    public ObservableCollection<PlanningAlert> Alerts { get; } = new();

    [ObservableProperty] private DateTime selectedDate = DateTime.Today;
    [ObservableProperty] private DayAssignmentRow? selectedAssignment;
    [ObservableProperty] private EmployeeOption? selectedEmployee;
    [ObservableProperty] private WorkstationOption? selectedWorkstation;
    [ObservableProperty] private ShiftOption? selectedShift;
    [ObservableProperty] private string comment = string.Empty;
    [ObservableProperty] private string statusMessage = string.Empty;
    private bool initialized;

    public DayPlanningViewModel()
    {
        OnlyProblems = AppSettingsService.LoadCurrentUserPreferences().DayPlanningOnlyProblems;
        onlyProblemsInitialized = true;
        LoadReferenceData();
        initialized = true;
        LoadDay();
    }

    partial void OnOnlyProblemsChanged(bool value)
    {
        ApplyProblemFilter();
        if (onlyProblemsInitialized)
            AppSettingsService.UpdateCurrentUserPreferences(
                preferences => preferences.DayPlanningOnlyProblems = value);
    }

    partial void OnSelectedRootOptionChanged(WorkstationRootOption? value) =>
        ApplyProblemFilter();

    private void ApplyProblemFilter()
    {
        var rootId = SelectedRootOption?.Id;
        VisibleStaffing.Clear();
        foreach (var row in DashboardOverview.FilterByRootWorkstation(
                     DashboardOverview.FilterProblems(
                         Staffing, x => x.StatusText, OnlyProblems),
                     x => x.RootWorkstationId, rootId))
            VisibleStaffing.Add(row);
        VisibleAssignments.Clear();
        foreach (var row in DashboardOverview.FilterByRootWorkstation(
                     Assignments, x => x.RootWorkstationId, rootId))
            VisibleAssignments.Add(row);
        OnPropertyChanged(nameof(ShowStaffingNoProblems));
    }

    /// <summary>
    /// Bereichs-Optionen aus allen Arbeitsplätzen (auch inaktive Wurzeln,
    /// damit gefilterte Einsätze auffindbar bleiben); Auswahl bleibt erhalten.
    /// </summary>
    private void RefreshRootOptions(IReadOnlyCollection<Workstation> allWorkstations)
    {
        var selectedId = SelectedRootOption?.Id;
        var roots = WorkstationHierarchy.BuildRootLookup(allWorkstations).Values
            .GroupBy(x => x.RootWorkstationId)
            .Select(x => x.First())
            .OrderBy(x => x.RootName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        RootOptions.Clear();
        RootOptions.Add(new WorkstationRootOption(null, "Alle Bereiche"));
        foreach (var root in roots)
            RootOptions.Add(new WorkstationRootOption(root.RootWorkstationId, root.RootName));
        // Direkt setzen ohne Filter-Lauf; LoadDay ruft ApplyProblemFilter danach.
        selectedRootOption = RootOptions.FirstOrDefault(x => x.Id == selectedId)
                             ?? RootOptions[0];
        OnPropertyChanged(nameof(SelectedRootOption));
    }

    public string SelectedDateText => SelectedDate.ToString("dddd, dd.MM.yyyy");

    /// <summary>Profil-Begriff für Arbeitsplätze, z. B. „Stationen &amp; Zimmer“.</summary>
    public string WorkplacesLabel => IndustryProfiles.Current.WorkplacesLabel;

    partial void OnSelectedDateChanged(DateTime value)
    {
        OnPropertyChanged(nameof(SelectedDateText));
        if (!initialized)
            return;

        RefreshAllowedShifts(SelectedShift?.Id);
        LoadDay();
    }

    partial void OnSelectedAssignmentChanged(DayAssignmentRow? value)
    {
        if (value is null)
            return;

        SelectedEmployee = Employees.FirstOrDefault(x => x.Id == value.EmployeeId);
        SelectedWorkstation = Workstations.FirstOrDefault(x => x.Id == value.WorkstationId);
        SelectedShift = Shifts.FirstOrDefault(x => x.Id == value.ShiftId);
        Comment = value.Comment ?? string.Empty;
        StatusMessage = string.Empty;
    }

    [RelayCommand] private void PreviousDay() => SelectedDate = IndustryScope.AddDaysSafe(SelectedDate, -1);
    [RelayCommand] private void Today() => SelectedDate = DateTime.Today;
    [RelayCommand] private void NextDay() => SelectedDate = IndustryScope.AddDaysSafe(SelectedDate, 1);

    [RelayCommand]
    private void Refresh()
    {
        LoadReferenceData();
        LoadDay(SelectedAssignment?.Id);
        StatusMessage = "Planung aktualisiert.";
    }

    [RelayCommand]
    private void NewAssignment()
    {
        SelectedAssignment = null;
        ResetEditor();
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void Save()
    {
        if (SelectedEmployee is null)
        {
            StatusMessage = "Bitte einen Mitarbeiter auswählen.";
            return;
        }
        if (SelectedWorkstation is null)
        {
            StatusMessage = "Bitte einen Arbeitsplatz auswählen.";
            return;
        }
        if (SelectedShift is null)
        {
            StatusMessage = "Bitte eine für diesen Arbeitsplatz und Tag freigegebene Schicht auswählen.";
            return;
        }

        var ps = SelectedDate.Date + SelectedShift.StartTime;
        var pe = SelectedDate.Date + SelectedShift.EndTime;
        if (pe <= ps)
            pe = pe.AddDays(1);

        using var db = new AppDbContext();
        var employeeId = SelectedEmployee.Id;
        var editingId = SelectedAssignment?.Id;

        if (db.Absences.AsNoTracking().Any(x =>
                x.EmployeeId == employeeId &&
                x.StartDate.Date <= pe.Date &&
                x.EndDate.Date >= ps.Date))
        {
            StatusMessage = $"{SelectedEmployee.DisplayName} ist im gewählten Zeitraum als abwesend erfasst.";
            return;
        }

        var candidates = db.PlanningAssignments.AsNoTracking()
            .Where(x =>
                x.EmployeeId == employeeId &&
                (!editingId.HasValue || x.Id != editingId.Value) &&
                x.Date.Date >= SelectedDate.AddDays(-1).Date &&
                x.Date.Date <= SelectedDate.AddDays(1).Date)
            .ToList();

        if (candidates.Any(x =>
            {
                var interval = GetInterval(x.Date, x.StartTime, x.EndTime);
                return ps < interval.End && interval.Start < pe;
            }))
        {
            StatusMessage = $"Doppelbelegung: {SelectedEmployee.DisplayName} ist in diesem Zeitraum bereits eingeplant.";
            return;
        }

        PlanningAssignment entity;
        if (SelectedAssignment is null)
        {
            entity = new PlanningAssignment();
            db.PlanningAssignments.Add(entity);
        }
        else
        {
            var existing = db.PlanningAssignments.FirstOrDefault(x => x.Id == SelectedAssignment.Id);
            if (existing is null)
            {
                StatusMessage = "Der Einsatz wurde nicht mehr gefunden. Liste wurde aktualisiert.";
                LoadDay();
                return;
            }
            entity = existing;
        }

        entity.EmployeeId = SelectedEmployee.Id;
        entity.WorkstationId = SelectedWorkstation.Id;
        entity.ShiftId = SelectedShift.Id;
        entity.Date = SelectedDate.Date;
        entity.StartTime = SelectedShift.StartTime;
        entity.EndTime = SelectedShift.EndTime;
        entity.BreakMinutes = SelectedShift.BreakMinutes;
        entity.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim();
        db.SaveChanges();

        LoadDay(entity.Id);
        StatusMessage = "Zuweisung gespeichert.";
    }

    [RelayCommand]
    private void Delete()
    {
        if (SelectedAssignment is null)
        {
            StatusMessage = "Bitte zuerst eine Zuweisung auswählen.";
            return;
        }

        using var db = new AppDbContext();
        var entity = db.PlanningAssignments.FirstOrDefault(x => x.Id == SelectedAssignment.Id);
        if (entity is null)
        {
            LoadDay();
            return;
        }

        var label = $"{SelectedAssignment.EmployeeName} · {SelectedAssignment.WorkstationName} · {SelectedDate:dd.MM.yyyy}";
        RecycleBinService.ArchiveDeletion(db, entity, entity.Id.ToString(), label);
        db.PlanningAssignments.Remove(entity);
        db.SaveChanges();
        LoadDay();
        StatusMessage = "Zuweisung entfernt und im Papierkorb archiviert.";
    }

    private void LoadReferenceData()
    {
        using var db = new AppDbContext();
        var employeeId = SelectedEmployee?.Id;
        var workstationId = SelectedWorkstation?.Id;
        var shiftId = SelectedShift?.Id;

        Employees.Clear();
        foreach (var employee in db.Employees.AsNoTracking()
                     .Where(x => x.IsActive)
                     .OrderBy(x => x.LastName)
                     .ThenBy(x => x.FirstName))
        {
            Employees.Add(new EmployeeOption
            {
                Id = employee.Id,
                DisplayName = $"{employee.LastName}, {employee.FirstName}",
                ShortName = employee.LastName,
                Initials = EmployeeInitialsService.Build3(employee.FirstName, employee.LastName),
                Role = employee.Role
            });
        }

        Workstations.Clear();
        // Baum-Reihenfolge (Kinder unter Eltern); Auswahl zeigt den Pfad,
        // damit gleichnamige Zimmer/Betten/Maschinen unterscheidbar sind.
        // Stations-Vorgabe „Im Dienstplan sichtbar“ (V10) respektieren.
        var activeWorkstations = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Where(x => x.IsActive && x.ShowInPlanning)
            .ToList();
        foreach (var workstation in WorkstationHierarchy.SortTree(activeWorkstations))
        {
            Workstations.Add(new WorkstationOption
            {
                Id = workstation.Id,
                Name = workstation.HierarchyPath
            });
        }

        SelectedEmployee = Employees.FirstOrDefault(x => x.Id == employeeId) ?? Employees.FirstOrDefault();
        SelectedWorkstation = Workstations.FirstOrDefault(x => x.Id == workstationId) ?? Workstations.FirstOrDefault();
        RefreshAllowedShifts(shiftId);
    }

    private void RefreshAllowedShifts(int? preferredShiftId = null)
    {
        var desiredShiftId = preferredShiftId ?? SelectedShift?.Id;
        Shifts.Clear();

        if (SelectedWorkstation is null)
        {
            SelectedShift = null;
            return;
        }

        using var db = new AppDbContext();
        var allowed = ProductionScheduleService.LoadAllowedShiftsForDate(db, SelectedWorkstation.Id, SelectedDate);
        foreach (var shift in allowed)
        {
            Shifts.Add(new ShiftOption
            {
                Id = shift.Id,
                Name = shift.Name,
                StartTime = shift.StartTime,
                EndTime = shift.EndTime,
                BreakMinutes = shift.BreakMinutes
            });
        }

        SelectedShift = Shifts.FirstOrDefault(x => x.Id == desiredShiftId) ?? Shifts.FirstOrDefault();
    }

    private void LoadDay(int? selectId = null)
    {
        using var db = new AppDbContext();
        // Pfade über alle Arbeitsplätze (auch inaktive Eltern), Baum-Position
        // für die Sortierung der Zuweisungen.
        var allWorkstations = IndustryScope.Visible(db.Workstations).AsNoTracking().ToList();
        var pathLookup = WorkstationHierarchy.BuildPathLookup(allWorkstations);
        var rootLookup = WorkstationHierarchy.BuildRootLookup(allWorkstations);
        RefreshRootOptions(allWorkstations);
        var treeOrder = WorkstationHierarchy.SortTree(allWorkstations)
            .Select((workstation, index) => (workstation.Id, index))
            .ToDictionary(x => x.Id, x => x.index);
        var list = db.PlanningAssignments.AsNoTracking()
            .Include(x => x.Employee)
            .Include(x => x.Workstation)
            .Include(x => x.Shift)
            .Where(x => x.Date.Date == SelectedDate.Date)
            .AsEnumerable()
            .Where(x => treeOrder.ContainsKey(x.WorkstationId))
            .OrderBy(x => treeOrder.TryGetValue(x.WorkstationId, out var index) ? index : int.MaxValue)
            .ThenBy(x => x.StartTime)
            .ThenBy(x => x.Employee.LastName)
            .ToList();

        Assignments.Clear();
        foreach (var assignment in list)
        {
            Assignments.Add(new DayAssignmentRow
            {
                Id = assignment.Id,
                EmployeeId = assignment.EmployeeId,
                WorkstationId = assignment.WorkstationId,
                ShiftId = assignment.ShiftId,
                EmployeeName = $"{assignment.Employee.LastName}, {assignment.Employee.FirstName}",
                Role = assignment.Employee.Role,
                WorkstationName = WorkstationHierarchy.PathOrName(
                    pathLookup, assignment.WorkstationId, assignment.Workstation.Name),
                RootWorkstationId = rootLookup.TryGetValue(assignment.WorkstationId, out var assignmentRoot)
                    ? assignmentRoot.RootWorkstationId
                    : assignment.WorkstationId,
                ShiftName = assignment.Shift?.Name ?? "Individuell",
                TimeText = $"{assignment.StartTime:hh\\:mm}–{assignment.EndTime:hh\\:mm}",
                Comment = assignment.Comment
            });
        }

        BuildStaffing(list, db, pathLookup, rootLookup);
        ApplyProblemFilter();
        BuildAlerts(list, db, pathLookup);
        OnPropertyChanged(nameof(AlertSummaryText));
        SelectedAssignment = selectId.HasValue ? Assignments.FirstOrDefault(x => x.Id == selectId) : null;
        if (SelectedAssignment is null)
            ResetEditor();
        RefreshEmployeeSuggestions();
        RefreshSkillAlerts();
    }

    private void BuildStaffing(
        List<PlanningAssignment> list, AppDbContext db,
        IReadOnlyDictionary<int, string> pathLookup,
        IReadOnlyDictionary<int, WorkstationRootRef> rootLookup)
    {
        Staffing.Clear();
        var activeWorkstations = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Where(x => x.IsActive)
            .ToList();
        var workstations = WorkstationHierarchy.SortTree(activeWorkstations);

        foreach (var workstation in workstations)
        {
            var allowed = ProductionScheduleService.LoadAllowedShiftsForDate(db, workstation.Id, SelectedDate);
            foreach (var shift in allowed)
            {
                var planned = list
                    .Where(x => x.WorkstationId == workstation.Id && x.ShiftId == shift.Id)
                    .Select(x => x.EmployeeId)
                    .Distinct()
                    .Count();

                Staffing.Add(new StaffingRow
                {
                    WorkstationId = workstation.Id,
                    WorkstationName = workstation.IndentedName,
                    WorkstationPath = WorkstationHierarchy.PathOrName(
                        pathLookup, workstation.Id, workstation.Name),
                    RootWorkstationId = rootLookup.TryGetValue(workstation.Id, out var staffingRoot)
                        ? staffingRoot.RootWorkstationId
                        : workstation.Id,
                    ShiftName = shift.Name,
                    TimeText = $"{shift.StartTime:hh\\:mm}–{shift.EndTime:hh\\:mm}",
                    PlannedStaff = planned,
                    MinimumStaff = workstation.MinimumStaff,
                    OptimalStaff = workstation.OptimalStaff,
                    MaximumStaff = workstation.MaximumStaff,
                    StatusText = planned < workstation.MinimumStaff
                        ? "Unterbesetzt"
                        : planned < workstation.OptimalStaff
                            ? "Knapp besetzt"
                            : planned > workstation.MaximumStaff ? "Überbesetzt" : "OK"
                });
            }

            foreach (var group in list
                         .Where(x =>
                             x.WorkstationId == workstation.Id &&
                             (!x.ShiftId.HasValue || !allowed.Any(s => s.Id == x.ShiftId.Value)))
                         .GroupBy(x => new { x.ShiftId, x.StartTime, x.EndTime }))
            {
                var planned = group.Select(x => x.EmployeeId).Distinct().Count();
                Staffing.Add(new StaffingRow
                {
                    WorkstationId = workstation.Id,
                    WorkstationName = workstation.IndentedName,
                    WorkstationPath = WorkstationHierarchy.PathOrName(
                        pathLookup, workstation.Id, workstation.Name),
                    RootWorkstationId = rootLookup.TryGetValue(workstation.Id, out var staffingRoot)
                        ? staffingRoot.RootWorkstationId
                        : workstation.Id,
                    ShiftName = group.First().Shift?.Name ?? "Individuell / nicht freigegeben",
                    TimeText = $"{group.Key.StartTime:hh\\:mm}–{group.Key.EndTime:hh\\:mm}",
                    PlannedStaff = planned,
                    MinimumStaff = workstation.MinimumStaff,
                    OptimalStaff = workstation.OptimalStaff,
                    MaximumStaff = workstation.MaximumStaff,
                    StatusText = "Nicht freigegeben"
                });
            }
        }
    }

    private void BuildAlerts(
        List<PlanningAssignment> list, AppDbContext db,
        IReadOnlyDictionary<int, string> pathLookup)
    {
        Alerts.Clear();
        foreach (var row in Staffing)
        {
            if (row.PlannedStaff < row.MinimumStaff)
                Alerts.Add(new PlanningAlert
                {
                    Severity = "Rot",
                    Message = $"{row.WorkstationPath} / {row.ShiftName} ist unterbesetzt: {row.PlannedStaff}/{row.MinimumStaff} Mindestbesetzung."
                });
            else if (row.PlannedStaff > row.MaximumStaff)
                Alerts.Add(new PlanningAlert
                {
                    Severity = "Gelb",
                    Message = $"{row.WorkstationPath} / {row.ShiftName} ist überbesetzt: {row.PlannedStaff}/{row.MaximumStaff}."
                });
        }

        if (list.Count == 0)
            Alerts.Add(new PlanningAlert { Severity = "Hinweis", Message = "Für diesen Tag sind noch keine Mitarbeiter eingeplant." });

        var employeeIds = list.Select(x => x.EmployeeId).Distinct().ToList();
        var absences = db.Absences.AsNoTracking()
            .Where(x =>
                employeeIds.Contains(x.EmployeeId) &&
                x.StartDate.Date <= SelectedDate.AddDays(1) &&
                x.EndDate.Date >= SelectedDate)
            .ToList();

        foreach (var assignment in list)
        {
            var interval = GetInterval(assignment.Date, assignment.StartTime, assignment.EndTime);
            if (absences.Any(x =>
                    x.EmployeeId == assignment.EmployeeId &&
                    x.StartDate.Date <= interval.End.Date &&
                    x.EndDate.Date >= interval.Start.Date))
            {
                Alerts.Add(new PlanningAlert
                {
                    Severity = "Rot",
                    Message = $"{assignment.Employee.LastName}, {assignment.Employee.FirstName} ist eingeplant, aber abwesend."
                });
            }

            if (!assignment.ShiftId.HasValue ||
                !ProductionScheduleService.IsShiftAllowedOnDate(
                    db,
                    assignment.WorkstationId,
                    assignment.ShiftId.Value,
                    assignment.Date))
            {
                Alerts.Add(new PlanningAlert
                {
                    Severity = "Rot",
                    Message = $"{WorkstationHierarchy.PathOrName(pathLookup, assignment.WorkstationId, assignment.Workstation.Name)} / {assignment.Shift?.Name ?? "Individuell"} ist an diesem Tag nicht freigegeben."
                });
            }
        }
    }

    private void ResetEditor()
    {
        SelectedEmployee ??= Employees.FirstOrDefault();
        SelectedWorkstation ??= Workstations.FirstOrDefault();
        if (SelectedShift is null || Shifts.All(x => x.Id != SelectedShift.Id))
            SelectedShift = Shifts.FirstOrDefault();
        Comment = string.Empty;
    }

    private static (DateTime Start, DateTime End) GetInterval(DateTime date, TimeSpan start, TimeSpan end)
    {
        var intervalStart = date.Date + start;
        var intervalEnd = date.Date + end;
        if (intervalEnd <= intervalStart)
            intervalEnd = intervalEnd.AddDays(1);
        return (intervalStart, intervalEnd);
    }
}

public class EmployeeOption
{
    public int Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
}

public class WorkstationOption
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public class ShiftOption
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public TimeSpan StartTime { get; set; }
    public TimeSpan EndTime { get; set; }
    public int BreakMinutes { get; set; }
    public string DisplayName => $"{Name} ({StartTime:hh\\:mm}–{EndTime:hh\\:mm})";
}

/// <summary>Option des Bereichsfilters (V6); Id null = „Alle Bereiche“.</summary>
public sealed record WorkstationRootOption(int? Id, string Name);

public class DayAssignmentRow
{
    public int Id { get; set; }

    /// <summary>Oberste Ebene (Station/Linie/Team) für den Bereichsfilter (V6).</summary>
    public int? RootWorkstationId { get; set; }
    public int EmployeeId { get; set; }
    public int WorkstationId { get; set; }
    public int? ShiftId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string WorkstationName { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public string TimeText { get; set; } = string.Empty;
    public string? Comment { get; set; }
}

public class StaffingRow
{
    public int WorkstationId { get; set; }

    /// <summary>Eingerückter Name für die Baum-Anzeige in der Liste.</summary>
    public string WorkstationName { get; set; } = string.Empty;

    /// <summary>Voller Hierarchie-Pfad für Hinweise/Meldungen.</summary>
    public string WorkstationPath { get; set; } = string.Empty;

    /// <summary>Oberste Ebene (Station/Linie/Team) für den Bereichsfilter (V6).</summary>
    public int? RootWorkstationId { get; set; }
    public string ShiftName { get; set; } = string.Empty;
    public string TimeText { get; set; } = string.Empty;
    public int PlannedStaff { get; set; }
    public int MinimumStaff { get; set; }
    public int OptimalStaff { get; set; }
    public int MaximumStaff { get; set; }
    public string StatusText { get; set; } = string.Empty;
}

public class PlanningAlert
{
    public string Severity { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}
