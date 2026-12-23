using System.Windows.Controls;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.Views;

public partial class WorkplacesShiftsView : UserControl
{
    public WorkplacesShiftsView()
    {
        InitializeComponent();
        // Tab-Beschriftung folgt dem Branchenprofil, z. B. „Stationen & Zimmer / Schichtmodell“.
        WorkplacesTab.Header = $"{IndustryProfiles.Current.WorkplacesLabel} / Schichtmodell";
    }
}
