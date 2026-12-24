namespace Produktionsplanung.App.Services;

/// <summary>Ein Einsatz für die Branchen-Regeln (reine Daten, testbar).</summary>
public sealed record IndustryRuleAssignment(
    int EmployeeId, string EmployeeName, DateTime Date,
    TimeSpan StartTime, TimeSpan EndTime, string? ShiftName,
    int? WorkstationId, string? WorkstationType,
    int? RootWorkstationId = null,
    IReadOnlyCollection<int>? QualificationIds = null);

/// <summary>
/// Oberste Ebene (Station/Team) mit Besetzung und den selbst definierten
/// Stations-Vorgaben (V10): Pikett nötig, Mindestbesetzung kritisch,
/// Ruhezeit-Stunden, Betriebstage. Ohne Vorgaben gilt das bisherige Verhalten.
/// </summary>
public sealed record IndustryRuleRoot(
    int WorkstationId, string Name, int PlannedStaff, int MinimumStaff,
    bool RequiresOnCall = false,
    bool MinimumCritical = true,
    double RestHours = IndustryRules.MinimumRestHours,
    int OperatingDaysMask = StationSetup.AllDaysMask,
    string? OnCallShiftName = null,
    IReadOnlyList<StationQualificationRequirement>? QualificationRequirements = null,
    bool RequiresHandover = false,
    bool HasHandoverToday = true);

public sealed record IndustryRuleIssue(
    string Severity, string Title, string Message, int? WorkstationId);

/// <summary>
/// Branchen-Regeln (V8): nur Warnungen für Konfliktzentrale/Dashboard,
/// keine harte Blockade. Regeln sind nur im jeweiligen Profil aktiv.
/// </summary>
public static class IndustryRules
{
    /// <summary>Mindest-Ruhezeit zwischen zwei Einsätzen (Spital), Stunden.</summary>
    public const double MinimumRestHours = 11;

    /// <summary>Ab diesem Homeoffice-Anteil der heutigen Einsätze warnt das Büro-Profil.</summary>
    public const double HomeofficeWarningShare = 0.5;

    public static bool IsOnCallShift(string? shiftName) =>
        !string.IsNullOrWhiteSpace(shiftName) &&
        (shiftName.Contains("Pikett", StringComparison.OrdinalIgnoreCase) ||
         shiftName.Contains("Bereitschaft", StringComparison.OrdinalIgnoreCase));

    /// <param name="assignments">Einsätze von gestern bis morgen (Ruhezeit/Pikett brauchen die Ränder).</param>
    public static List<IndustryRuleIssue> Evaluate(
        string profileId,
        DateTime today,
        IReadOnlyList<IndustryRuleRoot> roots,
        IReadOnlyList<IndustryRuleAssignment> assignments)
    {
        var issues = new List<IndustryRuleIssue>();
        var profile = IndustryProfiles.Resolve(profileId);

        // V16: Mindestbesetzung gilt in allen Branchen (Produktion ohne
        // Pikett-Regel). Schweregrad und
        // Betriebstage folgen den Stations-Vorgaben (Standard: kritisch).
        foreach (var root in roots.Where(x => x.MinimumStaff > 0 && x.PlannedStaff < x.MinimumStaff
                                              && StationSetup.IsOperatingDay(x.OperatingDaysMask, today.DayOfWeek)))
        {
            issues.Add(new IndustryRuleIssue(
                root.MinimumCritical ? "Rot" : "Gelb",
                profile.Id == IndustryProfiles.OfficeId
                    ? $"Team unter Mindestbesetzung · {root.Name}"
                    : $"Mindestbesetzung unterschritten · {root.Name}",
                $"{root.Name}: {root.PlannedStaff}/{root.MinimumStaff} Personen eingeplant " +
                $"({root.MinimumStaff - root.PlannedStaff} fehlen zur Mindestbesetzung).",
                root.WorkstationId));
        }

        // V16: „Geforderte Qualifikationen (Mindestanzahl)“ auswerten –
        // heute eingeplante Personen je oberster Ebene zählen.
        foreach (var root in roots.Where(x =>
                     StationSetup.IsOperatingDay(x.OperatingDaysMask, today.DayOfWeek)))
        {
            foreach (var requirement in root.QualificationRequirements
                         ?? Array.Empty<StationQualificationRequirement>())
            {
                if (requirement.MinimumCount <= 0)
                    continue;
                var planned = assignments
                    .Where(x => x.Date.Date == today.Date &&
                                (x.RootWorkstationId == root.WorkstationId ||
                                 x.WorkstationId == root.WorkstationId) &&
                                x.QualificationIds is not null &&
                                x.QualificationIds.Contains(requirement.QualificationId))
                    .Select(x => x.EmployeeId)
                    .Distinct()
                    .Count();
                if (planned >= requirement.MinimumCount)
                    continue;
                issues.Add(new IndustryRuleIssue(
                    root.MinimumCritical ? "Rot" : "Gelb",
                    $"Qualifikation unter Mindestanzahl · {root.Name}",
                    $"{root.Name}: Qualifikation „{requirement.QualificationName}“ " +
                    $"{planned}/{requirement.MinimumCount} Personen eingeplant " +
                    $"({requirement.MinimumCount - planned} fehlen).",
                    root.WorkstationId));
            }
        }

        // V16: Schichtübergabe nötig, aber heute keine Übergabe erfasst.
        foreach (var root in roots.Where(x => x.RequiresHandover && !x.HasHandoverToday
                                              && x.PlannedStaff > 0
                                              && StationSetup.IsOperatingDay(x.OperatingDaysMask, today.DayOfWeek)))
        {
            issues.Add(new IndustryRuleIssue(
                "Gelb",
                $"Schichtübergabe fehlt · {root.Name}",
                $"{root.Name}: Schichtübergabe ist als nötig markiert, für heute ist aber keine Übergabe erfasst.",
                root.WorkstationId));
        }

        if (profile.Id == IndustryProfiles.HospitalId)
        {
            // Pikett für heute / kommende Nacht. Stationen mit eigener
            // Pikett-Vorgabe werden einzeln geprüft; ohne solche Vorgaben
            // gilt die bisherige globale Prüfung.
            bool OnCallFor(int? rootId, string? shiftName) => assignments.Any(x =>
                (x.Date.Date == today.Date || x.Date.Date == today.Date.AddDays(1)) &&
                (rootId is null || x.RootWorkstationId == rootId || x.WorkstationId == rootId) &&
                (IsOnCallShift(x.ShiftName) ||
                 (!string.IsNullOrWhiteSpace(shiftName) &&
                  string.Equals(x.ShiftName, shiftName, StringComparison.OrdinalIgnoreCase))));
            var onCallRoots = roots.Where(x => x.RequiresOnCall).ToList();
            if (onCallRoots.Count > 0)
            {
                foreach (var root in onCallRoots.Where(x => !OnCallFor(x.WorkstationId, x.OnCallShiftName)))
                {
                    issues.Add(new IndustryRuleIssue(
                        "Gelb",
                        $"Kein Pikett geplant · {root.Name}",
                        $"{root.Name}: Für heute und die kommende Nacht ist kein Pikett-/Bereitschaftsdienst " +
                        "eingeplant, obwohl die Station Pikett verlangt (Stations-Vorgaben).",
                        root.WorkstationId));
                }
            }
            else if (!OnCallFor(null, null))
            {
                issues.Add(new IndustryRuleIssue(
                    "Gelb",
                    "Kein Pikett geplant",
                    "Für heute und die kommende Nacht ist kein Pikett-/Bereitschaftsdienst eingeplant. " +
                    "Pikett-Schicht (z. B. „Pikett Nacht“) in der Planung besetzen oder Pikett in den " +
                    "Stations-Vorgaben definieren.",
                    null));
            }

            // Ruhezeit < 11 h zwischen zwei Einsätzen derselben Person.
            foreach (var group in assignments.GroupBy(x => x.EmployeeId))
            {
                var intervals = group
                    .Select(x => (Start: x.Date.Date + x.StartTime,
                                  End: x.Date.Date + x.EndTime + (x.EndTime <= x.StartTime
                                      ? TimeSpan.FromDays(1) : TimeSpan.Zero),
                                  x.EmployeeName,
                                  RestHours: RestHoursFor(roots, x)))
                    .OrderBy(x => x.Start)
                    .ToList();
                for (var i = 1; i < intervals.Count; i++)
                {
                    var rest = intervals[i].Start - intervals[i - 1].End;
                    // Massgeblich ist die strengere Vorgabe der beiden Stationen.
                    var required = Math.Max(intervals[i - 1].RestHours, intervals[i].RestHours);
                    if (rest >= TimeSpan.Zero && rest.TotalHours < required)
                    {
                        issues.Add(new IndustryRuleIssue(
                            "Gelb",
                            $"Ruhezeit zu kurz · {intervals[i].EmployeeName}",
                            $"Nur {rest.TotalHours:0.#} h Ruhezeit zwischen dem Einsatz bis " +
                            $"{intervals[i - 1].End:dd.MM. HH:mm} und dem nächsten ab " +
                            $"{intervals[i].Start:dd.MM. HH:mm} (Minimum {required:0.#} h laut Stations-Vorgaben).",
                            null));
                    }
                }
            }
        }

        if (profile.Id == IndustryProfiles.OfficeId)
        {
            var todayAssignments = assignments.Where(x => x.Date.Date == today.Date).ToList();
            if (todayAssignments.Count > 0)
            {
                var homeoffice = todayAssignments.Count(x =>
                    string.Equals(x.WorkstationType, "Homeoffice", StringComparison.OrdinalIgnoreCase));
                var share = (double)homeoffice / todayAssignments.Count;
                if (share > HomeofficeWarningShare)
                {
                    issues.Add(new IndustryRuleIssue(
                        "Gelb",
                        "Hoher Homeoffice-Anteil heute",
                        $"{homeoffice} von {todayAssignments.Count} Einsätzen heute sind Homeoffice " +
                        $"({share:P0}). Anwesenheit vor Ort prüfen (Empfang, Besprechungen).",
                        null));
                }
            }
        }

        return issues;
    }

    /// <summary>Ruhezeit-Vorgabe der Station eines Einsatzes; ohne Vorgabe 11 h.</summary>
    private static double RestHoursFor(
        IReadOnlyList<IndustryRuleRoot> roots, IndustryRuleAssignment assignment)
    {
        var root = roots.FirstOrDefault(x =>
            x.WorkstationId == assignment.RootWorkstationId ||
            x.WorkstationId == assignment.WorkstationId);
        return root is not null && root.RestHours > 0 ? root.RestHours : MinimumRestHours;
    }
}
