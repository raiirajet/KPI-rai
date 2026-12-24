using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.Views;

public partial class ProviderAdminWindow : Window
{
    public ProviderAdminWindow()
    {
        InitializeComponent();
        OwnerEmail.Text = ProviderAdminService.OwnerEmail;
        Loaded += ProviderAdminWindow_Loaded;
    }

    private async void ProviderAdminWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!ProviderAdminService.IsSignedIn)
        {
            ShowLogin();
            OwnerPassword.Focus();
            return;
        }

        ShowAdmin();
        await LoadLicensesAsync();
    }

    private async void Login_Click(object sender, RoutedEventArgs e) => await LoginAsync();

    private async void OwnerPassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LoginAsync();
        }
    }

    private async Task LoginAsync()
    {
        LoginButton.IsEnabled = false;
        LoginStatus.Text = "Anmeldung wird geprüft…";
        try
        {
            await ProviderAdminService.SignInAsync(OwnerPassword.Password);
            OwnerPassword.Clear();
            LoginStatus.Text = string.Empty;
            ShowAdmin();
            await LoadLicensesAsync();
        }
        catch (Exception ex)
        {
            LoginStatus.Text = FriendlyError.Describe(ex);
        }
        finally
        {
            LoginButton.IsEnabled = true;
        }
    }

    private void ShowLogin()
    {
        AdminPanel.Visibility = Visibility.Collapsed;
        LoginPanel.Visibility = Visibility.Visible;
    }

    private void ShowAdmin()
    {
        LoginPanel.Visibility = Visibility.Collapsed;
        AdminPanel.Visibility = Visibility.Visible;
    }

    private async Task LoadLicensesAsync(string? successMessage = null)
    {
        SetAdminBusy(true, "Firmen und Lizenzen werden geladen…");
        try
        {
            var selectedId = SelectedLicense?.InstallationId;
            var licenses = await ProviderAdminService.LoadLicensesAsync();
            LicenseGrid.ItemsSource = licenses;
            CountLabel.Text = $"{licenses.Count} Registrierung(en)";
            LicenseGrid.SelectedItem = licenses.FirstOrDefault(x => x.InstallationId == selectedId) ?? licenses.FirstOrDefault();
            AdminStatus.Text = successMessage ?? (licenses.Count == 0 ? "Noch keine Registrierungen vorhanden." : string.Empty);
            UpdateExpiryPicker();
        }
        catch (Exception ex)
        {
            AdminStatus.Text = FriendlyError.Describe(ex);
            if (!ProviderAdminService.IsSignedIn)
                ShowLogin();
        }
        finally
        {
            SetAdminBusy(false);
        }
    }

    private ProviderLicenseRecord? SelectedLicense => LicenseGrid.SelectedItem as ProviderLicenseRecord;

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadLicensesAsync();

    private void Logout_Click(object sender, RoutedEventArgs e)
    {
        ProviderAdminService.SignOut();
        LicenseGrid.ItemsSource = null;
        CompanyUserGrid.ItemsSource = null;
        CompanyUserStatus.Text = string.Empty;
        ValidUntilPicker.SelectedDate = null;
        OwnerPassword.Clear();
        LoginStatus.Text = string.Empty;
        ShowLogin();
        OwnerPassword.Focus();
    }

    private void LicenseGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateExpiryPicker();
        CompanyUserGrid.ItemsSource = null;
        CompanyUserStatus.Text = SelectedLicense is null
            ? string.Empty
            : "Benutzer dieser Firma über «Benutzer laden» anzeigen.";
    }

    private ProviderCompanyUser? SelectedCompanyUser => CompanyUserGrid.SelectedItem as ProviderCompanyUser;

    private void UpdateExpiryPicker()
    {
        ValidUntilPicker.SelectedDate = SelectedLicense?.ValidUntilUtc?.ToLocalTime().Date;
    }

    private async void SetExpiry_Click(object sender, RoutedEventArgs e)
    {
        var item = SelectedLicense;
        if (item is null)
        {
            AdminStatus.Text = "Bitte zuerst eine Firma auswählen.";
            return;
        }
        if (!ValidUntilPicker.SelectedDate.HasValue)
        {
            AdminStatus.Text = "Bitte ein Ablaufdatum auswählen.";
            return;
        }

        var endOfLocalDay = DateTime.SpecifyKind(
            ValidUntilPicker.SelectedDate.Value.Date.AddDays(1).AddTicks(-1),
            DateTimeKind.Local);
        var validUntilUtc = endOfLocalDay.ToUniversalTime();

        SetAdminBusy(true, $"Ablaufdatum für {item.CompanyName} wird gespeichert…");
        try
        {
            await ProviderAdminService.SetLicenseExpiryAsync(item.InstallationId, validUntilUtc);
            await LoadLicensesAsync($"Lizenz für {item.CompanyName} ist jetzt bis {endOfLocalDay:dd.MM.yyyy} gültig.");
        }
        catch (Exception ex)
        {
            AdminStatus.Text = FriendlyError.Describe(ex);
            SetAdminBusy(false);
        }
    }

    private async void Extend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string raw } || !int.TryParse(raw, out var days))
            return;
        await ExtendSelectedAsync(days);
    }

    private async void CustomExtend_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(CustomDays.Text, out var days) || days is < 1 or > 3650)
        {
            AdminStatus.Text = "Bitte 1 bis 3650 Tage eingeben.";
            return;
        }
        await ExtendSelectedAsync(days);
    }

    private async Task ExtendSelectedAsync(int days)
    {
        var item = SelectedLicense;
        if (item is null)
        {
            AdminStatus.Text = "Bitte zuerst eine Firma auswählen.";
            return;
        }

        SetAdminBusy(true, $"Lizenz für {item.CompanyName} wird um {days} Tage verlängert…");
        try
        {
            await ProviderAdminService.ExtendLicenseAsync(item.InstallationId, days);
            CustomDays.Clear();
            await LoadLicensesAsync($"Lizenz für {item.CompanyName} wurde um {days} Tage verlängert.");
        }
        catch (Exception ex)
        {
            AdminStatus.Text = FriendlyError.Describe(ex);
            SetAdminBusy(false);
        }
    }

    private async void Suspend_Click(object sender, RoutedEventArgs e)
    {
        var item = SelectedLicense;
        if (item is null)
        {
            AdminStatus.Text = "Bitte zuerst eine Firma auswählen.";
            return;
        }

        if (MessageBox.Show(this,
                $"Lizenz von „{item.CompanyName}“ wirklich sperren?",
                "Lizenz sperren",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        SetAdminBusy(true, $"Lizenz für {item.CompanyName} wird gesperrt…");
        try
        {
            await ProviderAdminService.SuspendLicenseAsync(item.InstallationId);
            await LoadLicensesAsync($"Lizenz für {item.CompanyName} wurde gesperrt.");
        }
        catch (Exception ex)
        {
            AdminStatus.Text = FriendlyError.Describe(ex);
            SetAdminBusy(false);
        }
    }

    private async void LoadUsers_Click(object sender, RoutedEventArgs e) => await LoadCompanyUsersAsync();

    private async Task LoadCompanyUsersAsync(string? successMessage = null)
    {
        var item = SelectedLicense;
        if (item is null)
        {
            CompanyUserStatus.Text = "Bitte zuerst eine Firma auswählen.";
            return;
        }

        SetAdminBusy(true, $"Benutzer von {item.CompanyName} werden geladen…");
        try
        {
            var users = await ProviderAdminService.LoadCompanyUsersAsync(item.InstallationId);
            CompanyUserGrid.ItemsSource = users;
            CompanyUserGrid.SelectedItem = users.FirstOrDefault();
            CompanyUserStatus.Text = successMessage ??
                (users.Count == 0
                    ? "Für diese Lizenz sind noch keine Benutzer synchronisiert."
                    : $"{users.Count} Benutzer geladen.");
            AdminStatus.Text = string.Empty;
        }
        catch (Exception ex)
        {
            CompanyUserStatus.Text = FriendlyError.Describe(ex);
            if (!ProviderAdminService.IsSignedIn)
                ShowLogin();
        }
        finally
        {
            SetAdminBusy(false);
        }
    }

    private async void ResetUserPassword_Click(object sender, RoutedEventArgs e)
    {
        var item = SelectedLicense;
        var user = SelectedCompanyUser;
        if (item is null)
        {
            CompanyUserStatus.Text = "Bitte zuerst eine Firma auswählen.";
            return;
        }
        if (user is null)
        {
            CompanyUserStatus.Text = "Bitte zuerst «Benutzer laden» und einen Benutzer auswählen.";
            return;
        }
        if (!user.IsActive)
        {
            CompanyUserStatus.Text = "Dieser Benutzer ist deaktiviert. Ein temporäres Passwort ist erst nach der Aktivierung sinnvoll.";
            return;
        }
        if (MessageBox.Show(this,
                $"Für «{user.Username}» ({item.CompanyName}) ein temporäres Passwort erzeugen?\n\n" +
                "Das bisherige Passwort wird sofort ungültig. Das temporäre Passwort wird nur einmal angezeigt, " +
                "ist 7 Tage gültig und muss beim ersten Login geändert werden.",
                "Temporäres Passwort erzeugen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        SetAdminBusy(true, $"Temporäres Passwort für {user.Username} wird erzeugt…");
        try
        {
            var result = await ProviderAdminService.ResetUserPasswordAsync(item.InstallationId, user.SourceUserId);
            var window = new TemporaryPasswordWindow(
                string.IsNullOrWhiteSpace(result.Username) ? user.Username : result.Username,
                result.TemporaryPassword,
                result.ExpiresAtUtc)
            {
                Owner = this
            };
            window.ShowDialog();
            await LoadCompanyUsersAsync($"Temporäres Passwort für {user.Username} wurde erzeugt und einmalig angezeigt.");
        }
        catch (Exception ex)
        {
            CompanyUserStatus.Text = FriendlyError.Describe(ex);
            SetAdminBusy(false);
        }
    }

    private void SetAdminBusy(bool busy, string? message = null)
    {
        AdminPanel.IsEnabled = !busy;
        if (!string.IsNullOrWhiteSpace(message))
            AdminStatus.Text = message;
    }
}
