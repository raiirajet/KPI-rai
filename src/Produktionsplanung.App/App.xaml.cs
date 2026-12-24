using System.Windows;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App;

public partial class App : Application
{
    private static bool globalHandlersRegistered;

    /// <summary>
    /// V16 Gesamtprüfung: kein unbehandelter Fehler beendet die App ohne
    /// deutsche Meldung. UI-Fehler werden protokolliert und die App bleibt
    /// offen, wo das vertretbar ist.
    /// </summary>
    private void RegisterGlobalExceptionHandlers()
    {
        if (globalHandlersRegistered)
            return;
        globalHandlersRegistered = true;
        DispatcherUnhandledException += (_, args) =>
        {
            FriendlyError.Log("Unbehandelter UI-Fehler", args.Exception);
            args.Handled = true;
            try
            {
                MessageBox.Show(
                    FriendlyError.Describe(args.Exception) +
                    "\n\nDie Anwendung bleibt geöffnet. Bitte die letzte Aktion prüfen und ggf. die Ansicht aktualisieren.",
                    "SolutionCompakt – Fehler",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch
            {
                // Meldung darf selbst nie zum Absturz führen.
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
                FriendlyError.Log("Unbehandelter Hintergrund-Fehler", exception);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            FriendlyError.Log("Unbeobachteter Task-Fehler", args.Exception);
            args.SetObserved();
        };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        RegisterGlobalExceptionHandlers();
        try
        {
            await OnStartupCore(e);
        }
        catch (Exception ex)
        {
            FriendlyError.Log("Startfehler", ex);
            try
            {
                MessageBox.Show(
                    "SolutionCompakt konnte nicht vollständig gestartet werden.\n\n" +
                    FriendlyError.Describe(ex),
                    "SolutionCompakt – Start",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // Siehe oben.
            }
            Shutdown();
        }
    }

    private async System.Threading.Tasks.Task OnStartupCore(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        AppPaths.InitializeStorageMode(e.Args);
        ThemeService.ApplyCurrent();
        FirebaseCompanyClient.RestoreSession();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, args) =>
        { if (sender is Window window && ReferenceEquals(args.OriginalSource, window)) CloudEditBaseline.Attach(window); }));
        CentralModeService.EnsureTemplateExists();
        if (FirebaseCompanyClient.Enabled && CentralModeService.IsEnabled) { MessageBox.Show("Firebase-Firmenkonto und PostgreSQL-Zentralmodus dürfen nicht gleichzeitig aktiviert sein. Bitte den PostgreSQL-Zentralmodus deaktivieren.", "Betriebsart prüfen"); Shutdown(); return; }
        if (CentralModeService.IsEnabled)
            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        if (!StartupHealthService.TryPrepare(out var startupError, out var startupWarning))
        {
            MessageBox.Show(startupError, "SolutionCompakt – Startprüfung", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        if (!string.IsNullOrWhiteSpace(startupWarning))
            MessageBox.Show(startupWarning, "SolutionCompakt – Speicherhinweis", MessageBoxButton.OK, MessageBoxImage.Warning);

        try
        {
            if (CentralModeService.IsEnabled)
            {
                CentralModeService.EnsureLocalCompanyIdentityFromProfile();
                var initialization = await CentralDatabaseService.InitializeAsync();
                CentralModeService.UpdateProfileFromLocalIdentity();
                if (initialization.Migrated)
                {
                    MessageBox.Show(
                        "Der zentrale Mehrbenutzerbetrieb wurde eingerichtet.\n\n" +
                        "Die vorhandene lokale Datenbank wurde einmalig auf PostgreSQL übertragen. Ab jetzt arbeiten alle entsprechend konfigurierten PCs auf derselben zentralen Datenbank.",
                        "SolutionCompakt – Zentralbetrieb aktiviert",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            else
            {
                using var db = new AppDbContext(AppDatabaseMode.Local);
                db.Database.EnsureCreated();
                DatabaseSchemaUpdater.Apply(db);
                // V16: Altbestand einmalig der Branche zuordnen (idempotent).
                IndustryScope.MigrateUnassigned(db);
                // Auch die Firmen-Arbeitskopie (Cloud-Cache) auf den aktuellen
                // Stand bringen, damit neue Spalten (z. B. MustChangePassword)
                // schon vor dem Login/PIN-Zugang vorhanden sind.
                if (AppPaths.CloudDatabaseOverride is { } cloudCache && File.Exists(cloudCache))
                {
                    using var cloudDb = new AppDbContext(cloudCache);
                    DatabaseSchemaUpdater.Apply(cloudDb);
                    IndustryScope.MigrateUnassigned(cloudDb);
                }
                if (!FirebaseCompanyClient.Enabled) DemoDataSeeder.Seed(db);
                CompanyIdentityService.EnsureExistingInstallationIdentity();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "SolutionCompakt konnte den Datenspeicher nicht initialisieren.\n\n" + FriendlyError.Describe(ex) +
                (CentralModeService.IsEnabled
                    ? $"\n\nZentralmodus-Konfiguration: {CentralModeService.ConfigPath}"
                    : string.Empty),
                "SolutionCompakt – Datenbank",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
            return;
        }

        var licenseGate = await LicenseService.EvaluateStartupAsync();
        if (!licenseGate.Allowed && string.Equals(licenseGate.Status, "suspended", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                LicenseService.SuspendedMessage,
                "SolutionCompakt – Installation gesperrt",
                MessageBoxButton.OK,
                MessageBoxImage.Stop);
            Shutdown();
            return;
        }

        // V15: Firma im Papierkorb/gelöscht – Lizenzfenster mit verständlicher
        // Meldung, Export/Entfernen der lokalen Daten und erneuter Prüfung
        // nach Wiederherstellung. Kein Trial-/Offline-Zugang.
        if (!licenseGate.Allowed && LicenseService.IsCompanyGoneStatus(licenseGate.Status))
        {
            var trashWindow = new LicenseWindow(licenseGate.Message);
            if (trashWindow.ShowDialog() != true)
            {
                Shutdown();
                return;
            }
            licenseGate = await LicenseService.EvaluateStartupAsync();
            if (!licenseGate.Allowed)
            {
                MessageBox.Show(
                    licenseGate.Message,
                    "SolutionCompakt – kein Zugang",
                    MessageBoxButton.OK,
                    MessageBoxImage.Stop);
                Shutdown();
                return;
            }
        }

        if (!licenseGate.Allowed && (CentralModeService.IsEnabled || (AuthenticationService.HasUsers() && !FirebaseCompanyClient.Enabled)))
        {
            var licenseWindow = new LicenseWindow(licenseGate.Message);
            if (licenseWindow.ShowDialog() != true)
            {
                Shutdown();
                return;
            }

            licenseGate = await LicenseService.EvaluateStartupAsync();
            if (!licenseGate.Allowed)
            {
                var blocking = LicenseService.IsBlockingStatus(licenseGate.Status);
                MessageBox.Show(
                    blocking ? LicenseService.BlockingMessage(licenseGate.Status, licenseGate.PurgeAfterUtc) : licenseGate.Message,
                    blocking ? "SolutionCompakt – kein Zugang" : "SolutionCompakt – Registrierung erforderlich",
                    MessageBoxButton.OK,
                    blocking ? MessageBoxImage.Stop : MessageBoxImage.Warning);
                Shutdown();
                return;
            }
        }

        var login = new LoginWindow();
        if (login.ShowDialog() != true || !SessionService.IsAuthenticated)
        {
            Shutdown();
            return;
        }

        if (licenseGate.IsTrial && !FirebaseCompanyClient.Enabled)
        {
            MessageBox.Show(
                $"DEMO-Version · {licenseGate.TrialDaysRemaining} Tag(e) Testphase verbleibend.\n\nEigentum von Irajet Ramadani – nur zu Testzwecken zu verwenden.",
                "SolutionCompakt – DEMO",MessageBoxButton.OK,MessageBoxImage.Information);
        }

        var main = new MainWindow();
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
        OnlineAccessSyncService.StartRetryWorker();
        if (FirebaseCompanyClient.Enabled) { main.EnableCentralMessageMode(); FirebaseCompanySync.Start(); }

        if (CentralModeService.IsEnabled)
        {
            main.EnableCentralMessageMode();
            var realtime = await CentralRealtimeService.StartAsync();
            if (!realtime.Success)
            {
                MessageBox.Show(
                    realtime.Message + "\n\nDie zentrale Datenbank bleibt nutzbar, aber automatische Echtzeit-Aktualisierungen zwischen PCs sind bis zur Wiederherstellung der Serververbindung eingeschränkt.",
                    "SolutionCompakt – Echtzeitverbindung",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        OnlineAccessSyncService.StopRetryWorker();
        FirebaseCompanySync.Stop();
        try
        {
            if (SessionService.IsAuthenticated)
                AuditService.Log("Abmeldung", "Session", SessionService.CurrentUser?.Id.ToString(), null);

            var settings = AppSettingsService.Load();
            if (!CentralModeService.IsEnabled && settings.AutoBackupOnExit && !SessionService.RequiresRestart)
                BackupService.CreateAutomaticBackup(settings);
        }
        catch
        {
            // Ein Fehler beim Auto-Backup/Audit darf das Beenden der Anwendung nicht blockieren.
        }
        finally
        {
            if (CentralModeService.IsEnabled)
            {
                try { CentralRealtimeService.StopAsync().GetAwaiter().GetResult(); } catch { }
            }
            SessionService.SignOut();
            StartupHealthService.Release();
        }

        base.OnExit(e);
    }
}
