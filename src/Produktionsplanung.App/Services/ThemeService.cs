using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Produktionsplanung.App.Services;

/// <summary>
/// V13 Design: Firmenfarbe (Akzent), Dunkelmodus, Schriftgrösse, Dichte
/// und eigenes Logo. Wirkt über die vorhandenen Brush-Ressourcen, damit
/// alle Hauptansichten ohne Umbau mitziehen. Pro Nutzer gespeichert
/// (Modus/Schrift/Dichte), Firmenfarbe/Logo firmenweit in den Einstellungen.
/// </summary>
public static class ThemeService
{
    public static IReadOnlyList<string> AccentPalette { get; } = new[]
    {
        "#2563EB", "#0E9594", "#15803D", "#7C4DBE", "#C2410C",
        "#B91C1C", "#0F766E", "#9D2449", "#334155", "#B45309"
    };

    public static string NormalizeHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return "#2563EB";
        var value = hex.Trim();
        if (!value.StartsWith('#')) value = "#" + value;
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(value)!;
            return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }
        catch { return "#2563EB"; }
    }

    public static string NormalizeMode(string? mode) =>
        mode is "Dunkel" or "System" ? mode : "Hell";

    public static bool IsDark(string? mode)
    {
        if (NormalizeMode(mode) == "Dunkel") return true;
        if (NormalizeMode(mode) != "System") return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch { return false; }
    }

    public static double FontScaleFactor(string? scale) => scale switch
    {
        "Klein" => 0.92,
        "Gross" => 1.12,
        _ => 1.0
    };

    public static double DensityFactor(string? density) => density == "Kompakt" ? 0.94 : 1.0;

    /// <summary>Gesamt-Skalierung für Schrift + Dichte (LayoutTransform).</summary>
    public static double UiScale(UserUiPreferences prefs) =>
        FontScaleFactor(prefs.FontScale) * DensityFactor(prefs.UiDensity);

    private static Color Mix(Color color, Color other, double amount) => Color.FromRgb(
        (byte)Math.Round(color.R + (other.R - color.R) * amount),
        (byte)Math.Round(color.G + (other.G - color.G) * amount),
        (byte)Math.Round(color.B + (other.B - color.B) * amount));

    private static void SetBrush(string key, Color color)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return;
        if (resources[key] is SolidColorBrush brush && !brush.IsFrozen)
            brush.Color = color;
        else
            resources[key] = new SolidColorBrush(color);
    }

    /// <summary>Design aus Einstellungen + Nutzer-Vorgaben anwenden.</summary>
    public static void Apply(AppSettings settings, UserUiPreferences prefs)
    {
        if (Application.Current is null) return;
        var accent = (Color)ColorConverter.ConvertFromString(NormalizeHex(settings.AccentColor))!;
        var dark = IsDark(prefs.ThemeMode);

        SetBrush("PrimaryBrush", accent);
        SetBrush("PrimaryDarkBrush", Mix(accent, Colors.Black, 0.18));
        SetBrush("PrimarySoftBrush", Mix(accent, dark ? Color.FromRgb(0x1E, 0x29, 0x3B) : Colors.White, dark ? 0.75 : 0.92));
        SetBrush("InfoBrush", accent);
        SetBrush("InfoSoftBrush", Mix(accent, dark ? Color.FromRgb(0x1E, 0x29, 0x3B) : Colors.White, dark ? 0.75 : 0.92));
        SetBrush("FocusRingBrush", Mix(accent, Colors.White, 0.45));
        SetBrush("SelectedSurfaceBrush", Mix(accent, dark ? Color.FromRgb(0x1E, 0x29, 0x3B) : Colors.White, dark ? 0.65 : 0.88));
        SetBrush("HoverSurfaceBrush", Mix(accent, dark ? Color.FromRgb(0x1E, 0x29, 0x3B) : Colors.White, dark ? 0.82 : 0.95));

        if (dark)
        {
            SetBrush("TextBrush", Color.FromRgb(0xE2, 0xE8, 0xF0));
            SetBrush("MutedTextBrush", Color.FromRgb(0x94, 0xA3, 0xB8));
            SetBrush("CardBrush", Color.FromRgb(0x1E, 0x29, 0x3B));
            SetBrush("SurfaceBrush", Color.FromRgb(0x0F, 0x17, 0x2A));
            SetBrush("SubtleSurfaceBrush", Color.FromRgb(0x1A, 0x24, 0x36));
            SetBrush("BorderBrush", Color.FromRgb(0x33, 0x41, 0x55));
            SetBrush("HeaderSurfaceBrush", Color.FromRgb(0x1A, 0x24, 0x36));
            SetBrush("GridLineBrush", Color.FromRgb(0x2B, 0x3A, 0x4F));
            SetBrush("SidebarBrush", Color.FromRgb(0x0B, 0x12, 0x20));
            SetBrush("SuccessSoftBrush", Color.FromRgb(0x14, 0x2E, 0x22));
            SetBrush("WarningSoftBrush", Color.FromRgb(0x33, 0x27, 0x14));
            SetBrush("DangerSoftBrush", Color.FromRgb(0x33, 0x1A, 0x1A));
        }
        else
        {
            SetBrush("TextBrush", Color.FromRgb(0x17, 0x20, 0x33));
            SetBrush("MutedTextBrush", Color.FromRgb(0x64, 0x74, 0x8B));
            SetBrush("CardBrush", Colors.White);
            SetBrush("SurfaceBrush", Color.FromRgb(0xF5, 0xF7, 0xFA));
            SetBrush("SubtleSurfaceBrush", Color.FromRgb(0xF8, 0xFA, 0xFC));
            SetBrush("BorderBrush", Color.FromRgb(0xD9, 0xE2, 0xEC));
            SetBrush("HeaderSurfaceBrush", Color.FromRgb(0xF3, 0xF6, 0xF9));
            SetBrush("GridLineBrush", Color.FromRgb(0xE8, 0xEE, 0xF5));
            SetBrush("SidebarBrush", Color.FromRgb(0x0E, 0x25, 0x39));
            SetBrush("SuccessSoftBrush", Color.FromRgb(0xEC, 0xFD, 0xF3));
            SetBrush("WarningSoftBrush", Color.FromRgb(0xFF, 0xF7, 0xED));
            SetBrush("DangerSoftBrush", Color.FromRgb(0xFE, 0xF2, 0xF2));
        }

        // Dichte: Seiten-/Kartenabstände für neu geladene Ansichten.
        var compact = prefs.UiDensity == "Kompakt";
        Application.Current.Resources["PagePadding"] = new Thickness(compact ? 14 : 24);
        Application.Current.Resources["CardPadding"] = new Thickness(compact ? 12 : 18);
    }

    public static void ApplyCurrent()
    {
        try { Apply(AppSettingsService.Load(), AppSettingsService.LoadCurrentUserPreferences()); }
        catch { /* Design darf den Start nie blockieren */ }
    }

    /// <summary>Logo aus Base64 laden (lokal gespeichert, max. ca. 500 KB Datei).</summary>
    public static BitmapImage? LoadLogo(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length == 0 || bytes.Length > 600_000) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    public const int MaxLogoBytes = 500_000;
}
