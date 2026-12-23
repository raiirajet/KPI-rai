using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Produktionsplanung.App.Services;
using Produktionsplanung.App.ViewModels;

namespace Produktionsplanung.App.Views;

public partial class WeekPlanningView : UserControl
{
    public WeekPlanningView()
    {
        InitializeComponent();
        var viewModel = new WeekPlanningViewModel();
        viewModel.PropertyChanged += ViewModel_PropertyChanged;
        DataContext = viewModel;
        PreviewKeyDown += WeekPlanning_PreviewKeyDown;
        viewModel.RefreshProductionOrderCoverage();
        RefreshOnlineWeekPlanStatus();
    }

    // ---------- V12: Drag & Drop Wochenplan ----------
    private Point _dragStart;
    private WeekAssignmentChip? _selectedChip;
    private WeekMatrixCell? _pickerCell;
    private WeekAssignmentChip? _pickerChip;

    private WeekPlanningViewModel? Vm => DataContext as WeekPlanningViewModel;

    private void Chip_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        if ((sender as FrameworkElement)?.Tag is WeekAssignmentChip chip)
            _selectedChip = chip;
        if (e.ClickCount == 2 && _selectedChip is not null)
        {
            var cell = FindAncestor<Border>(sender as DependencyObject)?.DataContext as WeekMatrixCell
                       ?? new WeekMatrixCell { Date = _selectedChip.Date, EmployeeId = _selectedChip.EmployeeId, WorkstationId = _selectedChip.WorkstationId };
            OpenQuickPicker(cell, _selectedChip);
            e.Handled = true;
        }
    }

    private void Chip_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if ((sender as FrameworkElement)?.Tag is not WeekAssignmentChip chip) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        DragDrop.DoDragDrop((DependencyObject)sender,
            new DataObject("WeekChip", chip),
            DragDropEffects.Move | DragDropEffects.Copy);
    }

    private void Chip_MouseUp(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void Palette_MouseDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void Palette_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if ((sender as FrameworkElement)?.Tag is not WeekPaletteItem item) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        DragDrop.DoDragDrop((DependencyObject)sender,
            new DataObject("WeekPalette", item), DragDropEffects.Copy);
    }

    private void Cell_MouseDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void Cell_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null || (sender as FrameworkElement)?.Tag is not WeekMatrixCell cell) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStart.X) > 4 || Math.Abs(pos.Y - _dragStart.Y) > 4) return;
        // Klick auf den Namen öffnet die Mitarbeiter-Karte (wie bisher).
        if (TryGetEmployeeRow(e.OriginalSource as DependencyObject, out var row) && row.EmployeeId.HasValue)
        {
            if (Application.Current.MainWindow is MainWindow mainWindow)
                mainWindow.OpenEmployeeQuickCard(row.EmployeeId.Value, Vm.WeekStart);
            return;
        }
        // Klick auf leere Zelle (nicht auf einen Chip): Schnell-Erfassen.
        if (FindAncestor<Border>(e.OriginalSource as DependencyObject)?.Tag is WeekAssignmentChip) return;
        if (cell.EmployeeId is null && Vm.IsEmployeeMode) return;
        OpenQuickPicker(cell, null);
    }

    private void Cell_DragOver(object sender, DragEventArgs e)
    {
        if (Vm is null || (sender as FrameworkElement)?.Tag is not WeekMatrixCell cell) return;
        var chip = e.Data.GetData("WeekChip") as WeekAssignmentChip;
        var palette = e.Data.GetData("WeekPalette") as WeekPaletteItem;
        if (chip is null && palette is null) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        var check = Vm.PreviewDrop(chip, palette, cell);
        cell.DropState = !check.CanDrop ? "Bad" : check.HasWarnings ? "Warn" : "Ok";
        Vm.StatusMessage = check.CanDrop
            ? (check.HasWarnings ? "⚠ " + check.Summary : "Loslassen zum Ablegen.")
            : "Nicht möglich: " + check.Summary;
        e.Effects = check.CanDrop
            ? ((e.KeyStates & DragDropKeyStates.ControlKey) != 0 || palette is not null
                ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Cell_DragLeave(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is WeekMatrixCell cell) cell.DropState = string.Empty;
    }

    private void Cell_Drop(object sender, DragEventArgs e)
    {
        if (Vm is null || (sender as FrameworkElement)?.Tag is not WeekMatrixCell cell) return;
        cell.DropState = string.Empty;
        var copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        if (e.Data.GetData("WeekChip") is WeekAssignmentChip chip)
            Vm.DropChip(chip, cell, copy);
        else if (e.Data.GetData("WeekPalette") is WeekPaletteItem palette)
            Vm.DropPalette(palette, cell);
        e.Handled = true;
    }

    private void Trash_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("WeekChip") ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Trash_Drop(object sender, DragEventArgs e)
    {
        if (Vm is not null && e.Data.GetData("WeekChip") is WeekAssignmentChip chip)
            Vm.DeleteChip(chip);
        e.Handled = true;
    }

    private void OpenQuickPicker(WeekMatrixCell cell, WeekAssignmentChip? chip)
    {
        if (Vm is null) return;
        if (!Vm.CanEditPlan)
        {
            Vm.StatusMessage = "Planen ist nur für Planer und Administratoren möglich.";
            return;
        }
        _pickerCell = cell;
        _pickerChip = chip;
        var presetEmployeeId = chip?.EmployeeId ?? cell.EmployeeId;
        if (presetEmployeeId.HasValue)
            Vm.SelectedPickerEmployee = Vm.PickerEmployees.FirstOrDefault(x => x.Id == presetEmployeeId.Value) ?? Vm.SelectedPickerEmployee;
        if (chip is not null)
        {
            Vm.SelectedPickerShift = Vm.PickerShifts.FirstOrDefault(x => x.Id == chip.ShiftId) ?? Vm.SelectedPickerShift;
            Vm.SelectedPickerWorkstation = Vm.PickerWorkstations.FirstOrDefault(x => x.Id == chip.WorkstationId) ?? Vm.SelectedPickerWorkstation;
            QuickPickerTitle.Text = "Einsatz bearbeiten";
        }
        else
        {
            if (cell.WorkstationId.HasValue)
                Vm.SelectedPickerWorkstation = Vm.PickerWorkstations.FirstOrDefault(x => x.Id == cell.WorkstationId.Value) ?? Vm.SelectedPickerWorkstation;
            QuickPickerTitle.Text = $"Einsatz erstellen · {cell.Date:ddd dd.MM.}";
        }
        QuickPickerPopup.IsOpen = true;
    }

    private void QuickPickerSave_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || _pickerCell is null) return;
        if (Vm.SelectedPickerShift is null || Vm.SelectedPickerWorkstation is null)
        {
            Vm.StatusMessage = "Bitte Schicht und Station wählen.";
            return;
        }
        if (Vm.QuickSave(_pickerCell, _pickerChip, Vm.SelectedPickerShift.Id, Vm.SelectedPickerWorkstation.Id, Vm.SelectedPickerEmployee?.Id))
            QuickPickerPopup.IsOpen = false;
    }

    private void QuickPickerCancel_Click(object sender, RoutedEventArgs e) => QuickPickerPopup.IsOpen = false;

    private WeekAssignmentChip? ChipFromMenu(object sender) =>
        ((sender as MenuItem)?.Parent as ContextMenu)?.PlacementTarget is FrameworkElement target
            ? target.Tag as WeekAssignmentChip
            : null;

    private void ChipEdit_Click(object sender, RoutedEventArgs e)
    {
        var chip = ChipFromMenu(sender);
        if (chip is null) return;
        OpenQuickPicker(new WeekMatrixCell
        {
            Date = chip.Date, EmployeeId = chip.EmployeeId, WorkstationId = chip.WorkstationId
        }, chip);
    }

    private void ChipCopy_Click(object sender, RoutedEventArgs e)
    {
        var chip = ChipFromMenu(sender);
        if (chip is not null) Vm?.CopyChipToNextDay(chip);
    }

    private void ChipDelete_Click(object sender, RoutedEventArgs e)
    {
        var chip = ChipFromMenu(sender);
        if (chip is not null) Vm?.DeleteChip(chip);
    }

    private void WeekPlanning_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _selectedChip is not null && Vm is not null)
        {
            Vm.DeleteChip(_selectedChip);
            _selectedChip = null;
            e.Handled = true;
        }
        else if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && Vm is not null)
        {
            Vm.UndoLastCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ExportWeeklyPlanPdf_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WeekPlanningViewModel viewModel)
            return;

        try
        {
            var settings = AppSettingsService.Load();
            var exportDirectory = string.IsNullOrWhiteSpace(settings.DefaultExportDirectory)
                ? AppPaths.ExportsDirectory
                : settings.DefaultExportDirectory;
            Directory.CreateDirectory(exportDirectory);

            var dialog = new SaveFileDialog
            {
                Title = "Wochenplan als PDF exportieren",
                Filter = "PDF-Dokument (*.pdf)|*.pdf",
                AddExtension = true,
                DefaultExt = ".pdf",
                FileName = WeeklyPlanPdfService.BuildFileName(viewModel.WeekStart),
                InitialDirectory = exportDirectory
            };

            if (dialog.ShowDialog() != true)
                return;

            var includeWeekends = ExportWeekendsCheckBox.IsChecked == true;
            var result = WeeklyPlanPdfService.Export(viewModel.WeekStart, dialog.FileName, includeWeekends);
            viewModel.StatusMessage = $"PDF-Wochenplan erstellt: {result.PageCount} Seite(n), {result.ProductionShiftCount} Produktionsschichten · {(includeWeekends ? "mit Wochenende" : "Mo–Fr")}.";

            Process.Start(new ProcessStartInfo(result.FilePath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = $"PDF-Export fehlgeschlagen: {ex.Message}";
            MessageBox.Show(ex.Message, "PDF-Export", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PublishOnlineWeekPlan_Click(object sender, RoutedEventArgs e)
    {
        if (!SessionService.IsAdministrator || DataContext is not WeekPlanningViewModel viewModel) return;
        if (!OnlineWeekPlanService.IsFirebaseConfigured(AppSettingsService.Load()))
        {
            ConfigureFirebase_Click(sender, e);
            if (!OnlineWeekPlanService.IsFirebaseConfigured(AppSettingsService.Load())) return;
        }
        try
        {
            var snapshot = OnlineWeekPlanService.BuildSnapshot(viewModel.WeekStart);
            var dialog = new PublishWeekPlanWindow(snapshot) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Publication is not { } receipt) return;
            viewModel.StatusMessage = string.IsNullOrEmpty(dialog.ReceiptWarning)
                ? $"{receipt.WeekId} veröffentlicht am {receipt.PublishedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss} Uhr."
                : dialog.ReceiptWarning;
            RefreshOnlineWeekPlanStatus();
            if (!string.IsNullOrEmpty(dialog.ReceiptWarning))
                OnlinePublicationStatusText.Text = viewModel.StatusMessage;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Online-Veröffentlichung", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PrepareOnlineWeekPlan_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WeekPlanningViewModel viewModel)
            return;

        try
        {
            var result = OnlineWeekPlanService.PreparePackage(viewModel.WeekStart);
            viewModel.StatusMessage = $"Online-Paket {result.WeekId} vorbereitet: {result.AssignmentCount} Personaleinsätze, {result.ProductionSlotCount} Produktionsschichten.";
            RefreshOnlineWeekPlanStatus();
            Process.Start(new ProcessStartInfo(Path.GetDirectoryName(result.FilePath)!)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = "Online-Paket konnte nicht vorbereitet werden: " + ex.Message;
            MessageBox.Show(ex.Message, "Online-Wochenplan", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ConfigureFirebase_Click(object sender, RoutedEventArgs e)
    {
        if (!SessionService.IsAdministrator)
            return;

        var dialog = new FirebaseWeekPlanConfigWindow { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
        RefreshOnlineWeekPlanStatus();
    }

    private void OpenOnlineWeekPlan_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppSettingsService.Load();
        if (!Uri.TryCreate(settings.FirebaseHostingUrl, UriKind.Absolute, out var uri))
        {
            MessageBox.Show("Die Firebase Hosting URL ist noch nicht konfiguriert.",
                "Online-Wochenplan", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
    }

    private void RefreshOnlineWeekPlanStatus()
    {
        var settings = AppSettingsService.Load();
        var prepared = settings.LastOnlineWeekPreparedAtUtc.HasValue
            ? $" · letztes Paket {settings.LastOnlineWeekPreparedId} am {settings.LastOnlineWeekPreparedAtUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm}"
            : " · noch kein Paket vorbereitet";

        OnlineWeekPlanStatusText.Text = OnlineWeekPlanService.FirebaseStatusText(settings) + prepared;
        PublishOnlineWeekPlanButton.IsEnabled = SessionService.IsAdministrator;
        var weekId = OnlineWeekPlanService.WeekIdFor(((WeekPlanningViewModel)DataContext).WeekStart);
        OnlineWeekPlanPublication? receipt = null;
        settings.OnlineWeekPublications?.TryGetValue(OnlineWeekPlanPublisher.ReceiptKey(settings.CompanyId, weekId), out receipt);
        OnlinePublicationStatusText.Text = receipt is null
            ? $"{weekId}: Von diesem Gerät noch keine Veröffentlichung bestätigt."
            : $"{weekId} · zuletzt aus dieser App veröffentlicht: {receipt.PublishedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss} Uhr · {receipt.PublishedBy}";
        PrepareOnlineWeekPlanButton.IsEnabled = SessionService.IsAdministrator;
        ConfigureFirebaseButton.IsEnabled = SessionService.IsAdministrator;
        OpenOnlineWeekPlanButton.IsEnabled = Uri.TryCreate(settings.FirebaseHostingUrl, UriKind.Absolute, out _);
    }

    private static bool TryGetEmployeeRow(DependencyObject? source, out WeekMatrixRow row)
    {
        row = null!;
        var textBlock = FindAncestor<TextBlock>(source);
        if (textBlock?.DataContext is not WeekMatrixRow candidate || candidate.EmployeeId is null)
            return false;
        if (!string.Equals(textBlock.Text, candidate.Label, StringComparison.Ordinal))
            return false;
        row = candidate;
        return true;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not WeekPlanningViewModel viewModel) return;
        if (e.PropertyName == nameof(WeekPlanningViewModel.WeekStart)) RefreshOnlineWeekPlanStatus();
        if (e.PropertyName is nameof(WeekPlanningViewModel.WeekStart) or nameof(WeekPlanningViewModel.StatusMessage))
            viewModel.RefreshProductionOrderCoverage();
    }
}
