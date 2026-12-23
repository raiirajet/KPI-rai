using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Produktionsplanung.App.Views;

namespace Produktionsplanung.App.Services;

/// <summary>
/// Klare Struktur (V11): Die Navigation bleibt so, wie sie in MainWindow
/// definiert ist – Übersicht · Planung · Personal · Betrieb · Produktion ·
/// Verwaltung. Früher wurden Stammdaten-Einträge (Mitarbeitende,
/// Arbeitsplätze, Artikel, Benutzer) zur Laufzeit aus der Navigation
/// entfernt und nur über das Einstellungs-Dashboard angeboten; das machte
/// die App unübersichtlich. Jetzt ist jeder Bereich direkt in seiner
/// Gruppe erreichbar. Dieser Service stellt nur noch sicher, dass auch
/// Planer (nicht nur Admins) die Einstellungen mit dem
/// Verwaltungs-Dashboard öffnen können – Berechtigungen innerhalb der
/// Einstellungen bleiben unverändert.
/// </summary>
internal static class NavigationLayoutService
{
    [ModuleInitializer]
    internal static void Register()
    {
        EventManager.RegisterClassHandler(
            typeof(MainWindow),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnMainWindowLoaded));
    }

    private static void OnMainWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not MainWindow window ||
            window.FindName("SettingsButton") is not Button settings)
            return;
        if (settings.ToolTip?.ToString() == "Einstellungen & Verwaltung")
            return; // bereits eingerichtet

        settings.ToolTip = "Einstellungen & Verwaltung";
        settings.IsEnabled = SessionService.IsPlannerOrAdmin;
        settings.Click += (_, _) =>
        {
            if (SessionService.IsPlannerOrAdmin && !SessionService.IsAdministrator)
                NavigateToSettings(window);
        };

        if (window.FindName("ContentHost") is ContentControl contentHost)
        {
            var descriptor = DependencyPropertyDescriptor.FromProperty(
                ContentControl.ContentProperty, typeof(ContentControl));
            descriptor?.AddValueChanged(contentHost, (_, _) =>
            {
                if (contentHost.Content is SettingsView)
                    SetActiveNavigation(window, settings);
            });
        }
    }

    private static void NavigateToSettings(MainWindow window)
    {
        try
        {
            var routeType = typeof(MainWindow).GetNestedType(
                "NavigationRoute", BindingFlags.NonPublic);
            var createEntry = typeof(MainWindow).GetMethod(
                "CreateEntry", BindingFlags.Instance | BindingFlags.NonPublic);
            var navigate = typeof(MainWindow).GetMethod(
                "Navigate", BindingFlags.Instance | BindingFlags.NonPublic);
            if (routeType is null || createEntry is null || navigate is null)
                return;

            var route = Enum.Parse(routeType, "Settings");
            var entry = createEntry.Invoke(
                window, new object?[] { route, null, null, null, null });
            if (entry is not null)
                navigate.Invoke(window, new[] { entry, (object)true });
        }
        catch
        {
            // Navigation remains protected by the existing MainWindow permissions if reflection is unavailable.
        }
    }

    private static void SetActiveNavigation(MainWindow window, Button button)
    {
        try
        {
            typeof(MainWindow)
                .GetMethod("SetActiveNavigation",
                    BindingFlags.Instance | BindingFlags.NonPublic)?
                .Invoke(window, new object?[] { button });
        }
        catch
        {
            // Cosmetic only; navigation itself is unaffected.
        }
    }
}
