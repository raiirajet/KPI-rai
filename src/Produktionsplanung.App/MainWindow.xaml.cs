using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Produktionsplanung.App.Services;
using Produktionsplanung.App.ViewModels;
using Produktionsplanung.App.Views;

namespace Produktionsplanung.App;

public partial class MainWindow : Window
{
    private static string BaseWindowTitle => IndustryProfiles.Current.Id switch
    {
        IndustryProfiles.HospitalId => "SolutionCompakt – Spital- & Dienstplanung",
        IndustryProfiles.OfficeId => "SolutionCompakt – Büro- & Personalplanung",
        _ => "SolutionCompakt – Produktions- & Personalplanung"
    };
    private readonly Stack<NavigationEntry> navigationHistory = new();
    private NavigationEntry? currentNavigation;
    private EmployeeQuickCardWindow? employeeQuickCardWindow;
    private bool sidebarCollapsed;
    private bool overviewGroupCollapsed;
    private bool planningGroupCollapsed;
    private bool peopleGroupCollapsed;
    private bool operationsGroupCollapsed;
    private bool productionGroupCollapsed;
    private bool systemGroupCollapsed;
    private readonly DispatcherTimer inactivityTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer messageTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer licenseTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly HashSet<int> deferredMessageIds = new();
    private MessageCenterWindow? messageCenterWindow;
    private AppTourWindow? appTourWindow;
    private bool messagePopupOpen;
    private DateTime lastActivityUtc = DateTime.UtcNow;
    private bool sessionLocked;
    private bool updatingIndustryProfileCombo;
    private bool licenseCheckRunning;
    private bool licenseBlocked;
    private readonly List<Window> licenseDisabledWindows = new();
    private List<DashboardIssue> notificationIssues = new();

    public MainWindow()
    {
        InitializeComponent();
        ApplyRolePermissions();

        var preferences = AppSettingsService.LoadCurrentUserPreferences();
        CurrentPageHint.Visibility = preferences.ShowContextHints ? Visibility.Visible : Visibility.Collapsed;
        overviewGroupCollapsed = preferences.OverviewGroupCollapsed;
        planningGroupCollapsed = preferences.PlanningGroupCollapsed;
        // Alte Gruppe „Stammdaten & Personal“ geht in „Personal“ auf (V11).
        peopleGroupCollapsed = preferences.PeopleGroupCollapsed ||
                               preferences.MasterDataGroupCollapsed;
        operationsGroupCollapsed = preferences.OperationsGroupCollapsed;
        productionGroupCollapsed = preferences.ProductionGroupCollapsed;
        systemGroupCollapsed = preferences.SystemGroupCollapsed;
        SetSidebarCollapsed(preferences.SidebarCollapsed, persist: false);
        ApplyIndustryProfile();
        ApplyDesignPreferences(preferences);
        RefreshCompanyLogo();

        inactivityTimer.Tick += InactivityTimer_Tick;
        inactivityTimer.Start();
        messageTimer.Tick += MessageTimer_Tick;
        messageTimer.Start();
        licenseTimer.Tick += LicenseTimer_Tick;
        licenseTimer.Start();
        ApplyLicensePresentation();
        InputManager.Current.PreProcessInput += InputManager_PreProcessInput;
        Closing += MainWindow_Closing;
        if (FirebaseCompanyClient.Enabled)
        {
            CloudSyncButton.Visibility = Visibility.Visible;
            void RefreshCloudStatus() => Dispatcher.InvokeAsync(() => { CloudSyncButton.Content = FirebaseCompanySync.Status; CloudSyncButton.ToolTip = "Synchronisation und Konflikte öffnen"; });
            void ReloadCloudData() => Dispatcher.InvokeAsync(() =>
            { if (!CloudEditBaseline.HasDrafts && !(ContentHost.Content is IUnsavedChangesAware aware && aware.HasUnsavedChanges)) ReloadFirebaseViews(); });
            void RevokeCloudAccess() => Dispatcher.InvokeAsync(() =>
            { if (!IsLoaded) return; ApplyRuntimeLicenseGate(new(false, false, 0, "cloud-login", FirebaseCompanyClient.Profile?.LicenseValidUntilUtc, "Der Firmenzugang wurde geändert oder gesperrt. Bitte erneut anmelden. Offene Eingaben bleiben erhalten.")); });
            FirebaseCompanySync.AccessRevoked += RevokeCloudAccess;
            FirebaseCompanySync.DataApplied += ReloadCloudData;
            FirebaseCompanySync.Changed += RefreshCloudStatus;
            Closed += (_, _) => { FirebaseCompanySync.Changed -= RefreshCloudStatus; FirebaseCompanySync.DataApplied -= ReloadCloudData; FirebaseCompanySync.AccessRevoked -= RevokeCloudAccess; };
        }
        Closed += MainWindow_Closed;
        Loaded += MainWindow_Loaded;

        Navigate(CreateEntry(NavigationRoute.Dashboard), addToHistory: false);
        RefreshNotifications();
        RefreshPersonalMessages(showPopup: false);
        Dispatcher.BeginInvoke(new Action(() => RefreshPersonalMessages(showPopup: true)), DispatcherPriority.Background);
    }

    private void ApplyRolePermissions()
    {
        var user = SessionService.CurrentUser;
        SessionInfoBlock.Text = user is null ? "Nicht angemeldet" : $"{user.DisplayName} · {user.Role}";
        TopbarUserNameBlock.Text = user?.DisplayName ?? "Nicht angemeldet";
        TopbarRoleBlock.Text = user?.Role ?? "Keine Sitzung";
        TopbarInitialsBlock.Text = GetInitials(user?.DisplayName);
        VersionBlock.Text = $"Version {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0"}";
        var canOperate = SessionService.IsPlannerOrAdmin;
        PlanningCalendarButton.IsEnabled = canOperate; DayPlanningButton.IsEnabled = canOperate; WeekPlanningButton.IsEnabled = canOperate; OnCallCalendarButton.IsEnabled = canOperate; WhatIfPlanningButton.IsEnabled = canOperate;
        WorkTimeCalendarButton.IsEnabled = canOperate; ProductionOrdersButton.IsEnabled = canOperate; ManufacturingControlButton.IsEnabled = canOperate; ProductionActualButton.IsEnabled = canOperate;
        ShiftHandoverButton.IsEnabled = canOperate;
        EmployeesButton.IsEnabled = canOperate; WorkstationsButton.IsEnabled = canOperate;
        AbsencesButton.IsEnabled = canOperate;
        UserAdminButton.IsEnabled = SessionService.IsAdministrator; SettingsButton.IsEnabled = SessionService.IsAdministrator;
    }

    private static string GetInitials(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return "SC";
        var parts = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 1) return parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant();
        return $"{parts[0][0]}{parts[^1][0]}".ToUpperInvariant();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        OnlineAccessSyncService.QueueSync(preservePending: true);

        MaybeShowIndustrySetup();
        var preferences = AppSettingsService.LoadCurrentUserPreferences();
        if (preferences.AppTourLastShownVersion < AppTourCatalog.CurrentVersion)
            _ = Dispatcher.BeginInvoke(new Action(() => StartGuidedTour(automatic: true)), DispatcherPriority.Background);

        var settings = AppSettingsService.Load();
        if (!settings.AutoUpdateEnabled || AppPaths.IsPortableMode)
            return;

        var update = await UpdateService.CheckAsync();
        if (!update.Success || !update.UpdateAvailable || update.LatestVersion is null)
            return;

        var answer = MessageBox.Show(
            this,
            $"Eine neue SolutionCompakt-Version ist verfügbar.\n\nInstalliert: {update.CurrentVersion.ToString(3)}\nNeu: {update.LatestVersion.ToString(3)}\n\nJetzt herunterladen und installieren?",
            "SolutionCompakt Update",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (answer != MessageBoxResult.Yes)
            return;

        try
        {
            IsEnabled = false;
            await UpdateService.DownloadAndLaunchAsync(update);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            IsEnabled = !licenseBlocked;
            MessageBox.Show(
                this,
                "Das Update konnte nicht gestartet werden.\n\n" + ex.Message,
                "SolutionCompakt Update",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void LicenseTimer_Tick(object? sender, EventArgs e)
    {
        if (licenseCheckRunning || SessionService.RequiresRestart) return;
        licenseCheckRunning = true;
        try
        {
            var gate = await LicenseService.EvaluateStartupAsync();
            ApplyLicensePresentation(gate);
            ApplyRuntimeLicenseGate(gate);
        }
        catch (Exception ex)
        {
            ApplyRuntimeLicenseGate(new(false, false, 0, "unknown", null,
                "Lizenzprüfung vorübergehend nicht möglich. " + FriendlyError.Describe(ex)));
        }
        finally { licenseCheckRunning = false; }
    }

    internal void ApplyRuntimeLicenseGate(LicenseGateResult gate, bool showMessage = true)
    {
        if (gate.Allowed)
        {
            if (!licenseBlocked) return;
            licenseBlocked = false;
            foreach (var window in licenseDisabledWindows)
                window.IsEnabled = true;
            licenseDisabledWindows.Clear();
            Title = BaseWindowTitle;
            return;
        }

        var firstBlock = !licenseBlocked;
        licenseBlocked = true;
        foreach (Window window in Application.Current.Windows)
        {
            if (!window.IsEnabled) continue;
            licenseDisabledWindows.Add(window);
            window.IsEnabled = false;
        }
        Title = BaseWindowTitle + " · Lizenzprüfung – Arbeit pausiert";
        if (firstBlock && showMessage)
            MessageBox.Show(this,
                gate.Message + "\n\nDie Arbeit ist pausiert. Offene Eingaben bleiben erhalten. " +
                "Die Lizenz wird automatisch erneut geprüft; nach erfolgreicher Prüfung können Sie weiterarbeiten.",
                "SolutionCompakt – Lizenzprüfung", MessageBoxButton.OK, MessageBoxImage.Warning);
        // Keep the timer running. Never discard open editors by shutting down on a network error.
    }

    private void ApplyLicensePresentation(LicenseGateResult? gate = null)
    {
        bool isTrial;
        if (gate is not null)
        {
            isTrial = gate.Allowed && gate.IsTrial;
        }
        else
        {
            var settings = AppSettingsService.Load();
            var now = DateTime.UtcNow;
            var active = string.Equals(settings.LicenseStatus, "active", StringComparison.OrdinalIgnoreCase) &&
                         settings.LicenseValidUntilUtc is { } validUntil &&
                         validUntil > now;
            var blocking = LicenseService.IsBlockingStatus(settings.LicenseStatus);
            var trialEnd = settings.TrialStartedAtUtc?.AddDays(LicenseService.TrialDays);
            isTrial = !active && !blocking && trialEnd is { } end && end > now;
        }

        LicenseModeBadge.Visibility = isTrial ? Visibility.Visible : Visibility.Collapsed;
        Title = isTrial ? BaseWindowTitle + " · DEMO" : BaseWindowTitle;
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e) => StartGuidedTour();

    /// <summary>V13: Schriftgrösse/Dichte als Skalierung, Logo in der Sidebar.</summary>
    public void ApplyDesignPreferences(UserUiPreferences preferences)
    {
        var scale = ThemeService.UiScale(preferences);
        RootGrid.LayoutTransform = Math.Abs(scale - 1) < 0.001
            ? Transform.Identity
            : new ScaleTransform(scale, scale);
    }

    public void RefreshCompanyLogo()
    {
        var logo = ThemeService.LoadLogo(AppSettingsService.Load().CompanyLogoBase64);
        CompanyLogoImage.Source = logo;
        CompanyLogoImage.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        DefaultBrandLogo.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RefreshContextHelpPreference()
    {
        var preferences = AppSettingsService.LoadCurrentUserPreferences();
        CurrentPageHint.Visibility = preferences.ShowContextHints ? Visibility.Visible : Visibility.Collapsed;
        if (currentNavigation is not null)
            CurrentPageHint.Text = AppTourCatalog.GetContextHint(currentNavigation.ButtonName);
    }

    public void StartGuidedTour(bool automatic = false, bool fromBeginning = false)
    {
        if (!SessionService.IsAuthenticated)
            return;

        var initialIndex = automatic || fromBeginning ? 0 : AppTourCatalog.FindStepIndex(currentNavigation?.ButtonName);
        if (appTourWindow is not null)
        {
            appTourWindow.ShowStepForNavigation(currentNavigation?.ButtonName);
            appTourWindow.Activate();
            return;
        }

        appTourWindow = new AppTourWindow(this, initialIndex, automatic);
        appTourWindow.Closed += (_, _) => appTourWindow = null;
        appTourWindow.Show();
    }

    public void OpenTourArea(string areaKey)
    {
        switch (areaKey)
        {
            case "dashboard":
                Navigate(CreateEntry(NavigationRoute.Dashboard));
                break;
            case "planning":
                if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.PlanningCalendar));
                break;
            case "dayplanning":
                OpenDayPlanning(DateTime.Today);
                break;
            case "weekplanning":
                OpenWeekPlanning();
                break;
            case "oncall":
                if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.OnCallCalendar));
                break;
            case "worktime":
                OpenWorkTimeCalendar();
                break;
            case "whatif":
                OpenWhatIfPlanning();
                break;
            case "orders":
                OpenProductionOrders();
                break;
            case "batches":
                OpenBatchArchive();
                break;
            case "cockpit":
                OpenManufacturingControl();
                break;
            case "actual":
                OpenProductionActual();
                break;
            case "handover":
                OpenShiftHandover();
                break;
            case "analytics":
                Navigate(CreateEntry(NavigationRoute.Analytics));
                break;
            case "articles":
                OpenArticles();
                break;
            case "employees":
                if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Employees));
                break;
            case "workstations":
                if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Workstations));
                break;
            case "absences":
                if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Absences));
                break;
            case "messages":
                MessageButton_Click(this, new RoutedEventArgs());
                break;
            case "notifications":
                NotificationButton_Click(this, new RoutedEventArgs());
                break;
            case "users":
                if (SessionService.IsAdministrator) Navigate(CreateEntry(NavigationRoute.UserAdmin));
                break;
            case "settings":
                OpenSettings();
                break;
        }
    }

    private void ShowDashboard_Click(object sender, RoutedEventArgs e) => Navigate(CreateEntry(NavigationRoute.Dashboard));
    private void ShowPlanningCalendar_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.PlanningCalendar)); }
    private void ShowDayPlanning_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.DayPlanning, date: DateTime.Today)); }
    private void ShowWeekPlanning_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.WeekPlanning)); }
    private void ShowOnCallCalendar_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.OnCallCalendar)); }
    private void ShowWhatIfPlanning_Click(object sender, RoutedEventArgs e) => OpenWhatIfPlanning();
    private void ShowWorkTimeCalendar_Click(object sender, RoutedEventArgs e) => OpenWorkTimeCalendar();
    private void ShowProductionOrders_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ProductionOrders)); }
    private void ShowManufacturingControl_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ManufacturingControl)); }
    private void ShowProductionActual_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ProductionActual)); }
    private void ShowShiftHandover_Click(object sender, RoutedEventArgs e) => OpenShiftHandover();
    private void ShowAnalytics_Click(object sender, RoutedEventArgs e) => Navigate(CreateEntry(NavigationRoute.Analytics));
    private void ShowEmployees_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Employees)); }
    private void ShowWorkstations_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Workstations)); }
    private void ShowAbsences_Click(object sender, RoutedEventArgs e) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Absences)); }
    private void ShowUserAdmin_Click(object sender, RoutedEventArgs e) { if (SessionService.IsAdministrator) Navigate(CreateEntry(NavigationRoute.UserAdmin)); }
    private void ShowSettings_Click(object sender, RoutedEventArgs e) { if (SessionService.IsAdministrator) Navigate(CreateEntry(NavigationRoute.Settings)); }

    public void OpenDayPlanning(DateTime date) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.DayPlanning, date: date.Date)); }
    public void OpenWeekPlanning() { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.WeekPlanning)); }
    public void OpenPlanningCalendar() { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.PlanningCalendar)); }
    public void OpenWhatIfPlanning() { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.WhatIfPlanning)); }
    public void OpenProductionOrders() { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ProductionOrders)); }
    public void OpenManufacturingControl(int? id = null) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ManufacturingControl, productionOrderId: id)); }
    public void OpenProductionActual(int? id = null) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ProductionActual, productionOrderId: id)); }
    public void OpenShiftHandover(int? id = null) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ShiftHandover, shiftHandoverId: id)); }
    public void OpenSettings() { if (SessionService.IsAdministrator) Navigate(CreateEntry(NavigationRoute.Settings)); }
    public void OpenWorkTimeCalendar() { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.WorkTimeCalendar)); }
    public void OpenEmployees() { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Employees)); }
    public void OpenWorkstations() { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Workstations)); }
    public void OpenEmployee(int employeeId) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.Employees, employeeId: employeeId)); }
    public void OpenProductionOrder(int productionOrderId) { if (SessionService.IsPlannerOrAdmin) Navigate(CreateEntry(NavigationRoute.ProductionOrders, productionOrderId: productionOrderId)); }

    public void OpenEmployeeQuickCard(int employeeId, DateTime? contextDate = null)
    {
        if (!SessionService.IsPlannerOrAdmin) return;
        if (employeeQuickCardWindow is not null) { employeeQuickCardWindow.Close(); employeeQuickCardWindow = null; }
        employeeQuickCardWindow = new EmployeeQuickCardWindow(employeeId, contextDate) { Owner = this };
        employeeQuickCardWindow.Closed += (_, _) => employeeQuickCardWindow = null;
        employeeQuickCardWindow.Show();
    }

    public void OpenBatch(int id) => Navigate(new(NavigationRoute.Batch, "Chargendetails", nameof(BatchesButton), () => new BatchDetailsView(id), ProductionOrderId: id));
    public void OpenArticles() => Navigate(new(NavigationRoute.Articles, "Artikel & Chargenhistorie", nameof(ArticlesButton), () => new ArticlesView()));
    public void OpenBatchArchive() => Navigate(new(NavigationRoute.BatchArchive, "Abgeschlossene Chargen", nameof(BatchesButton), () => new BatchBrowserView("Abgeschlossen", archive: true)));
    public void CreateBatch(int? articleId = null)
    {
        if (!SessionService.IsPlannerOrAdmin || !CanLeaveCurrentContent()) return;
        try
        {
            var dialog = new NewBatchWindow(articleId) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.CreatedId > 0)
                OpenBatch(dialog.CreatedId);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "Die Chargenerfassung konnte nicht geöffnet werden.\n\n" + ex.Message,
                "Neue Charge",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
    private void ShowArticles_Click(object sender, RoutedEventArgs e) => OpenArticles();
    private void ShowBatches_Click(object sender, RoutedEventArgs e) => OpenBatchArchive();

    private NavigationEntry CreateEntry(
        NavigationRoute route,
        DateTime? date = null,
        int? employeeId = null,
        int? productionOrderId = null,
        int? shiftHandoverId = null) => route switch
    {
        NavigationRoute.Dashboard => new(route, "Dashboard", nameof(DashboardButton), () => new DashboardView()),
        NavigationRoute.PlanningCalendar => new(route, "Planung", nameof(PlanningCalendarButton),
            () => new PlanningCalendarView(date?.Date, date.HasValue ? (int?)0 : null), Date: date?.Date),
        NavigationRoute.DayPlanning => new(route, NavigationStructure.DayPlanningLabel(IndustryProfiles.Current.Id), nameof(DayPlanningButton),
            () => new DayPlanningView(date?.Date ?? DateTime.Today), Date: date?.Date),
        NavigationRoute.WeekPlanning => new(route, NavigationStructure.WeekPlanningLabel(IndustryProfiles.Current.Id), nameof(WeekPlanningButton), () => new WeekPlanningView()),
        NavigationRoute.OnCallCalendar => new(route, "Pikett-Kalender", nameof(OnCallCalendarButton), () => new OnCallCalendarView()),
        NavigationRoute.Batch => new(route, "Chargendetails", nameof(BatchesButton),
            () => new BatchDetailsView(productionOrderId ?? 0), ProductionOrderId: productionOrderId),
        NavigationRoute.Articles => new(route, "Artikel & Chargenhistorie", nameof(ArticlesButton), () => new ArticlesView()),
        NavigationRoute.BatchArchive => new(route, "Abgeschlossene Chargen", nameof(BatchesButton),
            () => new BatchBrowserView("Abgeschlossen", archive: true)),
        NavigationRoute.WhatIfPlanning => new(route, "What-if-Simulation", nameof(WhatIfPlanningButton), () => new WhatIfPlanningView()),
        NavigationRoute.WorkTimeCalendar => new(route, "Arbeitszeit / Betrieb", nameof(WorkTimeCalendarButton), () => new WorkTimeCalendarView()),
        NavigationRoute.ProductionOrders when productionOrderId.HasValue => new(route, "Produktionsaufträge", nameof(ProductionOrdersButton), () => new ProductionOrdersView(productionOrderId.Value), ProductionOrderId: productionOrderId),
        NavigationRoute.ProductionOrders => new(route, "Produktionsaufträge", nameof(ProductionOrdersButton), () => new ProductionOrdersView()),
        NavigationRoute.ManufacturingControl => new(route, "Auftragscockpit", nameof(ManufacturingControlButton), () => new ManufacturingControlView(productionOrderId), ProductionOrderId: productionOrderId),
        NavigationRoute.ProductionActual => new(route, "Ist-Produktion / OEE", nameof(ProductionActualButton), () => new ProductionActualView(productionOrderId), ProductionOrderId: productionOrderId),
        NavigationRoute.ShiftHandover => new(route, "Schichtübergabe", nameof(ShiftHandoverButton), () => new ShiftHandoverView(shiftHandoverId), ShiftHandoverId: shiftHandoverId),
        NavigationRoute.Analytics => new(route, "Auswertungen / KPIs", nameof(AnalyticsButton), () => new AnalyticsView()),
        NavigationRoute.Employees when employeeId.HasValue => new(route, "Mitarbeiter & Skills", nameof(EmployeesButton), () => new EmployeesView(employeeId.Value), EmployeeId: employeeId),
        NavigationRoute.Employees => new(route, "Mitarbeiter & Skills", nameof(EmployeesButton), () => new EmployeesView()),
        NavigationRoute.Workstations => new(route, "Arbeitsplätze & Schichten", nameof(WorkstationsButton), () => new WorkplacesShiftsView()),
        NavigationRoute.Absences => new(route, "Abwesenheiten", nameof(AbsencesButton), () => new AbsencesView()),
        NavigationRoute.UserAdmin => new(route, "Benutzer / Audit", nameof(UserAdminButton), () => new UserAdminView()),
        NavigationRoute.Settings => new(route, "Einstellungen", nameof(SettingsButton), () => new SettingsView()),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    /// <summary>
    /// Ansicht nach Cloud-Aktualisierung neu laden – Route UND Parameter
    /// (Datum, Mitarbeitende, Auftrag, Übergabe, Charge) bleiben erhalten,
    /// auch auf Chargen-/Artikel-Routen (V16, früher Absturz).
    /// </summary>
    public void ReloadFirebaseViews()
    {
        CloudEditBaseline.Clear();
        if (currentNavigation is null)
            return;
        try
        {
            ShowEntry(CreateEntry(
                currentNavigation.Route,
                currentNavigation.Date,
                currentNavigation.EmployeeId,
                currentNavigation.ProductionOrderId,
                currentNavigation.ShiftHandoverId));
        }
        catch (Exception ex)
        {
            FriendlyError.Log("Ansicht nach Cloud-Aktualisierung neu laden", ex);
            ShowEntry(CreateEntry(NavigationRoute.Dashboard));
        }
    }

    private void CloudSync_Click(object sender, RoutedEventArgs e) => new CloudSyncWindow { Owner = this }.ShowDialog();

    private void Navigate(NavigationEntry entry, bool addToHistory = true)
    {
        // Zentraler Branchen-Guard (V16): Produktionsmodule nur Produktion,
        // Pikett nur Spital – egal über welchen Weg die Route kommt.
        if (!IndustryScope.IsRouteAllowed(entry.Route.ToString()))
        {
            MessageBox.Show(this,
                $"„{entry.Title}“ ist im Branchenprofil „{IndustryProfiles.Current.DisplayName}“ nicht verfügbar. " +
                "Zum Testen bitte das Branchenprofil wechseln.",
                "Branchenprofil", MessageBoxButton.OK, MessageBoxImage.Information);
            entry = CreateEntry(NavigationRoute.Dashboard);
        }
        if (!CanLeaveCurrentContent())
            return;

        if (addToHistory && currentNavigation is not null) navigationHistory.Push(currentNavigation);
        ShowEntry(entry);
    }

    private void ShowEntry(NavigationEntry entry)
    {
        CloudEditBaseline.Clear();
        ContentHost.Content = entry.GetContent();
        currentNavigation = entry;
        CurrentPageTitle.Text = entry.Title;
        var preferences = AppSettingsService.LoadCurrentUserPreferences();
        CurrentPageHint.Text = AppTourCatalog.GetContextHint(entry.ButtonName);
        CurrentPageHint.Visibility = preferences.ShowContextHints ? Visibility.Visible : Visibility.Collapsed;
        SetActiveNavigation(FindName(entry.ButtonName) as Button);
        BackButton.IsEnabled = navigationHistory.Count > 0;
        RefreshNotifications();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (navigationHistory.Count == 0 || !CanLeaveCurrentContent()) return;
        var entry = navigationHistory.Pop();
        ShowEntry(IndustryScope.IsRouteAllowed(entry.Route.ToString())
            ? entry
            : CreateEntry(NavigationRoute.Dashboard));
    }

    private bool CanLeaveCurrentContent()
    {
        if (ContentHost.Content is not IUnsavedChangesAware dirtyAware ||
            !dirtyAware.HasUnsavedChanges)
            return true;

        var result = MessageBox.Show(
            this,
            $"Es gibt ungespeicherte Änderungen in „{dirtyAware.UnsavedChangesDescription}“.\n\n" +
            "Ja = speichern und fortfahren\nNein = Änderungen verwerfen\nAbbrechen = hier bleiben",
            "Ungespeicherte Änderungen",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Cancel)
            return false;

        if (result == MessageBoxResult.No)
        {
            dirtyAware.DiscardChanges();
            return true;
        }

        return dirtyAware.TrySaveChanges();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (licenseBlocked)
        {
            e.Cancel = MessageBox.Show(this,
                "Die Arbeit ist pausiert. Beim Beenden gehen ungespeicherte Eingaben verloren. Trotzdem beenden?",
                "SolutionCompakt beenden", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes;
            return;
        }

        if (!CanLeaveCurrentContent())
            e.Cancel = true;
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        inactivityTimer.Stop();
        messageTimer.Stop();
        licenseTimer.Stop();
        messageCenterWindow?.Close();
        appTourWindow?.Close();
        InputManager.Current.PreProcessInput -= InputManager_PreProcessInput;
    }

    private void InputManager_PreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (licenseBlocked || sessionLocked || !SessionService.IsAuthenticated)
            return;

        if (e.StagingItem.Input is KeyboardEventArgs or MouseEventArgs)
            lastActivityUtc = DateTime.UtcNow;
    }

    private void InactivityTimer_Tick(object? sender, EventArgs e)
    {
        if (licenseBlocked || sessionLocked || !SessionService.IsAuthenticated)
            return;

        var settings = AppSettingsService.Load();
        if (!settings.AutoLockEnabled)
        {
            lastActivityUtc = DateTime.UtcNow;
            return;
        }

        var timeoutMinutes = Math.Clamp(settings.AutoLockMinutes, 1, 240);
        if (DateTime.UtcNow - lastActivityUtc < TimeSpan.FromMinutes(timeoutMinutes))
            return;

        LockSession();
    }

    private void LockSession()
    {
        if (licenseBlocked || sessionLocked || SessionService.CurrentUser is null)
            return;

        sessionLocked = true;
        employeeQuickCardWindow?.Close();
        messageCenterWindow?.Close();
        messageCenterWindow = null;
        employeeQuickCardWindow = null;
        AuditService.Log("Sitzung gesperrt", "Session", SessionService.CurrentUser.Id.ToString(),
            "Automatische Sperre wegen Inaktivität.");

        try
        {
            var unlock = new SessionUnlockWindow { Owner = this };
            unlock.ShowDialog();
        }
        finally
        {
            sessionLocked = false;
            lastActivityUtc = DateTime.UtcNow;
            if (SessionService.IsAuthenticated)
            {
                AuditService.Log("Sitzung entsperrt", "Session", SessionService.CurrentUser?.Id.ToString(), null);
                RefreshPersonalMessages(showPopup: true);
            }
        }
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e) => SetSidebarCollapsed(!sidebarCollapsed);

    private void SetSidebarCollapsed(bool collapsed, bool persist = true)
    {
        sidebarCollapsed = collapsed;
        SidebarColumn.Width = new GridLength(collapsed ? 78 : 260);
        FullBrand.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CompactBrand.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        FooterDetails.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CompactFooter.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;

        foreach (var header in new[]
                 {
                     OverviewGroupHeader, PlanningGroupHeader, PeopleGroupHeader,
                     OperationsGroupHeader, ProductionGroupHeader, SystemGroupHeader
                 })
            header.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;

        foreach (var button in NavigationButtons())
        {
            button.Content = collapsed ? string.Empty : button.ToolTip?.ToString() ?? string.Empty;
            button.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            button.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            button.Width = collapsed ? 48 : double.NaN;
            button.Height = collapsed ? 48 : 46;
            button.Padding = collapsed ? new Thickness(0) : new Thickness(9, 0, 9, 0);
            button.Margin = collapsed ? new Thickness(0, 4, 0, 4) : new Thickness(0, 3, 0, 3);
        }

        ApplyGroupVisibility();
        if (persist)
            AppSettingsService.UpdateCurrentUserPreferences(preferences => preferences.SidebarCollapsed = collapsed);
    }

    private void ToggleOverviewGroup_Click(object sender, RoutedEventArgs e)
    {
        overviewGroupCollapsed = !overviewGroupCollapsed;
        AppSettingsService.UpdateCurrentUserPreferences(preferences => preferences.OverviewGroupCollapsed = overviewGroupCollapsed);
        ApplyGroupVisibility();
    }

    private void TogglePlanningGroup_Click(object sender, RoutedEventArgs e)
    {
        planningGroupCollapsed = !planningGroupCollapsed;
        AppSettingsService.UpdateCurrentUserPreferences(preferences => preferences.PlanningGroupCollapsed = planningGroupCollapsed);
        ApplyGroupVisibility();
    }

    private void ToggleProductionGroup_Click(object sender, RoutedEventArgs e)
    {
        productionGroupCollapsed = !productionGroupCollapsed;
        AppSettingsService.UpdateCurrentUserPreferences(preferences => preferences.ProductionGroupCollapsed = productionGroupCollapsed);
        ApplyGroupVisibility();
    }

    private void TogglePeopleGroup_Click(object sender, RoutedEventArgs e)
    {
        peopleGroupCollapsed = !peopleGroupCollapsed;
        AppSettingsService.UpdateCurrentUserPreferences(preferences =>
        {
            preferences.PeopleGroupCollapsed = peopleGroupCollapsed;
            preferences.MasterDataGroupCollapsed = peopleGroupCollapsed;
        });
        ApplyGroupVisibility();
    }

    private void ToggleOperationsGroup_Click(object sender, RoutedEventArgs e)
    {
        operationsGroupCollapsed = !operationsGroupCollapsed;
        AppSettingsService.UpdateCurrentUserPreferences(preferences => preferences.OperationsGroupCollapsed = operationsGroupCollapsed);
        ApplyGroupVisibility();
    }

    private void ToggleSystemGroup_Click(object sender, RoutedEventArgs e)
    {
        systemGroupCollapsed = !systemGroupCollapsed;
        AppSettingsService.UpdateCurrentUserPreferences(preferences => preferences.SystemGroupCollapsed = systemGroupCollapsed);
        ApplyGroupVisibility();
    }

    /// <summary>
    /// Wendet das aktive Branchenprofil auf die Navigation an: Begriffe anpassen und
    /// Produktionsmodule (Aufträge, Chargen, Auftragscockpit, Ist-Produktion/OEE,
    /// Artikel) bei Spital/Büro ausblenden. Daten bleiben unverändert erhalten.
    /// </summary>
    public void ApplyIndustryProfile()
    {
        var profile = IndustryProfiles.Current;
        // Schnellwechsel in der Kopfzeile: Admin wählt, andere sehen nur das aktive Profil.
        updatingIndustryProfileCombo = true;
        IndustryProfileCombo.ItemsSource = IndustryProfiles.All;
        IndustryProfileCombo.SelectedItem = profile;
        updatingIndustryProfileCombo = false;
        IndustryProfileCombo.Visibility = SessionService.IsAdministrator
            ? Visibility.Visible : Visibility.Collapsed;
        IndustryProfileLabel.Text = profile.DisplayName;
        IndustryProfileLabel.Visibility = SessionService.IsAdministrator
            ? Visibility.Collapsed : Visibility.Visible;
        WorkstationsButton.ToolTip = $"{profile.WorkplacesLabel} & Schichten";
        if (!sidebarCollapsed)
            WorkstationsButton.Content = $"{profile.WorkplacesLabel} / Schichten";
        DayPlanningButton.Content = NavigationStructure.DayPlanningLabel(profile.Id);
        DayPlanningButton.ToolTip = NavigationStructure.DayPlanningLabel(profile.Id);
        WeekPlanningButton.Content = NavigationStructure.WeekPlanningLabel(profile.Id);
        WeekPlanningButton.ToolTip = NavigationStructure.WeekPlanningLabel(profile.Id);
        Title = BaseWindowTitle;
        ApplyGroupVisibility();
    }


    private void IndustryProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingIndustryProfileCombo || !SessionService.IsAdministrator ||
            IndustryProfileCombo.SelectedItem is not IndustryProfile profile ||
            profile.Id == IndustryProfiles.Current.Id)
            return;
        try
        {
            IndustryProfileService.SwitchProfile(profile);
            ApplyIndustryProfile();
            // V16: Nach Profilwechsel aufs Dashboard – keine Ansicht der
            // alten Branche (z. B. Pikett/Aufträge) bleibt offen.
            navigationHistory.Clear();
            ShowEntry(CreateEntry(NavigationRoute.Dashboard));
            RefreshNotifications();
            if (MessageBox.Show(this,
                    $"Branchenprofil „{profile.DisplayName}“ ist jetzt aktiv.\n\n" +
                    $"Branchen-Vorlagen jetzt übernehmen? {profile.TemplateSummary}\n" +
                    "Es werden nur fehlende Einträge angelegt. „Nein“ = später in den Einstellungen möglich.",
                    "Branchen-Vorlagen übernehmen",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                var result = IndustryProfileService.ApplyTemplates(profile);
                ShowEntry(CreateEntry(NavigationRoute.Dashboard));
                MessageBox.Show(this, result.Summary, "Branchen-Vorlagen",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Branchenprofil konnte nicht gewechselt werden: {ex.Message}",
                "Branchenprofil", MessageBoxButton.OK, MessageBoxImage.Warning);
            ApplyIndustryProfile();
        }
    }

    /// <summary>Einrichtungs-Assistent nur bei neuer Installation und nur für Admin.</summary>
    private void MaybeShowIndustrySetup()
    {
        if (!SessionService.IsAdministrator ||
            !IndustryProfileService.NeedsSetup(AppSettingsService.Load()))
            return;
        var window = new IndustrySetupWindow { Owner = this };
        if (window.ShowDialog() == true)
        {
            ApplyIndustryProfile();
            navigationHistory.Clear();
            ShowEntry(CreateEntry(NavigationRoute.Dashboard));
            RefreshNotifications();
        }
    }

    /// <summary>
    /// Klare Struktur (V11): Übersicht · Planung · Personal · Betrieb
    /// (Stationen/Teams/Linien) · Produktion (nur Produktionsprofil) ·
    /// Verwaltung. Sichtbarkeit folgt NavigationStructure; Berechtigungen
    /// (IsEnabled) und Profil-Sichtbarkeit bleiben wie bisher.
    /// </summary>
    private void ApplyGroupVisibility()
    {
        var profile = IndustryProfiles.Current;
        ApplyGroup(OverviewGroupHeader, "ÜBERSICHT", overviewGroupCollapsed,
            DashboardButton, AnalyticsButton);
        ApplyGroup(PlanningGroupHeader, "PLANUNG", planningGroupCollapsed,
            PlanningCalendarButton, DayPlanningButton, WeekPlanningButton,
            OnCallCalendarButton, ShiftHandoverButton,
            WhatIfPlanningButton, WorkTimeCalendarButton);
        // Pikett-Kalender: nur Spital-Profil (V16, auch für Admins).
        if (!NavigationStructure.IsButtonVisible(
                nameof(OnCallCalendarButton), profile, SessionService.IsAdministrator))
            OnCallCalendarButton.Visibility = Visibility.Collapsed;
        ApplyGroup(PeopleGroupHeader, "PERSONAL", peopleGroupCollapsed,
            EmployeesButton, AbsencesButton);
        ApplyGroup(OperationsGroupHeader,
            NavigationStructure.OperationsTitle(profile.Id), operationsGroupCollapsed,
            WorkstationsButton);
        // Produktions-Gruppe nur im Produktionsprofil; sonst bleiben die
        // Daten bestehen, Gruppe und Einträge sind aber ausgeblendet.
        if (profile.ShowProductionModules)
        {
            ProductionGroupHeader.Visibility = sidebarCollapsed
                ? Visibility.Collapsed : Visibility.Visible;
            ApplyGroup(ProductionGroupHeader, "PRODUKTION", productionGroupCollapsed,
                ProductionOrdersButton, ManufacturingControlButton,
                ProductionActualButton, BatchesButton, ArticlesButton);
        }
        else
        {
            ProductionGroupHeader.Visibility = Visibility.Collapsed;
            foreach (var button in new[]
                     {
                         ProductionOrdersButton, ManufacturingControlButton,
                         ProductionActualButton, BatchesButton, ArticlesButton
                     })
                button.Visibility = Visibility.Collapsed;
        }
        ApplyGroup(SystemGroupHeader, "VERWALTUNG", systemGroupCollapsed,
            UserAdminButton, SettingsButton);
    }

    private void ApplyGroup(Button header, string title, bool collapsed, params Button[] buttons)
    {
        header.Content = title;
        header.Tag = collapsed ? "▸" : "▾";
        var visibility = sidebarCollapsed || !collapsed ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in buttons)
            button.Visibility = visibility;
    }

    private IEnumerable<Button> NavigationButtons() =>
        NavigationPanel.Children.OfType<Button>().Where(x => x.CommandParameter is not null);

    private static Color GetNavigationAccent(Button button)
    {
        if (button.CommandParameter is SolidColorBrush brush)
            return brush.Color;

        if (button.CommandParameter is string value &&
            ColorConverter.ConvertFromString(value) is Color color)
            return color;

        return Color.FromRgb(59, 130, 246);
    }

    private void SetActiveNavigation(Button? active)
    {
        foreach (var button in NavigationButtons())
        {
            button.Background = Brushes.Transparent;
            button.BorderBrush = Brushes.Transparent;
            button.BorderThickness = new Thickness(0);
            button.Foreground = new SolidColorBrush(Color.FromRgb(200, 216, 230));
            button.FontWeight = FontWeights.Medium;
        }

        if (active is null)
            return;

        var accent = GetNavigationAccent(active);
        var accentBrush = new SolidColorBrush(accent);
        var activeBackground = new SolidColorBrush(Color.FromArgb(52, accent.R, accent.G, accent.B));
        active.Background = activeBackground;
        active.BorderBrush = accentBrush;
        active.BorderThickness = new Thickness(1);
        active.Foreground = Brushes.White;
        active.FontWeight = FontWeights.SemiBold;
    }

    private void RefreshNotifications()
    {
        try
        {
            var dashboard = new DashboardViewModel();
            notificationIssues = dashboard.Issues.ToList();
            NotificationCountText.Text = notificationIssues.Count > 99 ? "99+" : notificationIssues.Count.ToString();
            NotificationCountBadge.Visibility = notificationIssues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NotificationButton.ToolTip = notificationIssues.Count == 0
                ? "Keine offenen Hinweise"
                : $"{notificationIssues.Count} offene Hinweise";
        }
        catch
        {
            notificationIssues = new List<DashboardIssue>();
            NotificationCountBadge.Visibility = Visibility.Collapsed;
            NotificationButton.ToolTip = "Benachrichtigungen konnten nicht geladen werden";
        }
    }

    private void NotificationButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshNotifications();
        var menu = new ContextMenu { PlacementTarget = NotificationButton };

        if (notificationIssues.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "✓ Keine offenen Hinweise", IsEnabled = false });
        }
        else
        {
            foreach (var issue in notificationIssues.Take(12))
            {
                var prefix = issue.Severity == "Rot" ? "●" : "▲";
                var item = new MenuItem
                {
                    Header = $"{prefix}  {issue.Title}\n    {issue.Message}",
                    Tag = issue
                };
                item.Click += NotificationItem_Click;
                menu.Items.Add(item);
            }

            if (notificationIssues.Count > 12)
            {
                menu.Items.Add(new Separator());
                var moreItem = new MenuItem
                {
                    Header = $"+ {notificationIssues.Count - 12} weitere Hinweise im Dashboard",
                    Tag = new DashboardIssue { Route = "Dashboard" }
                };
                moreItem.Click += NotificationItem_Click;
                menu.Items.Add(moreItem);
            }
        }

        NotificationButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void NotificationItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: DashboardIssue issue })
            return;

        switch (issue.Route)
        {
            case "DayPlanning" when SessionService.IsPlannerOrAdmin:
                OpenDayPlanning(issue.Date ?? DateTime.Today);
                break;
            case "ProductionOrders" when SessionService.IsPlannerOrAdmin && issue.EntityId.HasValue:
                OpenProductionOrder(issue.EntityId.Value);
                break;
            case "ProductionOrders" when SessionService.IsPlannerOrAdmin:
                Navigate(CreateEntry(NavigationRoute.ProductionOrders));
                break;
            case "Settings" when SessionService.IsAdministrator:
                Navigate(CreateEntry(NavigationRoute.Settings));
                break;
            default:
                Navigate(CreateEntry(NavigationRoute.Dashboard));
                break;
        }
    }

    private void MessageTimer_Tick(object? sender, EventArgs e)
    {
        if (licenseBlocked || sessionLocked || !SessionService.IsAuthenticated || messagePopupOpen)
            return;

        RefreshPersonalMessages(showPopup: true);
    }

    private void RefreshPersonalMessages(bool showPopup)
    {
        try
        {
            var count = UserMessageService.GetUnreadCount();
            MessageCountText.Text = count > 99 ? "99+" : count.ToString();
            MessageCountBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            MessageButton.ToolTip = count == 0
                ? "Persönliche Hinweise · keine ungelesenen Nachrichten"
                : $"Persönliche Hinweise · {count} ungelesen";

            if (showPopup && count > 0)
                ShowNextMessagePopup();
        }
        catch
        {
            MessageCountBadge.Visibility = Visibility.Collapsed;
            MessageButton.ToolTip = "Persönliche Hinweise konnten nicht geladen werden";
        }
    }

    private void ShowNextMessagePopup()
    {
        if (messagePopupOpen || sessionLocked || !SessionService.IsAuthenticated)
            return;

        var message = UserMessageService.GetUnread().FirstOrDefault(x => !deferredMessageIds.Contains(x.Id));
        if (message is null)
            return;

        messagePopupOpen = true;
        try
        {
            var popup = new MessagePopupWindow(message) { Owner = this };
            if (popup.ShowDialog() == true)
            {
                UserMessageService.Acknowledge(message.Id);
                deferredMessageIds.Remove(message.Id);
                RefreshPersonalMessages(showPopup: false);
                Dispatcher.BeginInvoke(new Action(ShowNextMessagePopup), DispatcherPriority.Background);
            }
            else
            {
                deferredMessageIds.Add(message.Id);
                RefreshPersonalMessages(showPopup: false);
            }
        }
        finally
        {
            messagePopupOpen = false;
        }
    }

    private void MessageButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SessionService.IsAuthenticated)
            return;

        if (messageCenterWindow is not null)
        {
            messageCenterWindow.Activate();
            return;
        }

        messageCenterWindow = new MessageCenterWindow { Owner = this };
        messageCenterWindow.MessagesChanged += (_, _) => RefreshPersonalMessages(showPopup: false);
        messageCenterWindow.Closed += (_, _) =>
        {
            messageCenterWindow = null;
            RefreshPersonalMessages(showPopup: false);
        };
        messageCenterWindow.Show();
    }

    private void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ChangePasswordWindow { Owner = this };
        dialog.ShowDialog();
    }

    private enum NavigationRoute
    {
        Batch, Articles, BatchArchive, Dashboard, PlanningCalendar, DayPlanning, WeekPlanning, OnCallCalendar, WhatIfPlanning, WorkTimeCalendar, ProductionOrders, ManufacturingControl,
        ProductionActual, ShiftHandover, Analytics, Employees, Workstations, Absences, UserAdmin, Settings
    }

    private sealed record NavigationEntry(
        NavigationRoute Route,
        string Title,
        string ButtonName,
        Func<object> CreateContent,
        DateTime? Date = null,
        int? EmployeeId = null,
        int? ProductionOrderId = null,
        int? ShiftHandoverId = null)
    {
        private object? content;
        public object GetContent() => content ??= CreateContent();
    }
}
