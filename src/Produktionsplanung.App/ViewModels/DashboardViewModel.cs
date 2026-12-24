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

    /// <summary>
    /// Konfliktzentrale (V6): Hinweise gruppiert nach oberster Ebene
    /// (Station/Linie/Team, sonst „Allgemein“), kritisch zuerst.
    /// <see cref="VisibleIssueRows"/> ist die flache Anzeige (Gruppenkopf
    /// plus eingerückte Einträge) nach Schweregrad-Filter, Aufklapp-Zustand
    /// und Top-Anzeige; <see cref="Issues"/> bleibt die volle Liste für
    /// Zähler und Handlungsbedarf-Ampel.
    /// </summary>
    public ObservableCollection<DashboardIssueRow> VisibleIssueRows { get; } = new();
    private List<DashboardIssueGroup<DashboardIssue>> issueGroups = new();
    private readonly HashSet<string> issueExpandedOverrides = new();
    private readonly HashSet<string> issueCollapsedOverrides = new();

    [ObservableProperty] private string issueSeverityFilter = DashboardOverview.IssueFilterAll;
    [ObservableProperty] private bool showAllIssueGroups;
    [ObservableProperty] private int warningProblems;
    [ObservableProperty] private string conflictCountText = string.Empty;

    public bool IsIssueFilterAll
    {
        get => IssueSeverityFilter == DashboardOverview.IssueFilterAll;
        set { if (value) IssueSeverityFilter = DashboardOverview.IssueFilterAll; }
    }
    public bool IsIssueFilterCritical
    {
        get => IssueSeverityFilter == DashboardOverview.IssueFilterCritical;
        set { if (value) IssueSeverityFilter = DashboardOverview.IssueFilterCritical; }
    }
    public bool IsIssueFilterWarnings
    {
        get => IssueSeverityFilter == DashboardOverview.IssueFilterWarnings;
        set { if (value) IssueSeverityFilter = DashboardOverview.IssueFilterWarnings; }
    }

    public bool ShowAllIssueGroupsButton =>
        issueGroups.Count > DashboardOverview.DefaultVisibleIssueGroups;
    public string ShowAllIssueGroupsText => ShowAllIssueGroups
        ? "Weniger anzeigen"
        : $"Alle anzeigen ({issueGroups.Count} Gruppen)";
    public bool ShowIssueFilterEmpty => OpenProblems > 0 && issueGroups.Count == 0;
    public ObservableCollection<DashboardOrderRow> TodayOrders { get; } = new();

    /// <summary>
    /// Aufklappbare Besetzungsansicht (V5): eine Ansicht statt Oberste-Ebene-
    /// Karte plus Arbeitsplatzstatus-Grid. <see cref="StaffingRoots"/> ist
    /// der volle Baum für Kennzahlen, <see cref="VisibleStaffingRows"/> die
    /// flache Anzeige nach Aufklapp-Zustand und „Nur Probleme“-Filter.
    /// </summary>
    public List<WorkstationStaffingNode> StaffingRoots { get; private set; } = new();
    public ObservableCollection<DashboardStaffingRow> VisibleStaffingRows { get; } = new();

    // Vom Nutzer geänderte Aufklapp-Zustände (pro Nutzer gespeichert);
    // alles andere folgt dem Standard: Problem-Ebenen auf, OK-Ebenen zu.
    private readonly HashSet<int> staffingExpandedOverrides = new();
    private readonly HashSet<int> staffingCollapsedOverrides = new();

    /// <summary>Profil-Begriff für Arbeitsplätze, z. B. „Stationen &amp; Zimmer“.</summary>
    [ObservableProperty] private string workplacesLabel = IndustryProfiles.Current.WorkplacesLabel;

    /// <summary>Produktionsinhalte (Chargen, Aufträge, Läufe) nur im Produktionsprofil.</summary>
    [ObservableProperty] private bool showProductionModules = true;
    public bool ShowNonProductionOverview => !ShowProductionModules;

    [ObservableProperty] private string dashboardSubtitle = string.Empty;

    // Klare Struktur (V11): Kopfzeile mit Datum, Profil und einem Satz zum
    // wichtigsten Status; „Mehr anzeigen“ standardmässig eingeklappt;
    // „Erste Schritte“-Checkliste für neue Nutzer.
    [ObservableProperty] private string headerLine = string.Empty;
    [ObservableProperty] private string statusSentence = string.Empty;
    [ObservableProperty] private bool moreSectionsExpanded;
    private bool moreSectionsInitialized;
    public ObservableCollection<FirstStepItem> FirstStepItems { get; } = new();
    [ObservableProperty] private bool showFirstSteps;
    [ObservableProperty] private string firstStepsProgress = string.Empty;
    [ObservableProperty] private string firstStepsTitle = "Erste Schritte";
    [ObservableProperty] private string conflictSubtitle = string.Empty;

    // Branchen-Texte ohne fremde Begriffe (V16).
    public string StaffingHint => IndustryProfiles.Current.Id switch
    {
        IndustryProfiles.HospitalId => "Station aufklappen für Zimmer und Betten darunter. Zahlen zählen den ganzen Teilbaum, Problem-Ebenen sind standardmässig offen.",
        IndustryProfiles.OfficeId => "Team aufklappen für Arbeitsplätze und Räume darunter. Zahlen zählen den ganzen Teilbaum, Problem-Ebenen sind standardmässig offen.",
        _ => "Linie aufklappen für Maschinen und Anlagen darunter. Zahlen zählen den ganzen Teilbaum, Problem-Ebenen sind standardmässig offen."
    };
    public string EmptyStaffingText =>
        $"Noch keine {StationSetup.RootLabel(IndustryProfiles.Current.Id)} vorhanden. Erstellen Sie die erste Einheit mit Ihren eigenen Vorgaben.";
    public string CreateStationLabel =>
        $"{StationSetup.RootLabel(IndustryProfiles.Current.Id)} erstellen";
    public string MoreSectionsHeader => ShowProductionModules
        ? "Mehr anzeigen: Produktion, Chargen, Aufträge und Datensicherung"
        : "Mehr anzeigen: Übergaben, Abwesenheiten und Datensicherung";
    /// <summary>Rollen-Hinweis: Planungs-Buttons nur für Planer/Admin (V16).</summary>
    public bool CanPlan => SessionService.IsPlannerOrAdmin;
    public string RoleHint => CanPlan
        ? string.Empty
        : "Nur Ansicht: Planen und Ändern ist Planern und Administratoren vorbehalten.";

    /// <summary>„Nur Probleme“ in den Besetzungslisten; im Dashboard standardmässig an.</summary>
    [ObservableProperty] private bool onlyProblems = true;
    private bool onlyProblemsInitialized;

    public bool ShowStaffingNoProblems =>
        OnlyProblems && StaffingRoots.Count > 0 && VisibleStaffingRows.Count == 0;
    public bool ShowStaffingEmpty => StaffingRoots.Count == 0;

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
        var preferences = AppSettingsService.LoadCurrentUserPreferences();
        OnlyProblems = preferences.DashboardOnlyProblems;
        foreach (var id in preferences.DashboardStaffingExpandedIds)
            staffingExpandedOverrides.Add(id);
        foreach (var id in preferences.DashboardStaffingCollapsedIds)
            staffingCollapsedOverrides.Add(id);
        onlyProblemsInitialized = true;
        MoreSectionsExpanded = preferences.DashboardMoreExpanded;
        moreSectionsInitialized = true;
        Load();
    }

    partial void OnMoreSectionsExpandedChanged(bool value)
    {
        if (moreSectionsInitialized)
            AppSettingsService.UpdateCurrentUserPreferences(
                preferences => preferences.DashboardMoreExpanded = value);
    }

    [RelayCommand]
    private void DismissFirstSteps()
    {
        AppSettingsService.UpdateCurrentUserPreferences(
            preferences => preferences.FirstStepsDismissed = true);
        ShowFirstSteps = false;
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

    private void ApplyProblemFilter() => RebuildVisibleStaffingRows();

    partial void OnIssueSeverityFilterChanged(string value)
    {
        ShowAllIssueGroups = false;
        RebuildIssueRows();
        OnPropertyChanged(nameof(IsIssueFilterAll));
        OnPropertyChanged(nameof(IsIssueFilterCritical));
        OnPropertyChanged(nameof(IsIssueFilterWarnings));
    }

    partial void OnShowAllIssueGroupsChanged(bool value) => RebuildIssueRows();

    private bool IsIssueGroupExpanded(DashboardIssueGroup<DashboardIssue> group)
    {
        if (issueCollapsedOverrides.Contains(group.Key))
            return false;
        if (issueExpandedOverrides.Contains(group.Key))
            return true;
        // Standard: Gruppen mit kritischen Einträgen offen, reine
        // Warnungs-Gruppen eingeklappt (Kopf mit Zähler bleibt sichtbar).
        return group.HasCritical;
    }

    private void RebuildIssueRows()
    {
        issueGroups = DashboardOverview.GroupIssues(
            Issues, x => x.Severity, x => x.GroupKey, x => x.GroupTitle,
            IssueSeverityFilter);
        VisibleIssueRows.Clear();
        var visibleGroups = ShowAllIssueGroups
            ? issueGroups
            : issueGroups.Take(DashboardOverview.DefaultVisibleIssueGroups).ToList();
        foreach (var group in visibleGroups)
        {
            var expanded = IsIssueGroupExpanded(group);
            VisibleIssueRows.Add(DashboardIssueRow.Header(group, expanded));
            if (!expanded)
                continue;
            foreach (var issue in group.Items)
                VisibleIssueRows.Add(DashboardIssueRow.Entry(group.Key, issue));
        }
        OnPropertyChanged(nameof(ShowAllIssueGroupsButton));
        OnPropertyChanged(nameof(ShowAllIssueGroupsText));
        OnPropertyChanged(nameof(ShowIssueFilterEmpty));
    }

    [RelayCommand]
    private void ToggleIssueGroup(DashboardIssueRow? row)
    {
        if (row is null || !row.IsHeader)
            return;
        if (row.IsExpanded)
        {
            issueExpandedOverrides.Remove(row.GroupKey);
            issueCollapsedOverrides.Add(row.GroupKey);
        }
        else
        {
            issueCollapsedOverrides.Remove(row.GroupKey);
            issueExpandedOverrides.Add(row.GroupKey);
        }
        RebuildIssueRows();
    }

    [RelayCommand]
    private void ToggleShowAllIssueGroups() => ShowAllIssueGroups = !ShowAllIssueGroups;

    private bool IsStaffingNodeExpanded(WorkstationStaffingNode node)
    {
        if (staffingCollapsedOverrides.Contains(node.WorkstationId))
            return false;
        if (staffingExpandedOverrides.Contains(node.WorkstationId))
            return true;
        return DashboardOverview.ShouldExpandByDefault(node);
    }

    private void RebuildVisibleStaffingRows()
    {
        VisibleStaffingRows.Clear();
        foreach (var node in DashboardOverview.FlattenStaffingTree(
                     StaffingRoots, OnlyProblems, IsStaffingNodeExpanded))
        {
            VisibleStaffingRows.Add(new DashboardStaffingRow(
                node, IsStaffingNodeExpanded(node)));
        }

        OnPropertyChanged(nameof(ShowStaffingNoProblems));
        OnPropertyChanged(nameof(ShowStaffingEmpty));
    }

    private void SaveStaffingExpansionOverrides() =>
        AppSettingsService.UpdateCurrentUserPreferences(preferences =>
        {
            preferences.DashboardStaffingExpandedIds =
                staffingExpandedOverrides.OrderBy(x => x).ToList();
            preferences.DashboardStaffingCollapsedIds =
                staffingCollapsedOverrides.OrderBy(x => x).ToList();
        });

    [RelayCommand]
    private void ToggleStaffingNode(DashboardStaffingRow? row)
    {
        if (row is null || !row.HasChildren)
            return;
        var id = row.WorkstationId;
        if (row.IsExpanded)
        {
            staffingExpandedOverrides.Remove(id);
            staffingCollapsedOverrides.Add(id);
        }
        else
        {
            staffingCollapsedOverrides.Remove(id);
            staffingExpandedOverrides.Add(id);
        }
        SaveStaffingExpansionOverrides();
        RebuildVisibleStaffingRows();
    }

    [RelayCommand]
    private void ExpandAllStaffing() => SetAllStaffingExpanded(expanded: true);

    [RelayCommand]
    private void CollapseAllStaffing() => SetAllStaffingExpanded(expanded: false);

    private void SetAllStaffingExpanded(bool expanded)
    {
        void Visit(WorkstationStaffingNode node)
        {
            if (node.HasChildren)
            {
                if (expanded)
                {
                    staffingCollapsedOverrides.Remove(node.WorkstationId);
                    staffingExpandedOverrides.Add(node.WorkstationId);
                }
                else
                {
                    staffingExpandedOverrides.Remove(node.WorkstationId);
                    staffingCollapsedOverrides.Add(node.WorkstationId);
                }
            }
            foreach (var child in node.Children)
                Visit(child);
        }

        foreach (var root in StaffingRoots)
            Visit(root);
        SaveStaffingExpansionOverrides();
        RebuildVisibleStaffingRows();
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
        HeaderLine = $"{today:dddd, dd.MM.yyyy} · {profile.DisplayName}";

        using var db = new AppDbContext();
        if (ShowProductionModules)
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
            .Include(x => x.Workstation)
            .Where(x => x.Date.Date == today)
            .ToList()
            .Where(x => IndustryScope.IsVisible(x.Workstation.IndustryProfileId))
            .Select(x => x.EmployeeId)
            .Distinct()
            .ToList();

        ActiveEmployees = activeEmployeeIds.Count;
        AbsentEmployees = absentEmployeeIds.Count(x => activeEmployeeIds.Contains(x));
        AvailableEmployees = Math.Max(0, ActiveEmployees - AbsentEmployees);
        PlannedEmployees = plannedEmployeeIds.Count(x => activeEmployeeIds.Contains(x));

        var runSlots = !ShowProductionModules
            ? new List<ProductionRunSlot>()
            : db.ProductionRunSlots.AsNoTracking()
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
        RunningOrders = ShowProductionModules
            ? db.ProductionOrders.Count(x => x.Status == "Läuft") : 0;
        var utcStart = today.ToUniversalTime();
        var utcEnd = today.AddDays(1).ToUniversalTime();
        CompletedOrdersToday = ShowProductionModules
            ? db.ProductionOrders.Count(x => x.Status == "Abgeschlossen" && x.CompletedAtUtc >= utcStart && x.CompletedAtUtc < utcEnd)
            : 0;

        var coverage = ShowProductionModules
            ? ProductionOrderCoverageService.Load(today, today)
            : new List<ProductionOrderCoverageRow>();
        UnderstaffedOrders = coverage.Count(x => x.CoverageStatus == "Unterbesetzt");

        // Besetzungs-Baum einmal aggregieren: Grundlage für die
        // aufklappbare Besetzungsansicht und – ausserhalb der Produktion –
        // für die Besetzungs-Kachel (dort gibt es keine Auftragsabdeckung).
        // Produktions-Infos (Läufe/Abdeckung je Arbeitsplatz) fliessen nur
        // im Produktionsprofil in die Knoten ein.
        var productionInfo = ShowProductionModules
            ? BuildProductionInfo(db, runSlots, coverage)
            : null;
        StaffingRoots = LoadStaffingTree(db, today, productionInfo)
            .OrderBy(x => WorkstationHierarchy.StaffingStatusRank(x.StatusText))
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var rootAggregates = StaffingRoots
            .Select(root => new WorkstationRootStaffing
            {
                RootWorkstationId = root.WorkstationId,
                RootName = root.Name,
                RootType = root.Type,
                WorkstationCount = root.WorkstationCount,
                PlannedStaff = root.PlannedStaff,
                MinimumStaff = root.MinimumStaff,
                OptimalStaff = root.OptimalStaff,
                MaximumStaff = root.MaximumStaff,
                StatusText = root.StatusText
            })
            .ToList();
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

        var visibleHandovers = db.ShiftHandovers.AsNoTracking()
            .Include(x => x.Workstation)
            .Where(x => x.Status != "Erledigt")
            .ToList()
            .Where(x => x.Workstation is null ||
                        IndustryScope.IsVisible(x.Workstation.IndustryProfileId))
            .ToList();
        OpenHandovers = visibleHandovers.Count;
        CriticalHandovers = visibleHandovers.Count(x => x.Priority == "Kritisch");

        var allWorkstations = IndustryScope.Visible(db.Workstations).AsNoTracking().ToList();
        var pathLookup = WorkstationHierarchy.BuildPathLookup(allWorkstations);
        var rootLookup = WorkstationHierarchy.BuildRootLookup(allWorkstations);
        UpdateBackupStatus();
        BuildIssues(db, today, activeEmployeeIds, absentEmployeeIds, coverage, runSlots, pathLookup, rootLookup, rootAggregates);
        if (ShowProductionModules)
        {
            BuildOrders(runSlots, coverage, pathLookup);
        }
        else
        {
            // Produktionslisten bleiben leer und ausgeblendet; die Daten
            // selbst werden nicht angefasst.
            TodayOrders.Clear();
        }

        OpenProblems = Issues.Count;
        CriticalProblems = Issues.Count(x => x.Severity == "Rot");
        WarningProblems = OpenProblems - CriticalProblems;
        ConflictCountText = $"{CriticalProblems} kritisch · {WarningProblems} Warnungen";
        ShowAllIssueGroups = false;
        RebuildIssueRows();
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
        StatusSentence = DashboardSections.StatusSentence(
            CriticalProblems, OpenProblems, UnderstaffedRoots, PersonnelCoveragePercent);
        UpdateFirstSteps(db, profile);
        ApplyProblemFilter();
        LastUpdatedText = $"Aktualisiert: {DateTime.Now:HH:mm}";
    }

    private void UpdateFirstSteps(AppDbContext db, IndustryProfile profile)
    {
        var preferences = AppSettingsService.LoadCurrentUserPreferences();
        var state = FirstSteps.Build(
            hasStations: IndustryScope.Visible(db.Workstations).Any(x => x.ParentWorkstationId == null && x.IsActive),
            hasEmployees: db.Employees.Any(x => x.IsActive),
            hasShifts: IndustryScope.Visible(db.Shifts).Any(),
            hasAssignments: db.PlanningAssignments.AsNoTracking()
                .Include(x => x.Workstation)
                .AsEnumerable()
                .Any(x => IndustryScope.IsVisible(x.Workstation.IndustryProfileId)),
            dismissed: preferences.FirstStepsDismissed,
            rootLabel: StationSetup.RootLabel(profile.Id));
        FirstStepItems.Clear();
        foreach (var item in state.Items)
            FirstStepItems.Add(item);
        ShowFirstSteps = state.ShowChecklist;
        FirstStepsProgress = state.ProgressText;
        FirstStepsTitle = $"Erste Schritte · {state.ProgressText}";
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
        IReadOnlyDictionary<int, string> pathLookup,
        IReadOnlyDictionary<int, WorkstationRootRef> rootLookup,
        IReadOnlyList<WorkstationRootStaffing> rootAggregates)
    {
        Issues.Clear();

        // Gruppe der Konfliktzentrale = oberste Ebene des Arbeitsplatzes;
        // ohne Arbeitsplatz „Allgemein“ (Standardwerte von DashboardIssue).
        (string Key, string Title) GroupFor(int? workstationId) =>
            workstationId is int id && rootLookup.TryGetValue(id, out var root)
                ? ($"root:{root.RootWorkstationId}", root.RootName)
                : (DashboardOverview.GeneralIssueGroupKey,
                   DashboardOverview.GeneralIssueGroupTitle);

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
            var coverageGroup = GroupFor(row.WorkstationId);
            Issues.Add(new DashboardIssue
            {
                Severity = "Rot",
                GroupKey = coverageGroup.Key,
                GroupTitle = coverageGroup.Title,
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
            .ToList()
            .Where(x => IndustryScope.IsVisible(x.Workstation.IndustryProfileId))
            .ToList();

        foreach (var assignment in todayAssignments)
        {
            var assignmentGroup = GroupFor(assignment.WorkstationId);
            if (absentEmployeeIds.Contains(assignment.EmployeeId))
            {
                Issues.Add(new DashboardIssue
                {
                    Severity = "Rot",
                    GroupKey = assignmentGroup.Key,
                    GroupTitle = assignmentGroup.Title,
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
                    GroupKey = assignmentGroup.Key,
                    GroupTitle = assignmentGroup.Title,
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
                    GroupKey = assignmentGroup.Key,
                    GroupTitle = assignmentGroup.Title,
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
                var overdueGroup = GroupFor(order.WorkstationId);
                Issues.Add(new DashboardIssue
                {
                    Severity = "Gelb",
                    GroupKey = overdueGroup.Key,
                    GroupTitle = overdueGroup.Title,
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
                var problemGroup = GroupFor(order.WorkstationId);
                Issues.Add(new DashboardIssue
                {
                    Severity = "Rot",
                    GroupKey = problemGroup.Key,
                    GroupTitle = problemGroup.Title,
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
            .ToList()
            .Where(x => x.Workstation is null ||
                        IndustryScope.IsVisible(x.Workstation.IndustryProfileId))
            .Take(8)
            .ToList();

        foreach (var handover in criticalHandovers)
        {
            var handoverGroup = GroupFor(handover.WorkstationId);
            Issues.Add(new DashboardIssue
            {
                Severity = "Rot",
                GroupKey = handoverGroup.Key,
                GroupTitle = handoverGroup.Title,
                Title = $"Kritische Schichtübergabe · {handover.Subject}",
                Message = $"{(handover.WorkstationId is int handoverWorkstationId ? WorkstationHierarchy.PathOrName(pathLookup, handoverWorkstationId, handover.Workstation?.Name ?? "Ohne Arbeitsplatz") : "Ohne Arbeitsplatz")} · {handover.FromShift?.Name ?? "Ohne Schicht"} → {handover.ToShift?.Name ?? "Ohne Schicht"} · {handover.HandoverDate:dd.MM.yyyy}",
                Route = "ShiftHandover",
                EntityId = handover.Id
            });
        }

        // Branchen-Regeln (V8/V10): Mindestbesetzung Station/Team, Pikett und
        // Ruhezeit (Spital), Homeoffice-Anteil (Büro). Nur Warnungen. Die
        // selbst definierten Stations-Vorgaben (Pikett nötig, kritisch,
        // Ruhezeit, Betriebstage) steuern die Prüfung je Station.
        var stationSettings = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Where(x => x.ParentWorkstationId == null)
            .ToDictionary(x => x.Id);
        var shiftNames = IndustryScope.Visible(db.Shifts).AsNoTracking()
            .ToDictionary(x => x.Id, x => x.Name);
        var visibleQualificationIds = IndustryScope.Visible(db.Qualifications)
            .AsNoTracking().Select(x => x.Id).ToHashSet();
        var qualificationsByEmployee = db.EmployeeQualifications.AsNoTracking()
            .Where(x => visibleQualificationIds.Contains(x.QualificationId))
            .ToList()
            .GroupBy(x => x.EmployeeId)
            .ToDictionary(x => x.Key, x => x.Select(q => q.QualificationId).ToList());
        var ruleAssignments = db.PlanningAssignments.AsNoTracking()
            .Include(x => x.Employee)
            .Include(x => x.Workstation)
            .Include(x => x.Shift)
            .Where(x => x.Date.Date >= today.AddDays(-1) && x.Date.Date <= today.AddDays(1)
                        && activeEmployeeIds.Contains(x.EmployeeId))
            .ToList()
            .Where(x => IndustryScope.IsVisible(x.Workstation.IndustryProfileId))
            .Select(x => new IndustryRuleAssignment(
                x.EmployeeId,
                $"{x.Employee.LastName}, {x.Employee.FirstName}",
                x.Date, x.StartTime, x.EndTime, x.Shift?.Name,
                x.WorkstationId, x.Workstation.Type,
                rootLookup.TryGetValue(x.WorkstationId, out var assignmentRoot)
                    ? assignmentRoot.RootWorkstationId
                    : x.WorkstationId,
                qualificationsByEmployee.TryGetValue(x.EmployeeId, out var qualificationIds)
                    ? qualificationIds
                    : Array.Empty<int>()))
            .ToList();
        var handoverWorkstationIdsToday = db.ShiftHandovers.AsNoTracking()
            .Where(x => x.HandoverDate.Date == today && x.WorkstationId != null)
            .Select(x => x.WorkstationId!.Value)
            .ToHashSet();
        var ruleRoots = rootAggregates
            .Select(x =>
            {
                stationSettings.TryGetValue(x.RootWorkstationId, out var station);
                return new IndustryRuleRoot(
                    x.RootWorkstationId,
                    station is null ? x.RootName : station.DisplayLabel,
                    x.PlannedStaff, x.MinimumStaff,
                    RequiresOnCall: station?.RequiresOnCall ?? false,
                    MinimumCritical: station?.MinimumStaffCritical ?? true,
                    RestHours: station is not null && station.RestHours > 0
                        ? station.RestHours
                        : IndustryRules.MinimumRestHours,
                    OperatingDaysMask: station?.OperatingDaysMask ?? StationSetup.AllDaysMask,
                    OnCallShiftName: station?.OnCallShiftId is int onCallShiftId &&
                                     shiftNames.TryGetValue(onCallShiftId, out var onCallName)
                        ? onCallName
                        : null,
                    QualificationRequirements: station is null
                        ? null
                        : StationSetup.ParseRequirements(station.StaffingRequirementsJson)
                            .Qualifications
                            .Where(q => visibleQualificationIds.Contains(q.QualificationId))
                            .ToList(),
                    RequiresHandover: station?.RequiresHandover ?? false,
                    HasHandoverToday: handoverWorkstationIdsToday.Contains(x.RootWorkstationId));
            })
            .ToList();
        foreach (var issue in IndustryRules.Evaluate(
                     IndustryProfiles.Current.Id, today, ruleRoots, ruleAssignments))
        {
            var issueGroup = GroupFor(issue.WorkstationId);
            Issues.Add(new DashboardIssue
            {
                Severity = issue.Severity,
                GroupKey = issueGroup.Key,
                GroupTitle = issueGroup.Title,
                Title = issue.Title,
                Message = issue.Message,
                Route = "DayPlanning",
                Date = today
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

    /// <summary>
    /// Produktions-Info je Arbeitsplatz (Läufe heute, Abdeckung, Lauf-Status)
    /// wie früher im Arbeitsplatzstatus-Grid; fliesst in die Knoten der
    /// Besetzungsansicht ein und wird dort je Teilbaum aggregiert.
    /// </summary>
    private static Dictionary<int, WorkstationProductionInfo> BuildProductionInfo(
        AppDbContext db,
        List<ProductionRunSlot> runSlots,
        List<ProductionOrderCoverageRow> coverage)
    {
        var coverageBySlot = coverage
            .Where(x => x.RunSlotId > 0)
            .ToDictionary(x => x.RunSlotId);
        var activeWorkstations = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Where(x => x.IsActive)
            .ToList();

        var result = new Dictionary<int, WorkstationProductionInfo>();
        foreach (var workstation in activeWorkstations)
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

            result[workstation.Id] = new WorkstationProductionInfo(
                workstationSlots.Count, openSlots.Count, planned, required, status);
        }
        return result;
    }

    private static List<WorkstationStaffingNode> LoadStaffingTree(
        AppDbContext db,
        DateTime today,
        IReadOnlyDictionary<int, WorkstationProductionInfo>? productionInfo)
    {
        var activeWorkstations = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Where(x => x.IsActive)
            .ToList();
        var todayAssignments = db.PlanningAssignments.AsNoTracking()
            .Where(x => x.Date.Date == today)
            .Select(x => new { x.WorkstationId, x.EmployeeId })
            .ToList()
            .Select(x => (x.WorkstationId, x.EmployeeId));

        return WorkstationHierarchy.AggregateStaffingTree(
            activeWorkstations, todayAssignments, productionInfo);
    }
}

public class DashboardIssue
{
    public string Severity { get; set; } = string.Empty;

    /// <summary>Gruppe der Konfliktzentrale (oberste Ebene oder „Allgemein“, V6).</summary>
    public string GroupKey { get; set; } = DashboardOverview.GeneralIssueGroupKey;
    public string GroupTitle { get; set; } = DashboardOverview.GeneralIssueGroupTitle;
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

/// <summary>
/// Anzeige-Zeile der aufklappbaren Besetzungsansicht (V5): ein Knoten des
/// Besetzungs-Baums mit Aufklapp-Zustand und Einrückung je Ebene.
/// </summary>
public sealed class DashboardStaffingRow
{
    public DashboardStaffingRow(WorkstationStaffingNode node, bool isExpanded)
    {
        Node = node;
        IsExpanded = isExpanded;
    }

    public WorkstationStaffingNode Node { get; }
    public bool IsExpanded { get; }

    public int WorkstationId => Node.WorkstationId;
    public string Name => Node.Name;
    public string Type => Node.Type;
    public string Area => Node.Area;
    public string Path => Node.Path;
    public int Level => Node.Level;
    public bool HasChildren => Node.HasChildren;
    public int WorkstationCount => Node.WorkstationCount;
    public int PlannedStaff => Node.PlannedStaff;
    public int MinimumStaff => Node.MinimumStaff;
    public int OptimalStaff => Node.OptimalStaff;
    public string StatusText => Node.StatusText;
    public string CoverageText => $"{Node.PlannedStaff}/{Node.MinimumStaff}";

    /// <summary>Läufe heute inkl. Unterebenen (nur Produktionsprofil sichtbar).</summary>
    public int OrderCount => Node.OrderCount;
    public string ProductionCoverageText => Node.OpenOrderCount == 0
        ? "—"
        : $"{Node.ProductionPlannedStaff}/{Node.ProductionRequiredStaff}";
    public string ProductionStatusText => Node.ProductionStatusText;

    /// <summary>Einrückung je Ebene in Pixeln für die Baum-Anzeige.</summary>
    public double IndentWidth => Level * 22;

    public string ToggleGlyph => !HasChildren ? string.Empty : IsExpanded ? "▾" : "▸";

    /// <summary>Pfad nur unterhalb der obersten Ebene als Unterzeile zeigen.</summary>
    public bool ShowPath => Level > 0 && !string.IsNullOrWhiteSpace(Path);

    /// <summary>
    /// Explizite Vererbung: an übergeordneten Ebenen geplante Personen als
    /// Unterzeile, damit klar ist, dass sie für die oberste Ebene zählen,
    /// nicht für den Bedarf dieses Knotens.
    /// </summary>
    public string InheritanceText => Node.InheritanceText;
    public bool ShowInheritance => !string.IsNullOrWhiteSpace(InheritanceText);
}

/// <summary>
/// Anzeige-Zeile der gruppierten Konfliktzentrale (V6): entweder ein
/// Gruppenkopf („Station A: 3 Probleme (2 kritisch)“, aufklappbar) oder
/// ein eingerückter Hinweis darunter.
/// </summary>
public sealed class DashboardIssueRow
{
    private DashboardIssueRow(
        string groupKey, bool isHeader, bool isExpanded,
        string headerText, DashboardIssue? issue)
    {
        GroupKey = groupKey;
        IsHeader = isHeader;
        IsExpanded = isExpanded;
        HeaderText = headerText;
        Issue = issue;
    }

    public static DashboardIssueRow Header(
        DashboardIssueGroup<DashboardIssue> group, bool isExpanded) =>
        new(group.Key, isHeader: true, isExpanded, group.HeaderText, issue: null);

    public static DashboardIssueRow Entry(string groupKey, DashboardIssue issue) =>
        new(groupKey, isHeader: false, isExpanded: false, string.Empty, issue);

    public string GroupKey { get; }
    public bool IsHeader { get; }
    public bool IsIssue => !IsHeader;
    public bool IsExpanded { get; }
    public string HeaderText { get; }
    public DashboardIssue? Issue { get; }

    public string ToggleGlyph => IsExpanded ? "▾" : "▸";
    public string Severity => Issue?.Severity ?? string.Empty;
    public string Title => Issue?.Title ?? string.Empty;
    public string Message => Issue?.Message ?? string.Empty;
}
