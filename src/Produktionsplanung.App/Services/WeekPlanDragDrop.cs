namespace Produktionsplanung.App.Services;

/// <summary>Ein geplanter Einsatz als reine Daten für die Wochenplan-Prüfung (V12, testbar).</summary>
public sealed record WeekPlanSlot(
    int AssignmentId, int EmployeeId, int WorkstationId, int? ShiftId,
    DateTime Date, TimeSpan StartTime, TimeSpan EndTime, string? ShiftName = null);

public sealed record WeekPlanAbsence(int EmployeeId, DateTime StartDate, DateTime EndDate, string Type);

/// <summary>
/// Ergebnis der Zielprüfung beim Ziehen im Wochenplan: harte Konflikte
/// blockieren (Abwesenheit, Doppelbelegung, Qualifikation, Schicht nicht
/// freigegeben), Warnungen (Ruhezeit, Pikett) lassen das Ablegen zu und
/// werden nur angezeigt – wie in den Branchen-Regeln (V8).
/// </summary>
public sealed record WeekPlanDropCheck(
    IReadOnlyList<string> HardConflicts, IReadOnlyList<string> Warnings)
{
    public bool CanDrop => HardConflicts.Count == 0;
    public bool HasWarnings => Warnings.Count > 0;
    public string Summary => HardConflicts.Count > 0
        ? string.Join(" ", HardConflicts)
        : Warnings.Count > 0 ? string.Join(" ", Warnings) : "Ziel ist frei.";
}

/// <summary>Reine Logik für Drag &amp; Drop im Wochenplan (V12): Zielvalidierung und Matrix-Hilfen.</summary>
public static class WeekPlanDragDrop
{
    public static (DateTime Start, DateTime End) Interval(DateTime date, TimeSpan start, TimeSpan end)
    {
        var from = date.Date + start;
        var to = date.Date + end;
        if (to <= from) to = to.AddDays(1);
        return (from, to);
    }

    public static bool Overlaps(WeekPlanSlot a, WeekPlanSlot b)
    {
        var (aStart, aEnd) = Interval(a.Date, a.StartTime, a.EndTime);
        var (bStart, bEnd) = Interval(b.Date, b.StartTime, b.EndTime);
        return aStart < bEnd && bStart < aEnd;
    }

    /// <summary>
    /// Prüft, ob <paramref name="candidate"/> gelegt werden darf.
    /// <paramref name="existing"/> enthält die Einsätze der betroffenen Person
    /// rund um die Zielwoche; der verschobene Einsatz selbst
    /// (<paramref name="ignoreAssignmentId"/>) zählt nicht als Konflikt.
    /// </summary>
    public static WeekPlanDropCheck Validate(
        WeekPlanSlot candidate,
        IReadOnlyList<WeekPlanSlot> existing,
        IReadOnlyList<WeekPlanAbsence> absences,
        bool isQualified,
        string? qualificationMessage,
        bool shiftAllowed,
        string workstationName,
        string shiftName,
        double restHours = IndustryRules.MinimumRestHours,
        bool checkRest = true)
    {
        var hard = new List<string>();
        var warnings = new List<string>();
        var (start, end) = Interval(candidate.Date, candidate.StartTime, candidate.EndTime);

        if (!shiftAllowed)
            hard.Add($"{workstationName} / {shiftName} ist am {candidate.Date:dd.MM.} nicht freigegeben.");

        var absence = absences.FirstOrDefault(x => x.EmployeeId == candidate.EmployeeId
            && x.StartDate.Date <= end.Date && x.EndDate.Date >= start.Date);
        if (absence is not null)
            hard.Add($"Abwesend ({absence.Type}) – Einsatz kann hier nicht liegen.");

        var others = existing
            .Where(x => x.EmployeeId == candidate.EmployeeId && x.AssignmentId != candidate.AssignmentId)
            .ToList();
        if (others.Any(x => x.Date.Date == candidate.Date.Date
                            && x.WorkstationId == candidate.WorkstationId
                            && x.ShiftId == candidate.ShiftId))
            hard.Add("Bereits genau hier eingeplant.");
        else if (others.Any(x => Overlaps(candidate, x)))
            hard.Add("Doppelbelegung: In dieser Zeit ist bereits ein anderer Einsatz geplant.");

        if (!isQualified)
            hard.Add("Pflichtqualifikation fehlt." +
                     (string.IsNullOrWhiteSpace(qualificationMessage) ? "" : " " + qualificationMessage));

        if (checkRest && restHours > 0)
        {
            foreach (var other in others)
            {
                var (oStart, oEnd) = Interval(other.Date, other.StartTime, other.EndTime);
                double? rest = null;
                if (oEnd <= start) rest = (start - oEnd).TotalHours;
                else if (end <= oStart) rest = (oStart - end).TotalHours;
                if (rest is { } hours && hours < restHours)
                {
                    warnings.Add($"Ruhezeit nur {hours:0.#} h (Vorgabe {restHours:0.#} h).");
                    break;
                }
            }
        }

        if (IndustryRules.IsOnCallShift(candidate.ShiftName ?? shiftName))
            warnings.Add("Pikett-Dienst – Ruhezeit danach beachten.");

        return new WeekPlanDropCheck(hard, warnings);
    }

    /// <summary>Montag der Woche, in der <paramref name="date"/> liegt.</summary>
    public static DateTime MondayOf(DateTime date)
    {
        var offset = (7 + ((int)date.DayOfWeek - (int)DayOfWeek.Monday)) % 7;
        return date.Date.AddDays(-offset);
    }

    /// <summary>Die sieben Tage Mo–So ab <paramref name="weekStart"/>.</summary>
    public static IReadOnlyList<DateTime> WeekDays(DateTime weekStart) =>
        Enumerable.Range(0, 7).Select(i => MondayOf(weekStart).AddDays(i)).ToList();

    /// <summary>Besetzungs-Ampel eines Tages: Rot unter Min, Gelb unter Optimal, sonst Grün.</summary>
    public static string DayStatus(int planned, int minimum, int optimal) =>
        planned < minimum ? "Rot" : planned < optimal ? "Gelb" : "Grün";
}
