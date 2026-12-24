using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

internal static partial class Program
{
    // V15.1: Login-Deadlock bei erster Cloud-Übernahme. Der
    // Firmenadministrator muss die Freigabe direkt erteilen können,
    // statt an sich selbst verwiesen zu werden.
    private static void FirstCloudReleaseAdministratorNotDeadlocked()
    {
        // Administrator, lokale Daten gehören zur Firma: Wahl lokal/leer.
        Check(FirstCloudRelease.Decide(UserRoles.Administrator, localDataBelongsToOtherCompany: false)
                == FirstCloudReleaseChoice.AdministratorMayChoose,
            "Administrator cannot choose first cloud release");
        // Administrator nach Umverbinden auf andere Firma: nur leerer Start,
        // archivierte Fremddaten werden nie importiert.
        Check(FirstCloudRelease.Decide(UserRoles.Administrator, localDataBelongsToOtherCompany: true)
                == FirstCloudReleaseChoice.AdministratorEmptyOnly,
            "Administrator after rebind may import foreign local data");
        // Nicht-Administratoren bleiben blockiert.
        Check(FirstCloudRelease.Decide(UserRoles.Planner, false)
                == FirstCloudReleaseChoice.BlockedNotAdministrator,
            "Planner can release first cloud data");
        Check(FirstCloudRelease.Decide(UserRoles.Observer, false)
                == FirstCloudReleaseChoice.BlockedNotAdministrator,
            "Observer can release first cloud data");
        Check(FirstCloudRelease.Decide(null, false)
                == FirstCloudReleaseChoice.BlockedNotAdministrator,
            "Unknown role can release first cloud data");

        // Blockade-Meldung nennt den freigabeberechtigten Administrator.
        var users = new[]
        {
            new FirebasePublicUser(1, "admin", "Irajet", UserRoles.Administrator, true),
            new FirebasePublicUser(2, "planer", "Planer", UserRoles.Planner, true),
            new FirebasePublicUser(3, "alt", "Alt Admin", UserRoles.Administrator, false),
        };
        var message = FirstCloudRelease.BlockedMessage("Irajet", users);
        Check(message.Contains("Irajet (admin)"), "Blocked message does not name the administrator");
        Check(!message.Contains("Alt Admin"), "Blocked message names an inactive administrator");
        Check(message.Contains("erste Cloud-Übernahme"), "Blocked message does not explain the pending release");
    }
}
