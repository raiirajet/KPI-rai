using System.Windows.Controls;
using Produktionsplanung.App.ViewModels;

namespace Produktionsplanung.App.Views;

public partial class OnCallCalendarView : UserControl
{
    public OnCallCalendarView()
    {
        InitializeComponent();
        DataContext = new OnCallCalendarViewModel();
    }
}
