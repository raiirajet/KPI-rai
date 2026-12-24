using System.Windows;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;
using Produktionsplanung.App.Views;

namespace Produktionsplanung.App;

public partial class LoginWindow : Window
{
    private readonly bool _hasUsers;
    private bool _registrationMode;
    private bool _quickAccessMode;
    private int _failedPinAttempts;

    public LoginWindow()
    {
        InitializeComponent();
        _hasUsers = AuthenticationService.HasUsers();
        ModeSwitchContainer.Visibility = _hasUsers ? Visibility.Collapsed : Visibility.Visible;

        ApplyLoginMode(preferQuickAccess: _hasUsers);
        CloudCompanyCodeBox.Text = AppSettingsService.Load().CompanyCode;
        RefreshCompanyCodeDisplay();
        var cachedSettings = AppSettingsService.Load();
        if (LicenseService.IsCompanyGoneStatus(cachedSettings.LicenseStatus))
            ShowCompanyGonePanel(cachedSettings.LicenseStatus, cachedSettings.LicensePurgeAfterUtc);
        CloudLoginCheckBox.IsChecked = FirebaseCompanyClient.Enabled || !_hasUsers;

        Loaded += (_, _) =>
        {
            if (_quickAccessMode)
                QuickPinBox.Focus();
            else if (_registrationMode)
                CompanyNameBox.Focus();
            else
                UsernameBox.Focus();
        };
    }

    private void LoginMode_Click(object sender, RoutedEventArgs e)
    {
        ApplyLoginMode(preferQuickAccess: true);
    }

    private void RegisterMode_Click(object sender, RoutedEventArgs e)
    {
        ApplyRegistrationMode();
    }

    private void ApplyLoginMode(bool preferQuickAccess)
    {
        _registrationMode = false;
        CloudLoginCheckBox.Visibility = Visibility.Visible;
        _failedPinAttempts = 0;
        Title = "SolutionCompakt Anmeldung";
        CompanyPanel.Visibility = Visibility.Collapsed;
        ConfirmPasswordPanel.Visibility = Visibility.Collapsed;
        ForgotPasswordButton.Visibility = Visibility.Visible;
        ConfirmPasswordBox.Clear();
        UpdateModeButtonStyles();

        var remembered = preferQuickAccess && _hasUsers
            ? QuickAccessService.GetRememberedUser()
            : null;

        if (remembered is not null)
        {
            _quickAccessMode = true;
            StandardLoginPanel.Visibility = Visibility.Collapsed;
            QuickAccessPanel.Visibility = Visibility.Visible;
            ModeTitle.Text = "Willkommen zurück";
            ModeDescription.Text = "Diese Anmeldung bleibt auf diesem Gerät gespeichert und ist mit deinem 4-stelligen PIN geschützt.";
            QuickAccessUserBlock.Text = $"{remembered.DisplayName} · {remembered.Username}";
            UsernameBox.Text = remembered.Username;
            RememberMeCheckBox.IsChecked = true;
            SubmitButton.Content = "Mit PIN anmelden";
            SetStatus(string.Empty);
            QuickPinBox.Focus();
            return;
        }

        _quickAccessMode = false;
        QuickAccessPanel.Visibility = Visibility.Collapsed;
        StandardLoginPanel.Visibility = Visibility.Visible;
        ModeTitle.Text = "Anmeldung";
        ApplyCompanyDescription();
        SubmitButton.Content = "Anmelden";

        if (!_hasUsers)
            SetStatus("Auf dieser Installation ist noch kein Benutzerkonto vorhanden. Du kannst dich mit dem Anbieter-Konto anmelden oder die Firma zuerst registrieren.");
        else
            SetStatus(string.Empty);
    }

    private void ApplyRegistrationMode()
    {
        if (_hasUsers)
        {
            ApplyLoginMode(preferQuickAccess: true);
            return;
        }

        _registrationMode = true;
        CloudLoginCheckBox.IsChecked = false;
        CloudLoginCheckBox.Visibility = Visibility.Collapsed;
        _quickAccessMode = false;
        _failedPinAttempts = 0;
        Title = "SolutionCompakt Registrierung";
        QuickAccessPanel.Visibility = Visibility.Collapsed;
        StandardLoginPanel.Visibility = Visibility.Visible;
        CompanyPanel.Visibility = Visibility.Visible;
        ConfirmPasswordPanel.Visibility = Visibility.Visible;
        ForgotPasswordButton.Visibility = Visibility.Collapsed;
        ModeTitle.Text = "Firma registrieren";
        ModeDescription.Text = "Firmenname und erstes Administratorkonto einrichten.";
        SubmitButton.Content = "Firma registrieren und anmelden";

        var current = AppSettingsService.Load();
        if (CompanyIdentityService.IsRegistered())
        {
            CompanyNameBox.Text = current.CompanyName;
            ModeDescription.Text = "Die Firma wurde bereits gespeichert. Schließe die Ersteinrichtung mit dem Administratorkonto ab.";
        }

        if (string.IsNullOrWhiteSpace(UsernameBox.Text))
            UsernameBox.Text = "admin";

        SetStatus(string.Empty);
        UpdateModeButtonStyles();
        CompanyNameBox.Focus();
    }

    private void UpdateModeButtonStyles()
    {
        if (LoginModeButton is null || RegisterModeButton is null)
            return;

        LoginModeButton.Style = (Style)FindResource(_registrationMode
            ? "ActionButtonStyle"
            : "PrimaryActionButtonStyle");
        RegisterModeButton.Style = (Style)FindResource(_registrationMode
            ? "PrimaryActionButtonStyle"
            : "ActionButtonStyle");
    }

    private void SetStatus(string message, bool success = false)
    {
        StatusBlock.Foreground = (System.Windows.Media.Brush)FindResource(success ? "SuccessBrush" : "DangerBrush");
        StatusBlock.Text = message;
    }

    private void ApplyCompanyDescription()
    {
        var company = AppSettingsService.Load();
        if (!string.IsNullOrWhiteSpace(company.CompanyName) &&
            !string.Equals(company.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase))
        {
            ModeDescription.Text = $"{company.CompanyName}\nMit deinem lokalen Benutzerkonto anmelden.";
        }
        else
        {
            ModeDescription.Text = "Mit deinem lokalen Benutzerkonto anmelden.";
        }
    }

    /// <summary>Firmen-Code der aktuell verbundenen Firma fix anzeigen.</summary>
    private void RefreshCompanyCodeDisplay()
    {
        var settings = AppSettingsService.Load();
        if (string.IsNullOrWhiteSpace(settings.CompanyCode))
        {
            CompanyCodePanel.Visibility = Visibility.Collapsed;
            return;
        }
        CompanyCodePanel.Visibility = Visibility.Visible;
        CompanyCodeBlock.Text = string.IsNullOrWhiteSpace(settings.CompanyName) ||
                                string.Equals(settings.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase)
            ? $"Firmen-Code: {settings.CompanyCode}"
            : $"Verbunden mit {settings.CompanyName} · Firmen-Code: {settings.CompanyCode}";
    }

    /// <summary>V15: Papierkorb/gelöscht verständlich anzeigen + lokale Daten anbieten.</summary>
    private void ShowCompanyGonePanel(string status, DateTime? purgeAfterUtc)
    {
        var message = LicenseService.BlockingMessage(status, purgeAfterUtc);
        TrashTextBlock.Text = message +
            "\n\nSie können die lokalen Daten dieser Firma exportieren/archivieren oder – nur nach " +
            "ausdrücklicher Bestätigung und mit Backup vorher – von diesem PC entfernen.";
        TrashPanel.Visibility = Visibility.Visible;
        SetStatus(message);
    }

    private void ArchiveLocal_Click(object sender, RoutedEventArgs e) =>
        CompanyTrashActions.ArchiveWithMessage(this);

    private void RemoveLocal_Click(object sender, RoutedEventArgs e)
    {
        if (CompanyTrashActions.RemoveWithConfirmation(this, AppSettingsService.Load().LicenseStatus))
        {
            DialogResult = false;
            Close();
        }
    }

    private void CopyCompanyCode_Click(object sender, RoutedEventArgs e)
    {
        var code = AppSettingsService.Load().CompanyCode;
        if (string.IsNullOrWhiteSpace(code))
            return;
        Clipboard.SetText(code);
        SetStatus($"Firmen-Code {code} wurde kopiert.", success: true);
    }

    private void ChangeCompanyCode_Click(object sender, RoutedEventArgs e)
    {
        // Ändern heisst: andere Firma verbinden. Die eigentliche Umstellung
        // passiert erst nach erfolgreicher Anmeldung an der neuen Firma,
        // mit Backup/Archiv und ausdrücklicher Bestätigung (LoginCompanyAsync).
        ApplyLoginMode(preferQuickAccess: false);
        CloudLoginCheckBox.IsChecked = true;
        SetStatus("Anderen Firmen-Code eingeben und mit Benutzername/Passwort (oder temporärem Passwort) dieser Firma anmelden. " +
                  "Vor dem Verbinden wird ein Backup der lokalen Daten erstellt; Daten werden nicht vermischt.");
        CloudCompanyCodeBox.Focus();
        CloudCompanyCodeBox.SelectAll();
    }

    private void RememberMe_Changed(object sender, RoutedEventArgs e)
    {
        if (PinSetupPanel is null)
            return;
        PinSetupPanel.Visibility = RememberMeCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (RememberMeCheckBox.IsChecked != true)
        {
            AccessPinBox.Clear();
            ConfirmAccessPinBox.Clear();
        }
    }

    private void SwitchToPassword_Click(object sender, RoutedEventArgs e)
    {
        ApplyLoginMode(preferQuickAccess: false);
        RememberMeCheckBox.IsChecked = true;
        PinSetupPanel.Visibility = Visibility.Visible;
        ModeTitle.Text = "Anmeldung mit Passwort";
        ApplyCompanyDescription();
        SubmitButton.Content = "Anmelden";
        PasswordBox.Focus();
    }

    private bool _submitRunning;

    private async void Submit_Click(object sender, RoutedEventArgs e)
    {
        // V16: Doppelklick-Schutz + Fehler nie unbehandelt aus async void.
        if (_submitRunning)
            return;
        _submitRunning = true;
        SubmitButton.IsEnabled = false;
        try
        {
            await SubmitCoreAsync(sender, e);
        }
        catch (Exception ex)
        {
            SetStatus(FriendlyError.Describe(ex, "Anmeldung"));
        }
        finally
        {
            _submitRunning = false;
            SubmitButton.IsEnabled = true;
        }
    }

    private async Task SubmitCoreAsync(object sender, RoutedEventArgs e)
    {
        SetStatus(string.Empty);

        if (_quickAccessMode)
        {
            var cached = AppSettingsService.Load();
            if (LicenseService.IsCompanyGoneStatus(cached.LicenseStatus))
            { ShowCompanyGonePanel(cached.LicenseStatus, cached.LicensePurgeAfterUtc); return; }
            if (FirebaseCompanyClient.Enabled && AppPaths.CloudDatabaseOverride is null) { ApplyLoginMode(false); SetStatus("Die Firmenarbeitskopie muss neu geladen werden. Bitte mit dem Passwort anmelden."); return; }
            if (FirebaseCompanyClient.Enabled && !await FirebaseCompanyClient.ValidateCachedAsync())
            {
                ApplyLoginMode(preferQuickAccess: false);
                var afterCheck = AppSettingsService.Load();
                if (LicenseService.IsCompanyGoneStatus(afterCheck.LicenseStatus))
                    ShowCompanyGonePanel(afterCheck.LicenseStatus, afterCheck.LicensePurgeAfterUtc);
                else
                    SetStatus("Bitte erneut mit dem Firmenkonto anmelden.");
                return;
            }
            if (FirebaseCompanyClient.Profile?.MustChangePassword == true ||
                QuickAccessService.GetRememberedUser()?.MustChangePassword == true)
            {
                QuickPinBox.Clear();
                ApplyLoginMode(preferQuickAccess: false);
                SetStatus("Für dieses Konto muss zuerst ein neues Passwort gesetzt werden. Bitte mit dem (temporären) Passwort anmelden, nicht mit dem PIN.");
                PasswordBox.Focus();
                return;
            }
            var quick = QuickAccessService.LoginWithPin(QuickPinBox.Password);
            QuickPinBox.Clear();
            if (!quick.Success)
            {
                _failedPinAttempts++;
                SetStatus(quick.Message);
                if (_failedPinAttempts >= 5)
                {
                    SwitchToPassword_Click(sender, e);
                    SetStatus("Zu viele falsche PIN-Versuche. Bitte einmal mit dem Passwort anmelden.");
                }
                else
                {
                    QuickPinBox.Focus();
                }
                return;
            }

            OnlineAccessSyncService.QueueSync(preservePending: true);
            DialogResult = true;
            Close();
            return;
        }

        var username = UsernameBox.Text.Trim();
        var password = PasswordBox.Password;

        if (!_registrationMode && CloudLoginCheckBox.IsChecked != true && string.Equals(username, ProviderAdminService.OwnerEmail, StringComparison.OrdinalIgnoreCase))
        {
            await OpenProviderAdministrationAsync(password);
            return;
        }

        if (!_registrationMode && CloudLoginCheckBox.IsChecked == true)
        {
            await LoginCompanyAsync(username, password.Trim());
            return;
        }

        var localLicense = await LicenseService.EvaluateStartupAsync();
        if (!localLicense.Allowed)
        {
            if (LicenseService.IsCompanyGoneStatus(localLicense.Status))
                ShowCompanyGonePanel(localLicense.Status, localLicense.PurgeAfterUtc);
            else
                SetStatus(localLicense.Message);
            return;
        }
        if (!_registrationMode && !_hasUsers)
        {
            SetStatus("Auf dieser Installation ist noch kein Benutzerkonto vorhanden. Bitte zuerst „Registrieren“ wählen.");
            return;
        }

        string? newlyCreatedRecoveryCode = null;

        if (RememberMeCheckBox.IsChecked == true)
        {
            var pinValidation = QuickAccessService.ValidatePinPair(AccessPinBox.Password, ConfirmAccessPinBox.Password);
            if (pinValidation is not null)
            {
                SetStatus(pinValidation);
                return;
            }
        }

        if (_registrationMode)
        {
            if (password != ConfirmPasswordBox.Password)
            {
                SetStatus("Die Passwörter stimmen nicht überein.");
                return;
            }

            var current = AppSettingsService.Load();
            var companyCode = CompanyIdentityService.IsRegistered()
                ? current.CompanyCode
                : CompanyIdentityService.CreateRegistrationCode(CompanyNameBox.Text);

            var created = AuthenticationService.CreateInitialAdministrator(
                CompanyNameBox.Text,
                companyCode,
                username,
                username,
                password);
            if (!created.Success)
            {
                SetStatus(created.Message);
                return;
            }

            newlyCreatedRecoveryCode = RecoveryCodeService.CreateOrReplaceRecoveryCode(
                allowWithoutAuthenticatedAdministrator: true);
        }

        var login = AuthenticationService.Login(username, password);
        if (!login.Success || login.User is null)
        {
            // Ein temporäres Passwort aus der Lizenzverwaltung gilt auf dem
            // Server (Firmenkonto), nicht in der lokalen Datenbank dieses
            // PCs. Lokal erzeugte Temp-Passwörter kommen oben durch; scheitert
            // ein Temp-Format lokal, auf den Firmen-Weg umschalten statt nur
            // «ungültig» zu melden.
            if (!_registrationMode && PasswordService.IsTemporaryPasswordFormat(password))
            {
                CloudLoginCheckBox.IsChecked = true;
                SetStatus("Dieses temporäre Passwort gilt nicht für die lokale Anmeldung dieses PCs. " +
                          "Stammt es aus der Lizenzverwaltung, gehört es zum Firmenkonto (Cloud): " +
                          "Firmen-Code prüfen und erneut «Anmelden» klicken – oder über «Passwort vergessen?» " +
                          "im Reiter «Temporäres Passwort» direkt ein neues Passwort setzen.");
                CloudCompanyCodeBox.Focus();
                return;
            }
            SetStatus(login.Message);
            return;
        }

        if (!EnsurePasswordChangedLocally(login.User, password))
            return;

        if (RememberMeCheckBox.IsChecked == true)
        {
            var configured = QuickAccessService.Configure(login.User, AccessPinBox.Password, ConfirmAccessPinBox.Password);
            if (!configured.Success)
            {
                SetStatus(configured.Message);
                SessionService.SignOut();
                return;
            }
        }
        else
        {
            QuickAccessService.Clear();
        }

        if (login.User.Role == UserRoles.Administrator && !RecoveryCodeService.HasRecoveryCode())
            newlyCreatedRecoveryCode = RecoveryCodeService.CreateOrReplaceRecoveryCode();

        if (!string.IsNullOrWhiteSpace(newlyCreatedRecoveryCode))
            ShowRecoveryCode(newlyCreatedRecoveryCode);

        OnlineAccessSyncService.QueueSync(preservePending: true);
        DialogResult = true;
        Close();
    }

    private void CloudLogin_Changed(object sender, RoutedEventArgs e)
    {
        if (CloudCompanyPanel is null) return;
        CloudCompanyPanel.Visibility = CloudLoginCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        // «Passwort vergessen» bleibt auch im Cloud-Modus sichtbar (temporäres
        // Passwort vom Administrator / aus der Lizenzverwaltung).
        ForgotPasswordButton.Visibility = _registrationMode ? Visibility.Collapsed : Visibility.Visible;
        if (CloudLoginCheckBox.IsChecked == true) ModeDescription.Text = "Firmen-Code, Benutzername und Passwort verbinden diesen PC mit deiner bestehenden Firma.";
    }
    private async Task LoginCompanyAsync(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(CloudCompanyCodeBox.Text) || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        { SetStatus("Bitte Firmen-Code, Benutzername und Passwort eingeben."); return; }
        if (CentralModeService.IsEnabled) { SetStatus("Diese Installation verwendet PostgreSQL. Die Übernahme dieses Datenbestands muss vor dem Wechsel zum Firebase-Firmenkonto vorbereitet werden."); return; }
        if (RememberMeCheckBox.IsChecked == true && QuickAccessService.ValidatePinPair(AccessPinBox.Password, ConfirmAccessPinBox.Password) is {} pinError)
        { SetStatus(pinError); return; }
        SubmitButton.IsEnabled = false;
        var previousProfile = FirebaseCompanyClient.Profile;
        void Progress() => Dispatcher.InvokeAsync(() => SetStatus(FirebaseCompanySync.Status, true));
        FirebaseCompanySync.Changed += Progress;
        try
        {
            SetStatus("Firmenkonto wird angemeldet…", true);
            var profile = await FirebaseCompanyClient.AuthenticateAsync(CloudCompanyCodeBox.Text.Trim(), username, password);
            var current = AppSettingsService.Load();
            var reboundFromDifferentCompany = false;
            if (CompanyIdentityService.IsRegistered() && !string.Equals(current.CompanyId, profile.CompanyId, StringComparison.OrdinalIgnoreCase))
            {
                // Schutzmechanismus mit Ausweg: Die lokale Installation hat
                // eine eigene Firmen-ID (z. B. LegacyMigration), das Cloud-
                // Konto eine andere. Verbinden ist möglich, aber nur mit
                // Backup/Archiv und ausdrücklicher Bestätigung.
                var sameCompany = CompanyIdentityService.IsSameCompany(current, profile.CompanyCode, profile.CompanyName);
                var answer = MessageBox.Show(
                    $"Diese Installation ist lokal mit „{current.CompanyName}“ ({current.CompanyCode}) verbunden, " +
                    $"das Firmenkonto gehört zu „{profile.CompanyName}“ ({profile.CompanyCode}).\n\n" +
                    (sameCompany
                        ? "Name und Firmen-Code sind gleich – das ist dieselbe Firma, nur mit abweichender interner ID " +
                          "(z. B. aus einer alten Installation). Die Installation kann sicher mit dem Firmenkonto verbunden werden.\n\n"
                        : "Das ist eine andere Firma. Die lokalen Daten werden NICHT in diese Firma übernommen.\n\n") +
                    "Vor dem Verbinden wird ein Backup erstellt und die lokale Installation archiviert. " +
                    "Es geht nichts verloren und es wird nichts vermischt.\n\n" +
                    "Installation jetzt mit dieser Firma verbinden?",
                    "Firma verbinden",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes)
                {
                    FirebaseCompanyClient.Profile = previousProfile;
                    SetStatus("Anmeldung abgebrochen. Diese Installation bleibt mit der bisherigen Firma verbunden.");
                    return;
                }
                SetStatus("Backup wird erstellt und Installation verbunden…", success: true);
                var backupPath = CompanyIdentityService.ArchiveLocalInstallationAndRebind(
                    profile.CompanyId, profile.CompanyCode, profile.CompanyName);
                reboundFromDifferentCompany = !sameCompany;
                RefreshCompanyCodeDisplay();
                SetStatus($"Verbunden. Lokales Backup: {backupPath}", success: true);
            }
            if (profile.MustChangePassword)
            {
                if (profile.TemporaryPasswordExpiresAtUtc is { } temporaryExpiry && temporaryExpiry <= DateTime.UtcNow)
                    throw new InvalidOperationException(
                        $"Das temporäre Passwort ist abgelaufen (gültig bis {temporaryExpiry.ToLocalTime():dd.MM.yyyy HH:mm}). " +
                        "Bitte einen Administrator oder die Lizenzverwaltung um ein neues temporäres Passwort bitten.");
                var dialog = ChangePasswordWindow.RequiredCloud(profile.TemporaryPasswordExpiresAtUtc, password);
                dialog.Owner = this;
                if (dialog.ShowDialog() != true)
                {
                    FirebaseCompanyClient.Profile = previousProfile;
                    PasswordBox.Clear();
                    SetStatus("Passwortänderung abgebrochen. Ohne neues Passwort ist keine Anmeldung möglich.");
                    return;
                }
                var newPassword = dialog.EnteredNewPassword;
                SetStatus("Neues Passwort wird gesetzt…", true);
                await FirebaseCompanyClient.ChangeTemporaryPasswordAsync(
                    CloudCompanyCodeBox.Text.Trim(), username, password, newPassword);
                try { AuthenticationService.ApplyServerPasswordChange(username, newPassword); }
                catch { /* Lokaler Abgleich ist optional; Connect übernimmt das neue Passwort. */ }
                profile = await FirebaseCompanyClient.AuthenticateAsync(CloudCompanyCodeBox.Text.Trim(), username, newPassword);
                if (profile.MustChangePassword)
                    throw new InvalidOperationException("Das Passwort muss weiterhin geändert werden. Bitte erneut anmelden oder einen Administrator kontaktieren.");
                password = newPassword;
            }
            if (profile.DataSetId is null)
            {
                // V15.1: Kein Deadlock mehr. Ein Firmenadministrator gibt die
                // erste Cloud-Übernahme hier direkt frei (nach erfolgreicher
                // Anmeldung und abgeschlossener Passwortänderung oben), statt
                // an sich selbst verwiesen zu werden.
                var choice = FirstCloudRelease.Decide(profile.Role, reboundFromDifferentCompany);
                if (choice == FirstCloudReleaseChoice.BlockedNotAdministrator)
                    throw new InvalidOperationException(FirstCloudRelease.BlockedMessage(profile.CompanyName, profile.Users));

                if (choice == FirstCloudReleaseChoice.AdministratorEmptyOnly)
                {
                    // Lokale Daten gehören zur bisherigen Firma und wurden
                    // beim Verbinden archiviert; sie werden nie importiert.
                    if (MessageBox.Show(
                            $"Die Firma {profile.CompanyName} hat ihre Daten noch nicht freigegeben (erste Cloud-Übernahme steht aus).\n\n" +
                            "Sie sind Firmenadministrator und können die Freigabe jetzt erteilen. " +
                            "Die archivierten lokalen Daten der bisherigen Firma werden dabei NICHT übernommen; " +
                            "die Firma startet mit einem leeren Cloud-Stand.\n\n" +
                            "Erste Cloud-Übernahme jetzt mit leerem Stand freigeben?",
                            "Erste Cloud-Übernahme freigeben", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    { SetStatus("Freigabe abgebrochen. Die Firma hat weiterhin keine Cloud-Daten freigegeben."); return; }
                    SetStatus("Leerer Cloud-Stand wird freigegeben…", true);
                    await FirebaseCompanySync.ImportEmptyAsync();
                }
                else
                {
                    var localCount = 0;
                    if (_hasUsers)
                    {
                        using var preview = new AppDbContext(AppPaths.LocalDatabasePath);
                        localCount = FirebaseCloudStorage.Export(preview).Count;
                    }
                    var answer = MessageBox.Show(
                        $"Die Firma {profile.CompanyName} hat ihre Daten noch nicht freigegeben (erste Cloud-Übernahme steht aus).\n\n" +
                        "Sie sind Firmenadministrator und können die Freigabe jetzt erteilen:\n\n" +
                        $"• JA: Die lokalen Daten dieses PCs ({localCount} Datensätze) als ersten Cloud-Stand übernehmen. " +
                        "Die lokale Datenbank bleibt als Rückfallkopie erhalten.\n" +
                        "• NEIN: Mit leerem Cloud-Stand starten. Vorher wird ein Backup/Archiv der lokalen Daten erstellt.\n" +
                        "• ABBRECHEN: Nichts freigeben.",
                        "Erste Cloud-Übernahme freigeben", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                    if (answer == MessageBoxResult.Cancel)
                    { SetStatus("Freigabe abgebrochen. Die Firma hat weiterhin keine Cloud-Daten freigegeben."); return; }
                    if (answer == MessageBoxResult.Yes && _hasUsers)
                    {
                        SetStatus("Lokale Daten werden als erster Cloud-Stand übernommen…", true);
                        await Task.Run(async () => { using var source = new AppDbContext(AppPaths.LocalDatabasePath); await FirebaseCompanySync.ImportAsync(source); });
                    }
                    else
                    {
                        // Leer starten: lokale Daten vorher sichern/archivieren.
                        if (_hasUsers)
                        {
                            SetStatus("Backup/Archiv der lokalen Daten wird erstellt…", true);
                            var archive = CompanyIdentityService.ArchiveLocalCompanyData("vor leerem Cloud-Start (erste Cloud-Übernahme)");
                            SetStatus($"Archiv erstellt: {archive}", true);
                        }
                        SetStatus("Leerer Cloud-Stand wird freigegeben…", true);
                        await FirebaseCompanySync.ImportEmptyAsync();
                    }
                }
            }
            await FirebaseCompanySync.ConnectAsync(password);
            PasswordBox.Clear();
            if (RememberMeCheckBox.IsChecked == true)
            {
                var configured = QuickAccessService.Configure(SessionService.CurrentUser!, AccessPinBox.Password, ConfirmAccessPinBox.Password);
                if (!configured.Success) throw new InvalidOperationException(configured.Message);
            }
            DialogResult = true; Close();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            FirebaseCompanyClient.Profile = previousProfile;
            if (FirebaseCompanyClient.OfflineAccessAllowed && previousProfile?.Username.Equals(username, StringComparison.OrdinalIgnoreCase) == true && previousProfile.CompanyCode.Equals(CloudCompanyCodeBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var offline = AuthenticationService.Login(username, password);
                if (offline.Success && offline.User is not null)
                {
                    if (EnsurePasswordChangedLocally(offline.User, password))
                    { DialogResult = true; Close(); }
                    return;
                }
            }
            SetStatus("Keine Verbindung zu Firebase. Die erste Firmenanmeldung benötigt Internet; später ist Offline-Arbeit bis zu 24 Stunden nach der letzten Prüfung möglich.");
        }
        catch (Exception ex)
        {
            FirebaseCompanyClient.Profile = previousProfile;
            // V15: 403 company_trashed/company_deleted (korrektes Passwort,
            // Firma im Papierkorb/gelöscht) verständlich anzeigen, nicht
            // generisch „ungültig“, und lokale Daten anbieten.
            if (LicenseService.TryGetCompanyBlock(ex, out var blockStatus, out var purgeAfterUtc))
            {
                LicenseService.CacheCompanyBlock(blockStatus, purgeAfterUtc);
                PasswordBox.Clear();
                ShowCompanyGonePanel(blockStatus, purgeAfterUtc);
            }
            else
            {
                // Nie rohe (englische) Exception-Texte anzeigen.
                SetStatus(FriendlyError.Describe(ex));
            }
        }
        finally { FirebaseCompanySync.Changed -= Progress; SubmitButton.IsEnabled = true; }
    }

    private async Task OpenProviderAdministrationAsync(string password)
    {
        SubmitButton.IsEnabled = false;
        SetStatus("Lizenzverwaltung wird geöffnet…", success: true);
        try
        {
            await ProviderAdminService.SignInAsync(password);
            PasswordBox.Clear();
            SetStatus(string.Empty);
            var window = new ProviderAdminWindow { Owner = this };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            SetStatus(FriendlyError.Describe(ex));
        }
        finally
        {
            SubmitButton.IsEnabled = true;
        }
    }

    private void ForgotPassword_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PasswordRecoveryWindow(UsernameBox.Text, CloudCompanyCodeBox.Text) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            SetStatus("Passwort zurückgesetzt. Bitte mit dem neuen Passwort anmelden. Ein gespeicherter PIN-Zugang wurde aus Sicherheitsgründen ebenfalls aufgehoben.", success: true);
            PasswordBox.Clear();
            RememberMeCheckBox.IsChecked = false;
            PasswordBox.Focus();
        }
    }

    /// <summary>
    /// Zwangsdialog nach lokalem Login mit temporärem Passwort.
    /// Abbrechen («Abmelden») meldet wieder ab und verweigert den Zugang.
    /// </summary>
    private bool EnsurePasswordChangedLocally(UserAccount user, string currentPassword)
    {
        if (!user.MustChangePassword)
            return true;
        var dialog = ChangePasswordWindow.RequiredLocal(user.TemporaryPasswordExpiresAtUtc, currentPassword);
        dialog.Owner = this;
        if (dialog.ShowDialog() == true)
            return true;
        SessionService.SignOut();
        PasswordBox.Clear();
        SetStatus("Passwortänderung abgebrochen. Ohne neues Passwort ist keine Anmeldung möglich.");
        return false;
    }

    private static void ShowRecoveryCode(string code)
    {
        MessageBox.Show(
            "WICHTIG: Bewahre diesen Recovery-Code sicher ausserhalb der App auf.\n\n" +
            $"{code}\n\n" +
            "Mit diesem Code kann am Anmeldefenster ein vergessenes Passwort zurückgesetzt werden – " +
            "aber nur auf diesem PC (dieser Installation). Der Code wird aus Sicherheitsgründen nicht im Klartext " +
            "gespeichert, nicht synchronisiert und kann später nicht angezeigt werden. " +
            "Ohne Code kann ein Administrator oder die Lizenzverwaltung ein temporäres Passwort erzeugen.",
            "SolutionCompakt Recovery-Code",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
