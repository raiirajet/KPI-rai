using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

/// <summary>
/// V12: Wochenplan als ziehbare Matrix. Zeilen sind Mitarbeitende oder
/// Stationen (umschaltbar), Spalten Mo–So. Einsätze lassen sich ziehen
/// (Strg = kopieren), aus der Palette offener Schichten erstellen und auf
/// die Entfernen-Zone ziehen. Harte Konflikte blockieren, Warnungen
/// (Ruhezeit/Pikett) werden nur angezeigt.
/// </summary>
public partial class WeekPlanningViewModel
{
    public ObservableCollection<WeekMatrixRow> MatrixRows { get; } = new();
    public ObservableCollection<WeekPaletteItem> PaletteItems { get; } = new();
    public ObservableCollection<WeekDaySummary> DaySummaries { get; } = new();
    public ObservableCollection<Shift> PickerShifts { get; } = new();
    public ObservableCollection<Workstation> PickerWorkstations { get; } = new();
    public ObservableCollection<Employee> PickerEmployees { get; } = new();

    [ObservableProperty] private string matrixMode = "Mitarbeitende";
    [ObservableProperty] private string searchText = string.Empty;
    [ObservableProperty] private Shift? selectedPickerShift;
    [ObservableProperty] private Workstation? selectedPickerWorkstation;
    [ObservableProperty] private Employee? selectedPickerEmployee;
    [ObservableProperty] private bool canUndo;

    public bool IsEmployeeMode => MatrixMode == "Mitarbeitende";
    public string MatrixTitle => IsEmployeeMode ? "Wochenplan · Mitarbeitende" : $"Wochenplan · {WorkplacesLabel}";
    public string ConflictSummary
    {
        get
        {
            var limits = LimitWarnings();
            var baseText = Alerts.Count == 0
                ? "Keine Konflikte in dieser Woche ✓"
                : $"{Alerts.Count} Konflikt(e) / Hinweis(e) in dieser Woche";
            return limits.Count == 0 ? baseText
                : baseText + " · ⚠ " + string.Join(" ", limits.Take(2)) +
                  (limits.Count > 2 ? $" (+{limits.Count - 2} weitere)" : "");
        }
    }

    /// <summary>V13: Arbeitsgrenzen (Tage am Stück / Wochenstunden) als Warnung.</summary>
    private List<string> LimitWarnings()
    {
        var settings = AppSettingsService.Load();
        var limits = new WorkLimitSettings(settings.MaxConsecutiveDays, settings.MaxWeeklyHours);
        if (limits.MaxConsecutiveDays <= 0 && limits.MaxWeeklyHours <= 0) return new List<string>();
        var warnings = new List<string>();
        foreach (var employee in _weekEmployees)
        {
            var days = _weekAssignments.Where(x => x.EmployeeId == employee.Id)
                .Select(x =>
                {
                    var start = x.Date.Date + x.StartTime;
                    var end = x.Date.Date + x.EndTime;
                    if (end <= start) end = end.AddDays(1);
                    return (x.Date, Math.Max(0, (end - start).TotalHours - x.BreakMinutes / 60d));
                });
            warnings.AddRange(WorkLimits.Check($"{employee.LastName}, {employee.FirstName}", days, limits));
        }
        return warnings;
    }
    public bool CanEditPlan => SessionService.IsPlannerOrAdmin;

    partial void OnMatrixModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsEmployeeMode));
        OnPropertyChanged(nameof(MatrixTitle));
        RebuildMatrixFromCache();
    }

    partial void OnSearchTextChanged(string value) => RebuildMatrixFromCache();

    [RelayCommand] private void ShowEmployees() => MatrixMode = "Mitarbeitende";
    [RelayCommand] private void ShowStations() => MatrixMode = "Stationen";

    // Zwischenspeicher der geladenen Woche für Matrix/Palette/Validierung.
    private List<PlanningAssignment> _weekAssignments = new();
    private List<Absence> _weekAbsences = new();
    private List<Employee> _weekEmployees = new();
    private List<Workstation> _weekWorkstations = new();
    private List<Shift> _weekShifts = new();
    private IReadOnlyDictionary<int, string> _pathLookup = new Dictionary<int, string>();
    private IReadOnlyDictionary<int, WorkstationRootRef> _rootLookup = new Dictionary<int, WorkstationRootRef>();
    private int? _lastShiftId;
    private int? _lastWorkstationId;
    private readonly Stack<WeekUndoEntry> _undo = new();

    private sealed record WeekUndoEntry(string Label, PlanningAssignment? Before, int? CreatedId, List<int>? CreatedIds = null);

    internal void CacheWeekData(
        List<PlanningAssignment> assignments, List<Absence> absences,
        List<Employee> employees, List<Workstation> workstations,
        IReadOnlyDictionary<int, string> pathLookup,
        IReadOnlyDictionary<int, WorkstationRootRef> rootLookup)
    {
        _weekAssignments = assignments;
        _weekAbsences = absences;
        _weekEmployees = employees;
        _weekWorkstations = workstations;
        _pathLookup = pathLookup;
        _rootLookup = rootLookup;
        using var db = new AppDbContext();
        _weekShifts = IndustryScope.Visible(db.Shifts).AsNoTracking().AsEnumerable()
            .OrderBy(x => x.StartTime).ThenBy(x => x.Name).ToList();
        PickerShifts.Clear();
        foreach (var shift in _weekShifts) PickerShifts.Add(shift);
        PickerWorkstations.Clear();
        foreach (var ws in WorkstationHierarchy.SortTree(
                     workstations.Where(x => x.IsActive && x.ShowInPlanning).ToList()))
            PickerWorkstations.Add(ws);
        SelectedPickerShift = PickerShifts.FirstOrDefault(x => x.Id == _lastShiftId) ?? PickerShifts.FirstOrDefault();
        SelectedPickerWorkstation = PickerWorkstations.FirstOrDefault(x => x.Id == _lastWorkstationId)
                                    ?? PickerWorkstations.FirstOrDefault();
        PickerEmployees.Clear();
        foreach (var employee in employees) PickerEmployees.Add(employee);
        SelectedPickerEmployee ??= PickerEmployees.FirstOrDefault();
        BuildPalette(db);
        RebuildMatrixFromCache();
        OnPropertyChanged(nameof(ConflictSummary));
        OnPropertyChanged(nameof(CanEditPlan));
    }

    private void BuildPalette(AppDbContext db)
    {
        PaletteItems.Clear();
        var open = new List<WeekPaletteItem>();
        foreach (var ws in _weekWorkstations.Where(x => x.IsActive && x.ShowInPlanning && x.OptimalStaff > 0))
        {
            for (var day = 0; day < 7; day++)
            {
                var date = WeekStart.AddDays(day).Date;
                foreach (var shift in ProductionScheduleService.LoadAllowedShiftsForDate(db, ws.Id, date))
                {
                    var planned = _weekAssignments
                        .Where(x => x.Date.Date == date && x.WorkstationId == ws.Id && x.ShiftId == shift.Id)
                        .Select(x => x.EmployeeId).Distinct().Count();
                    var missing = ws.OptimalStaff - planned;
                    if (missing <= 0) continue;
                    open.Add(new WeekPaletteItem
                    {
                        Date = date,
                        WorkstationId = ws.Id,
                        ShiftId = shift.Id,
                        Label = $"{ws.DisplayLabel} · {shift.Name}",
                        Detail = $"{date:ddd dd.MM.} · {shift.StartTime:hh\\:mm}–{shift.EndTime:hh\\:mm} · {missing} offen",
                        Missing = missing,
                        ColorBrush = ColorBrushFor(ws)
                    });
                }
            }
        }
        foreach (var item in open.OrderByDescending(x => x.Missing).ThenBy(x => x.Date).Take(24))
            PaletteItems.Add(item);
    }

    private void RebuildMatrixFromCache()
    {
        MatrixRows.Clear();
        DaySummaries.Clear();
        if (_weekEmployees.Count == 0 && _weekWorkstations.Count == 0) return;
        var days = WeekPlanDragDrop.WeekDays(WeekStart);
        var rootId = SelectedRootOption?.Id;
        var search = SearchText.Trim();

        // Besetzungs-Zeile pro Tag (Ampel gegen Min/Optimal der sichtbaren Stationen).
        var visibleStations = _weekWorkstations
            .Where(x => x.IsActive && x.ShowInPlanning)
            .Where(x => rootId is null || RootOf(x.Id) == rootId)
            .ToList();
        foreach (var day in days)
        {
            var planned = _weekAssignments.Where(x => x.Date.Date == day)
                .Select(x => x.EmployeeId).Distinct().Count();
            var minimum = visibleStations.Sum(x => x.MinimumStaff);
            var optimal = visibleStations.Sum(x => x.OptimalStaff);
            var status = WeekPlanDragDrop.DayStatus(planned, minimum, optimal);
            DaySummaries.Add(new WeekDaySummary
            {
                Date = day,
                Header = day.ToString("ddd dd.MM.", CultureInfo.GetCultureInfo("de-CH")),
                Text = $"{planned} geplant" + (minimum > 0 ? $" · Min {minimum}" : ""),
                HolidayText = HolidayTextFor(day),
                IsToday = day == DateTime.Today,
                IsWeekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
                StatusBrush = status switch
                {
                    "Rot" => Brushes.Firebrick,
                    "Gelb" => Brushes.DarkGoldenrod,
                    _ => Brushes.SeaGreen
                }
            });
        }

        if (IsEmployeeMode)
        {
            foreach (var employee in _weekEmployees)
            {
                var name = $"{employee.LastName}, {employee.FirstName}";
                if (search.Length > 0 && !name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                var own = _weekAssignments.Where(x => x.EmployeeId == employee.Id).ToList();
                if (rootId is not null && !own.Any(x => RootOf(x.WorkstationId) == rootId)) continue;
                var plannedHours = own.Sum(x =>
                {
                    var start = x.Date.Date + x.StartTime;
                    var end = x.Date.Date + x.EndTime;
                    if (end <= start) end = end.AddDays(1);
                    return Math.Max(0, (end - start).TotalHours - x.BreakMinutes / 60d);
                });
                var target = TargetHours.Evaluate(plannedHours, employee.WeeklyTargetHours);
                var row = new WeekMatrixRow
                {
                    EmployeeId = employee.Id,
                    Label = name,
                    SubLabel = $"{employee.Role} · {target.Text} · {target.Status}" +
                               (employee.WorkloadPercent != 100 ? $" · {employee.WorkloadPercent}%" : "")
                };
                foreach (var day in days)
                {
                    var cell = NewCell(day, employee.Id, null);
                    var absence = _weekAbsences.FirstOrDefault(x => x.EmployeeId == employee.Id
                        && x.StartDate.Date <= day && x.EndDate.Date >= day);
                    if (absence is not null) cell.AbsenceText = $"Abwesend: {absence.Type}";
                    foreach (var a in own.Where(x => x.Date.Date == day).OrderBy(x => x.StartTime))
                        cell.Chips.Add(ChipFor(a, stationLabel: true));
                    row.Cells.Add(cell);
                }
                if (!OnlyProblems || RowHasProblem(row)) MatrixRows.Add(row);
            }
        }
        else
        {
            foreach (var ws in WorkstationHierarchy.SortTree(visibleStations))
            {
                if (search.Length > 0 && !ws.DisplayLabel.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                var own = _weekAssignments.Where(x => x.WorkstationId == ws.Id).ToList();
                var row = new WeekMatrixRow
                {
                    WorkstationId = ws.Id,
                    Label = ws.IndentedName.Trim(),
                    SubLabel = ws.Type + (string.IsNullOrWhiteSpace(ws.Code) ? "" : $" · {ws.Code}")
                };
                foreach (var day in days)
                {
                    var cell = NewCell(day, null, ws.Id);
                    foreach (var a in own.Where(x => x.Date.Date == day).OrderBy(x => x.StartTime))
                        cell.Chips.Add(ChipFor(a, stationLabel: false));
                    row.Cells.Add(cell);
                }
                if (!OnlyProblems || RowHasProblem(row)) MatrixRows.Add(row);
            }
        }
    }

    private static string HolidayTextFor(DateTime day)
    {
        var settings = AppSettingsService.Load();
        var holiday = HolidayCalendar.On(settings.HolidayRegion, settings.CustomHolidays, day);
        return holiday is null ? string.Empty : "🎉 " + holiday.Name;
    }

    private int RootOf(int workstationId) =>
        _rootLookup.TryGetValue(workstationId, out var root) ? root.RootWorkstationId : workstationId;

    private static bool RowHasProblem(WeekMatrixRow row) =>
        row.Cells.Any(c => c.Chips.Any(chip => chip.HasConflict)
                           || (c.AbsenceText.Length > 0 && c.Chips.Count > 0));

    private WeekMatrixCell NewCell(DateTime day, int? employeeId, int? workstationId) => new()
    {
        Date = day,
        EmployeeId = employeeId,
        WorkstationId = workstationId,
        IsToday = day == DateTime.Today,
        IsWeekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
        HolidayText = HolidayTextFor(day)
    };

    private WeekAssignmentChip ChipFor(PlanningAssignment a, bool stationLabel)
    {
        var ws = _weekWorkstations.FirstOrDefault(x => x.Id == a.WorkstationId);
        var shiftName = a.Shift?.Name ?? "Individuell";
        var shiftLabel = string.IsNullOrWhiteSpace(a.Shift?.ShortCode) ? shiftName : a.Shift!.ShortCode;
        var absence = _weekAbsences.Any(x => x.EmployeeId == a.EmployeeId
            && x.StartDate.Date <= a.Date.Date && x.EndDate.Date >= a.Date.Date);
        return new WeekAssignmentChip
        {
            AssignmentId = a.Id,
            EmployeeId = a.EmployeeId,
            WorkstationId = a.WorkstationId,
            ShiftId = a.ShiftId,
            Date = a.Date.Date,
            Label = stationLabel
                ? $"{ws?.DisplayLabel ?? "Station"} · {shiftLabel}"
                : $"{a.Employee.LastName}, {a.Employee.FirstName} · {shiftLabel}",
            Detail = $"{a.StartTime:hh\\:mm}–{a.EndTime:hh\\:mm}"
                     + (IndustryRules.IsOnCallShift(shiftName) ? " · Pikett" : ""),
            ToolTip = $"{WorkstationHierarchy.PathOrName(_pathLookup, a.WorkstationId, ws?.Name ?? "")} · {shiftName} {a.StartTime:hh\\:mm}–{a.EndTime:hh\\:mm}"
                      + (absence ? "\n⚠ Person ist an diesem Tag abwesend." : ""),
            IsOnCall = IndustryRules.IsOnCallShift(shiftName),
            HasConflict = absence,
            ColorBrush = ShiftColorBrushFor(a.Shift) ?? (ws is null ? Brushes.SlateGray : ColorBrushFor(ws))
        };
    }

    /// <summary>V13: eigene Schichtfarbe hat Vorrang vor der Stationsfarbe.</summary>
    private static Brush? ShiftColorBrushFor(Shift? shift)
    {
        if (shift is null || string.IsNullOrWhiteSpace(shift.Color)) return null;
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(shift.Color)!); }
        catch { return null; }
    }

    private static Brush ColorBrushFor(Workstation ws)
    {
        if (!string.IsNullOrWhiteSpace(ws.Color))
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(ws.Color)!;
                return new SolidColorBrush(color);
            }
            catch { /* ungültige Farbe: Standard unten */ }
        }
        var palette = new[] { "#2F6FED", "#0E9594", "#7C4DBE", "#D97706", "#C2410C", "#15803D", "#0F766E", "#9D2449" };
        var hex = palette[Math.Abs(ws.Id) % palette.Length];
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
    }

    // ---------- Validierung & Aktionen ----------

    private WeekPlanDropCheck CheckCandidate(PlanningAssignment candidate, AppDbContext db)
    {
        var ws = _weekWorkstations.FirstOrDefault(x => x.Id == candidate.WorkstationId)
                 ?? IndustryScope.Visible(db.Workstations).AsNoTracking().First(x => x.Id == candidate.WorkstationId);
        var shift = candidate.ShiftId.HasValue
            ? _weekShifts.FirstOrDefault(x => x.Id == candidate.ShiftId.Value)
            : null;
        var existing = db.PlanningAssignments.AsNoTracking()
            .Where(x => x.EmployeeId == candidate.EmployeeId
                        && x.Date.Date >= candidate.Date.AddDays(-2).Date
                        && x.Date.Date <= candidate.Date.AddDays(2).Date)
            .AsEnumerable()
            .Select(x => new WeekPlanSlot(x.Id, x.EmployeeId, x.WorkstationId, x.ShiftId,
                x.Date, x.StartTime, x.EndTime, x.Shift?.Name))
            .ToList();
        var absences = db.Absences.AsNoTracking()
            .Where(x => x.EmployeeId == candidate.EmployeeId
                        && x.StartDate.Date <= candidate.Date.AddDays(1).Date
                        && x.EndDate.Date >= candidate.Date.AddDays(-1).Date)
            .AsEnumerable()
            .Select(x => new WeekPlanAbsence(x.EmployeeId, x.StartDate, x.EndDate, x.Type))
            .ToList();
        var skill = QualificationPlanningService.CheckEmployee(db, candidate.EmployeeId, candidate.WorkstationId);
        var shiftAllowed = !candidate.ShiftId.HasValue
            || ProductionScheduleService.IsShiftAllowedOnDate(db, candidate.WorkstationId, candidate.ShiftId.Value, candidate.Date);
        return WeekPlanDragDrop.Validate(
            new WeekPlanSlot(candidate.Id, candidate.EmployeeId, candidate.WorkstationId, candidate.ShiftId,
                candidate.Date, candidate.StartTime, candidate.EndTime, shift?.Name),
            existing, absences, skill.IsQualified, skill.Message, shiftAllowed,
            ws.DisplayLabel, shift?.Name ?? "Individuell",
            restHours: ws.RestHours > 0 ? ws.RestHours : IndustryRules.MinimumRestHours);
    }

    /// <summary>Prüfung für die Ziel-Hervorhebung beim Ziehen (ohne zu speichern).</summary>
    public WeekPlanDropCheck PreviewDrop(WeekAssignmentChip? chip, WeekPaletteItem? palette, WeekMatrixCell cell)
    {
        using var db = new AppDbContext();
        var candidate = BuildCandidate(chip, palette, cell, db);
        return candidate is null
            ? new WeekPlanDropCheck(new[] { "Hier kann nichts abgelegt werden." }, Array.Empty<string>())
            : CheckCandidate(candidate, db);
    }

    private PlanningAssignment? BuildCandidate(
        WeekAssignmentChip? chip, WeekPaletteItem? palette, WeekMatrixCell cell, AppDbContext db,
        int? shiftOverride = null, int? workstationOverride = null)
    {
        int employeeId, workstationId;
        int? shiftId;
        TimeSpan start, end;
        var breakMinutes = 0;
        string? comment = null;
        var id = 0;

        if (chip is not null)
        {
            var source = db.PlanningAssignments.AsNoTracking().FirstOrDefault(x => x.Id == chip.AssignmentId);
            if (source is null) return null;
            id = source.Id;
            employeeId = cell.EmployeeId ?? source.EmployeeId;
            workstationId = workstationOverride ?? cell.WorkstationId ?? source.WorkstationId;
            shiftId = shiftOverride ?? source.ShiftId;
            start = source.StartTime; end = source.EndTime;
            breakMinutes = source.BreakMinutes; comment = source.Comment;
            if (shiftOverride.HasValue)
            {
                var shift = _weekShifts.FirstOrDefault(x => x.Id == shiftOverride.Value);
                if (shift is null) return null;
                start = shift.StartTime; end = shift.EndTime; breakMinutes = shift.BreakMinutes;
            }
        }
        else if (palette is not null)
        {
            if (cell.EmployeeId is null) return null;
            var shift = _weekShifts.FirstOrDefault(x => x.Id == palette.ShiftId);
            if (shift is null) return null;
            employeeId = cell.EmployeeId.Value;
            workstationId = cell.WorkstationId ?? palette.WorkstationId;
            shiftId = palette.ShiftId;
            start = shift.StartTime; end = shift.EndTime; breakMinutes = shift.BreakMinutes;
        }
        else
        {
            // Schnell-Erfassen per Klick auf leere Zelle / Bearbeiten.
            if (shiftOverride is null) return null;
            var shift = _weekShifts.FirstOrDefault(x => x.Id == shiftOverride.Value);
            if (shift is null) return null;
            if (cell.EmployeeId is null) return null;
            employeeId = cell.EmployeeId.Value;
            workstationId = workstationOverride ?? cell.WorkstationId ?? 0;
            if (workstationId == 0) return null;
            shiftId = shift.Id;
            start = shift.StartTime; end = shift.EndTime; breakMinutes = shift.BreakMinutes;
        }

        return new PlanningAssignment
        {
            Id = id,
            EmployeeId = employeeId,
            WorkstationId = workstationId,
            ShiftId = shiftId,
            Date = cell.Date.Date,
            StartTime = start,
            EndTime = end,
            BreakMinutes = breakMinutes,
            Comment = comment
        };
    }

    private bool EnsurePlanner()
    {
        if (CanEditPlan) return true;
        StatusMessage = "Planen ist nur für Planer und Administratoren möglich.";
        return false;
    }

    private void PushUndo(string label, PlanningAssignment? before, int? createdId)
    {
        _undo.Push(new WeekUndoEntry(label, before is null ? null : Clone(before), createdId));
        CanUndo = _undo.Count > 0;
    }

    private static PlanningAssignment Clone(PlanningAssignment a) => new()
    {
        Id = a.Id, EmployeeId = a.EmployeeId, WorkstationId = a.WorkstationId, ShiftId = a.ShiftId,
        Date = a.Date, StartTime = a.StartTime, EndTime = a.EndTime,
        BreakMinutes = a.BreakMinutes, Comment = a.Comment
    };

    /// <summary>Einsatz ziehen: verschieben oder mit Strg kopieren.</summary>
    public bool DropChip(WeekAssignmentChip chip, WeekMatrixCell cell, bool copy)
    {
        if (!EnsurePlanner()) return false;
        using var db = new AppDbContext();
        var candidate = BuildCandidate(chip, null, cell, db);
        if (candidate is null) { StatusMessage = "Einsatz wurde nicht mehr gefunden."; return false; }
        if (!copy && candidate.EmployeeId == chip.EmployeeId
            && candidate.WorkstationId == chip.WorkstationId && candidate.Date == chip.Date)
            return false;
        if (copy) candidate.Id = 0;
        var check = CheckCandidate(candidate, db);
        if (!check.CanDrop) { StatusMessage = "Nicht möglich: " + check.Summary; return false; }

        if (copy)
        {
            db.PlanningAssignments.Add(candidate);
            db.SaveChanges();
            PushUndo("Kopieren", null, candidate.Id);
            StatusMessage = "Einsatz kopiert." + WarningSuffix(check);
        }
        else
        {
            var entity = db.PlanningAssignments.First(x => x.Id == chip.AssignmentId);
            PushUndo("Verschieben", entity, null);
            entity.EmployeeId = candidate.EmployeeId;
            entity.WorkstationId = candidate.WorkstationId;
            entity.Date = candidate.Date;
            db.SaveChanges();
            StatusMessage = "Einsatz verschoben." + WarningSuffix(check);
        }
        LoadWeek();
        return true;
    }

    /// <summary>Offene Schicht aus der Palette in eine Zelle ziehen.</summary>
    public bool DropPalette(WeekPaletteItem palette, WeekMatrixCell cell)
    {
        if (!EnsurePlanner()) return false;
        using var db = new AppDbContext();
        var candidate = BuildCandidate(null, palette, cell, db);
        if (candidate is null)
        {
            StatusMessage = "Bitte die offene Schicht auf eine Person (Mitarbeitende-Ansicht) ziehen.";
            return false;
        }
        var check = CheckCandidate(candidate, db);
        if (!check.CanDrop) { StatusMessage = "Nicht möglich: " + check.Summary; return false; }
        db.PlanningAssignments.Add(candidate);
        db.SaveChanges();
        PushUndo("Erstellen", null, candidate.Id);
        _lastShiftId = candidate.ShiftId;
        _lastWorkstationId = candidate.WorkstationId;
        StatusMessage = "Einsatz erstellt." + WarningSuffix(check);
        LoadWeek();
        return true;
    }

    /// <summary>Schnell-Erfassen (Klick auf leere Zelle) oder Bearbeiten (Doppelklick).</summary>
    public bool QuickSave(WeekMatrixCell cell, WeekAssignmentChip? chip, int shiftId, int workstationId, int? employeeId = null)
    {
        if (!EnsurePlanner()) return false;
        using var db = new AppDbContext();
        var effectiveCell = cell.EmployeeId is null && employeeId.HasValue
            ? new WeekMatrixCell { Date = cell.Date, EmployeeId = employeeId, WorkstationId = cell.WorkstationId }
            : cell;
        var candidate = BuildCandidate(chip, null, effectiveCell, db, shiftId, workstationId);
        if (candidate is null) { StatusMessage = "Bitte Schicht und Station wählen."; return false; }
        var check = CheckCandidate(candidate, db);
        if (!check.CanDrop) { StatusMessage = "Nicht möglich: " + check.Summary; return false; }
        if (chip is null)
        {
            db.PlanningAssignments.Add(candidate);
            db.SaveChanges();
            PushUndo("Erstellen", null, candidate.Id);
            StatusMessage = "Einsatz erstellt." + WarningSuffix(check);
        }
        else
        {
            var entity = db.PlanningAssignments.First(x => x.Id == chip.AssignmentId);
            PushUndo("Bearbeiten", entity, null);
            entity.ShiftId = candidate.ShiftId;
            entity.WorkstationId = candidate.WorkstationId;
            entity.StartTime = candidate.StartTime;
            entity.EndTime = candidate.EndTime;
            entity.BreakMinutes = candidate.BreakMinutes;
            db.SaveChanges();
            StatusMessage = "Einsatz angepasst." + WarningSuffix(check);
        }
        _lastShiftId = shiftId;
        _lastWorkstationId = workstationId;
        LoadWeek();
        return true;
    }

    public bool DeleteChip(WeekAssignmentChip chip)
    {
        if (!EnsurePlanner()) return false;
        using var db = new AppDbContext();
        var entity = db.PlanningAssignments.FirstOrDefault(x => x.Id == chip.AssignmentId);
        if (entity is null) return false;
        PushUndo("Löschen", entity, null);
        db.PlanningAssignments.Remove(entity);
        db.SaveChanges();
        StatusMessage = "Einsatz gelöscht. Rückgängig ist möglich.";
        LoadWeek();
        return true;
    }

    /// <summary>Einsatz auf den nächsten Tag kopieren (Kontextmenü).</summary>
    public bool CopyChipToNextDay(WeekAssignmentChip chip)
    {
        var cell = new WeekMatrixCell
        {
            Date = chip.Date.AddDays(1),
            EmployeeId = IsEmployeeMode ? chip.EmployeeId : null,
            WorkstationId = IsEmployeeMode ? null : chip.WorkstationId
        };
        return DropChip(chip, cell, copy: true);
    }

    [RelayCommand]
    private void UndoLast()
    {
        if (_undo.Count == 0) return;
        var entry = _undo.Pop();
        CanUndo = _undo.Count > 0;
        using var db = new AppDbContext();
        if (entry.CreatedIds is { Count: > 0 })
        {
            foreach (var id in entry.CreatedIds)
            {
                var created = db.PlanningAssignments.FirstOrDefault(x => x.Id == id);
                if (created is not null) db.PlanningAssignments.Remove(created);
            }
        }
        else if (entry.CreatedId.HasValue)
        {
            var created = db.PlanningAssignments.FirstOrDefault(x => x.Id == entry.CreatedId.Value);
            if (created is not null) db.PlanningAssignments.Remove(created);
        }
        else if (entry.Before is not null)
        {
            var entity = db.PlanningAssignments.FirstOrDefault(x => x.Id == entry.Before.Id);
            if (entity is null)
            {
                var restored = Clone(entry.Before);
                restored.Id = 0;
                db.PlanningAssignments.Add(restored);
            }
            else
            {
                entity.EmployeeId = entry.Before.EmployeeId;
                entity.WorkstationId = entry.Before.WorkstationId;
                entity.ShiftId = entry.Before.ShiftId;
                entity.Date = entry.Before.Date;
                entity.StartTime = entry.Before.StartTime;
                entity.EndTime = entry.Before.EndTime;
                entity.BreakMinutes = entry.Before.BreakMinutes;
                entity.Comment = entry.Before.Comment;
            }
        }
        db.SaveChanges();
        StatusMessage = $"Rückgängig: {entry.Label}.";
        LoadWeek();
    }

    /// <summary>V13: mehrere erstellte Einsätze (Auto-Besetzen) als ein Undo-Schritt.</summary>
    private void PushUndoCreated(string label, List<int> createdIds)
    {
        _undo.Push(new WeekUndoEntry(label, null, null, createdIds));
        CanUndo = _undo.Count > 0;
    }

    private static string WarningSuffix(WeekPlanDropCheck check) =>
        check.HasWarnings ? " ⚠ " + string.Join(" ", check.Warnings) : "";
}

public sealed class WeekMatrixRow
{
    public int? EmployeeId { get; set; }
    public int? WorkstationId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string SubLabel { get; set; } = string.Empty;
    public ObservableCollection<WeekMatrixCell> Cells { get; } = new();
}

public sealed partial class WeekMatrixCell : ObservableObject
{
    public DateTime Date { get; set; }
    public int? EmployeeId { get; set; }
    public int? WorkstationId { get; set; }
    public bool IsToday { get; set; }
    public bool IsWeekend { get; set; }
    public string AbsenceText { get; set; } = string.Empty;
    public string HolidayText { get; set; } = string.Empty;
    public bool HasHoliday => HolidayText.Length > 0;
    public bool HasAbsence => AbsenceText.Length > 0;
    public ObservableCollection<WeekAssignmentChip> Chips { get; } = new();

    /// <summary>"" = normal, "Ok" = Ziel frei, "Warn" = Warnung, "Bad" = harter Konflikt.</summary>
    [ObservableProperty] private string dropState = string.Empty;

    public Brush BackgroundBrush => DropState switch
    {
        "Ok" => new SolidColorBrush(Color.FromRgb(0xDC, 0xF2, 0xE3)),
        "Warn" => new SolidColorBrush(Color.FromRgb(0xFE, 0xF3, 0xC7)),
        "Bad" => new SolidColorBrush(Color.FromRgb(0xFD, 0xE2, 0xE2)),
        _ => IsToday
            ? new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFE))
            : IsWeekend
                ? new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6))
                : Brushes.Transparent
    };

    partial void OnDropStateChanged(string value) => OnPropertyChanged(nameof(BackgroundBrush));
}

public sealed class WeekAssignmentChip
{
    public int AssignmentId { get; set; }
    public int EmployeeId { get; set; }
    public int WorkstationId { get; set; }
    public int? ShiftId { get; set; }
    public DateTime Date { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string ToolTip { get; set; } = string.Empty;
    public bool IsOnCall { get; set; }
    public bool HasConflict { get; set; }
    public Brush ColorBrush { get; set; } = Brushes.SlateGray;
}

public sealed class WeekPaletteItem
{
    public DateTime Date { get; set; }
    public int WorkstationId { get; set; }
    public int ShiftId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public int Missing { get; set; }
    public Brush ColorBrush { get; set; } = Brushes.SlateGray;
}

public sealed class WeekDaySummary
{
    public DateTime Date { get; set; }
    public string Header { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public bool IsToday { get; set; }
    public bool IsWeekend { get; set; }
    public Brush StatusBrush { get; set; } = Brushes.SeaGreen;
    public string HolidayText { get; set; } = string.Empty;
    public bool HasHoliday => HolidayText.Length > 0;
}
