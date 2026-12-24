using System.IO;
using System.Text;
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
