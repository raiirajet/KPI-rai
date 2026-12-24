using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App;

public partial class PasswordRecoveryWindow : Window
{
    public PasswordRecoveryWindow(string? username = null, string? companyCode = null)
    {
        InitializeComponent();
        UsernameBox.Text = username?.Trim() ?? string.Empty;
        TemporaryUsernameBox.Text = username?.Trim() ?? string.Empty;
        CompanyCodeBox.Text = !string.IsNullOrWhiteSpace(companyCode)
            ? companyCode.Trim()
            : AppSettingsService.Load().CompanyCode;
        Loaded += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(UsernameBox.Text))
                UsernameBox.Focus();
            else
                RecoveryCodeBox.Focus();
        };
    }

    private void SetStatus(string message, bool success = false)
    {
        StatusBlock.Text = message;
        StatusBlock.Foreground = new SolidColorBrush(success
            ? Color.FromRgb(22, 163, 74)
            : Color.FromRgb(220, 38, 38));
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        SetStatus(string.Empty);
        if (NewPasswordBox.Password != ConfirmPasswordBox.Password)
        {
            SetStatus("Die Passwörter stimmen nicht überein.");
            return;
        }

        var result = RecoveryCodeService.ResetPassword(
            UsernameBox.Text,
            RecoveryCodeBox.Text,
            NewPasswordBox.Password);

        SetStatus(result.Message, result.Success);
        if (!result.Success)
            return;

        MessageBox.Show(result.Message, "Passwort zurückgesetzt", MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
        Close();
    }

    private async void TemporaryReset_Click(object sender, RoutedEventArgs e)
    {
        SetStatus(string.Empty);
        var companyCode = CompanyCodeBox.Text.Trim();
        var username = TemporaryUsernameBox.Text.Trim();
        var temporaryPassword = TemporaryPasswordBox.Password.Trim();
        var newPassword = TemporaryNewPasswordBox.Password;

        if (string.IsNullOrWhiteSpace(companyCode) || string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(temporaryPassword))
        {
            SetStatus("Bitte Firmen-Code, Benutzername und temporäres Passwort eingeben.");
            return;
        }
        if (newPassword != TemporaryConfirmPasswordBox.Password)
        {
            SetStatus("Die neuen Passwörter stimmen nicht überein.");
            return;
        }
        if (PasswordService.ValidatePassword(newPassword) is { } validation)
        {
            SetStatus(validation);
            return;
        }
        if (string.Equals(temporaryPassword, newPassword, StringComparison.Ordinal))
        {
            SetStatus("Das neue Passwort muss sich vom temporären Passwort unterscheiden.");
            return;
        }

        TemporaryResetButton.IsEnabled = false;
        try
        {
            SetStatus("Neues Passwort wird auf dem Server gesetzt…", success: true);
            await FirebaseCompanyClient.ChangeTemporaryPasswordAsync(
                companyCode, username, temporaryPassword, newPassword);

            // Lokalen Benutzer (falls vorhanden) auf das neue Passwort
            // abgleichen und die Synchronisation anstossen. Ein fehlender
            // lokaler Benutzer ist kein Fehler: Beim nächsten Firmen-Login
            // wird das neue Passwort übernommen.
            string localMessage;
            try
            {
                var local = AuthenticationService.ApplyServerPasswordChange(username, newPassword);
                localMessage = local.Success
                    ? " " + local.Message
                    : " Auf diesem PC gibt es keinen lokalen Benutzer mit diesem Namen; das neue Passwort gilt für die Firmenanmeldung.";
            }
            catch (Exception localEx)
            {
                FriendlyError.Log("Lokaler Passwort-Abgleich fehlgeschlagen", localEx);
                localMessage = " Der lokale Abgleich war nicht möglich; das neue Passwort wird beim nächsten Firmen-Login übernommen.";
            }
            OnlineAccessSyncService.QueueSync();

            var message = "Das neue Passwort wurde gesetzt. Du kannst dich jetzt damit anmelden." + localMessage;
            SetStatus(message, success: true);
            MessageBox.Show(message, "Passwort zurückgesetzt", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (FirebaseCloudException ex)
        {
            // Servermeldung (z. B. temporäres Passwort falsch oder abgelaufen).
            SetStatus(FriendlyError.Describe(ex));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            SetStatus("Keine Verbindung zum Server. Für das temporäre Passwort ist eine Internetverbindung nötig; bitte später erneut versuchen.");
        }
        catch (Exception ex)
        {
            SetStatus(FriendlyError.Describe(ex));
        }
        finally
        {
            TemporaryResetButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
