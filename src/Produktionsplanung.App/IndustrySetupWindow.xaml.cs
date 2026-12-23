using System.Windows;
using System.Windows.Controls;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App;

/// <summary>
/// Einrichtungs-Assistent (V8): Branchenwahl beim ersten Start und jederzeit
/// erneut aus den Einstellungen (Admin). Löscht nie Daten; Vorlagen werden
/// nur auf Wunsch und nur für fehlende Einträge angelegt.
/// </summary>
public partial class IndustrySetupWindow : Window
{
    private IndustryProfile selectedProfile = IndustryProfiles.Current;

    public IndustrySetupWindow()
    {
        InitializeComponent();
        var settings = AppSettingsService.Load();
        if (!string.Equals(settings.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase))
            CompanyNameBox.Text = settings.CompanyName;
        RenderSelection();
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            selectedProfile = IndustryProfiles.Resolve(id);
            RenderSelection();
        }
    }

    private void RenderSelection()
    {
        ProductionMark.Text = Mark(IndustryProfiles.ProductionId);
        HospitalMark.Text = Mark(IndustryProfiles.HospitalId);
        OfficeMark.Text = Mark(IndustryProfiles.OfficeId);
    }

    private string Mark(string id) =>
        selectedProfile.Id == id ? "✓ Ausgewählt" : string.Empty;

    private void Finish_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            IndustryProfileService.CompleteSetup(selectedProfile, CompanyNameBox.Text);
            if (TemplatesCheck.IsChecked == true)
                IndustryProfileService.ApplyTemplates(selectedProfile);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Einrichtung konnte nicht abgeschlossen werden: {ex.Message}",
                "Einrichtung", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
