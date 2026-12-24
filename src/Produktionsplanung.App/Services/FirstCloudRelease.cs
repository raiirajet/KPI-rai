using Produktionsplanung.App.Models;

namespace Produktionsplanung.App.Services;

/// <summary>
/// V15.1: Erste Cloud-Übernahme ohne Sackgasse. Hat die Firma serverseitig
/// noch keinen aktiven Datenstand (DataSetId == null), darf ein
/// Firmenadministrator die Freigabe direkt im Anmeldeablauf erteilen –
/// vorher verwies die App ihn an sich selbst. Nicht-Administratoren
/// bleiben blockiert und erfahren, wer freigeben kann.
/// </summary>
public enum FirstCloudReleaseChoice
{
    /// <summary>Kein Administrator: blockiert, Administrator muss freigeben.</summary>
    BlockedNotAdministrator,
    /// <summary>Administrator darf wählen: lokale Daten übernehmen oder leer starten.</summary>
    AdministratorMayChoose,
    /// <summary>
    /// Administrator, aber die lokalen Daten gehören zu einer anderen Firma
    /// (Installation gerade umverbunden): nur leerer Cloud-Start, die
    /// archivierten Fremddaten werden nie importiert.
    /// </summary>
    AdministratorEmptyOnly,
}

public static class FirstCloudRelease
{
    public static FirstCloudReleaseChoice Decide(string? role, bool localDataBelongsToOtherCompany)
    {
        if (!string.Equals(role, UserRoles.Administrator, StringComparison.Ordinal))
            return FirstCloudReleaseChoice.BlockedNotAdministrator;
        return localDataBelongsToOtherCompany
            ? FirstCloudReleaseChoice.AdministratorEmptyOnly
            : FirstCloudReleaseChoice.AdministratorMayChoose;
    }

    /// <summary>Verständliche Blockade-Meldung für Nicht-Administratoren.</summary>
    public static string BlockedMessage(string companyName, IEnumerable<FirebasePublicUser> users)
    {
        var administrators = users
            .Where(u => u.IsActive && string.Equals(u.Role, UserRoles.Administrator, StringComparison.Ordinal))
            .Select(u => string.IsNullOrWhiteSpace(u.DisplayName) || u.DisplayName == u.Username
                ? u.Username
                : $"{u.DisplayName} ({u.Username})")
            .ToList();
        var who = administrators.Count > 0
            ? $"Freigeben kann ein Firmenadministrator von {companyName}: {string.Join(", ", administrators)}. " +
              "Diese Person meldet sich in der App mit dem Firmenkonto an und gibt die erste Cloud-Übernahme dort direkt frei."
            : $"Freigeben kann ein Firmenadministrator von {companyName}, indem er sich in der App mit dem Firmenkonto anmeldet.";
        return "Die Firma hat ihre Daten noch nicht freigegeben (erste Cloud-Übernahme steht aus). " + who;
    }
}
