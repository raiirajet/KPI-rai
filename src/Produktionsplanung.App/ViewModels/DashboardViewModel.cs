using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    public ObservableCollection<DashboardIssue> Issues { get; } = new();
    public ObservableCollection<DashboardOrderRow> TodayOrders { get; } = new();
    public ObservableCollection<DashboardWorkstationRow> WorkstationStatuses { get; } = new();

    /// <summary>Besetzung je oberster Hierarchie-Ebene (Station/Linie/Team) inkl. Unterebenen.</summary>
    public ObservableCollection<DashboardRootStaffingRow> RootStaffing { get; } = new();

    /// <summary>Anzeige-Listen nach „Nur Probleme“-Filter; die vollen Listen oben bleiben für Kennzahlen erhalten.</summary>
    public ObservableCollection<DashboardRootStaffingRow> VisibleRootStaffing { get; } = new();
    public ObservableCollection<DashboardWorkstationRow> VisibleWorkstationStatuses { get; } = new();

    /// <summary>Profil-Begriff für Arbeitsplätze, z. B. „Stationen &amp; Zimmer“.</summary>
    [ObservableProperty] private string workplacesLabel = IndustryProfiles.Current.WorkplacesLabel;

    /// <summary>Produktionsinhalte (Chargen, Aufträge, Läufe) nur im Produktionsprofil.</summary>
    [ObservableProperty] private bool showProductionModules = true;
    public bool ShowNonProductionOverview => !ShowProductionModules;

    [ObservableProperty] private string dashboardSubtitle = string.Empty;
    [ObservableProperty] private string conflictSubtitle = string.Empty;

    /// <summary>„Nur Probleme“ in den Besetzungslisten; im Dashboard standardmässig an.</summary>
    [ObservableProperty] private bool onlyProblems = true;
    private bool onlyProblemsInitialized;

    public bool ShowRootStaffingNoProblems =>
        OnlyProblems && RootStaffing.Count > 0 && VisibleRootStaffing.Count == 0;
    public bool ShowWorkstationNoProblems =>
        OnlyProblems && WorkstationStatuses.Count > 0 && VisibleWorkstationStatuses.Count == 0;

    [ObservableProperty] private int activeEmployees;
    [ObservableProperty] private int availableEmployees;
    [ObservableProperty] private int plannedEmployees;
    [ObservableProperty] private int absentEmployees;
    [ObservableProperty] private int ordersToday;
    [ObservableProperty] private int runningOrders;
    [ObservableProperty] private int completedOrdersToday;
    [ObservableProperty] private int understaffedOrders;
    [ObservableProperty] private int personnelCoveragePercent;
    [ObservableProperty] private int openProblems;
    [ObservableProperty] private int criticalProblems;
    [ObservableProperty] private int understaffedRoots;
    [ObservableProperty] private int openHandovers;
    [ObservableProperty] private int criticalHandovers;

    // Ampel-Schweregrade der vier KPI-Kacheln („OK“/„Gelb“/„Rot“).
    [ObservableProperty] private string coverageSeverity = DashboardOverview.Ok;
    [ObservableProperty] private string problemsSeverity = DashboardOverview.Ok;
    [ObservableProperty] private string absenceSeverity = DashboardOverview.Ok;
    [ObservableProperty] private string understaffedSeverity = DashboardOverview.Ok;

    /// <summary>Ruhige Unterzeile mit den übrigen Tageszahlen statt eigener Kacheln.</summary>
    [ObservableProperty] private string summaryLine = string.Empty;
    [ObservableProperty] private string lastUpdatedText = string.Empty;
    [ObservableProperty] private string backupStatusText = string.Empty;
    [ObservableProperty] private string backupStatusSeverity = "OK";

    public string TodayText => DateTime.Today.ToString("dddd, dd.MM.yyyy");

    public DashboardViewModel()
    {
        OnlyProblems = AppSettingsService.LoadCurrentUserPreferences().DashboardOnlyProblems;
        onlyProblemsInitialized = true;
        Load();
    }

    partial void OnShowProductionModulesChanged(bool value) =>
        OnPropertyChanged(nameof(ShowNonProductionOverview));

    partial void OnOnlyProblemsChanged(bool value)
    {
        ApplyProblemFilter();
        if (onlyProblemsInitialized)
            AppSettingsService.UpdateCurrentUserPreferences(
                preferences => preferences.DashboardOnlyProblems = value);
    }

    private void ApplyProblemFilter()
    {
        VisibleRootStaffing.Clear();
        foreach (var row in DashboardOverview.FilterProblems(
                     RootStaffing, x => x.StatusText, OnlyProblems))
            VisibleRootStaffing.Add(row);

        VisibleWorkstationStatuses.Clear();
        foreach (var row in DashboardOverview.FilterProblems(
                     WorkstationStatuses, x => x.StatusText, OnlyProblems))
            VisibleWorkstationStatuses.Add(row);

        OnPropertyChanged(nameof(ShowRootStaffingNoProblems));
        OnPropertyChanged(nameof(ShowWorkstationNoProblems));
    }

    [RelayCommand]
    private void Refresh() => Load();

    private void Load()
    {
        var today = DateTime.Today;
        var profile = IndustryProfiles.Current;
        ShowProductionModules = DashboardOverview.ShowProductionContent(profile);
        WorkplacesLabel = profile.WorkplacesLabel;
        DashboardSubtitle = ShowProductionModules
            ? "Heute: Personal, Aufträge, Linien und Handlungsbedarf auf einen Blick."
            : $"Heute: Personal, {profile.WorkplacesLabel}, Übergaben und Handlungsbedarf auf einen Blick.";
        ConflictSubtitle = ShowProductionModules
            ? "Engpässe, Qualifikationen, Abwesenheiten und überfällige Aufträge"
            : "Engpässe, Qualifikationen, Abwesenheiten und kritische Übergaben";

        using var db = new AppDbContext();
        ProductionScheduleService.EnsureMissingRunSlots(db);

        var activeEmployeeIds = db.Employees.AsNoTracking()
            .Where(x => x.IsActive)
            .Select(x => x.Id)
            .ToList();

        var absentEmployeeIds = db.Absences.AsNoTracking()
            .Where(x => x.StartDate.Date <= today && x.EndDate.Date >= today)
            .Select(x => x.EmployeeId)
            .Distinct()
            .ToList();

        var plannedEmployeeIds = db.PlanningAssignments.AsNoTracking()
            .Where(x => x.Date.Date == today)
            .Select(x => x.EmployeeId)
            .Distinct()
            .ToList();

        ActiveEmployees = activeEmployeeIds.Count;
        AbsentEmployees = absentEmployeeIds.Count(x => activeEmployeeIds.Contains(x));
        AvailableEmployees = Math.Max(0, ActiveEmployees - AbsentEmployees);
        PlannedEmployees = plannedEmployeeIds.Count(x => activeEmployeeIds.Contains(x));

        var runSlots = db.ProductionRunSlots.AsNoTracking()
            .Include(x => x.Shift)
            .Include(x => x.ProductionOrder)
                .ThenInclude(x => x.Workstation)
            .Where(x => x.Date.Date == today)
            .AsEnumerable()
            .OrderBy(x => x.Shift.StartTime)
            .ThenBy(x => x.ProductionOrder.Workstation.Name)
            .ThenBy(x => x.ProductionOrder.OrderNumber)
            .ToList();

        OrdersToday = runSlots.Select(x => x.ProductionOrderId).Distinct().Count();
        RunningOrders = db.ProductionOrders.Count(x => x.Status == "Läuft");
        var utcStart = today.ToUniversalTime();
        var utcEnd = today.AddDays(1).ToUniversalTime();
        CompletedOrdersToday = db.ProductionOrders.Count(x => x.Status == "Abgeschlossen" && x.CompletedAtUtc >= utcStart && x.CompletedAtUtc < utcEnd);

        var coverage = ProductionOrderCoverageService.Load(today, today);
        UnderstaffedOrders = coverage.Count(x => x.CoverageStatus == "Unterbesetzt");

        // Besetzung je oberster Ebene einmal aggregieren: Grundlage für die
        // Dashboard-Karte und – ausserhalb der Produktion – für die
        // Besetzungs-Kachel (dort gibt es keine Auftragsabdeckung).
        var rootAggregates = LoadRootAggregates(db, today);
        UnderstaffedRoots = rootAggregates.Count(x => x.IsUnderstaffed);

        if (ShowProductionModules)
        {
            var requiredStaff = coverage.Sum(x => x.RequiredStaff);
            var coveredStaff = coverage.Sum(x => Math.Min(x.PlannedStaff, x.RequiredStaff));
            PersonnelCoveragePercent = DashboardOverview.CoveragePercent(coveredStaff, requiredStaff);
        }
        else
        {
            PersonnelCoveragePercent = DashboardOverview.RootCoveragePercent(rootAggregates);
        }

        OpenHandovers = db.ShiftHandovers.Count(x => x.Status != "Erledigt");
        CriticalHandovers = db.ShiftHandovers.Count(
            x => x.Status != "Erledigt" && x.Priority == "Kritisch");

        var pathLookup = WorkstationHierarchy.BuildPathLookup(
            db.Workstations.AsNoTracking().ToList());
        UpdateBackupStatus();
        BuildIssues(db, today, activeEmployeeIds, absentEmployeeIds, coverage, runSlots, pathLookup);
        if (ShowProductionModules)
        {
            BuildOrders(runSlots, coverage, pathLookup);
            BuildWorkstationStatuses(db, runSlots, coverage);
        }
        else
        {
            // Produktionslisten bleiben leer und ausgeblendet; die Daten
            // selbst werden nicht angefasst.
            TodayOrders.Clear();
            WorkstationStatuses.Clear();
        }
        BuildRootStaffing(rootAggregates);

        OpenProblems = Issues.Count;
        CriticalProblems = Issues.Count(x => x.Severity == "Rot");
        CoverageSeverity = DashboardOverview.CoverageSeverity(PersonnelCoveragePercent);
        ProblemsSeverity = DashboardOverview.ProblemsSeverity(OpenProblems, CriticalProblems);
        AbsenceSeverity = DashboardOverview.AbsenceSeverity(AbsentEmployees, ActiveEmployees);
        UnderstaffedSeverity = DashboardOverview.UnderstaffedSeverity(UnderstaffedRoots);
        SummaryLine = ShowProductionModules
            ? $"Aktiv {ActiveEmployees} · Verfügbar {AvailableEmployees} · Eingeplant {PlannedEmployees} · " +
              $"Laufende Chargen {RunningOrders} · Chargen heute {OrdersToday} · " +
              $"Abgeschlossen {CompletedOrdersToday} · Unterbesetzte Aufträge {UnderstaffedOrders}"
            : $"Aktiv {ActiveEmployees} · Verfügbar {AvailableEmployees} · Eingeplant {PlannedEmployees} · " +
              $"Offene Übergaben {OpenHandovers} · Kritische Übergaben {CriticalHandovers}";
        ApplyProblemFilter();
        LastUpdatedText = $"Aktualisiert: {DateTime.Now:HH:mm}";
    }

    private void UpdateBackupStatus()
    {
        var settings = AppSettingsService.Load();
        if (!settings.LastSuccessfulBackupAtLocal.HasValue)
        {
            BackupStatusSeverity = "Rot";
            BackupStatusText = "Noch kein erfolgreiches Backup protokolliert.";
            return;
        }

        var age = DateTime.Now - settings.LastSuccessfulBackupAtLocal.Value;
        var days = Math.Max(0, (int)Math.Floor(age.TotalDays));
        BackupStatusSeverity = days >= 14 ? "Rot" : days >= 7 ? "Gelb" : "OK";
        BackupStatusText = days == 0
            ? $"Letztes erfolgreiches Backup heute um {settings.LastSuccessfulBackupAtLocal.Value:HH:mm}."
            : $"Letztes erfolgreiches Backup vor {days} Tag(en) am {settings.LastSuccessfulBackupAtLocal.Value:dd.MM.yyyy HH:mm}.";
    }

    private void BuildIssues(
        AppDbContext db,
        DateTime today,
        List<int> activeEmployeeIds,
        List<int> absentEmployeeIds,
        List<ProductionOrderCoverageRow> coverage,
        List<ProductionRunSlot> runSlots,
        IReadOnlyDictionary<int, string> pathLookup)
    {
        Issues.Clear();

        if (BackupStatusSeverity != "OK")
        {
            Issues.Add(new DashboardIssue
            {
                Severity = BackupStatusSeverity,
                Title = BackupStatusSeverity == "Rot" ? "Backup erforderlich" : "Backup prüfen",
                Message = BackupStatusText,
                Route = "Settings"
            });
        }

        // Auftrags-Hinweise nur im Produktionsprofil; Spital/Büro sehen
        // Personal-, Qualifikations- und Übergabe-Hinweise.
        foreach (var row in ShowProductionModules
                     ? coverage.Where(x => x.CoverageStatus == "Unterbesetzt")
                     : Enumerable.Empty<ProductionOrderCoverageRow>())
        {
            Issues.Add(new DashboardIssue
            {
                Severity = "Rot",
                Title = $"Personal fehlt · {row.OrderNumber} · {row.ShiftName}",
                Message = $"{row.WorkstationName}: {row.PlannedStaff}/{row.RequiredStaff} Personen eingeplant ({Math.Abs(row.Difference)} fehlen), Produktionsschicht {row.SequenceNumber}.",
                Route = "DayPlanning",
                Date = today
            });
        }

        var todayAssignments = db.PlanningAssignments.AsNoTracking()
            .Include(x => x.Employee)
            .Include(x => x.Workstation)
            .Include(x => x.Shift)
            .Where(x => x.Date.Date == today && activeEmployeeIds.Contains(x.EmployeeId))
            .ToList();

        foreach (var assignment in todayAssignments)
        {
            if (absentEmployeeIds.Contains(assignment.EmployeeId))
            {
                Issues.Add(new DashboardIssue
                {
                    Severity = "Rot",
                    Title = "Abwesender Mitarbeiter eingeplant",
                    Message = $"{assignment.Employee.LastName}, {assignment.Employee.FirstName} ist auf {WorkstationHierarchy.PathOrName(pathLookup, assignment.WorkstationId, assignment.Workstation.Name)} / {assignment.Shift?.Name ?? "Individuell"} eingeplant.",
                    Route = "DayPlanning",
                    Date = today
                });
            }

            var skill = QualificationPlanningService.CheckEmployee(db, assignment.EmployeeId, assignment.WorkstationId);
            if (!skill.IsQualified)
            {
                Issues.Add(new DashboardIssue
                {
                    Severity = "Rot",
                    Title = $"Qualifikation fehlt · {assignment.Employee.LastName}, {assignment.Employee.FirstName}",
                    Message = $"{WorkstationHierarchy.PathOrName(pathLookup, assignment.WorkstationId, assignment.Workstation.Name)}: {skill.Message}",
                    Route = "DayPlanning",
                    Date = today
                });
            }

            if (!assignment.ShiftId.HasValue ||
                !ProductionScheduleService.IsShiftAllowedOnDate(db, assignment.WorkstationId, assignment.ShiftId.Value, today))
            {
                Issues.Add(new DashboardIssue
                {
                    Severity = "Rot",
                    Title = $"Schicht nicht freigegeben · {WorkstationHierarchy.PathOrName(pathLookup, assignment.WorkstationId, assignment.Workstation.Name)}",
                    Message = $"{assignment.Employee.LastName}, {assignment.Employee.FirstName}: {assignment.Shift?.Name ?? "Individuell"} ist für diesen Arbeitsplatz/Tag nicht freigegeben.",
                    Route = "DayPlanning",
                    Date = today
                });
            }
        }

        if (ShowProductionModules)
        {
            var overdueOrders = db.ProductionOrders.AsNoTracking()
                .Include(x => x.RunSlots)
                .Where(x => x.Status != "Abgeschlossen")
                .AsEnumerable()
                .Where(x => x.RunSlots.Count > 0 && x.RunSlots.Max(s => s.Date.Date) < today)
                .OrderBy(x => x.RunSlots.Max(s => s.Date))
                .Take(8)
                .ToList();

            foreach (var order in overdueOrders)
            {
                var lastDate = order.RunSlots.Max(x => x.Date);
                Issues.Add(new DashboardIssue
                {
                    Severity = "Gelb",
                    Title = $"Überfälliger Auftrag · {order.OrderNumber}",
                    Message = $"Letzte geplante Produktionsschicht war am {lastDate:dd.MM.yyyy}, aktueller Status: {order.Status}.",
                    Route = "ProductionOrders",
                    EntityId = order.Id
                });
            }

            foreach (var order in runSlots
                         .Select(x => x.ProductionOrder)
                         .Where(x => x.Status == "Problem")
                         .DistinctBy(x => x.Id)
                         .OrderBy(x => x.OrderNumber))
            {
                Issues.Add(new DashboardIssue
                {
                    Severity = "Rot",
                    Title = $"Auftragsproblem · {order.OrderNumber}",
                    Message = string.IsNullOrWhiteSpace(order.Comment)
                        ? $"{order.Product} ist als Problem markiert."
                        : order.Comment!,
                    Route = "ProductionOrders",
                    EntityId = order.Id
                });
            }
        }

        var criticalHandovers = db.ShiftHandovers.AsNoTracking()
            .Include(x => x.FromShift)
            .Include(x => x.ToShift)
            .Include(x => x.Workstation)
            .Where(x => x.Status != "Erledigt" && x.Priority == "Kritisch")
            .OrderBy(x => x.HandoverDate)
            .ThenBy(x => x.CreatedAtUtc)
            .Take(8)
            .ToList();

        foreach (var handover in criticalHandovers)
        {
            Issues.Add(new DashboardIssue
            {
                Severity = "Rot",
                Title = $"Kritische Schichtübergabe · {handover.Subject}",
                Message = $"{(handover.WorkstationId is int handoverWorkstationId ? WorkstationHierarchy.PathOrName(pathLookup, handoverWorkstationId, handover.Workstation?.Name ?? "Ohne Arbeitsplatz") : "Ohne Arbeitsplatz")} · {handover.FromShift?.Name ?? "Ohne Schicht"} → {handover.ToShift?.Name ?? "Ohne Schicht"} · {handover.HandoverDate:dd.MM.yyyy}",
                Route = "ShiftHandover",
                EntityId = handover.Id
            });
        }
    }

    private void BuildOrders(
        List<ProductionRunSlot> runSlots, List<ProductionOrderCoverageRow> coverage,
        IReadOnlyDictionary<int, string> pathLookup)
    {
        TodayOrders.Clear();
        var coverageBySlot = coverage
            .Where(x => x.RunSlotId > 0)
            .ToDictionary(x => x.RunSlotId);

        foreach (var slot in runSlots)
        {
            var order = slot.ProductionOrder;
            coverageBySlot.TryGetValue(slot.Id, out var slotCoverage);
            TodayOrders.Add(new DashboardOrderRow
            {
                OrderNumber = order.OrderNumber,
                Product = order.Product,
                WorkstationName = WorkstationHierarchy.PathOrName(
                    pathLookup, order.WorkstationId, order.Workstation.Name),
                ShiftName = slot.Shift.Name,
                RunText = $"{slot.SequenceNumber}/{Math.Max(1, order.PlannedShiftCount)}",
                Priority = order.Priority,
                Status = order.Status,
                CoverageText = order.Status == "Abgeschlossen"
                    ? "—"
                    : slotCoverage?.CoverageText ?? $"0/{order.RequiredStaff}",
                CoverageStatus = order.Status == "Abgeschlossen"
                    ? "Abgeschlossen"
                    : slotCoverage?.CoverageStatus ?? "Unterbesetzt"
            });
        }
    }

    private void BuildWorkstationStatuses(
        AppDbContext db,
        List<ProductionRunSlot> runSlots,
        List<ProductionOrderCoverageRow> coverage)
    {
        WorkstationStatuses.Clear();
        var coverageBySlot = coverage
            .Where(x => x.RunSlotId > 0)
            .ToDictionary(x => x.RunSlotId);
        var activeWorkstations = db.Workstations.AsNoTracking()
            .Where(x => x.IsActive)
            .ToList();
        var workstations = WorkstationHierarchy.SortTree(activeWorkstations);

        foreach (var workstation in workstations)
        {
            var workstationSlots = runSlots.Where(x => x.ProductionOrder.WorkstationId == workstation.Id).ToList();
            var openSlots = workstationSlots.Where(x => x.ProductionOrder.Status != "Abgeschlossen").ToList();
            var uncovered = openSlots.Count(x =>
                coverageBySlot.TryGetValue(x.Id, out var row) && row.CoverageStatus == "Unterbesetzt");
            var problemSlots = workstationSlots.Count(x => x.ProductionOrder.Status == "Problem");

            var required = openSlots.Sum(x => x.ProductionOrder.RequiredStaff);
            var planned = openSlots.Sum(x =>
                coverageBySlot.TryGetValue(x.Id, out var row) ? row.PlannedStaff : 0);

            var status = problemSlots > 0
                ? "Problem"
                : uncovered > 0
                    ? "Personal fehlt"
                    : openSlots.Count > 0
                        ? "Bereit"
                        : workstationSlots.Count > 0
                            ? "Abgeschlossen"
                            : "Kein Lauf";

            WorkstationStatuses.Add(new DashboardWorkstationRow
            {
                WorkstationName = workstation.IndentedName,
                Area = workstation.Area,
                OrderCount = workstationSlots.Count,
                OpenOrderCount = openSlots.Count,
                CoverageText = openSlots.Count == 0 ? "—" : $"{planned}/{required}",
                StatusText = status
            });
        }
    }
    private static List<WorkstationRootStaffing> LoadRootAggregates(AppDbContext db, DateTime today)
    {
        var activeWorkstations = db.Workstations.AsNoTracking()
            .Where(x => x.IsActive)
            .ToList();
        var todayAssignments = db.PlanningAssignments.AsNoTracking()
            .Where(x => x.Date.Date == today)
            .Select(x => new { x.WorkstationId, x.EmployeeId })
            .ToList()
            .Select(x => (x.WorkstationId, x.EmployeeId));

        return WorkstationHierarchy.AggregateRootStaffing(
            activeWorkstations, todayAssignments);
    }

    private void BuildRootStaffing(List<WorkstationRootStaffing> aggregates)
    {
        RootStaffing.Clear();
        foreach (var aggregate in aggregates
                     .OrderBy(x => x.StatusText switch
                     {
                         "Unterbesetzt" => 0,
                         "Knapp besetzt" => 1,
                         "Überbesetzt" => 2,
                         _ => 3
                     })
                     .ThenBy(x => x.RootName, StringComparer.CurrentCultureIgnoreCase))
        {
            RootStaffing.Add(new DashboardRootStaffingRow
            {
                RootName = aggregate.RootName,
                RootType = aggregate.RootType,
                WorkstationCount = aggregate.WorkstationCount,
                PlannedStaff = aggregate.PlannedStaff,
                MinimumStaff = aggregate.MinimumStaff,
                OptimalStaff = aggregate.OptimalStaff,
                CoverageText = $"{aggregate.PlannedStaff}/{aggregate.MinimumStaff}",
                StatusText = aggregate.StatusText
            });
        }
    }
}

public class DashboardIssue
{
    public string Severity { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Route { get; set; } = "Dashboard";
    public int? EntityId { get; set; }
    public DateTime? Date { get; set; }
}

public class DashboardOrderRow
{
    public string OrderNumber { get; set; } = string.Empty;
    public string Product { get; set; } = string.Empty;
    public string WorkstationName { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public string RunText { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string CoverageText { get; set; } = string.Empty;
    public string CoverageStatus { get; set; } = string.Empty;
}

public class DashboardWorkstationRow
{
    public string WorkstationName { get; set; } = string.Empty;
    public string Area { get; set; } = string.Empty;
    public int OrderCount { get; set; }
    public int OpenOrderCount { get; set; }
    public string CoverageText { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
}

public class DashboardRootStaffingRow
{
    public string RootName { get; set; } = string.Empty;
    public string RootType { get; set; } = string.Empty;
    public int WorkstationCount { get; set; }
    public int PlannedStaff { get; set; }
    public int MinimumStaff { get; set; }
    public int OptimalStaff { get; set; }
    public string CoverageText { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
}
