namespace Produktionsplanung.App.Services;

/// <summary>
/// Reine Logik für die übersichtliche Betriebsübersicht (V4):
/// Ampel-Schwellen der KPI-Kacheln, „Nur Probleme“-Filter der
/// Besetzungslisten und Profil-Sichtbarkeit der Produktionsinhalte.
/// Bewusst ohne DB-/UI-Zugriff, damit sie per Regressionstest prüfbar ist.
/// Schweregrade folgen dem bestehenden Muster: „OK“ (grün), „Gelb“, „Rot“.
/// </summary>
public static class DashboardOverview
{
    public const string Ok = "OK";
    public const string Yellow = "Gelb";
    public const string Red = "Rot";

    /// <summary>
    /// Besetzungsgrad in Prozent (0–100). Überdeckung zählt nicht über
    /// 100 %, fehlender Bedarf gilt als vollständig gedeckt.
    /// </summary>
    public static int CoveragePercent(int coveredStaff, int requiredStaff)
    {
        if (requiredStaff <= 0)
            return 100;
        var covered = Math.Clamp(coveredStaff, 0, requiredStaff);
        return (int)Math.Round(covered * 100.0 / requiredStaff, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Besetzungsgrad über alle obersten Ebenen (Station/Linie/Team):
    /// eingeplant gegen Mindestbesetzung, je Ebene gedeckelt, damit eine
    /// überbesetzte Station eine unterbesetzte nicht schönrechnet. Ohne
    /// Mindestbesetzung zählt die Optimalbesetzung als Massstab.
    /// </summary>
    public static int RootCoveragePercent(IEnumerable<WorkstationRootStaffing> roots)
    {
        var list = roots.ToList();
        var minimum = list.Sum(x => x.MinimumStaff);
        if (minimum > 0)
            return CoveragePercent(
                list.Sum(x => Math.Min(x.PlannedStaff, x.MinimumStaff)), minimum);

        var optimal = list.Sum(x => x.OptimalStaff);
        return optimal > 0
            ? CoveragePercent(list.Sum(x => Math.Min(x.PlannedStaff, x.OptimalStaff)), optimal)
            : 100;
    }

    /// <summary>Ampel Besetzung: ab 95 % grün, ab 80 % gelb, darunter rot.</summary>
    public static string CoverageSeverity(int percent) =>
        percent >= 95 ? Ok : percent >= 80 ? Yellow : Red;

    /// <summary>
    /// Ampel Handlungsbedarf: kein offener Punkt grün, nur Warnungen gelb,
    /// mindestens ein kritischer Punkt rot.
    /// </summary>
    public static string ProblemsSeverity(int openProblems, int criticalProblems) =>
        criticalProblems > 0 ? Red : openProblems > 0 ? Yellow : Ok;

    /// <summary>
    /// Ampel Abwesend heute: bis 10 % der Aktiven grün (normaler Betrieb),
    /// bis 20 % gelb, darüber rot.
    /// </summary>
    public static string AbsenceSeverity(int absentEmployees, int activeEmployees)
    {
        if (activeEmployees <= 0 || absentEmployees <= 0)
            return Ok;
        var share = absentEmployees * 100.0 / activeEmployees;
        return share <= 10 ? Ok : share <= 20 ? Yellow : Red;
    }

    /// <summary>Ampel unterbesetzte oberste Ebenen: 0 grün, 1 gelb, ab 2 rot.</summary>
    public static string UnderstaffedSeverity(int understaffedRoots) =>
        understaffedRoots <= 0 ? Ok : understaffedRoots == 1 ? Yellow : Red;

    /// <summary>
    /// Zählt ein Besetzungsstatus als Problem für den „Nur Probleme“-Filter?
    /// „Knapp besetzt“ und „Überbesetzt“ sind Warnungen und bleiben sichtbar;
    /// ruhige Zustände („OK“, „Bereit“, „Abgeschlossen“, „Kein Lauf“) fallen weg.
    /// </summary>
    public static bool IsStaffingProblem(string? statusText) =>
        statusText is "Unterbesetzt" or "Knapp besetzt" or "Überbesetzt"
            or "Nicht freigegeben" or "Personal fehlt" or "Problem";

    /// <summary>
    /// Anzeige-Filter der Besetzungslisten. Die volle Liste bleibt im
    /// ViewModel erhalten (Warnungen/Alarme rechnen weiter damit),
    /// gefiltert wird nur, was das Grid zeigt.
    /// </summary>
    public static List<T> FilterProblems<T>(
        IEnumerable<T> rows, Func<T, string?> statusSelector, bool onlyProblems)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(statusSelector);
        return onlyProblems
            ? rows.Where(row => IsStaffingProblem(statusSelector(row))).ToList()
            : rows.ToList();
    }

    /// <summary>
    /// Sichtbarkeit eines Knotens der aufklappbaren Besetzungsansicht (V5)
    /// im „Nur Probleme“-Filter: Problem-Knoten bleiben sichtbar, und
    /// Eltern von Problem-Kindern ebenfalls – sonst wäre das Problem
    /// unter einer OK-Station nicht auffindbar. OK-Blätter fallen weg.
    /// </summary>
    public static bool IsStaffingNodeVisible(WorkstationStaffingNode node, bool onlyProblems)
    {
        ArgumentNullException.ThrowIfNull(node);
        return !onlyProblems || node.IsProblem || node.HasProblemDescendant;
    }

    /// <summary>
    /// Standard-Aufklappzustand: Ebenen mit eigenem Problem oder Problem
    /// darunter sind aufgeklappt, OK-Ebenen eingeklappt. Blätter klappen nie.
    /// </summary>
    public static bool ShouldExpandByDefault(WorkstationStaffingNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.HasChildren && (node.IsProblem || node.HasProblemDescendant);
    }

    /// <summary>
    /// Flache Anzeige-Zeilen der Besetzungsansicht: Wurzeln in gegebener
    /// Reihenfolge, Kinder nur unter aufgeklappten Eltern, alles durch den
    /// „Nur Probleme“-Filter. <paramref name="isExpanded"/> entscheidet je
    /// Knoten (Standard oder Nutzer-Override aus dem ViewModel).
    /// </summary>
    public static List<WorkstationStaffingNode> FlattenStaffingTree(
        IEnumerable<WorkstationStaffingNode> roots,
        bool onlyProblems,
        Func<WorkstationStaffingNode, bool> isExpanded)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(isExpanded);
        var result = new List<WorkstationStaffingNode>();

        void Append(WorkstationStaffingNode node)
        {
            if (!IsStaffingNodeVisible(node, onlyProblems))
                return;
            result.Add(node);
            if (!isExpanded(node))
                return;
            foreach (var child in node.Children)
                Append(child);
        }

        foreach (var root in roots)
            Append(root);
        return result;
    }

    // --- Konfliktzentrale gruppieren (V6) ---------------------------------
    // Schweregrad-Filter der Konfliktzentrale.
    public const string IssueFilterAll = "Alle";
    public const string IssueFilterCritical = "Kritisch";
    public const string IssueFilterWarnings = "Warnungen";

    /// <summary>Gruppe für Hinweise ohne Arbeitsplatz (Backup, Personal, Übergabe ohne Ort …).</summary>
    public const string GeneralIssueGroupKey = "__allgemein";
    public const string GeneralIssueGroupTitle = "Allgemein";

    /// <summary>Wie viele Gruppen die Konfliktzentrale ohne „Alle anzeigen“ zeigt.</summary>
    public const int DefaultVisibleIssueGroups = 5;

    /// <summary>Schweregrad-Rang: kritisch (Rot) vor Warnung (Gelb) vor Rest.</summary>
    public static int IssueSeverityRank(string? severity) =>
        severity == Red ? 0 : severity == Yellow ? 1 : 2;

    /// <summary>Passt ein Hinweis zum Schweregrad-Filter der Konfliktzentrale?</summary>
    public static bool MatchesIssueFilter(string? severity, string? filter) => filter switch
    {
        IssueFilterCritical => severity == Red,
        IssueFilterWarnings => severity == Yellow,
        _ => true
    };

    /// <summary>
    /// Gruppiert Hinweise der Konfliktzentrale nach oberster Ebene
    /// (Station/Linie/Team); Hinweise ohne Arbeitsplatz landen in der
    /// Gruppe „Allgemein“. Innerhalb der Gruppe kritisch zuerst, Gruppen
    /// mit kritischen Einträgen oben (dann mehr kritische, dann mehr
    /// Einträge, dann Name). Der Schweregrad-Filter wirkt vor der
    /// Gruppierung; die volle Liste bleibt im ViewModel erhalten, damit
    /// Zähler und Ampel unverändert mit allen Hinweisen rechnen.
    /// </summary>
    public static List<DashboardIssueGroup<T>> GroupIssues<T>(
        IEnumerable<T> issues,
        Func<T, string?> severitySelector,
        Func<T, string?> groupKeySelector,
        Func<T, string?> groupTitleSelector,
        string? severityFilter)
    {
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(severitySelector);
        ArgumentNullException.ThrowIfNull(groupKeySelector);
        ArgumentNullException.ThrowIfNull(groupTitleSelector);

        return issues
            .Select((issue, index) => (Issue: issue, Index: index))
            .Where(x => MatchesIssueFilter(severitySelector(x.Issue), severityFilter))
            .GroupBy(x =>
            {
                var key = groupKeySelector(x.Issue);
                return string.IsNullOrWhiteSpace(key) ? GeneralIssueGroupKey : key;
            })
            .Select(group =>
            {
                var items = group
                    .OrderBy(x => IssueSeverityRank(severitySelector(x.Issue)))
                    .ThenBy(x => x.Index)
                    .Select(x => x.Issue)
                    .ToList();
                var title = items
                    .Select(groupTitleSelector)
                    .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                return new DashboardIssueGroup<T>
                {
                    Key = group.Key,
                    Title = group.Key == GeneralIssueGroupKey
                        ? GeneralIssueGroupTitle
                        : title ?? group.Key,
                    Items = items,
                    CriticalCount = items.Count(x => severitySelector(x) == Red),
                    WarningCount = items.Count(x => severitySelector(x) == Yellow)
                };
            })
            .OrderByDescending(x => x.HasCritical)
            .ThenByDescending(x => x.CriticalCount)
            .ThenByDescending(x => x.Items.Count)
            .ThenBy(x => x.Key == GeneralIssueGroupKey)
            .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Bereichsfilter der Planung (V6): nur Zeilen der gewählten obersten
    /// Ebene (Station/Linie/Team inkl. Unterebenen). Ohne Auswahl
    /// (<paramref name="selectedRootWorkstationId"/> null) bleibt alles
    /// sichtbar; Zeilen ohne oberste Ebene fallen bei aktiver Auswahl weg.
    /// Gefiltert wird nur die Anzeige, Warnungen rechnen mit der vollen Liste.
    /// </summary>
    public static List<T> FilterByRootWorkstation<T>(
        IEnumerable<T> rows,
        Func<T, int?> rootWorkstationIdSelector,
        int? selectedRootWorkstationId)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(rootWorkstationIdSelector);
        return selectedRootWorkstationId is int rootId
            ? rows.Where(row => rootWorkstationIdSelector(row) == rootId).ToList()
            : rows.ToList();
    }

    /// <summary>
    /// Produktionsinhalte des Dashboards (Chargen, Aufträge, Läufe,
    /// Produktions-Schnellzugriff) nur im Produktionsprofil zeigen.
    /// </summary>
    public static bool ShowProductionContent(IndustryProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.ShowProductionModules;
    }
}

/// <summary>
/// Eine Gruppe der Konfliktzentrale (V6): oberste Ebene oder „Allgemein“
/// mit ihren Hinweisen (kritisch zuerst) und Zählern für den Gruppenkopf.
/// </summary>
public sealed class DashboardIssueGroup<T>
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required List<T> Items { get; init; }
    public int CriticalCount { get; init; }
    public int WarningCount { get; init; }
    public bool HasCritical => CriticalCount > 0;

    /// <summary>Gruppenkopf, z. B. „Station A: 3 Probleme (2 kritisch)“.</summary>
    public string HeaderText =>
        $"{Title}: {Items.Count} {(Items.Count == 1 ? "Problem" : "Probleme")}" +
        (CriticalCount > 0 ? $" ({CriticalCount} kritisch)" : string.Empty);
}
