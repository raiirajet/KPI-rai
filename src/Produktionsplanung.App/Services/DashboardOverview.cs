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
