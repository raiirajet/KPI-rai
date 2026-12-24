namespace Produktionsplanung.App.Services;

/// <summary>
/// V11 „Klare Struktur“: reine, testbare Logik für die neue Navigation,
/// das entschlackte Dashboard, die „Erste Schritte“-Checkliste und die
/// Schritte des Einrichtungs-Assistenten. Weniger gleichzeitig sichtbar,
/// klare Hierarchie, ein roter Faden – ohne Funktionen zu entfernen.
/// </summary>

/// <summary>Eine Hauptgruppe der Navigation mit ihren Einträgen (Button-Namen).</summary>
public sealed record NavigationGroup(
    string Id,
    string Title,
    IReadOnlyList<string> ButtonNames,
    bool ProductionOnly = false);

public static class NavigationStructure
{
    public const string OverviewId = "uebersicht";
    public const string PlanningId = "planung";
    public const string PeopleId = "personal";
    public const string OperationsId = "betrieb";
    public const string ProductionId = "produktion";
    public const string AdminId = "verwaltung";

    /// <summary>
    /// Neue Gruppen (V11). Vorher: „Übersicht &amp; Planung“ (Dashboard, Planung,
    /// Pikett, What-if, Arbeitszeit), „Produktion/Betrieb“ (Chargen, Aufträge,
    /// Cockpit, OEE, Übergabe, Auswertungen), „Stammdaten &amp; Personal“
    /// (Artikel, Mitarbeitende, Arbeitsplätze, Abwesenheiten), „Verwaltung“.
    /// Jetzt folgt jede Gruppe genau einem Arbeitsbereich; Schichtübergabe
    /// gehört zur Planung, Auswertungen zur Übersicht, Artikel zur Produktion.
    /// </summary>
    public static IReadOnlyList<NavigationGroup> Groups { get; } = new[]
    {
        new NavigationGroup(OverviewId, "ÜBERSICHT",
            new[] { "DashboardButton", "AnalyticsButton" }),
        new NavigationGroup(PlanningId, "PLANUNG",
            new[]
            {
                "PlanningCalendarButton", "DayPlanningButton", "WeekPlanningButton",
                "OnCallCalendarButton", "ShiftHandoverButton",
                "WhatIfPlanningButton", "WorkTimeCalendarButton"
            }),
        new NavigationGroup(PeopleId, "PERSONAL",
            new[] { "EmployeesButton", "AbsencesButton" }),
        new NavigationGroup(OperationsId, "BETRIEB",
            new[] { "WorkstationsButton" }),
        new NavigationGroup(ProductionId, "PRODUKTION",
            new[]
            {
                "ProductionOrdersButton", "ManufacturingControlButton",
                "ProductionActualButton", "BatchesButton", "ArticlesButton"
            },
            ProductionOnly: true),
        new NavigationGroup(AdminId, "VERWALTUNG",
            new[] { "UserAdminButton", "SettingsButton" })
    };

    /// <summary>Überschrift der Betriebs-Gruppe je Branche (Stationen/Teams/Linien).</summary>
    public static string OperationsTitle(string profileId) =>
        IndustryProfiles.Resolve(profileId).Id switch
        {
            IndustryProfiles.HospitalId => "STATIONEN",
            IndustryProfiles.OfficeId => "TEAMS & RÄUME",
            _ => "LINIEN & ANLAGEN"
        };

    /// <summary>
    /// Sichtbare Gruppen je Profil: Die Produktions-Gruppe erscheint nur im
    /// Produktionsprofil (Daten bleiben bei Spital/Büro erhalten, nur die
    /// Einträge sind ausgeblendet – wie bisher).
    /// </summary>
    public static IReadOnlyList<NavigationGroup> VisibleGroups(IndustryProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Groups
            .Where(group => !group.ProductionOnly || profile.ShowProductionModules)
            .ToList();
    }

    /// <summary>Begriff Tagesplanung je Branche (V16).</summary>
    public static string DayPlanningLabel(string profileId) =>
        IndustryProfiles.Resolve(profileId).Id switch
        {
            IndustryProfiles.HospitalId => "Dienstplan Tag",
            IndustryProfiles.OfficeId => "Arbeitsplan Tag",
            _ => "Tagesplanung"
        };

    /// <summary>Begriff Wochenplanung je Branche (V16).</summary>
    public static string WeekPlanningLabel(string profileId) =>
        IndustryProfiles.Resolve(profileId).Id switch
        {
            IndustryProfiles.HospitalId => "Dienstplan Woche",
            IndustryProfiles.OfficeId => "Arbeitsplan Woche",
            _ => "Wochenplanung"
        };

    /// <summary>
    /// Ist ein Navigationseintrag im Profil sichtbar? Pikett-Kalender nur im
    /// Spital-Profil (V16, auch für Admins – Testen via Profilwechsel),
    /// Produktionsmodule nur im Produktionsprofil.
    /// </summary>
    public static bool IsButtonVisible(string buttonName, IndustryProfile profile, bool isAdministrator)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _ = isAdministrator;
        if (buttonName == "OnCallCalendarButton")
            return profile.Id == IndustryProfiles.HospitalId;
        var group = Groups.FirstOrDefault(x => x.ButtonNames.Contains(buttonName));
        return group is null || !group.ProductionOnly || profile.ShowProductionModules;
    }
}

/// <summary>
/// Dashboard-Abschnitte (V11): Oben Kopfzeile + vier Ampel-Kacheln, darunter
/// nur zwei Hauptbereiche. Alles Sekundäre liegt in „Mehr anzeigen“ und ist
/// standardmässig eingeklappt – keine Zahl geht verloren.
/// </summary>
public static class DashboardSections
{
    public const string Staffing = "Besetzung";
    public const string Issues = "Handlungsbedarf";
    public const string More = "Mehr anzeigen";

    public static bool IsExpandedByDefault(string section) =>
        section is Staffing or Issues;

    /// <summary>Ein Satz zum wichtigsten Status des Tages für die Kopfzeile.</summary>
    public static string StatusSentence(
        int criticalProblems, int openProblems, int understaffedRoots, int coveragePercent)
    {
        if (criticalProblems > 0)
            return criticalProblems == 1
                ? "1 kritischer Punkt braucht heute Aufmerksamkeit."
                : $"{criticalProblems} kritische Punkte brauchen heute Aufmerksamkeit.";
        if (understaffedRoots > 0)
            return understaffedRoots == 1
                ? "1 Bereich ist heute unter der Mindestbesetzung."
                : $"{understaffedRoots} Bereiche sind heute unter der Mindestbesetzung.";
        if (openProblems > 0)
            return openProblems == 1
                ? "1 Hinweis offen – sonst läuft der Tag wie geplant."
                : $"{openProblems} Hinweise offen – sonst läuft der Tag wie geplant.";
        return coveragePercent >= 100
            ? "Alles besetzt – keine offenen Probleme für heute."
            : "Keine offenen Probleme für heute.";
    }
}

/// <summary>Ein Punkt der „Erste Schritte“-Checkliste auf dem Dashboard.</summary>
public sealed record FirstStepItem(
    string Key, string Title, string Description, bool Done, string ActionLabel, string Route);

public sealed record FirstStepsState(
    IReadOnlyList<FirstStepItem> Items, bool ShowChecklist, string ProgressText);

public static class FirstSteps
{
    /// <summary>
    /// Checkliste für neue Nutzer: erscheint, solange Stationen oder
    /// Mitarbeitende fehlen (oder noch nichts geplant ist), verschwindet
    /// wenn alles erledigt ist und kann weggeklickt werden (wieder
    /// einblendbar über die Einstellungen).
    /// </summary>
    public static FirstStepsState Build(
        bool hasStations, bool hasEmployees, bool hasShifts, bool hasAssignments,
        bool dismissed, string rootLabel)
    {
        var items = new[]
        {
            new FirstStepItem("station", $"{rootLabel} erstellen",
                "Eigene Einheiten mit Ihren Vorgaben anlegen.",
                hasStations, $"{rootLabel} erstellen", "Workstations"),
            new FirstStepItem("employees", "Mitarbeitende erfassen",
                "Personen anlegen oder per Excel importieren.",
                hasEmployees, "Mitarbeitende öffnen", "Employees"),
            new FirstStepItem("shifts", "Schichten prüfen",
                "Schichtzeiten an Ihren Betrieb anpassen.",
                hasShifts, "Schichten öffnen", "Workstations"),
            new FirstStepItem("planning", "Planung öffnen",
                "Erste Einsätze in der Tages- oder Wochenplanung verteilen.",
                hasAssignments, "Planung öffnen", "Planning")
        };
        var done = items.Count(x => x.Done);
        var show = !dismissed && done < items.Length &&
                   (!hasStations || !hasEmployees || !hasAssignments);
        return new FirstStepsState(items, show, $"{done} von {items.Length} erledigt");
    }
}

/// <summary>Ein Schritt des Mehrschritt-Einrichtungs-Assistenten (V11).</summary>
public sealed record SetupWizardStep(string Key, string Title, string Description);

public static class SetupWizardSteps
{
    public static IReadOnlyList<SetupWizardStep> All { get; } = new[]
    {
        new SetupWizardStep("branche", "Branche",
            "Für welche Branche richten wir die App ein? Begriffe und sichtbare Module folgen dem Profil."),
        new SetupWizardStep("firma", "Firma",
            "Firmenname und Standort für Berichte und Exporte."),
        new SetupWizardStep("schichten", "Schichten",
            "Vorschläge je Branche – Name und Zeiten sind frei änderbar, nicht benötigte Schichten einfach ausschalten."),
        new SetupWizardStep("qualifikationen", "Qualifikationen",
            "Vorschläge übernehmen, anpassen oder eigene hinzufügen."),
        new SetupWizardStep("stationen", "Stationen",
            "Stationen, Linien oder Teams selbst erstellen – mit Untereinheiten und Besetzungs-Vorgaben."),
        new SetupWizardStep("regeln", "Regeln",
            "Ruhezeit und Warnungen als Standard für neue Stationen voreinstellen (Pikett nur im Spital)."),
        new SetupWizardStep("mitarbeitende", "Mitarbeitende",
            "Optional: Namen schnell erfassen – oder überspringen und später importieren."),
        new SetupWizardStep("zusammenfassung", "Zusammenfassung",
            "Alles prüfen und Einrichtung abschliessen. Jede Voreinstellung bleibt später änderbar.")
    };

    public static int Count => All.Count;

    public static string ProgressText(int stepIndex) =>
        $"Schritt {Math.Clamp(stepIndex + 1, 1, Count)} von {Count}";

    public static double ProgressFraction(int stepIndex) =>
        (Math.Clamp(stepIndex, 0, Count - 1) + 1) / (double)Count;
}
