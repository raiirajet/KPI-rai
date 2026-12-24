using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using Produktionsplanung.App;
using Produktionsplanung.App.Services;

internal static partial class Program
{
    // V15-Fix 1.0.24: cloud-schema.json fehlt neben der EXE (Portable-EXE
    // allein kopiert) -> früher TypeInitializationException roh in der UI.
    // Jetzt muss das eingebettete Schema greifen, auch bei ungültiger Datei.
    private static void CloudSchemaFallsBackToEmbeddedResource()
    {
        Stream? OpenEmbedded() => typeof(FirebaseCloudStorage).Assembly
            .GetManifestResourceStream(FirebaseCloudStorage.EmbeddedSchemaResourceName);

        // Eingebettete Ressource existiert wirklich (csproj EmbeddedResource).
        using (var embedded = OpenEmbedded())
            Check(embedded is not null, "Embedded cloud-schema.json resource is missing");

        var missing = Path.Combine(AppPaths.RootDirectory, "gibt-es-nicht", "cloud-schema.json");
        var fromMissing = FirebaseCloudStorage.LoadSchemaFrom(missing, OpenEmbedded, out var missingSource);
        Check(missingSource == "Eingebettet", "Missing schema file did not fall back to embedded resource");
        Check(fromMissing.ContainsKey("Employee") && fromMissing.ContainsKey("PlanningAssignment"),
            "Embedded schema is incomplete");
        Check(FirebaseCloudStorage.SupportedKinds.Contains("Employee"),
            "SupportedKinds does not load without crashing");

        // Ungültige Datei (kaputtes JSON und fremdes/altes Schema) -> Fallback.
        var invalid = Path.Combine(AppPaths.RootDirectory, "cloud-schema-invalid.json");
        File.WriteAllText(invalid, "kein json {");
        var fromInvalid = FirebaseCloudStorage.LoadSchemaFrom(invalid, OpenEmbedded, out var invalidSource);
        Check(invalidSource == "Eingebettet" && fromInvalid.ContainsKey("Employee"),
            "Invalid schema file did not fall back to embedded resource");

        File.WriteAllText(invalid, """{"Fremd":{"fields":{"Name":{"type":"string"}}}}""");
        var fromForeign = FirebaseCloudStorage.LoadSchemaFrom(invalid, OpenEmbedded, out var foreignSource);
        Check(foreignSource == "Eingebettet" && fromForeign.ContainsKey("Employee"),
            "Foreign/old schema file did not fall back to embedded resource");

        // Gültige Datei wird bevorzugt.
        var valid = Path.Combine(AppPaths.RootDirectory, "cloud-schema-valid.json");
        File.WriteAllText(valid, """
            {
              "Employee": {"fields": {"Name": {"type": "string"}}},
              "Workstation": {"fields": {"Name": {"type": "string"}}},
              "Shift": {"fields": {"Name": {"type": "string"}}},
              "PlanningAssignment": {"fields": {"Name": {"type": "string"}}}
            }
            """);
        var fromFile = FirebaseCloudStorage.LoadSchemaFrom(valid, OpenEmbedded, out var fileSource);
        Check(fileSource == "Datei" && fromFile.Count == 4, "Valid schema file was not preferred");

        // Beides kaputt: deutsche Meldung, keine TypeInitializationException.
        try
        {
            FirebaseCloudStorage.LoadSchemaFrom(invalid, () => null, out _);
            Check(false, "Broken schema everywhere did not throw");
        }
        catch (InvalidOperationException ex)
        {
            Check(ex.Message.Contains("vollständig neu", StringComparison.Ordinal),
                "Broken schema message is not understandable German");
            Check(!ex.Message.Contains("type initializer", StringComparison.OrdinalIgnoreCase),
                "Broken schema message leaks raw framework text");
        }

        // Rohe englische Framework-Fehler werden nie angezeigt.
        var typeInit = new TypeInitializationException(
            "Produktionsplanung.App.Services.FirebaseCloudStorage",
            new FileNotFoundException("Could not find file 'cloud-schema.json'."));
        var described = FriendlyError.Describe(typeInit);
        Check(described == FriendlyError.MissingProgramFileMessage,
            "TypeInitializationException was not translated to German");
        Check(!described.Contains("type initializer", StringComparison.OrdinalIgnoreCase),
            "Translated message still contains raw framework text");
        Check(FriendlyError.Describe(new InvalidOperationException("Sequence contains no elements"))
                == FriendlyError.GenericMessage,
            "English framework message was shown raw");
    }

    // V15: trashed/deleted sperrt wie suspended – kein Trial, kein Offline.
    private static void CompanyTrashLicenseGateBlocksTrialAndOffline()
    {
        var now = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
        var trialEnd = now.AddDays(5);
        var purge = now.AddDays(30);

        var trashed = LicenseService.EvaluateGate("trashed", now.AddDays(90), purge,
            trialEnd, now, onlineChecked: true, serverMessage: "Servermeldung");
        Check(!trashed.Allowed && !trashed.IsTrial, "Trashed company was allowed during trial");
        Check(trashed.Message.Contains("Papierkorb", StringComparison.Ordinal) &&
              trashed.Message.Contains("30 Tagen", StringComparison.Ordinal),
            "Trashed message does not explain recycle bin/restore window");
        Check(trashed.PurgeAfterUtc == purge, "Purge date was not carried through");

        var deleted = LicenseService.EvaluateGate("deleted", now.AddDays(90), null,
            trialEnd, now, onlineChecked: true);
        Check(!deleted.Allowed && deleted.Message.Contains("endgültig gelöscht", StringComparison.Ordinal),
            "Deleted company was allowed or message unclear");

        var suspended = LicenseService.EvaluateGate("suspended", null, null,
            trialEnd, now, onlineChecked: true);
        Check(!suspended.Allowed, "Suspended installation was allowed");

        // Gecacht + offline + laufende Testphase: trotzdem gesperrt.
        foreach (var status in new[] { "trashed", "deleted", "suspended" })
        {
            var offline = LicenseService.EvaluateGate(status, now.AddDays(90), purge,
                trialEnd, now, onlineChecked: false, serverMessage: "offline");
            Check(!offline.Allowed && !offline.IsTrial,
                $"Cached {status} allowed offline trial fallback");
        }

        // Gegenproben: aktive Lizenz und normale Testphase bleiben erlaubt.
        var active = LicenseService.EvaluateGate("active", now.AddDays(30), null,
            now.AddDays(-1), now, onlineChecked: true);
        Check(active.Allowed && !active.IsTrial, "Active license was blocked");
        var trial = LicenseService.EvaluateGate("pending", null, null,
            trialEnd, now, onlineChecked: true);
        Check(trial.Allowed && trial.IsTrial, "Normal trial was blocked");
        var expiredTrial = LicenseService.EvaluateGate("pending", null, null,
            now.AddDays(-1), now, onlineChecked: true, serverMessage: "Nicht freigeschaltet.");
        Check(!expiredTrial.Allowed, "Expired trial without license was allowed");
        var offlineActive = LicenseService.EvaluateGate("active", now.AddDays(30), null,
            now.AddDays(-1), now, onlineChecked: false, serverMessage: "offline");
        Check(!offlineActive.Allowed, "Offline use after trial without online check was allowed");

        // Login/Sync-403-Erkennung (code und nur Meldung).
        var loginTrashed = new FirebaseCloudException(HttpStatusCode.Forbidden,
            "Diese Firma befindet sich im Papierkorb.", code: "company_trashed", purgeAfterUtc: purge);
        Check(LicenseService.TryGetCompanyBlock(loginTrashed, out var loginStatus, out var loginPurge) &&
              loginStatus == "trashed" && loginPurge == purge,
            "company_trashed login error was not recognized");
        Check(FriendlyError.Describe(loginTrashed).Contains("Papierkorb", StringComparison.Ordinal),
            "Trashed login error was not shown understandably");

        var syncDeleted = new FirebaseCloudException(HttpStatusCode.Forbidden,
            "Diese Firma wurde endgültig gelöscht.");
        Check(LicenseService.TryGetCompanyBlock(syncDeleted, out var syncStatus, out _) &&
              syncStatus == "deleted",
            "Deleted sync 403 message was not recognized");

        var invalidLogin = new FirebaseCloudException(HttpStatusCode.Unauthorized,
            "Benutzername oder Passwort ist nicht korrekt.");
        Check(!LicenseService.TryGetCompanyBlock(invalidLogin, out _, out _),
            "Invalid login was mistaken for trashed/deleted");

        // Cache sperrt lokale Testphase und Offline-Zugang.
        LicenseService.EnsureLocalLicenseIdentity();
        LicenseService.CacheCompanyBlock("trashed", purge);
        var local = LicenseService.GetLocalTrialState();
        Check(!local.Allowed && !local.IsTrial &&
              local.Message.Contains("Papierkorb", StringComparison.Ordinal),
            "Cached trashed status did not block local trial state");
        FirebaseCompanyClient.Profile = new FirebaseCompanyProfile
        {
            CompanyId = Guid.NewGuid().ToString("N"),
            CompanyCode = "TEST-1",
            Username = "admin",
            Role = "Administrator",
            LicenseValidUntilUtc = DateTime.UtcNow.AddDays(30),
            LastVerifiedAtUtc = DateTime.UtcNow
        };
        Check(!FirebaseCompanyClient.OfflineAccessAllowed,
            "Cached trashed status allowed offline access");
        LicenseService.ClearCachedCompanyBlock();
        Check(AppSettingsService.Load().LicenseStatus == "active" &&
              AppSettingsService.Load().LicensePurgeAfterUtc is null,
            "Restored company block was not cleared from cache");
        FirebaseCompanyClient.Profile = null;
    }

    private static void CompanyTrashWindowsShowLocalDataOptions()
    {
        var purge = DateTime.UtcNow.AddDays(30);
        AppSettingsService.Update(settings =>
        {
            settings.CompanyName = "Papierkorb GmbH";
            settings.CompanyCode = "SC-TEST1";
            settings.CompanyId = Guid.NewGuid().ToString("N");
            settings.LicenseStatus = "trashed";
            settings.LicensePurgeAfterUtc = purge;
        });

        var login = new LoginWindow();
        var loginPanel = (Border)login.FindName("TrashPanel");
        var loginText = (TextBlock)login.FindName("TrashTextBlock");
        Check(loginPanel.Visibility == Visibility.Visible, "Login trash panel is not visible");
        Check(loginText.Text.Contains("Papierkorb", StringComparison.Ordinal),
            "Login trash panel does not explain recycle bin");
        login.Close();

        var license = new LicenseWindow();
        var licensePanel = (Border)license.FindName("TrashPanel");
        var registration = (StackPanel)license.FindName("RegistrationPanel");
        Check(licensePanel.Visibility == Visibility.Visible, "License trash panel is not visible");
        Check(registration.Visibility == Visibility.Collapsed,
            "Registration form is still shown for trashed company");
        license.Close();
    }

    private static void CompanyTrashLocalDataArchiveAndRemove()
    {
        var companyId = Guid.NewGuid().ToString("N");
        AppSettingsService.Update(settings =>
        {
            settings.CompanyName = "Entfernen GmbH";
            settings.CompanyCode = "SC-TEST2";
            settings.CompanyId = companyId;
            settings.FirebaseCompanyEnabled = true;
            settings.LicenseStatus = "deleted";
            settings.LicenseInstallationId = "alte-installation";
            settings.LicenseSecret = "altes-geheimnis";
            settings.TrialStartedAtUtc = DateTime.UtcNow.AddDays(-20);
        });
        var cloudCache = Path.Combine(AppPaths.DataDirectory, "Cloud", companyId, "1-Administrator");
        Directory.CreateDirectory(cloudCache);
        File.WriteAllText(Path.Combine(cloudCache, "produktionsplanung.db"), "cloud-cache");
        Directory.CreateDirectory(AppPaths.ConfigDirectory);
        var sessionFile = Path.Combine(AppPaths.ConfigDirectory, "firebase-company-session.bin");
        File.WriteAllText(sessionFile, "session");
        Check(File.Exists(AppPaths.LocalDatabasePath), "Local database missing before archive test");

        var archive = CompanyIdentityService.ArchiveLocalCompanyData("Test-Export");
        Check(Directory.Exists(archive), "Archive directory was not created");
        Check(File.Exists(Path.Combine(archive, "README.txt")), "Archive README missing");
        Check(File.Exists(Path.Combine(archive, "settings.json")), "Archive settings missing");
        Check(File.Exists(Path.Combine(archive, "Cloud-Arbeitskopie", "1-Administrator", "produktionsplanung.db")),
            "Cloud working copy was not archived");
        Check(File.Exists(AppPaths.LocalDatabasePath), "Archive/export deleted local data");

        var removeArchive = CompanyIdentityService.RemoveLocalCompanyData();
        Check(Directory.Exists(removeArchive), "Forced archive before removal is missing");
        Check(!File.Exists(AppPaths.LocalDatabasePath), "Local database was not removed");
        Check(!Directory.Exists(Path.Combine(AppPaths.DataDirectory, "Cloud", companyId)),
            "Cloud working copy was not removed");
        Check(!File.Exists(sessionFile), "Firebase session was not removed");
        var settings = AppSettingsService.Load();
        Check(settings.CompanyId == string.Empty && settings.CompanyCode == string.Empty,
            "Company identity was not reset");
        Check(settings.LicenseStatus == string.Empty && settings.LicensePurgeAfterUtc is null,
            "Trashed/deleted license cache was not reset");
        Check(settings.LicenseInstallationId == string.Empty && settings.TrialStartedAtUtc is null,
            "License identity was not reset for a fresh installation");
        Check(!settings.FirebaseCompanyEnabled, "Firebase company mode was not reset");
    }
}
