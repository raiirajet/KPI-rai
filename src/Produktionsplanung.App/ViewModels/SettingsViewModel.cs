using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    [ObservableProperty] private string companyName = "SolutionCompakt";
    [ObservableProperty] private string companyCode = string.Empty;
    [ObservableProperty] private string companyId = string.Empty;
    [ObservableProperty] private string companyRegistrationMode = string.Empty;
    [ObservableProperty] private string siteName = string.Empty;
    [ObservableProperty] private IndustryProfile selectedIndustryProfile = IndustryProfiles.Default;
    [ObservableProperty] private string defaultBackupDirectory = AppPaths.BackupsDirectory;
    [ObservableProperty] private string defaultExportDirectory = AppPaths.ExportsDirectory;
    [ObservableProperty] private bool autoBackupOnExit = true;
    [ObservableProperty] private int backupRetentionCount = 10;
    [ObservableProperty] private string csvDelimiter = ";";
    [ObservableProperty] private bool includeUtf8Bom = true;
    [ObservableProperty] private bool autoLockEnabled = true;
    [ObservableProperty] private int autoLockMinutes = 30;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string recoveryCodeStatus = "Nicht eingerichtet";
    [ObservableProperty] private bool showContextHints = true;
    [ObservableProperty] private RecycleBinRow? selectedRecycleBinItem;

    public ObservableCollection<RecycleBinRow> RecycleBinItems { get; } = new();
    public IReadOnlyList<int> AutoLockOptions { get; } = new[] { 15, 30, 60 };
    public IReadOnlyList<IndustryProfile> IndustryProfileOptions => IndustryProfiles.All;

    // Markierung der drei Auswahl-Karten ganz oben in „Allgemein“ (V8).
    public bool IsProductionProfile => SelectedIndustryProfile?.Id == IndustryProfiles.ProductionId;
    public bool IsHospitalProfile => SelectedIndustryProfile?.Id == IndustryProfiles.HospitalId;
    public bool IsOfficeProfile => SelectedIndustryProfile?.Id == IndustryProfiles.OfficeId;
    public string ActiveProfileText =>
        $"Aktiv: {(SelectedIndustryProfile ?? IndustryProfiles.Default).DisplayName} – Wechsel wirkt sofort, Daten bleiben erhalten.";

    partial void OnSelectedIndustryProfileChanged(IndustryProfile value)
    {
        OnPropertyChanged(nameof(IsProductionProfile));
        OnPropertyChanged(nameof(IsHospitalProfile));
        OnPropertyChanged(nameof(IsOfficeProfile));
        OnPropertyChanged(nameof(ActiveProfileText));
    }

    /// <summary>
    /// Profil sofort wechseln und speichern (Admin, Einstellungen sind nur für
    /// Admins erreichbar). Kein „Einstellungen speichern“ nötig; Vorlagen werden
    /// nur angeboten, nie automatisch angelegt.
    /// </summary>
    [RelayCommand]
    private void SwitchIndustryProfile(string? profileId)
    {
        var profile = IndustryProfiles.Resolve(profileId);
        if (profile.Id == IndustryProfiles.Current.Id)
        {
            SelectedIndustryProfile = profile;
            StatusMessage = $"Branchenprofil „{profile.DisplayName}“ ist bereits aktiv.";
            return;
        }
        try
        {
            IndustryProfileService.SwitchProfile(profile);
            SelectedIndustryProfile = profile;
            RefreshMainWindowIndustryProfile();
            StatusMessage = $"Branchenprofil „{profile.DisplayName}“ ist jetzt aktiv. " +
                            "Nur Anzeige, Begriffe und Module wurden angepasst – alle Daten bleiben erhalten.";
            if (MessageBox.Show(
                    $"Branchen-Vorlagen für „{profile.DisplayName}“ jetzt übernehmen?\n\n" +
                    $"{profile.TemplateSummary}\n\n" +
                    "Es werden nur fehlende Einträge angelegt. „Nein“ = später über den Button unten möglich.",
                    "Branchen-Vorlagen übernehmen",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                StatusMessage = IndustryProfileService.ApplyTemplates(profile).Summary;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Branchenprofil konnte nicht gewechselt werden: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RestartIndustrySetup()
    {
        var window = new IndustrySetupWindow
        {
            Owner = Application.Current.MainWindow
        };
        if (window.ShowDialog() == true)
        {
            LoadSettings();
            RefreshMainWindowIndustryProfile();
            StatusMessage = $"Einrichtung abgeschlossen. Aktiv: {IndustryProfiles.Current.DisplayName}.";
        }
    }
    public string DatabasePath => AppPaths.DatabasePath;
    public string SettingsPath => AppPaths.SettingsPath;

    public SettingsViewModel()
    {
        LoadSettings();
        LoadRecycleBin();
    }

    [RelayCommand]
    private async Task SaveSettings()
    {
        try
        {
            var settings = BuildSettings();
            if (FirebaseCompanyClient.Enabled) await FirebaseCompanyClient.CallAsync<object>("cloudCompanyUpdate", new { companyName = CompanyName, siteName = SiteName });
            AppSettingsService.Save(settings);
            ApplySettings(settings);
            RefreshRecoveryCodeStatus();
            RefreshMainWindowIndustryProfile();
            StatusMessage = "Einstellungen gespeichert.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Einstellungen konnten nicht gespeichert werden: {ex.Message}";
        }
    }

    partial void OnShowContextHintsChanged(bool value)
    {
        AppSettingsService.UpdateCurrentUserPreferences(preferences => preferences.ShowContextHints = value);
        if (Application.Current.MainWindow is Produktionsplanung.App.MainWindow mainWindow)
            mainWindow.RefreshContextHelpPreference();
    }

    [RelayCommand]
    private void ApplyIndustryTemplates()
    {
        var profile = SelectedIndustryProfile ?? IndustryProfiles.Default;
        if (MessageBox.Show(
                $"Branchen-Vorlagen für „{profile.DisplayName}“ übernehmen?\n\n" +
                $"{profile.TemplateSummary}\n\n" +
                "Es werden nur fehlende Einträge angelegt. Bestehende Daten werden nicht überschrieben oder gelöscht.",
                "Branchen-Vorlagen übernehmen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            // Profil zuerst speichern, damit Begriffe und Navigation sofort dazu passen.
            var settings = BuildSettings();
            AppSettingsService.Save(settings);
            ApplySettings(settings);
            RefreshMainWindowIndustryProfile();

            var result = IndustryProfileService.ApplyTemplates(profile);
            StatusMessage = result.Summary;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Branchen-Vorlagen konnten nicht übernommen werden: {ex.Message}";
        }
    }

    private static void RefreshMainWindowIndustryProfile()
    {
        if (Application.Current.MainWindow is Produktionsplanung.App.MainWindow mainWindow)
            mainWindow.ApplyIndustryProfile();
    }

    [RelayCommand]
    private void RefreshRecycleBin()
    {
        LoadRecycleBin();
        StatusMessage = $"{RecycleBinItems.Count} Papierkorb-Eintrag/Einträge geladen.";
    }

    [RelayCommand]
    private void RestoreRecycleBinItem()
    {
        if (SelectedRecycleBinItem is null)
        {
            StatusMessage = "Bitte zuerst einen Papierkorb-Eintrag auswählen.";
            return;
        }
        if (!SelectedRecycleBinItem.CanRestore)
        {
            StatusMessage = "Dieser Eintrag wurde bereits wiederhergestellt.";
            return;
        }

        if (MessageBox.Show(
                $"„{SelectedRecycleBinItem.DisplayName}“ wirklich wiederherstellen?",
                "Aus Papierkorb wiederherstellen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            RecycleBinService.Restore(SelectedRecycleBinItem.Id);
            LoadRecycleBin();
            StatusMessage = "Datensatz erfolgreich wiederhergestellt. Die Wiederherstellung wurde im Audit-Log protokolliert.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Wiederherstellung nicht möglich: {ex.Message}";
        }
    }

    [RelayCommand]
    private void StartGuidedTour()
    {
        if (Application.Current.MainWindow is Produktionsplanung.App.MainWindow mainWindow)
            mainWindow.StartGuidedTour(fromBeginning: true);
    }

    /// <summary>„Erste Schritte“-Checkliste auf dem Dashboard wieder einblenden (V11).</summary>
    [RelayCommand]
    private void ShowFirstStepsAgain()
    {
        AppSettingsService.UpdateCurrentUserPreferences(
            preferences => preferences.FirstStepsDismissed = false);
        StatusMessage = "Die „Erste Schritte“-Checkliste wird auf dem Dashboard wieder angezeigt, solange noch Schritte offen sind.";
    }

    [RelayCommand]
    private void ResetUiPreferences()
    {
        AppSettingsService.UpdateCurrentUserPreferences(preferences =>
        {
            preferences.SidebarCollapsed = false;
            preferences.OverviewGroupCollapsed = false;
            preferences.PlanningGroupCollapsed = false;
            preferences.PeopleGroupCollapsed = false;
            preferences.OperationsGroupCollapsed = false;
            preferences.ProductionGroupCollapsed = false;
            preferences.MasterDataGroupCollapsed = false;
            preferences.SystemGroupCollapsed = false;
            preferences.DashboardMoreExpanded = false;
            preferences.FirstStepsDismissed = false;
            preferences.CalendarSelectedViewIndex = 1;
            preferences.CalendarSearchText = string.Empty;
            preferences.CalendarShowAssignments = true;
            preferences.CalendarShowOrders = true;
            preferences.CalendarShowAbsences = true;
            preferences.CalendarShowOperatingCalendar = true;
            preferences.CalendarShowWeekends = true;
            preferences.ShowContextHints = true;
        });
        StatusMessage = "Persönliche Benutzeroberfläche zurückgesetzt. Die Navigation wird beim nächsten Anmelden vollständig mit den Standardwerten geladen.";
    }

    [RelayCommand]
    private void ManageRecoveryCode()
    {
        if (!SessionService.IsAdministrator)
        {
            StatusMessage = "Nur ein Administrator darf den Recovery-Code verwalten.";
            return;
        }

        var dialog = new Produktionsplanung.App.RecoveryCodeManagementWindow
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() == true)
        {
            RefreshRecoveryCodeStatus();
            StatusMessage = "Recovery-Code wurde erneuert. Der bisherige Code ist nicht mehr gültig.";
        }
    }

    [RelayCommand]
    private void BrowseBackupDirectory()
    {
        var current = AppSettingsService.ResolveStoragePath(DefaultBackupDirectory, "Backups");
        var dialog = new OpenFolderDialog
        {
            Title = "Standardordner für SolutionCompakt-Backups auswählen",
            InitialDirectory = Directory.Exists(current) ? current : AppPaths.BackupsDirectory
        };
        if (dialog.ShowDialog() == true)
            DefaultBackupDirectory = AppSettingsService.ToStoredStoragePath(dialog.FolderName, "Backups");
    }

    [RelayCommand]
    private void BrowseExportDirectory()
    {
        var current = AppSettingsService.ResolveStoragePath(DefaultExportDirectory, "Exports");
        var dialog = new OpenFolderDialog
        {
            Title = "Standardordner für SolutionCompakt-Exporte auswählen",
            InitialDirectory = Directory.Exists(current) ? current : AppPaths.ExportsDirectory
        };
        if (dialog.ShowDialog() == true)
            DefaultExportDirectory = AppSettingsService.ToStoredStoragePath(dialog.FolderName, "Exports");
    }

    [RelayCommand]
    private void CreateBackup()
    {
        try
        {
            var settings = BuildSettings();
            AppSettingsService.Save(settings);
            var dir = AppSettingsService.ResolveStoragePath(settings.DefaultBackupDirectory, "Backups");
            Directory.CreateDirectory(dir);
            var dialog = new SaveFileDialog
            {
                Title = "SolutionCompakt-Backup speichern",
                Filter = "SolutionCompakt Backup (*.kpibackup)|*.kpibackup",
                DefaultExt = ".kpibackup",
                AddExtension = true,
                InitialDirectory = dir,
                FileName = $"SolutionCompakt-{DateTime.Now:yyyyMMdd-HHmmss}.kpibackup"
            };
            if (dialog.ShowDialog() != true)
                return;

            var path = BackupService.CreateBackup(dialog.FileName, settings);
            ApplySettings(settings);
            StatusMessage = $"Backup erfolgreich erstellt: {path} · zuletzt erfolgreich {settings.LastSuccessfulBackupAtLocal:g}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Backup fehlgeschlagen: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RestoreBackup()
    {
        var dir = AppSettingsService.ResolveStoragePath(DefaultBackupDirectory, "Backups");
        var dialog = new OpenFileDialog
        {
            Title = "SolutionCompakt-Backup wiederherstellen",
            Filter = "SolutionCompakt Backup (*.kpibackup)|*.kpibackup|Alle Dateien (*.*)|*.*",
            InitialDirectory = Directory.Exists(dir) ? dir : AppPaths.BackupsDirectory
        };
        if (dialog.ShowDialog() != true)
            return;

        if (MessageBox.Show(
                "Beim Wiederherstellen wird die aktuelle lokale Datenbank ersetzt. SolutionCompakt erstellt davor automatisch ein Sicherheitsbackup. Fortfahren?",
                "Backup wiederherstellen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            var settings = BuildSettings();
            AppSettingsService.Save(settings);
            dir = AppSettingsService.ResolveStoragePath(settings.DefaultBackupDirectory, "Backups");
            Directory.CreateDirectory(dir);
            var safety = Path.Combine(dir, $"SolutionCompakt-vor-Restore-{DateTime.Now:yyyyMMdd-HHmmss}.kpibackup");
            BackupService.CreateBackup(safety, settings);
            BackupService.RestoreBackup(dialog.FileName);
            StatusMessage = $"Backup wiederhergestellt. Sicherheitsbackup: {safety}. Bitte SolutionCompakt jetzt neu starten.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Wiederherstellung fehlgeschlagen: {ex.Message}";
        }
        finally
        {
            if (SessionService.RequiresRestart)
            {
                Application.Current.MainWindow.IsEnabled = false;
                MessageBox.Show(
                    StatusMessage + "\nDie Anwendung wird jetzt geschlossen. Bitte erneut starten und anmelden.",
                    "SolutionCompakt wiederherstellen",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Application.Current.Shutdown();
            }
        }
    }

    [RelayCommand]
    private void RestartApplication()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                StatusMessage = "Der Anwendungspfad konnte nicht ermittelt werden.";
                return;
            }

            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Neustart nicht möglich: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ExportAll()
    {
        try
        {
            var settings = BuildSettings();
            AppSettingsService.Save(settings);
            var dir = AppSettingsService.ResolveStoragePath(settings.DefaultExportDirectory, "Exports");
            Directory.CreateDirectory(dir);
            var dialog = new OpenFolderDialog
            {
                Title = "Zielordner für SolutionCompakt-CSV-Export auswählen",
                InitialDirectory = dir
            };
            if (dialog.ShowDialog() != true)
                return;

            DefaultExportDirectory = AppSettingsService.ToStoredStoragePath(dialog.FolderName, "Exports");
            settings.DefaultExportDirectory = DefaultExportDirectory;
            AppSettingsService.Save(settings);
            var export = CsvExportService.ExportAll(dialog.FolderName, settings);
            StatusMessage = $"CSV-Export erfolgreich erstellt: {export}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Export fehlgeschlagen: {ex.Message}";
        }
    }

    [RelayCommand] private void OpenDataDirectory() => OpenDirectory(AppPaths.RootDirectory);
    [RelayCommand] private void OpenBackupDirectory() => OpenDirectory(AppSettingsService.ResolveStoragePath(DefaultBackupDirectory, "Backups"));
    [RelayCommand] private void OpenExportDirectory() => OpenDirectory(AppSettingsService.ResolveStoragePath(DefaultExportDirectory, "Exports"));

    private void LoadSettings()
    {
        var settings = AppSettingsService.Load();
        ApplySettings(settings);
        RefreshRecoveryCodeStatus(settings);
        ShowContextHints = AppSettingsService.LoadCurrentUserPreferences().ShowContextHints;
        StatusMessage = settings.LastSuccessfulBackupAtLocal.HasValue
            ? $"Letztes erfolgreiches Backup: {settings.LastSuccessfulBackupAtLocal:g} · {settings.LastSuccessfulBackupPath}"
            : "Noch kein erfolgreiches Backup protokolliert.";
    }

    private AppSettings BuildSettings()
    {
        // Vorhandene Einstellungen weiterverwenden, damit Security- und Benutzerprofile
        // beim Speichern dieser Seite nicht verloren gehen.
        var settings = AppSettingsService.Load();
        settings.CompanyName = CompanyName;
        settings.SiteName = SiteName;
        settings.IndustryProfile = (SelectedIndustryProfile ?? IndustryProfiles.Default).Id;
        settings.DefaultBackupDirectory = DefaultBackupDirectory;
        settings.DefaultExportDirectory = DefaultExportDirectory;
        settings.AutoBackupOnExit = AutoBackupOnExit;
        settings.BackupRetentionCount = BackupRetentionCount;
        settings.CsvDelimiter = CsvDelimiter;
        settings.IncludeUtf8Bom = IncludeUtf8Bom;
        settings.AutoLockEnabled = AutoLockEnabled;
        settings.AutoLockMinutes = AutoLockMinutes;
        SaveCustomization(settings);
        return settings;
    }

    private void ApplySettings(AppSettings settings)
    {
        CompanyName = settings.CompanyName;
        CompanyCode = settings.CompanyCode;
        CompanyId = settings.CompanyId;
        CompanyRegistrationMode = settings.CompanyRegistrationMode;
        SiteName = settings.SiteName;
        SelectedIndustryProfile = IndustryProfiles.Resolve(settings.IndustryProfile);
        DefaultBackupDirectory = settings.DefaultBackupDirectory;
        DefaultExportDirectory = settings.DefaultExportDirectory;
        AutoBackupOnExit = settings.AutoBackupOnExit;
        BackupRetentionCount = settings.BackupRetentionCount;
        CsvDelimiter = settings.CsvDelimiter;
        IncludeUtf8Bom = settings.IncludeUtf8Bom;
        AutoLockEnabled = settings.AutoLockEnabled;
        AutoLockMinutes = AutoLockOptions.Contains(settings.AutoLockMinutes) ? settings.AutoLockMinutes : 30;
        LoadCustomization(settings);
    }

    private void LoadRecycleBin()
    {
        var selectedId = SelectedRecycleBinItem?.Id;
        RecycleBinItems.Clear();
        foreach (var item in RecycleBinService.Load())
            RecycleBinItems.Add(item);
        SelectedRecycleBinItem = selectedId.HasValue
            ? RecycleBinItems.FirstOrDefault(x => x.Id == selectedId.Value)
            : RecycleBinItems.FirstOrDefault();
    }

    private void RefreshRecoveryCodeStatus() => RefreshRecoveryCodeStatus(AppSettingsService.Load());

    private void RefreshRecoveryCodeStatus(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.RecoveryCodeHash) || string.IsNullOrWhiteSpace(settings.RecoveryCodeSalt))
        {
            RecoveryCodeStatus = "Noch kein Recovery-Code eingerichtet.";
            return;
        }

        var baseStatus = settings.RecoveryCodeCreatedAtUtc.HasValue
            ? $"Eingerichtet · zuletzt erneuert {settings.RecoveryCodeCreatedAtUtc.Value.ToLocalTime():g}."
            : "Recovery-Code ist eingerichtet.";

        if (!string.IsNullOrWhiteSpace(settings.RecoveryCodePendingSupportSync))
            RecoveryCodeStatus = baseStatus + " · Support-Sicherung wartet auf Internetverbindung.";
        else if (settings.RecoveryCodeLastSupportSyncAtUtc.HasValue)
            RecoveryCodeStatus = baseStatus + $" · Für den Support gesichert {settings.RecoveryCodeLastSupportSyncAtUtc.Value.ToLocalTime():g}.";
        else
            RecoveryCodeStatus = baseStatus;
    }

    private void OpenDirectory(string dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ordner konnte nicht geöffnet werden: {ex.Message}";
        }
    }
}
