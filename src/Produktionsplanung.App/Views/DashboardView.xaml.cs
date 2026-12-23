using System.Windows;
using System.Windows.Controls;
using Produktionsplanung.App;
using Produktionsplanung.App.ViewModels;

namespace Produktionsplanung.App.Views;

public partial class DashboardView : UserControl
{
    private string? selectedDailyMetric;
    private string? dailyDetailRoute;

    public DashboardView()
    {
        InitializeComponent();
        DataContext = new DashboardViewModel();
        Loaded += (_, _) => ((DashboardViewModel)DataContext).RefreshCommand.Execute(null);
    }

    private void RefreshBatches_Click(object sender, RoutedEventArgs e)
    {
        ((BatchBrowserViewModel)Batches.DataContext).Refresh();
        if (!string.IsNullOrWhiteSpace(selectedDailyMetric))
            ShowDailyMetricDetails(selectedDailyMetric, allowToggle: false);
    }

    private void OpenArticles_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenArticles();
    private void OpenArchive_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenBatchArchive();
    private MainWindow? HostWindow => Window.GetWindow(this) as MainWindow;
    private void OpenPlanning_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenPlanningCalendar();
    private void OpenOrders_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenProductionOrders();
    private void OpenControl_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenManufacturingControl();
    private void OpenActual_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenProductionActual();
    private void OpenDayPlanning_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenDayPlanning(DateTime.Today);
    private void OpenHandover_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenShiftHandover();
    private void OpenWorkstations_Click(object sender, RoutedEventArgs e) => HostWindow?.OpenWorkstations();

    /// <summary>„Erste Schritte“-Checkliste (V11): Aktion je Punkt öffnen.</summary>
    private void FirstStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string route })
            return;
        switch (route)
        {
            case "Workstations": HostWindow?.OpenWorkstations(); break;
            case "Employees": HostWindow?.OpenEmployees(); break;
            case "Planning": HostWindow?.OpenPlanningCalendar(); break;
        }
    }

    private void DailyMetric_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string metric })
            ShowDailyMetricDetails(metric, allowToggle: true);
    }

    private void ShowDailyMetricDetails(string metric, bool allowToggle)
    {
        if (DataContext is not DashboardViewModel vm)
            return;

        if (allowToggle && selectedDailyMetric == metric && DailyDetailCard.Visibility == Visibility.Visible)
        {
            DailyDetailCard.Visibility = Visibility.Collapsed;
            selectedDailyMetric = null;
            dailyDetailRoute = null;
            return;
        }

        selectedDailyMetric = metric;
        DailyDetailCard.Visibility = Visibility.Visible;

        switch (metric)
        {
            case "Active":
                SetDailyDetails(
                    "Aktive Mitarbeitende",
                    "Alle aktuell aktiven Mitarbeitenden. Verfügbarkeit berücksichtigt Abwesenheiten; die Einsatzplanung zeigt, wer heute bereits zugeordnet ist.",
                    "Aktiv", vm.ActiveEmployees.ToString(),
                    "Verfügbar", vm.AvailableEmployees.ToString(),
                    "Abwesend", vm.AbsentEmployees.ToString(),
                    "Tagesplanung öffnen", "Planning");
                break;

            case "Available":
                SetDailyDetails(
                    "Verfügbare Mitarbeitende",
                    "Aktive Mitarbeitende ohne heutige Abwesenheit. Die freie Kapazität ergibt sich aus verfügbar minus bereits eingeplant.",
                    "Verfügbar", vm.AvailableEmployees.ToString(),
                    "Eingeplant", vm.PlannedEmployees.ToString(),
                    "Noch frei", Math.Max(0, vm.AvailableEmployees - vm.PlannedEmployees).ToString(),
                    "Tagesplanung öffnen", "Planning");
                break;

            case "Planned":
                SetDailyDetails(
                    "Heute eingeplant",
                    "So viele aktive Mitarbeitende sind heute bereits einer Planung zugeordnet. Personalabdeckung und Unterbesetzung zeigen den aktuellen Planungszustand.",
                    "Eingeplant", vm.PlannedEmployees.ToString(),
                    "Personalabdeckung", $"{vm.PersonnelCoveragePercent}%",
                    "Unterbesetzt", vm.UnderstaffedOrders.ToString(),
                    "Tagesplanung prüfen", "Planning");
                break;

            case "Absent":
                SetDailyDetails(
                    "Heute abwesend",
                    "Abwesenheiten reduzieren die verfügbare Kapazität für den heutigen Tag. In der Tagesplanung kannst du die Auswirkungen direkt prüfen.",
                    "Abwesend", vm.AbsentEmployees.ToString(),
                    "Aktiv", vm.ActiveEmployees.ToString(),
                    "Verfügbar", vm.AvailableEmployees.ToString(),
                    "Tagesplanung prüfen", "Planning");
                break;

            case "Completed":
                SetDailyDetails(
                    "Heute abgeschlossen",
                    "Heute abgeschlossene Produktionsaufträge im Verhältnis zu den geplanten und aktuell laufenden Aufträgen.",
                    "Abgeschlossen", vm.CompletedOrdersToday.ToString(),
                    "Heute geplant", vm.OrdersToday.ToString(),
                    "Laufend", vm.RunningOrders.ToString(),
                    "Abgeschlossene Chargen öffnen", "Archive");
                break;

            case "Understaffed":
                SetDailyDetails(
                    "Unterbesetzte Aufträge",
                    "Aufträge, bei denen für mindestens eine heutige Produktionsschicht weniger Personal eingeplant ist als benötigt.",
                    "Unterbesetzt", vm.UnderstaffedOrders.ToString(),
                    "Personalabdeckung", $"{vm.PersonnelCoveragePercent}%",
                    "Eingeplant", vm.PlannedEmployees.ToString(),
                    "Tagesplanung korrigieren", "Planning");
                break;

            case "Coverage":
                SetDailyDetails(
                    "Besetzung heute",
                    "Gedeckter Personalbedarf für heute. In der Tagesplanung kannst du Lücken direkt schliessen.",
                    "Besetzung", $"{vm.PersonnelCoveragePercent}%",
                    "Eingeplant", vm.PlannedEmployees.ToString(),
                    "Unterbesetzte Bereiche", vm.UnderstaffedRoots.ToString(),
                    "Tagesplanung öffnen", "Planning");
                break;

            case "Problems":
                SetDailyDetails(
                    "Handlungsbedarf",
                    "Offene Hinweise und Probleme für heute, aufgeschlüsselt nach kritischen Punkten und Warnungen. Details stehen in der Konfliktzentrale.",
                    "Offen", vm.OpenProblems.ToString(),
                    "Kritisch", vm.CriticalProblems.ToString(),
                    "Warnungen", Math.Max(0, vm.OpenProblems - vm.CriticalProblems).ToString(),
                    "Tagesplanung prüfen", "Planning");
                break;

            case "UnderstaffedRoots":
                SetDailyDetails(
                    "Unterbesetzte Bereiche",
                    "Oberste Ebenen (Station, Linie oder Team inklusive Unterebenen), die heute unter der Mindestbesetzung liegen.",
                    "Unterbesetzt", vm.UnderstaffedRoots.ToString(),
                    "Besetzung", $"{vm.PersonnelCoveragePercent}%",
                    "Eingeplant", vm.PlannedEmployees.ToString(),
                    "Tagesplanung korrigieren", "Planning");
                break;

            case "Running":
                SetDailyDetails(
                    "Laufende Chargen",
                    "Aktuell in Produktion befindliche Aufträge im Verhältnis zu den heute geplanten Chargen.",
                    "Laufend", vm.RunningOrders.ToString(),
                    "Heute geplant", vm.OrdersToday.ToString(),
                    "Abgeschlossen", vm.CompletedOrdersToday.ToString(),
                    "Aufträge öffnen", "Orders");
                break;

            case "OrdersToday":
                SetDailyDetails(
                    "Chargen heute",
                    "Für heute geplante Produktionsaufträge mit laufendem und bereits abgeschlossenem Anteil.",
                    "Heute geplant", vm.OrdersToday.ToString(),
                    "Laufend", vm.RunningOrders.ToString(),
                    "Abgeschlossen", vm.CompletedOrdersToday.ToString(),
                    "Aufträge öffnen", "Orders");
                break;

            case "Handovers":
                SetDailyDetails(
                    "Offene Schichtübergaben",
                    "Noch nicht erledigte Übergaben; kritische Punkte stehen zusätzlich in der Konfliktzentrale.",
                    "Offen", vm.OpenHandovers.ToString(),
                    "Kritisch", vm.CriticalHandovers.ToString(),
                    "Abwesend heute", vm.AbsentEmployees.ToString(),
                    "Schichtübergabe öffnen", "Handover");
                break;

            case "CriticalHandovers":
                SetDailyDetails(
                    "Kritische Schichtübergaben",
                    "Kritische, noch nicht erledigte Übergaben brauchen zuerst Aufmerksamkeit.",
                    "Kritisch", vm.CriticalHandovers.ToString(),
                    "Offen gesamt", vm.OpenHandovers.ToString(),
                    "Handlungsbedarf", vm.OpenProblems.ToString(),
                    "Schichtübergabe öffnen", "Handover");
                break;

            default:
                DailyDetailCard.Visibility = Visibility.Collapsed;
                selectedDailyMetric = null;
                dailyDetailRoute = null;
                break;
        }
    }

    private void SetDailyDetails(
        string title,
        string description,
        string stat1Label,
        string stat1Value,
        string stat2Label,
        string stat2Value,
        string stat3Label,
        string stat3Value,
        string actionText,
        string route)
    {
        DailyDetailTitle.Text = title;
        DailyDetailDescription.Text = description;
        DailyDetailStat1Label.Text = stat1Label;
        DailyDetailStat1Value.Text = stat1Value;
        DailyDetailStat2Label.Text = stat2Label;
        DailyDetailStat2Value.Text = stat2Value;
        DailyDetailStat3Label.Text = stat3Label;
        DailyDetailStat3Value.Text = stat3Value;
        DailyDetailActionButton.Content = actionText;
        dailyDetailRoute = route;
    }

    private void CloseDailyDetails_Click(object sender, RoutedEventArgs e)
    {
        DailyDetailCard.Visibility = Visibility.Collapsed;
        selectedDailyMetric = null;
        dailyDetailRoute = null;
    }

    private void DailyDetailAction_Click(object sender, RoutedEventArgs e)
    {
        if (HostWindow is null)
            return;

        switch (dailyDetailRoute)
        {
            case "Planning":
                HostWindow.OpenDayPlanning(DateTime.Today);
                break;
            case "Archive":
                HostWindow.OpenBatchArchive();
                break;
            case "Orders":
                HostWindow.OpenProductionOrders();
                break;
            case "Handover":
                HostWindow.OpenShiftHandover();
                break;
        }
    }

    private void OpenIssue_Click(object sender, RoutedEventArgs e)
    {
        // V6: Der Öffnen-Button trägt den Hinweis im Tag (Zeile ist Gruppenkopf oder Eintrag).
        var element = sender as FrameworkElement;
        var issue = element?.Tag as DashboardIssue ?? element?.DataContext as DashboardIssue;
        if (HostWindow is null || issue is null) return;
        if (issue.Route == "DayPlanning")
        {
            HostWindow.OpenDayPlanning(issue.Date ?? DateTime.Today);
        }
        else if (issue.Route == "ProductionOrders")
        {
            if (issue.EntityId.HasValue) HostWindow.OpenProductionOrder(issue.EntityId.Value);
            else HostWindow.OpenProductionOrders();
        }
        else if (issue.Route == "Settings")
        {
            HostWindow.OpenSettings();
        }
        else if (issue.Route == "ShiftHandover")
        {
            HostWindow.OpenShiftHandover(issue.EntityId);
        }
    }
}
