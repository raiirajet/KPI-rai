using System.Windows;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App;

public partial class LicenseWindow : Window
{
    public LicenseWindow(string? initialMessage = null)
    {
        InitializeComponent();
        var settings = AppSettingsService.Load();
        CompanyNameBox.Text = string.IsNullOrWhiteSpace(settings.CompanyName) ||
                              string.Equals(settings.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : settings.CompanyName;
        EmailBox.Text = settings.LicenseEmail;
        CurrentStatusBlock.Text = BuildCurrentStatus(settings);
        StatusBlock.Text = initialMessage ?? string.Empty;
        ApplyCompanyGoneState(settings);
    }

    /// <summary>V15: Papierkorb/gelöscht – Registrierung ausblenden, lokale Daten anbieten.</summary>
    private void ApplyCompanyGoneState(AppSettings settings)
    {
        if (!LicenseService.IsCompanyGoneStatus(settings.LicenseStatus))
        {
            TrashPanel.Visibility = Visibility.Collapsed;
            RegistrationPanel.Visibility = Visibility.Visible;
            RequestButton.Visibility = Visibility.Visible;
            return;
        }
        var trashed = string.Equals(settings.LicenseStatus, LicenseService.StatusTrashed, StringComparison.OrdinalIgnoreCase);
        Title = trashed ? "SolutionCompakt – Firma im Papierkorb" : "SolutionCompakt – Firma gelöscht";
        HeadingBlock.Text = trashed ? "Firma im Papierkorb" : "Firma endgültig gelöscht";
        DescriptionBlock.Text = LicenseService.BlockingMessage(settings.LicenseStatus, settings.LicensePurgeAfterUtc);
        TrashTextBlock.Text =
            "Sie können die lokalen Daten dieser Firma exportieren/archivieren oder – nur nach " +
            "ausdrücklicher Bestätigung und mit Backup vorher – von diesem PC entfernen. " +
            "Wurde die Firma vom Administrator wiederhergestellt, prüfen Sie die Freischaltung erneut.";
        TrashPanel.Visibility = Visibility.Visible;
        RegistrationPanel.Visibility = Visibility.Collapsed;
        RequestButton.Visibility = Visibility.Collapsed;
        CheckButton.Content = "Wiederherstellung / Freischaltung prüfen";
    }

    private void Archive_Click(object sender, RoutedEventArgs e) =>
        CompanyTrashActions.ArchiveWithMessage(this);

    private void RemoveLocal_Click(object sender, RoutedEventArgs e)
    {
        if (CompanyTrashActions.RemoveWithConfirmation(this, AppSettingsService.Load().LicenseStatus))
        {
            DialogResult = false;
            Close();
        }
    }

    private async void Request_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            var result = await LicenseService.RequestRegistrationAsync(CompanyNameBox.Text, EmailBox.Text);
            StatusBlock.Text = result.Message;
            var settings = AppSettingsService.Load();
            CurrentStatusBlock.Text = BuildCurrentStatus(settings);
            ApplyCompanyGoneState(settings);
            if (result.Success)
                CheckButton.Focus();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            var result = await LicenseService.CheckOnlineAsync();
            StatusBlock.Text = result.Message;
            var settings = AppSettingsService.Load();
            CurrentStatusBlock.Text = BuildCurrentStatus(settings);
            ApplyCompanyGoneState(settings);

            if (result.Success &&
                string.Equals(result.Status, "active", StringComparison.OrdinalIgnoreCase) &&
                result.ValidUntilUtc is { } validUntil &&
                validUntil > DateTime.UtcNow)
            {
                MessageBox.Show(
                    this,
                    $"SolutionCompakt ist bis {validUntil.ToLocalTime():d} freigeschaltet.",
                    "Freischaltung bestätigt",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                DialogResult = true;
                Close();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SetBusy(bool busy)
    {
        RequestButton.IsEnabled = !busy;
        CheckButton.IsEnabled = !busy;
        ArchiveButton.IsEnabled = !busy;
        RemoveLocalButton.IsEnabled = !busy;
    }

    private static string BuildCurrentStatus(AppSettings settings)
    {
        var status = settings.LicenseStatus switch
        {
            LicenseService.StatusTrashed => "Firma im Papierkorb (30 Tage)",
            LicenseService.StatusDeleted => "Firma endgültig gelöscht",
            LicenseService.StatusSuspended => "gesperrt",
            "active" => "aktiv",
            "" => "noch nicht registriert",
            _ => settings.LicenseStatus
        };
        if (LicenseService.IsCompanyGoneStatus(settings.LicenseStatus) && settings.LicensePurgeAfterUtc is { } purge)
            status += $" · endgültige Löschung frühestens am {purge.ToLocalTime():dd.MM.yyyy}";
        var valid = settings.LicenseValidUntilUtc.HasValue
            ? $" · gültig bis {settings.LicenseValidUntilUtc.Value.ToLocalTime():d}"
            : string.Empty;
        return $"Lizenzstatus: {status}{valid}";
    }
}
