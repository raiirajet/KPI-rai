using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;

namespace Produktionsplanung.App.Services;

public static class CompanyIdentityService
{
    public const string LocalRegistrationMode = "LocalOffline";
    public const string LegacyMigrationMode = "LegacyMigration";
    public const string SellerCloudMode = "SellerCloud";
    public const string SellerOfflinePackageMode = "SellerOfflinePackage";

    public static AppSettings EnsureExistingInstallationIdentity()
    {
        var settings = AppSettingsService.Load();
        if (!string.IsNullOrWhiteSpace(settings.CompanyId) &&
            !string.IsNullOrWhiteSpace(settings.CompanyCode))
            return settings;

        using var db = new AppDbContext();
        if (!db.UserAccounts.AsNoTracking().Any())
            return settings;

        return AppSettingsService.Update(value =>
        {
            value.CompanyId = string.IsNullOrWhiteSpace(value.CompanyId)
                ? Guid.NewGuid().ToString("N")
                : value.CompanyId;
            value.CompanyCode = string.IsNullOrWhiteSpace(value.CompanyCode)
                ? BuildUniqueLocalCode(value.CompanyName)
                : NormalizeCode(value.CompanyCode);
            if (string.IsNullOrWhiteSpace(value.CompanyRegistrationMode))
                value.CompanyRegistrationMode = LegacyMigrationMode;
            value.CompanyRegisteredAtUtc ??= DateTime.UtcNow;
        });
    }

    public static (bool Success, string Message, AppSettings? Settings) RegisterLocalCompany(
        string companyName,
        string companyCode)
    {
        using var db = new AppDbContext();
        if (db.UserAccounts.AsNoTracking().Any())
            return (false, "Die Firmenregistrierung wurde bereits abgeschlossen. Eine zweite Firma kann in dieser Installation nicht angelegt werden.", null);

        var name = NormalizeDisplayName(companyName);
        if (name.Length < 2)
            return (false, "Bitte einen gültigen Firmennamen eingeben.", null);

        var code = NormalizeCode(companyCode);
        if (code.Length < 3 || code.Length > 24)
            return (false, "Der Firmen-Code muss 3 bis 24 Zeichen lang sein.", null);
        if (code.Any(c => !(char.IsLetterOrDigit(c) || c == '-')))
            return (false, "Der Firmen-Code darf nur Buchstaben, Zahlen und Bindestriche enthalten.", null);

        var current = AppSettingsService.Load();
        var hasExistingIdentity =
            !string.IsNullOrWhiteSpace(current.CompanyId) &&
            !string.IsNullOrWhiteSpace(current.CompanyCode) &&
            !string.IsNullOrWhiteSpace(current.CompanyName) &&
            !string.Equals(current.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase);

        if (hasExistingIdentity)
        {
            var sameName = string.Equals(
                NormalizeNameForComparison(current.CompanyName),
                NormalizeNameForComparison(name),
                StringComparison.Ordinal);
            var sameCode = string.Equals(
                NormalizeCode(current.CompanyCode),
                code,
                StringComparison.Ordinal);

            if (!sameName || !sameCode)
            {
                return (false,
                    $"Diese Installation ist bereits für „{current.CompanyName}“ ({current.CompanyCode}) registriert. " +
                    "Eine zweite Firma bzw. ein zweiter Firmenname ist nicht zulässig.",
                    null);
            }

            if (!string.Equals(current.CompanyRegistrationMode, LocalRegistrationMode, StringComparison.Ordinal))
                return (false, "Diese Installation ist bereits einer Firma zugeordnet.", null);

            // An interrupted first setup may have persisted the company identity before the
            // administrator account was created. Reusing the exact same identity is safe and
            // lets the user finish setup without creating or overwriting another company.
            return (true, "Die bereits gespeicherte Firmenregistrierung wird fortgesetzt.", current);
        }

        if (!string.IsNullOrWhiteSpace(current.CompanyId) &&
            !string.IsNullOrWhiteSpace(current.CompanyCode) &&
            !string.Equals(current.CompanyRegistrationMode, LocalRegistrationMode, StringComparison.Ordinal))
        {
            return (false, "Diese Installation ist bereits einer Firma zugeordnet.", null);
        }

        var settings = AppSettingsService.Update(value =>
        {
            value.CompanyName = name;
            value.CompanyId = string.IsNullOrWhiteSpace(value.CompanyId)
                ? Guid.NewGuid().ToString("N")
                : value.CompanyId;
            value.CompanyCode = code;
            value.CompanyRegistrationMode = LocalRegistrationMode;
            value.CompanyRegisteredAtUtc = DateTime.UtcNow;
        });
        return (true, "Firma wurde lokal registriert.", settings);
    }

    /// <summary>
    /// Gleiche Firma trotz abweichender ID? Das kommt vor, wenn eine alte
    /// Installation ihre Firmen-ID lokal erzeugt hat (LegacyMigration),
    /// die Cloud-Firma aber dieselbe Firma mit eigenem Datensatz ist.
    /// Erkennbar an gleichem Firmen-Code und gleichem Namen.
    /// </summary>
    public static bool IsSameCompany(AppSettings settings, string? companyCode, string? companyName) =>
        string.Equals(NormalizeCode(settings.CompanyCode), NormalizeCode(companyCode), StringComparison.Ordinal) &&
        string.Equals(NormalizeNameForComparison(settings.CompanyName),
            NormalizeNameForComparison(companyName ?? string.Empty), StringComparison.Ordinal);

    /// <summary>
    /// Verbindet diese Installation mit einer anderen (Cloud-)Firma, ohne
    /// Daten zu vermischen: Zuerst Backup + Archiv der lokalen Installation,
    /// dann Firmen-Identität umstellen. Die lokale Datenbank bleibt als
    /// Archiv erhalten und wird nicht in die neue Firma importiert
    /// (Import nur nach ausdrücklicher Bestätigung im Login-Ablauf und nur
    /// bei gleicher Firma). Gibt den Backup-Pfad zurück.
    /// </summary>
    public static string ArchiveLocalInstallationAndRebind(
        string newCompanyId, string newCompanyCode, string newCompanyName)
    {
        var current = AppSettingsService.Load();
        var previousOverride = AppPaths.CloudDatabaseOverride;
        string backupPath;
        try
        {
            // Backup muss die lokale Datenbank sichern, nicht einen
            // allfälligen Cloud-Cache einer früheren Firma.
            AppPaths.CloudDatabaseOverride = null;
            backupPath = BackupService.CreateAutomaticBackup(current);
        }
        finally
        {
            AppPaths.CloudDatabaseOverride = previousOverride;
        }

        var archiveDirectory = Path.Combine(AppPaths.BackupsDirectory,
            $"Archiv-{NormalizeCode(current.CompanyCode)}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(archiveDirectory);
        if (File.Exists(AppPaths.SettingsPath))
            File.Copy(AppPaths.SettingsPath, Path.Combine(archiveDirectory, "settings.json"), overwrite: true);
        File.WriteAllText(Path.Combine(archiveDirectory, "README.txt"),
            $"Archiv der lokalen Installation vor dem Verbinden mit einer anderen Firma.\n" +
            $"Vorher: {current.CompanyName} ({current.CompanyCode}), ID {current.CompanyId}\n" +
            $"Nachher: {newCompanyName} ({NormalizeCode(newCompanyCode)}), ID {newCompanyId}\n" +
            $"Backup: {backupPath}\n" +
            "Die lokalen Daten wurden nicht in die neue Firma übernommen.\n");

        QuickAccessService.Clear();
        AppSettingsService.Update(value =>
        {
            value.CompanyId = newCompanyId;
            value.CompanyCode = NormalizeCode(newCompanyCode);
            value.CompanyName = NormalizeDisplayName(newCompanyName);
            value.CompanyRegistrationMode = "firebase";
            value.CompanyRegisteredAtUtc = DateTime.UtcNow;
            value.FirebaseCompanyEnabled = false;
        });
        AuditService.Log("Firma verbunden", "Company", newCompanyId,
            $"Installation von {current.CompanyName} ({current.CompanyCode}) mit {newCompanyName} ({NormalizeCode(newCompanyCode)}) verbunden; lokales Backup: {backupPath}");
        return backupPath;
    }

    /// <summary>
    /// V15: Lokale Daten der (im Papierkorb befindlichen/gelöschten) Firma
    /// exportieren/archivieren, ohne etwas zu löschen. Wiederverwendet das
    /// bestehende Backup (.kpibackup der lokalen Datenbank) und legt zusätzlich
    /// Einstellungen und – falls vorhanden – die Cloud-Arbeitskopie dieser
    /// Firma in einen Archivordner. Gibt den Archivordner zurück.
    /// </summary>
    public static string ArchiveLocalCompanyData(string reason)
    {
        if (CentralModeService.IsEnabled)
            throw new InvalidOperationException(
                "Im zentralen Mehrbenutzerbetrieb liegen die Daten in PostgreSQL. " +
                "Ein lokales Archiv ist hier nicht möglich; bitte den Administrator kontaktieren.");
        var current = AppSettingsService.Load();
        var previousOverride = AppPaths.CloudDatabaseOverride;
        string backupPath;
        try
        {
            // Backup muss die lokale Datenbank sichern, nicht den Cloud-Cache.
            AppPaths.CloudDatabaseOverride = null;
            backupPath = File.Exists(AppPaths.LocalDatabasePath)
                ? BackupService.CreateAutomaticBackup(current)
                : "keine lokale Datenbank vorhanden";
        }
        finally
        {
            AppPaths.CloudDatabaseOverride = previousOverride;
        }

        var code = NormalizeCode(current.CompanyCode);
        var archiveDirectory = Path.Combine(AppPaths.BackupsDirectory,
            $"Archiv-{(code.Length == 0 ? "Firma" : code)}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(archiveDirectory);
        if (File.Exists(AppPaths.SettingsPath))
            File.Copy(AppPaths.SettingsPath, Path.Combine(archiveDirectory, "settings.json"), overwrite: true);

        var cloudCache = CloudCacheDirectory(current.CompanyId);
        if (cloudCache is not null && Directory.Exists(cloudCache))
            CopyDirectory(cloudCache, Path.Combine(archiveDirectory, "Cloud-Arbeitskopie"));

        File.WriteAllText(Path.Combine(archiveDirectory, "README.txt"),
            $"Archiv der lokalen Firmendaten ({reason}).\n" +
            $"Firma: {current.CompanyName} ({current.CompanyCode}), ID {current.CompanyId}\n" +
            $"Lizenzstatus: {current.LicenseStatus}\n" +
            $"Backup der lokalen Datenbank: {backupPath}\n" +
            "Es wurde nichts gelöscht. Das Backup (.kpibackup) kann später über die " +
            "Backup-Wiederherstellung eingelesen werden, solange die Installation " +
            "wieder zu dieser Firma gehört.\n");
        return archiveDirectory;
    }

    /// <summary>
    /// V15: Lokale Daten dieser Firma entfernen und die Installation
    /// zurücksetzen. Nur nach ausdrücklicher Bestätigung in der Oberfläche
    /// aufrufen. Ein Archiv/Backup wird hier erzwungen: Schlägt das Archiv
    /// fehl, wird nichts gelöscht. Das Archiv selbst bleibt erhalten.
    /// Danach ist ein Neustart nötig (Benutzerliste/Sitzung sind veraltet).
    /// </summary>
    public static string RemoveLocalCompanyData()
    {
        if (CentralModeService.IsEnabled)
            throw new InvalidOperationException(
                "Im zentralen Mehrbenutzerbetrieb liegen die Daten in PostgreSQL und " +
                "können hier nicht lokal entfernt werden. Bitte den Administrator kontaktieren.");
        var current = AppSettingsService.Load();
        // Backup/Archiv erzwingen – bei Fehler bricht alles ab, nichts wird gelöscht.
        var archiveDirectory = ArchiveLocalCompanyData("vor dem Entfernen der lokalen Firmendaten");

        SessionService.SignOut();
        QuickAccessService.Clear();
        FirebaseCompanyClient.ClearSession();
        SqliteConnection.ClearAllPools();

        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            var databaseFile = AppPaths.LocalDatabasePath + suffix;
            if (File.Exists(databaseFile))
                File.Delete(databaseFile);
        }
        var cloudCache = CloudCacheDirectory(current.CompanyId);
        if (cloudCache is not null && Directory.Exists(cloudCache))
            Directory.Delete(cloudCache, recursive: true);

        // Installation zurücksetzen: Firmenidentität, Lizenz (inkl. Papierkorb-
        // Cache) und firmenbezogene Einstellungen entfernen. Die Lizenz-
        // Identität wird neu erzeugt, sonst würde der Server diese
        // Installation weiterhin als gelöschte Firma führen.
        AppSettingsService.Update(value =>
        {
            value.CompanyName = "SolutionCompakt";
            value.CompanyId = string.Empty;
            value.CompanyCode = string.Empty;
            value.CompanyRegistrationMode = string.Empty;
            value.CompanyRegisteredAtUtc = null;
            value.SiteName = string.Empty;
            value.CompanyLogoBase64 = string.Empty;
            value.FirebaseCompanyEnabled = false;
            value.OnlineWeekPublications.Clear();
            value.PendingOnlineAccessSync = null;
            value.LastOnlineAccessSyncAtUtc = null;
            value.LastOnlineWeekPreparedAtUtc = null;
            value.LastOnlineWeekPreparedId = string.Empty;
            value.LicenseEmail = string.Empty;
            value.LicenseStatus = string.Empty;
            value.LicenseValidUntilUtc = null;
            value.LicensePurgeAfterUtc = null;
            value.LicenseLastCheckedAtUtc = null;
            value.LicenseInstallationId = string.Empty;
            value.LicenseSecret = string.Empty;
            value.TrialStartedAtUtc = null;
            value.RecoveryCodeHash = string.Empty;
            value.RecoveryCodeSalt = string.Empty;
            value.RecoveryCodeCreatedAtUtc = null;
            value.RecoveryCodePendingSupportSync = string.Empty;
            value.RecoveryCodeLastSupportSyncAtUtc = null;
            value.UserUiPreferences.Clear();
        });
        return archiveDirectory;
    }

    private static string? CloudCacheDirectory(string? companyId)
    {
        var id = (companyId ?? string.Empty).Trim();
        // Nur ein einfacher Ordnername, nie ein Pfad aus den Einstellungen.
        if (id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            id.Contains('/') || id.Contains('\\'))
            return null;
        return Path.Combine(AppPaths.DataDirectory, "Cloud", id);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var directory in Directory.GetDirectories(source))
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }

    public static bool IsRegistered()
    {
        var settings = AppSettingsService.Load();
        return !string.IsNullOrWhiteSpace(settings.CompanyId) &&
               !string.IsNullOrWhiteSpace(settings.CompanyCode) &&
               !string.IsNullOrWhiteSpace(settings.CompanyName) &&
               !string.Equals(settings.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeCode(string? value)
    {
        var source = (value ?? string.Empty).Trim().ToUpperInvariant();
        var builder = new StringBuilder(source.Length);
        var previousDash = false;
        foreach (var c in source)
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
                previousDash = false;
            }
            else if (!previousDash && builder.Length > 0)
            {
                builder.Append('-');
                previousDash = true;
            }
        }

        return builder.ToString().Trim('-');
    }

    public static string SuggestCode(string? companyName)
    {
        var baseCode = NormalizeCode(companyName);
        if (string.IsNullOrWhiteSpace(baseCode))
            return string.Empty;
        if (baseCode.Length > 18)
            baseCode = baseCode[..18].Trim('-');
        return baseCode;
    }

    public static string CreateRegistrationCode(string? companyName) => BuildUniqueLocalCode(companyName);

    private static string NormalizeDisplayName(string? value) =>
        string.Join(' ', (value ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string NormalizeNameForComparison(string? value) =>
        NormalizeDisplayName(value).ToUpperInvariant();

    private static string BuildUniqueLocalCode(string? companyName)
    {
        var prefix = SuggestCode(companyName);
        if (string.IsNullOrWhiteSpace(prefix) || string.Equals(prefix, "SOLUTIONCOMPAKT", StringComparison.Ordinal))
            prefix = "SC";
        if (prefix.Length > 17)
            prefix = prefix[..17].Trim('-');
        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return $"{prefix}-{suffix}";
    }
}
