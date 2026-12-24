using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App;

/// <summary>
/// Einrichtungs-Assistent (V11): echter Mehrschritt-Assistent mit
/// Fortschrittsanzeige, Zurück/Weiter/Überspringen und Abbrechen.
/// Schritte: Branche, Firma, Schichten, Qualifikationen, Stationen,
/// Regeln, Mitarbeitende, Zusammenfassung. Alles Voreingestellte ist nur
/// Startwert; übernommen wird erst beim Fertig-Klick, idempotent und
/// ohne Daten zu löschen (SetupWizardService). Bestehende Installationen
/// sehen den Assistenten nicht ungefragt; aus den Einstellungen ist er
/// jederzeit erneut startbar (Admin).
/// </summary>
public partial class IndustrySetupWindow : Window
{
    private readonly SetupWizardDraft draft;
    private int stepIndex;

    public IndustrySetupWindow()
    {
        InitializeComponent();
        draft = SetupWizardDraft.CreateDefault(IndustryProfiles.Current);
        CompanyNameBox.Text = draft.CompanyName;
        SiteNameBox.Text = draft.SiteName;
        RulesOnCallCheck.IsChecked = draft.Rules.RequiresOnCall;
        RulesCriticalCheck.IsChecked = draft.Rules.MinimumStaffCritical;
        RulesHandoverCheck.IsChecked = draft.Rules.RequiresHandover;
        RulesRestHoursBox.Text = draft.Rules.RestHours.ToString("0.#", CultureInfo.CurrentCulture);
        RulesHolidayRegionCombo.ItemsSource = HolidayCalendar.Regions;
        RulesHolidayRegionCombo.SelectedItem = HolidayCalendar.Resolve(draft.Rules.HolidayRegion);
        RulesAccentColorBox.Text = draft.Rules.AccentColor;
        if (draft.Stations.Count == 0)
            draft.Stations.Add(new SetupStationDraft());
        RefreshLists();
        RenderSelection();
        RenderStep();
    }

    private FrameworkElement[] StepPanels => new FrameworkElement[]
    {
        StepBranchePanel, StepFirmaPanel, StepSchichtenPanel,
        StepQualifikationenPanel, StepStationenPanel, StepRegelnPanel,
        StepMitarbeitendePanel, StepZusammenfassungPanel
    };

    private void RefreshLists()
    {
        ShiftsList.ItemsSource = null;
        ShiftsList.ItemsSource = draft.Shifts;
        QualificationsList.ItemsSource = null;
        QualificationsList.ItemsSource = draft.Qualifications;
        StationsList.ItemsSource = null;
        StationsList.ItemsSource = draft.Stations;
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id })
            return;
        var profile = IndustryProfiles.Resolve(id);
        if (profile.Id != draft.Profile.Id)
        {
            // Vorschläge folgen der Branche; eingegebene Stationen,
            // Mitarbeitende und Regeln bleiben erhalten.
            draft.RefreshSuggestions(profile);
            draft.Rules.RequiresOnCall = draft.Rules.RequiresOnCall ||
                profile.Id == IndustryProfiles.HospitalId;
            draft.Rules.RequiresHandover = draft.Rules.RequiresHandover ||
                profile.Id == IndustryProfiles.HospitalId;
            RulesOnCallCheck.IsChecked = draft.Rules.RequiresOnCall;
            RulesHandoverCheck.IsChecked = draft.Rules.RequiresHandover;
            RefreshLists();
        }
        RenderSelection();
        RenderStationLabels();
    }

    private void RenderSelection()
    {
        ProductionMark.Text = Mark(IndustryProfiles.ProductionId);
        HospitalMark.Text = Mark(IndustryProfiles.HospitalId);
        OfficeMark.Text = Mark(IndustryProfiles.OfficeId);
    }

    private string Mark(string id) =>
        draft.Profile.Id == id ? "✓ Ausgewählt" : string.Empty;

    private void RenderStationLabels()
    {
        var root = StationSetup.RootLabel(draft.Profile.Id);
        StationNameHeader.Text = $"{root} (Name)";
        AddStationButton.Content = $"+ Weitere {root}";
        UnitCountHeader.Text = draft.Profile.Id switch
        {
            IndustryProfiles.HospitalId => "Zimmer",
            IndustryProfiles.OfficeId => "Arbeitsplätze",
            _ => "Maschinen"
        };
        SubUnitCountHeader.Text = draft.Profile.Id == IndustryProfiles.HospitalId
            ? "Betten/Zimmer"
            : "Untereinheiten";
        StationsHintText.Text =
            $"{root}en erstellen Sie selbst – keine festen Beispiel-Vorlagen. " +
            "Name, Kurzcode, Struktur und Besetzung sind Ihre Vorgaben.";
    }

    private void RenderStep()
    {
        var panels = StepPanels;
        for (var i = 0; i < panels.Length; i++)
            panels[i].Visibility = i == stepIndex
                ? Visibility.Visible
                : Visibility.Collapsed;

        var step = SetupWizardSteps.All[stepIndex];
        StepTitleText.Text = step.Title;
        StepDescriptionText.Text = step.Description;
        StepProgressText.Text = SetupWizardSteps.ProgressText(stepIndex);
        StepProgressBar.Value = SetupWizardSteps.ProgressFraction(stepIndex);
        BackButton.IsEnabled = stepIndex > 0;
        SkipButton.Visibility = stepIndex is >= 2 and <= 6
            ? Visibility.Visible
            : Visibility.Collapsed;
        NextButton.Content = stepIndex == SetupWizardSteps.Count - 1
            ? "Fertig – Einrichtung abschliessen"
            : "Weiter →";
        if (step.Key == "stationen")
            RenderStationLabels();
        if (step.Key == "zusammenfassung")
        {
            SyncDraftFromInputs();
            SummaryBox.Text = draft.SummaryText;
        }
    }

    /// <summary>Eingaben der einfachen Schritte in den Entwurf übernehmen.</summary>
    private void SyncDraftFromInputs()
    {
        draft.CompanyName = CompanyNameBox.Text;
        draft.SiteName = SiteNameBox.Text;
        draft.Rules.RequiresOnCall = RulesOnCallCheck.IsChecked == true;
        draft.Rules.MinimumStaffCritical = RulesCriticalCheck.IsChecked == true;
        draft.Rules.RequiresHandover = RulesHandoverCheck.IsChecked == true;
        if (IndustryScope.TryParseFinite(RulesRestHoursBox.Text, out var restHours))
            draft.Rules.RestHours = Math.Clamp(restHours, 0, 24);
        // Pikett gibt es nur im Spital-Profil.
        if (draft.Profile.Id != IndustryProfiles.HospitalId)
            draft.Rules.RequiresOnCall = false;
        if (RulesHolidayRegionCombo.SelectedItem is HolidayCalendar.Region region)
            draft.Rules.HolidayRegion = region.Id;
        draft.Rules.AccentColor = ThemeService.NormalizeHex(RulesAccentColorBox.Text);
        draft.EmployeeNamesText = EmployeeNamesBox.Text;
    }

    private string? ValidateStep()
    {
        var key = SetupWizardSteps.All[stepIndex].Key;
        if (key == "schichten" && !draft.SkipShifts)
        {
            foreach (var shift in draft.Shifts.Where(x =>
                         x.Enabled && !string.IsNullOrWhiteSpace(x.Name)))
            {
                if (!shift.TryParseTimes(out _, out _))
                    return $"Bitte Zeiten für „{shift.Name}“ als HH:mm eingeben (z. B. 07:00).";
            }
        }
        if (key == "regeln" && !draft.SkipRules &&
            !IndustryScope.TryParseFinite(RulesRestHoursBox.Text, out _))
            return "Bitte die Ruhezeit als Zahl in Stunden eingeben (z. B. 11).";
        return null;
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        // „Weiter“ nach einem früheren Überspringen hebt das Überspringen
        // für diesen Schritt wieder auf (V16).
        switch (SetupWizardSteps.All[stepIndex].Key)
        {
            case "schichten": draft.SkipShifts = false; break;
            case "qualifikationen": draft.SkipQualifications = false; break;
            case "stationen": draft.SkipStations = false; break;
            case "regeln": draft.SkipRules = false; break;
            case "mitarbeitende": draft.SkipEmployees = false; break;
        }
        if (ValidateStep() is { } error)
        {
            MessageBox.Show(this, error, "Einrichtung",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (stepIndex < SetupWizardSteps.Count - 1)
        {
            stepIndex++;
            RenderStep();
            return;
        }
        Finish();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (stepIndex <= 0)
            return;
        stepIndex--;
        RenderStep();
    }

    /// <summary>
    /// Schritt überspringen: Der Bereich wird nicht übernommen, es wird
    /// aber auch nichts gelöscht oder verändert.
    /// </summary>
    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        switch (SetupWizardSteps.All[stepIndex].Key)
        {
            case "schichten": draft.SkipShifts = true; break;
            case "qualifikationen": draft.SkipQualifications = true; break;
            case "stationen": draft.SkipStations = true; break;
            case "regeln": draft.SkipRules = true; break;
            case "mitarbeitende": draft.SkipEmployees = true; break;
        }
        if (stepIndex < SetupWizardSteps.Count - 1)
        {
            stepIndex++;
            RenderStep();
        }
    }

    private void AddShift_Click(object sender, RoutedEventArgs e)
    {
        draft.Shifts.Add(new SetupShiftDraft { Name = "Neue Schicht" });
        RefreshLists();
    }

    private void AddQualification_Click(object sender, RoutedEventArgs e)
    {
        draft.Qualifications.Add(new SetupQualificationDraft { Name = string.Empty });
        RefreshLists();
    }

    private void AddStation_Click(object sender, RoutedEventArgs e)
    {
        draft.Stations.Add(new SetupStationDraft());
        RefreshLists();
    }

    private void Finish()
    {
        try
        {
            SyncDraftFromInputs();
            var result = SetupWizardService.Apply(draft);
            MessageBox.Show(this, result.Summary, "Einrichtung",
                MessageBoxButton.OK, MessageBoxImage.Information);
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
        // Abbrechen übernimmt nichts; bestehende Daten bleiben unverändert.
        DialogResult = false;
        Close();
    }
}
