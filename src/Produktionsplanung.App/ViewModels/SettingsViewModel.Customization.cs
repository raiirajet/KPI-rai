using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

/// <summary>
/// V13 Anpassungen in den Einstellungen: Design (Firmenfarbe, Logo,
/// Dunkelmodus, Schriftgrösse, Dichte) und Regeln (Feiertage, Zuschläge,
/// Arbeitsgrenzen, Auto-Besetzen-Prioritäten). Design wirkt sofort als
/// Vorschau, gespeichert wird mit „Einstellungen speichern“ bzw. pro Nutzer.
/// </summary>
public partial class SettingsViewModel
{
    [ObservableProperty] private string accentColor = "#2563EB";
    [ObservableProperty] private string themeMode = "Hell";
    [ObservableProperty] private string fontScale = "Normal";
    [ObservableProperty] private string uiDensity = "Luftig";
    [ObservableProperty] private BitmapImage? companyLogo;
    [ObservableProperty] private string logoStatus = "Kein eigenes Logo – Standard wird gezeigt.";
    private string _logoBase64 = string.Empty;

    [ObservableProperty] private HolidayCalendar.Region selectedHolidayRegion = HolidayCalendar.Regions[0];
    [ObservableProperty] private string customHolidayDateText = string.Empty;
    [ObservableProperty] private string customHolidayName = string.Empty;
    [ObservableProperty] private string? selectedCustomHoliday;
    public ObservableCollection<string> CustomHolidayEntries { get; } = new();

    [ObservableProperty] private double surchargeNightPercent = 25;
    [ObservableProperty] private double surchargeWeekendPercent = 50;
    [ObservableProperty] private double surchargeHolidayPercent = 100;
    [ObservableProperty] private int maxConsecutiveDays;
    [ObservableProperty] private double maxWeeklyHours;
    [ObservableProperty] private double autoStaffFairnessWeight = 3;
    [ObservableProperty] private double autoStaffTargetHoursWeight = 2;
    [ObservableProperty] private double autoStaffRestWeight = 2;
    [ObservableProperty] private bool autoStaffQualificationRequired = true;

    public IReadOnlyList<string> AccentPalette => ThemeService.AccentPalette;
    public IReadOnlyList<string> ThemeModeOptions { get; } = new[] { "Hell", "Dunkel", "System" };
    public IReadOnlyList<string> FontScaleOptions { get; } = new[] { "Klein", "Normal", "Gross" };
    public IReadOnlyList<string> UiDensityOptions { get; } = new[] { "Luftig", "Kompakt" };
    public IReadOnlyList<HolidayCalendar.Region> HolidayRegionOptions => HolidayCalendar.Regions;

    public Brush AccentPreviewBrush
    {
        get
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(ThemeService.NormalizeHex(AccentColor))!); }
            catch { return Brushes.SteelBlue; }
        }
    }

    public string HolidayPreviewText
    {
        get
        {
            var year = DateTime.Today.Year;
            var holidays = HolidayCalendar.ForYear(SelectedHolidayRegion?.Id, year);
            var custom = HolidayCalendar.ParseCustom(CustomHolidayEntries);
            var next = holidays.Concat(custom).Where(x => x.Date >= DateTime.Today)
                .OrderBy(x => x.Date).Take(3)
                .Select(x => $"{x.Date:dd.MM.} {x.Name}");
            return $"{holidays.Count} gesetzliche + {custom.Count} eigene Feiertage {year}. " +
                   (next.Any() ? "Nächste: " + string.Join(" · ", next) : "");
        }
    }

    partial void OnAccentColorChanged(string value)
    {
        OnPropertyChanged(nameof(AccentPreviewBrush));
        PreviewDesign();
    }
    partial void OnThemeModeChanged(string value) => PreviewDesign();
    partial void OnFontScaleChanged(string value) => PreviewDesign();
    partial void OnUiDensityChanged(string value) => PreviewDesign();
    partial void OnSelectedHolidayRegionChanged(HolidayCalendar.Region value) =>
        OnPropertyChanged(nameof(HolidayPreviewText));

    private bool _loadingCustomization;

    private void PreviewDesign()
    {
        if (_loadingCustomization) return;
        var settings = AppSettingsService.Load();
        settings.AccentColor = ThemeService.NormalizeHex(AccentColor);
        var prefs = AppSettingsService.LoadCurrentUserPreferences();
        prefs.ThemeMode = ThemeMode;
        prefs.FontScale = FontScale;
        prefs.UiDensity = UiDensity;
        ThemeService.Apply(settings, prefs);
        if (Application.Current.MainWindow is MainWindow main)
            main.ApplyDesignPreferences(prefs);
    }

    private void LoadCustomization(AppSettings settings)
    {
        _loadingCustomization = true;
        try
        {
            AccentColor = settings.AccentColor;
            _logoBase64 = settings.CompanyLogoBase64;
            CompanyLogo = ThemeService.LoadLogo(_logoBase64);
            LogoStatus = CompanyLogo is null
                ? "Kein eigenes Logo – Standard wird gezeigt."
                : "Eigenes Logo aktiv (lokal gespeichert, max. 500 KB).";
            SelectedHolidayRegion = HolidayCalendar.Resolve(settings.HolidayRegion);
            CustomHolidayEntries.Clear();
            foreach (var entry in settings.CustomHolidays) CustomHolidayEntries.Add(entry);
            SurchargeNightPercent = settings.SurchargeNightPercent;
            SurchargeWeekendPercent = settings.SurchargeWeekendPercent;
            SurchargeHolidayPercent = settings.SurchargeHolidayPercent;
            MaxConsecutiveDays = settings.MaxConsecutiveDays;
            MaxWeeklyHours = settings.MaxWeeklyHours;
            AutoStaffFairnessWeight = settings.AutoStaffFairnessWeight;
            AutoStaffTargetHoursWeight = settings.AutoStaffTargetHoursWeight;
            AutoStaffRestWeight = settings.AutoStaffRestWeight;
            AutoStaffQualificationRequired = settings.AutoStaffQualificationRequired;
            var prefs = AppSettingsService.LoadCurrentUserPreferences();
            ThemeMode = prefs.ThemeMode;
            FontScale = prefs.FontScale;
            UiDensity = prefs.UiDensity;
        }
        finally { _loadingCustomization = false; }
        OnPropertyChanged(nameof(AccentPreviewBrush));
        OnPropertyChanged(nameof(HolidayPreviewText));
    }

    private void SaveCustomization(AppSettings settings)
    {
        settings.AccentColor = ThemeService.NormalizeHex(AccentColor);
        settings.CompanyLogoBase64 = _logoBase64;
        settings.HolidayRegion = SelectedHolidayRegion?.Id ?? "CH";
        settings.CustomHolidays = CustomHolidayEntries.ToList();
        settings.SurchargeNightPercent = SurchargeNightPercent;
        settings.SurchargeWeekendPercent = SurchargeWeekendPercent;
        settings.SurchargeHolidayPercent = SurchargeHolidayPercent;
        settings.MaxConsecutiveDays = MaxConsecutiveDays;
        settings.MaxWeeklyHours = MaxWeeklyHours;
        settings.AutoStaffFairnessWeight = AutoStaffFairnessWeight;
        settings.AutoStaffTargetHoursWeight = AutoStaffTargetHoursWeight;
        settings.AutoStaffRestWeight = AutoStaffRestWeight;
        settings.AutoStaffQualificationRequired = AutoStaffQualificationRequired;
        AppSettingsService.UpdateCurrentUserPreferences(prefs =>
        {
            prefs.ThemeMode = ThemeMode;
            prefs.FontScale = FontScale;
            prefs.UiDensity = UiDensity;
        });
        ThemeService.Apply(settings, AppSettingsService.LoadCurrentUserPreferences());
        if (Application.Current.MainWindow is MainWindow main)
        {
            main.ApplyDesignPreferences(AppSettingsService.LoadCurrentUserPreferences());
            main.RefreshCompanyLogo();
        }
    }

    [RelayCommand]
    private void PickAccentColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex)) AccentColor = ThemeService.NormalizeHex(hex);
    }

    [RelayCommand]
    private void ChooseLogo()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Firmenlogo wählen (PNG/JPG, max. 500 KB)",
            Filter = "Bilder|*.png;*.jpg;*.jpeg|Alle Dateien|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        var bytes = File.ReadAllBytes(dialog.FileName);
        if (bytes.Length > ThemeService.MaxLogoBytes)
        {
            StatusMessage = $"Logo ist zu gross ({bytes.Length / 1024} KB, maximal 500 KB). Bitte kleineres Bild wählen.";
            return;
        }
        _logoBase64 = Convert.ToBase64String(bytes);
        CompanyLogo = ThemeService.LoadLogo(_logoBase64);
        if (CompanyLogo is null)
        {
            _logoBase64 = string.Empty;
            StatusMessage = "Logo konnte nicht gelesen werden. Bitte PNG oder JPG wählen.";
            return;
        }
        LogoStatus = "Eigenes Logo gewählt – mit „Einstellungen speichern“ übernehmen.";
        StatusMessage = LogoStatus;
    }

    [RelayCommand]
    private void RemoveLogo()
    {
        _logoBase64 = string.Empty;
        CompanyLogo = null;
        LogoStatus = "Kein eigenes Logo – Standard wird gezeigt. Mit „Einstellungen speichern“ übernehmen.";
    }

    [RelayCommand]
    private void AddCustomHoliday()
    {
        if (!DateTime.TryParse(CustomHolidayDateText.Trim(), out var date)
            || string.IsNullOrWhiteSpace(CustomHolidayName))
        {
            StatusMessage = "Bitte Datum (z. B. 24.12.2026) und Name des eigenen Feiertags eingeben.";
            return;
        }
        var entry = HolidayCalendar.FormatCustom(date, CustomHolidayName);
        if (!CustomHolidayEntries.Contains(entry)) CustomHolidayEntries.Add(entry);
        CustomHolidayDateText = string.Empty;
        CustomHolidayName = string.Empty;
        OnPropertyChanged(nameof(HolidayPreviewText));
        StatusMessage = "Eigener Feiertag hinzugefügt – mit „Einstellungen speichern“ übernehmen.";
    }

    [RelayCommand]
    private void RemoveCustomHoliday()
    {
        if (SelectedCustomHoliday is null) return;
        CustomHolidayEntries.Remove(SelectedCustomHoliday);
        SelectedCustomHoliday = null;
        OnPropertyChanged(nameof(HolidayPreviewText));
    }
}
