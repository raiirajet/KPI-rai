namespace Produktionsplanung.App.Services;

/// <summary>Ein Einsatz für die Branchen-Regeln (reine Daten, testbar).</summary>
public sealed record IndustryRuleAssignment(
    int EmployeeId, string EmployeeName, DateTime Date,
    TimeSpan StartTime, TimeSpan EndTime, string? ShiftName,
    int? WorkstationId, string? WorkstationType);

/// <summary>Oberste Ebene (Station/Team) mit Besetzung für die Mindestbesetzung.</summary>
public sealed record IndustryRuleRoot(int WorkstationId, string Name, int PlannedStaff, int MinimumStaff);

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
        if (profile.Id == IndustryProfiles.ProductionId)
            return issues;

        // Mindestbesetzung je oberster Ebene (Station/Team) = kritisch.
        foreach (var root in roots.Where(x => x.MinimumStaff > 0 && x.PlannedStaff < x.MinimumStaff))
        {
            issues.Add(new IndustryRuleIssue(
                "Rot",
                profile.Id == IndustryProfiles.HospitalId
                    ? $"Mindestbesetzung unterschritten · {root.Name}"
                    : $"Team unter Mindestbesetzung · {root.Name}",
                $"{root.Name}: {root.PlannedStaff}/{root.MinimumStaff} Personen eingeplant " +
                $"({root.MinimumStaff - root.PlannedStaff} fehlen zur Mindestbesetzung).",
                root.WorkstationId));
        }

        if (profile.Id == IndustryProfiles.HospitalId)
        {
            // Pikett für heute / kommende Nacht.
            var onCallPlanned = assignments.Any(x =>
                (x.Date.Date == today.Date || x.Date.Date == today.Date.AddDays(1)) &&
                IsOnCallShift(x.ShiftName));
            if (!onCallPlanned)
            {
                issues.Add(new IndustryRuleIssue(
                    "Gelb",
                    "Kein Pikett geplant",
                    "Für heute und die kommende Nacht ist kein Pikett-/Bereitschaftsdienst eingeplant. " +
                    "Pikett-Schicht (z. B. „Pikett Nacht“ aus den Spital-Vorlagen) in der Planung besetzen.",
                    null));
            }

            // Ruhezeit < 11 h zwischen zwei Einsätzen derselben Person.
            foreach (var group in assignments.GroupBy(x => x.EmployeeId))
            {
                var intervals = group
                    .Select(x => (Start: x.Date.Date + x.StartTime,
                                  End: x.Date.Date + x.EndTime + (x.EndTime <= x.StartTime
                                      ? TimeSpan.FromDays(1) : TimeSpan.Zero),
                                  x.EmployeeName))
                    .OrderBy(x => x.Start)
                    .ToList();
                for (var i = 1; i < intervals.Count; i++)
                {
                    var rest = intervals[i].Start - intervals[i - 1].End;
                    if (rest >= TimeSpan.Zero && rest.TotalHours < MinimumRestHours)
                    {
                        issues.Add(new IndustryRuleIssue(
                            "Gelb",
                            $"Ruhezeit zu kurz · {intervals[i].EmployeeName}",
                            $"Nur {rest.TotalHours:0.#} h Ruhezeit zwischen dem Einsatz bis " +
                            $"{intervals[i - 1].End:dd.MM. HH:mm} und dem nächsten ab " +
                            $"{intervals[i].Start:dd.MM. HH:mm} (Minimum {MinimumRestHours:0} h).",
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
}
