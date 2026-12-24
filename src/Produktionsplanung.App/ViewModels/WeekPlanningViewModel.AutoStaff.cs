using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

/// <summary>
/// V13: Auto-Besetzen für die ganze Woche. Erzeugt zuerst eine Vorschau
/// (Änderungen, offene Lücken, Hinweise), übernommen wird erst nach
/// Bestätigung; danach ist Rückgängig möglich. Prioritäten sind in den
/// Einstellungen → Regeln &amp; Feiertage einstellbar.
/// </summary>
public partial class WeekPlanningViewModel
{
    public ObservableCollection<string> AutoStaffPreviewLines { get; } = new();
    [ObservableProperty] private bool hasAutoStaffPreview;
    [ObservableProperty] private string autoStaffSummary = string.Empty;
    private AutoStaffResult? _autoStaffResult;

    [RelayCommand]
    private void PreviewAutoStaff()
    {
        if (!EnsurePlanner()) return;
        using var db = new AppDbContext();
        var settings = AppSettingsService.Load();
        var slots = new List<AutoStaffSlot>();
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
                    slots.Add(new AutoStaffSlot(date, ws.Id, ws.DisplayLabel, shift.Id, shift.Name,
                        shift.StartTime, shift.EndTime, shift.BreakMinutes, missing,
                        ws.RequiredQualificationId, ws.RequiredQualificationLevel));
                }
            }
        }

        var qualifications = db.EmployeeQualifications.AsNoTracking().ToList()
            .GroupBy(x => x.EmployeeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<int, int>)g.ToDictionary(x => x.QualificationId, x => x.Level));
        var existing = db.PlanningAssignments.AsNoTracking()
            .Where(x => x.Date.Date >= WeekStart.AddDays(-2).Date && x.Date.Date <= WeekStart.AddDays(8).Date)
            .AsEnumerable().ToList();

        AutoStaffPerson PersonFor(Employee e, AutoStaffSlot slot)
        {
            var own = existing.Where(x => x.EmployeeId == e.Id).ToList();
            return new AutoStaffPerson(
                e.Id, $"{e.LastName}, {e.FirstName}",
                _weekAbsences.Any(x => x.EmployeeId == e.Id
                    && x.StartDate.Date <= slot.Date && x.EndDate.Date >= slot.Date),
                qualifications.TryGetValue(e.Id, out var q) ? q : new Dictionary<int, int>(),
                own.Where(x => x.Date.Date >= WeekStart.Date && x.Date.Date <= WeekStart.AddDays(6).Date)
                    .Sum(HoursOf),
                e.WeeklyTargetHours,
                own.Select(x => IntervalOf(x)).ToList(),
                own.Count(x => x.Date.Date >= WeekStart.Date && x.Date.Date <= WeekStart.AddDays(6).Date));
        }

        _autoStaffResult = AutoStaffingPlanner.Plan(
            slots,
            slot => _weekEmployees.Select(e => PersonFor(e, slot)).ToList(),
            new AutoStaffPriorities(settings.AutoStaffFairnessWeight,
                settings.AutoStaffTargetHoursWeight, settings.AutoStaffRestWeight,
                settings.AutoStaffQualificationRequired));

        AutoStaffPreviewLines.Clear();
        foreach (var p in _autoStaffResult.Proposals)
            AutoStaffPreviewLines.Add(
                $"{p.Slot.Date:ddd dd.MM.} · {p.Slot.WorkstationName} · {p.Slot.ShiftName} → {p.EmployeeName} ({p.Reason})");
        foreach (var gap in _autoStaffResult.Unfilled)
            AutoStaffPreviewLines.Add("⚠ Offen: " + gap);
        foreach (var warning in _autoStaffResult.Warnings)
            AutoStaffPreviewLines.Add("⚠ " + warning);
        if (slots.Count == 0)
            AutoStaffPreviewLines.Add(_weekWorkstations.Count == 0
                ? "Keine Arbeitsplätze in dieser Branche – bitte zuerst unter Arbeitsplätze anlegen."
                : "Keine offenen Schichten mit Optimal-Besetzung – bitte Optimal-Besetzung und freigegebene Schichten prüfen.");
        else if (AutoStaffPreviewLines.Count == 0)
            AutoStaffPreviewLines.Add("Keine offenen Schichten – die Woche ist bis Optimal besetzt ✓");
        AutoStaffSummary = "Vorschau Auto-Besetzen: " + _autoStaffResult.SummaryText +
                           " Erst „Übernehmen“ speichert die Vorschläge.";
        HasAutoStaffPreview = _autoStaffResult.Proposals.Count > 0;
        StatusMessage = AutoStaffSummary;
    }

    [RelayCommand]
    private void ApplyAutoStaff()
    {
        if (!EnsurePlanner() || _autoStaffResult is null || _autoStaffResult.Proposals.Count == 0) return;
        using var db = new AppDbContext();
        var createdIds = new List<int>();
        foreach (var p in _autoStaffResult.Proposals)
        {
            // Vor dem Speichern erneut prüfen (Daten können sich geändert haben).
            var candidate = new PlanningAssignment
            {
                EmployeeId = p.EmployeeId, WorkstationId = p.Slot.WorkstationId,
                ShiftId = p.Slot.ShiftId, Date = p.Slot.Date,
                StartTime = p.Slot.Start, EndTime = p.Slot.End,
                BreakMinutes = p.Slot.BreakMinutes, Comment = "Auto-Besetzen (V13)"
            };
            if (!CheckCandidate(candidate, db).CanDrop) continue;
            db.PlanningAssignments.Add(candidate);
            db.SaveChanges();
            createdIds.Add(candidate.Id);
        }
        if (createdIds.Count > 0)
            PushUndoCreated($"Auto-Besetzen ({createdIds.Count} Einsätze)", createdIds);
        StatusMessage = $"Auto-Besetzen übernommen: {createdIds.Count} Einsätze erstellt. Rückgängig ist möglich.";
        _autoStaffResult = null;
        HasAutoStaffPreview = false;
        AutoStaffPreviewLines.Clear();
        LoadWeek();
    }

    [RelayCommand]
    private void DiscardAutoStaff()
    {
        _autoStaffResult = null;
        HasAutoStaffPreview = false;
        AutoStaffPreviewLines.Clear();
        AutoStaffSummary = string.Empty;
        StatusMessage = "Auto-Besetzen-Vorschau verworfen – nichts wurde geändert.";
    }

    private static (DateTime Start, DateTime End) IntervalOf(PlanningAssignment a)
    {
        var start = a.Date.Date + a.StartTime;
        var end = a.Date.Date + a.EndTime;
        if (end <= start) end = end.AddDays(1);
        return (start, end);
    }

    private static double HoursOf(PlanningAssignment a)
    {
        var (start, end) = IntervalOf(a);
        return Math.Max(0, (end - start).TotalHours - a.BreakMinutes / 60d);
    }
}
