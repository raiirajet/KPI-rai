using System.Windows;

namespace Produktionsplanung.App.Services;

/// <summary>
/// V15: Gemeinsame Aktionen im Lizenz-/Login-Fenster, wenn die Firma im
/// Papierkorb liegt oder endgültig gelöscht wurde. Exportieren löscht nichts;
/// Entfernen nur nach doppelter ausdrücklicher Bestätigung und mit
/// erzwungenem Backup/Archiv vorher (siehe CompanyIdentityService).
/// </summary>
public static class CompanyTrashActions
{
    /// <summary>Lokale Daten exportieren/archivieren. True bei Erfolg.</summary>
    public static bool ArchiveWithMessage(Window owner)
    {
        try
        {
            var archive = CompanyIdentityService.ArchiveLocalCompanyData(
                "Firma im Papierkorb/gelöscht – Export aus dem Anmeldefenster");
            MessageBox.Show(owner,
                "Die lokalen Daten dieser Firma wurden exportiert/archiviert:\n\n" + archive +
                "\n\nEs wurde nichts gelöscht.",
                "Lokale Daten exportiert",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner,
                FriendlyError.Describe(ex, "Die lokalen Daten konnten nicht exportiert werden. Bitte den Administrator kontaktieren."),
                "Export fehlgeschlagen",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>
    /// Lokale Daten dieser Firma entfernen. True nur, wenn nach doppelter
    /// Bestätigung wirklich entfernt wurde; danach muss die App neu starten.
    /// </summary>
    public static bool RemoveWithConfirmation(Window owner, string? status)
    {
        var settings = AppSettingsService.Load();
        var company = string.IsNullOrWhiteSpace(settings.CompanyName)
            ? "dieser Firma"
            : $"„{settings.CompanyName}“ ({settings.CompanyCode})";
        var trashed = string.Equals(status, LicenseService.StatusTrashed, StringComparison.OrdinalIgnoreCase);

        var first = MessageBox.Show(owner,
            $"Lokale Daten von {company} auf diesem PC wirklich entfernen?\n\n" +
            (trashed
                ? "Die Firma befindet sich im Papierkorb und kann innerhalb von 30 Tagen " +
                  "durch den Administrator wiederhergestellt werden. Entfernen Sie die lokalen " +
                  "Daten nur, wenn das sicher nicht mehr nötig ist.\n\n"
                : string.Empty) +
            "Vorher wird zwingend ein Backup/Archiv erstellt und behalten. Danach werden die " +
            "lokale Datenbank, die Cloud-Arbeitskopie und die Firmen-Einstellungen dieser " +
            "Installation entfernt und die Installation zurückgesetzt. " +
            "SolutionCompakt muss danach neu gestartet werden.",
            "Lokale Daten entfernen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (first != MessageBoxResult.Yes)
            return false;

        var second = MessageBox.Show(owner,
            "Letzte Bestätigung: Lokale Daten dieser Firma jetzt entfernen?\n\n" +
            "Ohne das erstellte Archiv lassen sich die lokalen Daten danach nicht wiederherstellen.",
            "Wirklich entfernen?",
            MessageBoxButton.YesNo,
            MessageBoxImage.Stop);
        if (second != MessageBoxResult.Yes)
            return false;

        try
        {
            var archive = CompanyIdentityService.RemoveLocalCompanyData();
            MessageBox.Show(owner,
                "Die lokalen Daten dieser Firma wurden entfernt und die Installation zurückgesetzt.\n\n" +
                "Archiv/Backup bleibt erhalten:\n" + archive +
                "\n\nSolutionCompakt wird jetzt beendet. Bitte danach neu starten.",
                "Lokale Daten entfernt",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner,
                FriendlyError.Describe(ex,
                    "Die lokalen Daten konnten nicht entfernt werden. Es wurde nichts still gelöscht; " +
                    "bitte den Administrator kontaktieren."),
                "Entfernen fehlgeschlagen",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }
}
