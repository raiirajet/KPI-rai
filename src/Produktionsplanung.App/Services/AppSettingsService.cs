using System.IO;
using System.Text.Json;

namespace Produktionsplanung.App.Services;

public sealed class AppSettings
{
    public string CompanyName { get; set; } = "SolutionCompakt";
    public string CompanyId { get; set; } = string.Empty;
    public string CompanyCode { get; set; } = string.Empty;
    public string CompanyRegistrationMode { get; set; } = string.Empty;
    public DateTime? CompanyRegisteredAtUtc { get; set; }
    public string SiteName { get; set; } = string.Empty;

    // Branchenprofil (Produktion / Spital / Büro). Standard ist „Produktion“,
    // damit bestehende Installationen ohne gespeicherten Wert unverändert bleiben.
    public string IndustryProfile { get; set; } = IndustryProfiles.DefaultId;

    // Einrichtungs-Assistent (V8): false = neue Installation, Assistent zeigen.
    // null = bestehende Installation aus einer Version ohne dieses Feld,
    // gilt als eingerichtet und sieht den Assistenten nicht.
    public bool? IndustrySetupCompleted { get; set; }

    // Regel-Standards aus dem Einrichtungs-Assistenten (V11): Startwerte für
    // neue Stationen, jederzeit im Assistenten oder an der Station änderbar.
    public bool DefaultRequiresOnCall { get; set; }
    public double DefaultRestHours { get; set; } = 11;
    public bool DefaultMinimumStaffCritical { get; set; } = true;
    public bool DefaultRequiresHandover { get; set; }

    // V13 Anpassungen (firmenweit, lokal gespeichert; Logo bleibt lokal,
    // kein Cloud-Upload von Bilddaten). Defaults = bisheriges Verhalten.
    public string AccentColor { get; set; } = "#2563EB";
    public string CompanyLogoBase64 { get; set; } = string.Empty;
    public string HolidayRegion { get; set; } = "CH";
    public List<string> CustomHolidays { get; set; } = new();
    public double SurchargeNightPercent { get; set; } = 25;
    public double SurchargeWeekendPercent { get; set; } = 50;
    public double SurchargeHolidayPercent { get; set; } = 100;
    public int MaxConsecutiveDays { get; set; }
    public double MaxWeeklyHours { get; set; }
    public double AutoStaffFairnessWeight { get; set; } = 3;
    public double AutoStaffTargetHoursWeight { get; set; } = 2;
    public double AutoStaffRestWeight { get; set; } = 2;
    public bool AutoStaffQualificationRequired { get; set; } = true;
    public string DefaultBackupDirectory { get; set; } = AppPaths.IsPortableMode ? "Backups" : AppPaths.BackupsDirectory;
    public string DefaultExportDirectory { get; set; } = AppPaths.IsPortableMode ? "Exports" : AppPaths.ExportsDirectory;
    public bool AutoBackupOnExit { get; set; } = true;
    public int BackupRetentionCount { get; set; } = 10;
    public string CsvDelimiter { get; set; } = ";";
    public bool IncludeUtf8Bom { get; set; } = true;
    public DateTime? LastSuccessfulBackupAtLocal { get; set; }
    public string LastSuccessfulBackupPath { get; set; } = string.Empty;

    // Firebase-ready online week plan. These values are configuration identifiers/endpoints,
    // never service-account credentials or plaintext user passwords.
    public bool FirebaseCompanyEnabled { get; set; }
    public string FirebaseCloudBaseUrl { get; set; } = "https://europe-west1-solution-compact.cloudfunctions.net";
    public bool OnlineWeekPlanEnabled { get; set; }
    public string FirebaseProjectId { get; set; } = "solution-compact";
    public string FirebaseWebApiKey { get; set; } = "AIzaSyDvPkzX6B5vmA2VWjZooDW08Pw17mRA29Y";
    public string FirebaseAuthEndpoint { get; set; } = "https://europe-west1-solution-compact.cloudfunctions.net/login";
    public string FirebaseHostingUrl { get; set; } = "https://solution-compact.web.app";
    public string FirebasePublishEndpoint { get; set; } = "https://europe-west1-solution-compact.cloudfunctions.net/publishWeekPlan";
    public string FirebaseUserSyncEndpoint { get; set; } = "https://europe-west1-solution-compact.cloudfunctions.net/syncOnlineAccess";
    public DateTime? LastOnlineAccessSyncAtUtc { get; set; }
    public PendingOnlineAccessSync? PendingOnlineAccessSync { get; set; }
    public DateTime? LastOnlineWeekPreparedAtUtc { get; set; }
    public string LastOnlineWeekPreparedId { get; set; } = string.Empty;

    public Dictionary<string, OnlineWeekPlanPublication> OnlineWeekPublications { get; set; } = new();

    // Trial, registration and seller-managed licensing.
    public DateTime? TrialStartedAtUtc { get; set; }
    public string LicenseInstallationId { get; set; } = string.Empty;
    public string LicenseSecret { get; set; } = string.Empty;
    public string LicenseEmail { get; set; } = string.Empty;
    public string LicenseStatus { get; set; } = string.Empty;
    public DateTime? LicenseValidUntilUtc { get; set; }
    // V15: Firma im Papierkorb (LicenseStatus "trashed") – Zeitpunkt der
    // frühesten endgültigen Löschung vom Server (purgeAfterUtc), lokal
    // gecacht wie der gesperrte Status, damit auch offline kein Zugang geht.
    public DateTime? LicensePurgeAfterUtc { get; set; }
    public DateTime? LicenseLastCheckedAtUtc { get; set; }
    public string LicenseRequestEndpoint { get; set; } = "https://europe-west1-solution-compact.cloudfunctions.net/licenseRequest";
    public string LicenseStatusEndpoint { get; set; } = "https://europe-west1-solution-compact.cloudfunctions.net/licenseStatus";
    public string LicenseRecoverySyncEndpoint { get; set; } = "https://europe-west1-solution-compact.cloudfunctions.net/licenseRecoverySync";

    // Automatic update channel for installed Windows versions.
    public bool AutoUpdateEnabled { get; set; } = true;
    public string UpdateManifestUrl { get; set; } = "https://raw.githubusercontent.com/Happycupra/KPI-rai/main/downloads/update.json";

    // Security settings are installation-wide.
    public bool AutoLockEnabled { get; set; } = true;
    public int AutoLockMinutes { get; set; } = 30;

    // Optional device-local quick access. The four-digit PIN is never stored in plaintext.
    public bool RememberLoginEnabled { get; set; }
    public int? RememberedUserId { get; set; }
    public string RememberedUsername { get; set; } = string.Empty;
    public string QuickAccessPinHash { get; set; } = string.Empty;
    public string QuickAccessPinSalt { get; set; } = string.Empty;
    public DateTime? RememberLoginConfiguredAtUtc { get; set; }

    // Local recovery credential. The PBKDF2 hash/salt remains the local verifier.
    // A freshly generated code is held here only until it has been securely synchronized
    // to the private vendor license record, then this pending plaintext value is cleared.
    public string RecoveryCodeHash { get; set; } = string.Empty;
    public string RecoveryCodeSalt { get; set; } = string.Empty;
    public DateTime? RecoveryCodeCreatedAtUtc { get; set; }
    public string RecoveryCodePendingSupportSync { get; set; } = string.Empty;
    public DateTime? RecoveryCodeLastSupportSyncAtUtc { get; set; }

    // Legacy installation-wide UI values. They remain for backwards-compatible deserialization
    // and are copied into a user's profile the first time that user opens the new version.
    public bool SidebarCollapsed { get; set; }
    public bool PlanningGroupCollapsed { get; set; }
    public bool ProductionGroupCollapsed { get; set; }
    public bool MasterDataGroupCollapsed { get; set; }
    public bool SystemGroupCollapsed { get; set; }
    public int CalendarSelectedViewIndex { get; set; } = 1;
    public string CalendarSearchText { get; set; } = string.Empty;
    public bool CalendarShowAssignments { get; set; } = true;
    public bool CalendarShowOrders { get; set; } = true;
    public bool CalendarShowAbsences { get; set; } = true;
    public bool CalendarShowOperatingCalendar { get; set; } = true;
    public bool CalendarShowWeekends { get; set; } = true;

    public Dictionary<string, UserUiPreferences> UserUiPreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

// A durable intent to synchronize the latest database state. No password payload is copied here.
public sealed class PendingOnlineAccessSync
{
    public string PayloadVersion { get; set; } = Guid.NewGuid().ToString("N");
    public int Attempts { get; set; }
    public DateTime NextRetryAtUtc { get; set; } = DateTime.UtcNow;
    public string LastError { get; set; } = string.Empty;
}

public sealed class UserUiPreferences
{
    public bool SidebarCollapsed { get; set; }
    public bool PlanningGroupCollapsed { get; set; }
    public bool ProductionGroupCollapsed { get; set; }
    public bool MasterDataGroupCollapsed { get; set; }
    public bool SystemGroupCollapsed { get; set; }
    public int CalendarSelectedViewIndex { get; set; } = 1;
    public string CalendarSearchText { get; set; } = string.Empty;
    public bool CalendarShowAssignments { get; set; } = true;
    public bool CalendarShowOrders { get; set; } = true;
    public bool CalendarShowAbsences { get; set; } = true;
    public bool CalendarShowOperatingCalendar { get; set; } = true;
    public bool CalendarShowWeekends { get; set; } = true;
    public bool ShowContextHints { get; set; } = true;

    // „Nur Probleme“-Schalter der Besetzungslisten (V4). Dashboard standardmässig
    // an (Übersicht), Planung aus (volle Liste zum Arbeiten).
    public bool DashboardOnlyProblems { get; set; } = true;
    public bool DayPlanningOnlyProblems { get; set; }
    public bool WeekPlanningOnlyProblems { get; set; }

    // Aufklapp-Overrides der Besetzungsansicht im Dashboard (V5): nur die
    // vom Nutzer geänderten Knoten; alles andere folgt dem Standard
    // (Problem-Ebenen auf, OK-Ebenen zu).
    public List<int> DashboardStaffingExpandedIds { get; set; } = new();
    public List<int> DashboardStaffingCollapsedIds { get; set; } = new();

    // Klare Struktur (V11): neue Navigationsgruppen, Dashboard-„Mehr
    // anzeigen“ (standardmässig eingeklappt) und weggeklickte
    // „Erste Schritte“-Checkliste (in den Einstellungen wieder einblendbar).
    public bool OverviewGroupCollapsed { get; set; }
    public bool PeopleGroupCollapsed { get; set; }
    public bool OperationsGroupCollapsed { get; set; }
    public bool DashboardMoreExpanded { get; set; }
    public bool FirstStepsDismissed { get; set; }
    // V13 Design pro Nutzer: hell/dunkel/System, Schriftgrösse, Dichte.
    public string ThemeMode { get; set; } = "Hell";
    public string FontScale { get; set; } = "Normal";
    public string UiDensity { get; set; } = "Luftig";
    public int AppTourLastShownVersion { get; set; }
    public int AppTourCompletedVersion { get; set; }
}

public static class AppSettingsService
{
    private static readonly object Sync = new();

    internal static void RunExclusive(Action action)
    {
        lock (Sync) action();
    }
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        lock (Sync)
        {
            return LoadUnlocked();
        }
    }

    public static void Save(AppSettings settings)
    {
        lock (Sync)
        {
            SaveUnlocked(settings);
        }
    }

    public static AppSettings Update(Action<AppSettings> update)
    {
        lock (Sync)
        {
            var settings = LoadUnlocked();
            update(settings);
            SaveUnlocked(settings);
            return settings;
        }
    }

    public static UserUiPreferences LoadCurrentUserPreferences()
    {
        lock (Sync)
        {
            var settings = LoadUnlocked();
            var key = GetCurrentUserKey();
            if (!settings.UserUiPreferences.TryGetValue(key, out var preferences))
            {
                preferences = CreateLegacyPreferences(settings);
                settings.UserUiPreferences[key] = preferences;
                SaveUnlocked(settings);
            }
            return Clone(preferences);
        }
    }

    public static UserUiPreferences UpdateCurrentUserPreferences(Action<UserUiPreferences> update)
    {
        lock (Sync)
        {
            var settings = LoadUnlocked();
            var key = GetCurrentUserKey();
            if (!settings.UserUiPreferences.TryGetValue(key, out var preferences))
            {
                preferences = CreateLegacyPreferences(settings);
                settings.UserUiPreferences[key] = preferences;
            }
            update(preferences);
            Normalize(preferences);
            SaveUnlocked(settings);
            return Clone(preferences);
        }
    }

    public static string ResolveStoragePath(string? configured, string fallbackRelative)
    {
        var raw = string.IsNullOrWhiteSpace(configured) ? fallbackRelative : configured.Trim();
        if (Path.IsPathRooted(raw))
        {
            if (!AppPaths.IsPortableMode)
                return raw;
            var root = Path.GetPathRoot(raw);
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                return raw;
            return Path.Combine(AppPaths.RootDirectory, fallbackRelative);
        }
        return Path.GetFullPath(Path.Combine(AppPaths.RootDirectory, raw));
    }

    public static string ToStoredStoragePath(string? path, string fallbackRelative)
    {
        if (string.IsNullOrWhiteSpace(path))
            return AppPaths.IsPortableMode ? fallbackRelative : Path.Combine(AppPaths.RootDirectory, fallbackRelative);

        var full = Path.GetFullPath(path.Trim());
        if (AppPaths.IsPortableMode)
        {
            var root = Path.GetFullPath(AppPaths.RootDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(AppPaths.RootDirectory, full);
        }
        return full;
    }

    private static AppSettings LoadUnlocked()
    {
        AppPaths.EnsureDirectories();
        if (!File.Exists(AppPaths.SettingsPath))
            return NewDefaults();
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsPath), JsonOptions) ?? NewDefaults();
            Normalize(settings);
            return settings;
        }
        catch
        {
            return NewDefaults();
        }
    }

    private static void SaveUnlocked(AppSettings settings)
    {
        AppPaths.EnsureDirectories();
        Normalize(settings);
        var pendingPath = AppPaths.SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pendingPath, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(pendingPath, AppPaths.SettingsPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(pendingPath); } catch { }
        }
    }

    private static AppSettings NewDefaults() => new()
    {
        IndustrySetupCompleted = false,
        CompanyName = "SolutionCompakt",
        DefaultBackupDirectory = AppPaths.IsPortableMode ? "Backups" : AppPaths.BackupsDirectory,
        DefaultExportDirectory = AppPaths.IsPortableMode ? "Exports" : AppPaths.ExportsDirectory
    };

    private static string GetCurrentUserKey()
    {
        var username = SessionService.CurrentUser?.Username?.Trim();
        return string.IsNullOrWhiteSpace(username) ? "__default__" : username.ToLowerInvariant();
    }

    private static UserUiPreferences CreateLegacyPreferences(AppSettings settings) => new()
    {
        SidebarCollapsed = settings.SidebarCollapsed,
        PlanningGroupCollapsed = settings.PlanningGroupCollapsed,
        ProductionGroupCollapsed = settings.ProductionGroupCollapsed,
        MasterDataGroupCollapsed = settings.MasterDataGroupCollapsed,
        SystemGroupCollapsed = settings.SystemGroupCollapsed,
        CalendarSelectedViewIndex = settings.CalendarSelectedViewIndex,
        CalendarSearchText = settings.CalendarSearchText,
        CalendarShowAssignments = settings.CalendarShowAssignments,
        CalendarShowOrders = settings.CalendarShowOrders,
        CalendarShowAbsences = settings.CalendarShowAbsences,
        CalendarShowOperatingCalendar = settings.CalendarShowOperatingCalendar,
        CalendarShowWeekends = settings.CalendarShowWeekends,
        ShowContextHints = true,
        AppTourLastShownVersion = 0,
        AppTourCompletedVersion = 0
    };

    private static UserUiPreferences Clone(UserUiPreferences source) => new()
    {
        SidebarCollapsed = source.SidebarCollapsed,
        PlanningGroupCollapsed = source.PlanningGroupCollapsed,
        ProductionGroupCollapsed = source.ProductionGroupCollapsed,
        MasterDataGroupCollapsed = source.MasterDataGroupCollapsed,
        SystemGroupCollapsed = source.SystemGroupCollapsed,
        CalendarSelectedViewIndex = source.CalendarSelectedViewIndex,
        CalendarSearchText = source.CalendarSearchText,
        CalendarShowAssignments = source.CalendarShowAssignments,
        CalendarShowOrders = source.CalendarShowOrders,
        CalendarShowAbsences = source.CalendarShowAbsences,
        CalendarShowOperatingCalendar = source.CalendarShowOperatingCalendar,
        CalendarShowWeekends = source.CalendarShowWeekends,
        ShowContextHints = source.ShowContextHints,
        DashboardOnlyProblems = source.DashboardOnlyProblems,
        DayPlanningOnlyProblems = source.DayPlanningOnlyProblems,
        WeekPlanningOnlyProblems = source.WeekPlanningOnlyProblems,
        DashboardStaffingExpandedIds = new List<int>(source.DashboardStaffingExpandedIds),
        DashboardStaffingCollapsedIds = new List<int>(source.DashboardStaffingCollapsedIds),
        OverviewGroupCollapsed = source.OverviewGroupCollapsed,
        PeopleGroupCollapsed = source.PeopleGroupCollapsed,
        OperationsGroupCollapsed = source.OperationsGroupCollapsed,
        DashboardMoreExpanded = source.DashboardMoreExpanded,
        FirstStepsDismissed = source.FirstStepsDismissed,
        ThemeMode = source.ThemeMode,
        FontScale = source.FontScale,
        UiDensity = source.UiDensity,
        AppTourLastShownVersion = source.AppTourLastShownVersion,
        AppTourCompletedVersion = source.AppTourCompletedVersion
    };

    private static void Normalize(AppSettings settings)
    {
        var company = settings.CompanyName?.Trim() ?? string.Empty;
        settings.CompanyName = string.IsNullOrWhiteSpace(company) ||
                               string.Equals(company, "OpsCompact", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(company, "KPI-rai", StringComparison.OrdinalIgnoreCase)
            ? "SolutionCompakt"
            : company;
        settings.CompanyId = settings.CompanyId?.Trim() ?? string.Empty;
        settings.CompanyCode = settings.CompanyCode?.Trim().ToUpperInvariant() ?? string.Empty;
        settings.CompanyRegistrationMode = settings.CompanyRegistrationMode?.Trim() ?? string.Empty;
        settings.SiteName = settings.SiteName?.Trim() ?? string.Empty;
        settings.IndustryProfile = IndustryProfiles.Resolve(settings.IndustryProfile).Id;
        settings.DefaultBackupDirectory = ToStoredStoragePath(settings.DefaultBackupDirectory, "Backups");
        settings.DefaultExportDirectory = ToStoredStoragePath(settings.DefaultExportDirectory, "Exports");
        settings.BackupRetentionCount = Math.Clamp(settings.BackupRetentionCount, 1, 100);
        settings.CsvDelimiter = string.IsNullOrEmpty(settings.CsvDelimiter) ? ";" : settings.CsvDelimiter[..1];
        settings.LastSuccessfulBackupPath = settings.LastSuccessfulBackupPath?.Trim() ?? string.Empty;
        settings.FirebaseProjectId = settings.FirebaseProjectId?.Trim() ?? string.Empty;
        settings.FirebaseWebApiKey = settings.FirebaseWebApiKey?.Trim() ?? string.Empty;
        settings.FirebaseAuthEndpoint = settings.FirebaseAuthEndpoint?.Trim() ?? string.Empty;
        settings.FirebaseHostingUrl = settings.FirebaseHostingUrl?.Trim() ?? string.Empty;
        settings.FirebasePublishEndpoint = settings.FirebasePublishEndpoint?.Trim() ?? string.Empty;
        settings.FirebaseUserSyncEndpoint = string.IsNullOrWhiteSpace(settings.FirebaseUserSyncEndpoint)
            ? "https://europe-west1-solution-compact.cloudfunctions.net/syncOnlineAccess"
            : settings.FirebaseUserSyncEndpoint.Trim();
        settings.LastOnlineWeekPreparedId = settings.LastOnlineWeekPreparedId?.Trim() ?? string.Empty;
        settings.LicenseInstallationId = settings.LicenseInstallationId?.Trim() ?? string.Empty;
        settings.LicenseSecret = settings.LicenseSecret?.Trim() ?? string.Empty;
        settings.LicenseEmail = settings.LicenseEmail?.Trim().ToLowerInvariant() ?? string.Empty;
        settings.LicenseStatus = settings.LicenseStatus?.Trim().ToLowerInvariant() ?? string.Empty;
        settings.LicenseRequestEndpoint = string.IsNullOrWhiteSpace(settings.LicenseRequestEndpoint)
            ? "https://europe-west1-solution-compact.cloudfunctions.net/licenseRequest"
            : settings.LicenseRequestEndpoint.Trim();
        settings.LicenseStatusEndpoint = string.IsNullOrWhiteSpace(settings.LicenseStatusEndpoint)
            ? "https://europe-west1-solution-compact.cloudfunctions.net/licenseStatus"
            : settings.LicenseStatusEndpoint.Trim();
        settings.LicenseRecoverySyncEndpoint = string.IsNullOrWhiteSpace(settings.LicenseRecoverySyncEndpoint)
            ? "https://europe-west1-solution-compact.cloudfunctions.net/licenseRecoverySync"
            : settings.LicenseRecoverySyncEndpoint.Trim();
        settings.UpdateManifestUrl = string.IsNullOrWhiteSpace(settings.UpdateManifestUrl)
            ? "https://raw.githubusercontent.com/Happycupra/KPI-rai/main/downloads/update.json"
            : settings.UpdateManifestUrl.Trim();
        settings.AutoLockMinutes = Math.Clamp(settings.AutoLockMinutes, 1, 240);
        settings.RecoveryCodeHash = settings.RecoveryCodeHash?.Trim() ?? string.Empty;
        settings.RecoveryCodeSalt = settings.RecoveryCodeSalt?.Trim() ?? string.Empty;
        settings.RecoveryCodePendingSupportSync = settings.RecoveryCodePendingSupportSync?.Trim().ToUpperInvariant() ?? string.Empty;
        settings.AccentColor = ThemeService.NormalizeHex(settings.AccentColor);
        settings.CompanyLogoBase64 = settings.CompanyLogoBase64?.Trim() ?? string.Empty;
        if (settings.CompanyLogoBase64.Length > 700_000) settings.CompanyLogoBase64 = string.Empty;
        settings.HolidayRegion = HolidayCalendar.Resolve(settings.HolidayRegion).Id;
        settings.CustomHolidays = HolidayCalendar.ParseCustom(settings.CustomHolidays)
            .Select(x => HolidayCalendar.FormatCustom(x.Date, x.Name)).Distinct().ToList();
        settings.SurchargeNightPercent = Math.Clamp(settings.SurchargeNightPercent, 0, 300);
        settings.SurchargeWeekendPercent = Math.Clamp(settings.SurchargeWeekendPercent, 0, 300);
        settings.SurchargeHolidayPercent = Math.Clamp(settings.SurchargeHolidayPercent, 0, 300);
        settings.MaxConsecutiveDays = Math.Clamp(settings.MaxConsecutiveDays, 0, 31);
        settings.MaxWeeklyHours = Math.Clamp(settings.MaxWeeklyHours, 0, 100);
        settings.AutoStaffFairnessWeight = Math.Clamp(settings.AutoStaffFairnessWeight, 0, 10);
        settings.AutoStaffTargetHoursWeight = Math.Clamp(settings.AutoStaffTargetHoursWeight, 0, 10);
        settings.AutoStaffRestWeight = Math.Clamp(settings.AutoStaffRestWeight, 0, 10);
        settings.CalendarSelectedViewIndex = Math.Clamp(settings.CalendarSelectedViewIndex, 0, 2);
        settings.CalendarSearchText ??= string.Empty;

        settings.UserUiPreferences ??= new Dictionary<string, UserUiPreferences>(StringComparer.OrdinalIgnoreCase);
        var normalized = new Dictionary<string, UserUiPreferences>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in settings.UserUiPreferences)
        {
            var key = pair.Key?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(key) || pair.Value is null)
                continue;
            Normalize(pair.Value);
            normalized[key] = pair.Value;
        }
        settings.UserUiPreferences = normalized;
    }

    private static void Normalize(UserUiPreferences preferences)
    {
        preferences.CalendarSelectedViewIndex = Math.Clamp(preferences.CalendarSelectedViewIndex, 0, 2);
        preferences.CalendarSearchText ??= string.Empty;
        preferences.AppTourLastShownVersion = Math.Max(0, preferences.AppTourLastShownVersion);
        preferences.AppTourCompletedVersion = Math.Max(0, preferences.AppTourCompletedVersion);
        preferences.DashboardStaffingExpandedIds ??= new List<int>();
        preferences.DashboardStaffingCollapsedIds ??= new List<int>();
        preferences.ThemeMode = ThemeService.NormalizeMode(preferences.ThemeMode);
        preferences.FontScale = preferences.FontScale is "Klein" or "Gross" ? preferences.FontScale : "Normal";
        preferences.UiDensity = preferences.UiDensity == "Kompakt" ? "Kompakt" : "Luftig";
    }
}
