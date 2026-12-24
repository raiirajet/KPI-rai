namespace Produktionsplanung.App.Services;

/// <summary>
/// V13 Anpassungen: reine, testbare Logik für Feiertage, Zuschläge,
/// Arbeitsgrenzen, Pikett-Rotation, Auto-Besetzen und Soll/Ist.
/// Alle Vorgaben sind einstellbar; die Defaults entsprechen dem
/// bisherigen Verhalten (keine Zuschläge erzwungen, Warnungen statt Blockaden).
/// </summary>

public sealed record HolidayInfo(DateTime Date, string Name, bool IsCustom = false);

/// <summary>Feiertage CH (Kantone), DE und AT (Basis) plus eigene Feiertage.</summary>
public static class HolidayCalendar
{
    public sealed record Region(string Id, string DisplayName);

    public static IReadOnlyList<Region> Regions { get; } = new[]
    {
        new Region("CH", "Schweiz (Bund)"),
        new Region("CH-ZH", "Schweiz · Zürich"), new Region("CH-BE", "Schweiz · Bern"),
        new Region("CH-LU", "Schweiz · Luzern"), new Region("CH-UR", "Schweiz · Uri"),
        new Region("CH-SZ", "Schweiz · Schwyz"), new Region("CH-OW", "Schweiz · Obwalden"),
        new Region("CH-NW", "Schweiz · Nidwalden"), new Region("CH-GL", "Schweiz · Glarus"),
        new Region("CH-ZG", "Schweiz · Zug"), new Region("CH-FR", "Schweiz · Freiburg"),
        new Region("CH-SO", "Schweiz · Solothurn"), new Region("CH-BS", "Schweiz · Basel-Stadt"),
        new Region("CH-BL", "Schweiz · Basel-Landschaft"), new Region("CH-SH", "Schweiz · Schaffhausen"),
        new Region("CH-AR", "Schweiz · Appenzell Ausserrhoden"), new Region("CH-AI", "Schweiz · Appenzell Innerrhoden"),
        new Region("CH-SG", "Schweiz · St. Gallen"), new Region("CH-GR", "Schweiz · Graubünden"),
        new Region("CH-AG", "Schweiz · Aargau"), new Region("CH-TG", "Schweiz · Thurgau"),
        new Region("CH-TI", "Schweiz · Tessin"), new Region("CH-VD", "Schweiz · Waadt"),
        new Region("CH-VS", "Schweiz · Wallis"), new Region("CH-NE", "Schweiz · Neuenburg"),
        new Region("CH-GE", "Schweiz · Genf"), new Region("CH-JU", "Schweiz · Jura"),
        new Region("DE", "Deutschland (Basis)"),
        new Region("AT", "Österreich (Basis)"),
        new Region("NONE", "Keine gesetzlichen Feiertage"),
    };

    public static Region Resolve(string? id) =>
        Regions.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? Regions[0];

    /// <summary>Ostersonntag (Computus, gregorianisch).</summary>
    public static DateTime EasterSunday(int year)
    {
        var a = year % 19; var b = year / 100; var c = year % 100;
        var d = b / 4; var e = b % 4; var f = (b + 8) / 25; var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4; var k = c % 4;
        var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var month = (h + l - 7 * m + 114) / 31;
        var day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateTime(year, month, day);
    }

    private static bool In(string region, params string[] cantons) =>
        cantons.Contains(region, StringComparer.OrdinalIgnoreCase);

    /// <summary>Gesetzliche Feiertage eines Jahres für die Region (ohne eigene).</summary>
    public static List<HolidayInfo> ForYear(string? regionId, int year)
    {
        var region = Resolve(regionId).Id;
        var list = new List<HolidayInfo>();
        if (region == "NONE") return list;
        void Add(int month, int day, string name) => list.Add(new HolidayInfo(new DateTime(year, month, day), name));
        void AddDate(DateTime date, string name) => list.Add(new HolidayInfo(date.Date, name));
        var easter = EasterSunday(year);

        if (region.StartsWith("CH", StringComparison.Ordinal))
        {
            // Bundesweit / in praktisch allen Kantonen anerkannt.
            Add(1, 1, "Neujahr"); Add(1, 2, "Berchtoldstag");
            AddDate(easter.AddDays(-2), "Karfreitag");
            AddDate(easter.AddDays(1), "Ostermontag");
            AddDate(easter.AddDays(39), "Auffahrt");
            AddDate(easter.AddDays(50), "Pfingstmontag");
            Add(8, 1, "Bundesfeier");
            Add(12, 25, "Weihnachten"); Add(12, 26, "Stephanstag");
            if (region == "CH") return Sorted(list);
            // Kantonale Ergänzungen (Basis, eigene Feiertage jederzeit möglich).
            if (In(region, "CH-ZH", "CH-BL", "CH-SH", "CH-TG", "CH-NE", "CH-JU")) Add(5, 1, "Tag der Arbeit");
            if (In(region, "CH-LU", "CH-UR", "CH-SZ", "CH-OW", "CH-NW", "CH-ZG", "CH-FR", "CH-SO",
                    "CH-AI", "CH-TI", "CH-VS", "CH-JU", "CH-AG"))
                AddDate(easter.AddDays(60), "Fronleichnam");
            if (In(region, "CH-LU", "CH-UR", "CH-SZ", "CH-OW", "CH-NW", "CH-ZG", "CH-FR", "CH-SO",
                    "CH-AI", "CH-TI", "CH-VS", "CH-JU"))
                Add(8, 15, "Mariä Himmelfahrt");
            if (In(region, "CH-LU", "CH-UR", "CH-SZ", "CH-OW", "CH-NW", "CH-ZG", "CH-FR", "CH-SO",
                    "CH-AI", "CH-SG", "CH-TI", "CH-VS", "CH-JU", "CH-AG", "CH-GL"))
                Add(11, 1, "Allerheiligen");
            if (In(region, "CH-LU", "CH-UR", "CH-SZ", "CH-OW", "CH-NW", "CH-ZG", "CH-FR", "CH-SO",
                    "CH-AI", "CH-TI", "CH-VS", "CH-AG"))
                Add(12, 8, "Mariä Empfängnis");
            if (In(region, "CH-ZH", "CH-GL", "CH-SH", "CH-AR", "CH-AI", "CH-SG", "CH-AG", "CH-TG"))
                Add(12, 31, "Silvester");
            if (region == "CH-GE") AddDate(FirstWeekdayAfter(year, 9, DayOfWeek.Thursday, 1), "Jeûne genevois");
            if (region == "CH-VD") AddDate(easter.AddDays(51), "Lundi du Jeûne");
            if (region == "CH-NE") Add(3, 1, "Fête de la République");
            if (region == "CH-JU") Add(6, 23, "Fête de l'Indépendance");
            if (region == "CH-TI") Add(6, 29, "Peter und Paul");
            if (region == "CH-VS") Add(3, 19, "Josefstag");
            return Sorted(list);
        }

        if (region == "DE")
        {
            Add(1, 1, "Neujahr"); AddDate(easter.AddDays(-2), "Karfreitag");
            AddDate(easter.AddDays(1), "Ostermontag"); Add(5, 1, "Tag der Arbeit");
            AddDate(easter.AddDays(39), "Christi Himmelfahrt");
            AddDate(easter.AddDays(50), "Pfingstmontag");
            Add(10, 3, "Tag der Deutschen Einheit");
            Add(12, 25, "1. Weihnachtstag"); Add(12, 26, "2. Weihnachtstag");
            return Sorted(list);
        }

        // AT Basis
        Add(1, 1, "Neujahr"); Add(1, 6, "Heilige Drei Könige");
        AddDate(easter.AddDays(1), "Ostermontag"); Add(5, 1, "Staatsfeiertag");
        AddDate(easter.AddDays(39), "Christi Himmelfahrt");
        AddDate(easter.AddDays(50), "Pfingstmontag");
        AddDate(easter.AddDays(60), "Fronleichnam");
        Add(8, 15, "Mariä Himmelfahrt"); Add(10, 26, "Nationalfeiertag");
        Add(11, 1, "Allerheiligen"); Add(12, 8, "Mariä Empfängnis");
        Add(12, 25, "Christtag"); Add(12, 26, "Stefanitag");
        return Sorted(list);
    }

    private static DateTime FirstWeekdayAfter(int year, int month, DayOfWeek day, int skipWeeks)
    {
        var date = new DateTime(year, month, 1);
        while (date.DayOfWeek != day) date = date.AddDays(1);
        return date.AddDays(7 * skipWeeks);
    }

    private static List<HolidayInfo> Sorted(List<HolidayInfo> list) =>
        list.GroupBy(x => x.Date).Select(g => g.First()).OrderBy(x => x.Date).ToList();

    /// <summary>Eigene Feiertage als "yyyy-MM-dd|Name" je Eintrag (einstellbar).</summary>
    public static List<HolidayInfo> ParseCustom(IEnumerable<string>? entries)
    {
        var list = new List<HolidayInfo>();
        foreach (var entry in entries ?? Enumerable.Empty<string>())
        {
            var parts = (entry ?? string.Empty).Split('|', 2);
            if (parts.Length == 2 && DateTime.TryParse(parts[0].Trim(), out var date)
                && !string.IsNullOrWhiteSpace(parts[1]))
                list.Add(new HolidayInfo(date.Date, parts[1].Trim(), IsCustom: true));
        }
        return list;
    }

    public static string FormatCustom(DateTime date, string name) => $"{date:yyyy-MM-dd}|{name.Trim()}";

    /// <summary>Feiertag an einem Tag (gesetzlich oder eigen), sonst null.</summary>
    public static HolidayInfo? On(string? regionId, IEnumerable<string>? custom, DateTime date)
    {
        var day = date.Date;
        return ParseCustom(custom).FirstOrDefault(x => x.Date == day)
               ?? ForYear(regionId, day.Year).FirstOrDefault(x => x.Date == day);
    }

    public static bool IsHoliday(string? regionId, IEnumerable<string>? custom, DateTime date) =>
        On(regionId, custom, date) is not null;
}

/// <summary>Einstellbare Zuschläge in Prozent (Default: Nacht 25, WE 50, Feiertag 100).</summary>
public sealed record SurchargeSettings(double NightPercent = 25, double WeekendPercent = 50, double HolidayPercent = 100)
{
    public static SurchargeSettings Default => new();
    public SurchargeSettings Normalized() => new(
        Math.Clamp(NightPercent, 0, 300), Math.Clamp(WeekendPercent, 0, 300), Math.Clamp(HolidayPercent, 0, 300));
}

public sealed record SurchargeResult(
    double TotalHours, double NightHours, double WeekendHours, double HolidayHours,
    double SurchargeHours, double? SurchargeAmount)
{
    public string SummaryText =>
        $"Zuschlag {SurchargeHours:0.#} h" +
        (SurchargeAmount.HasValue ? $" · {SurchargeAmount.Value:0.00}" : "") +
        $" (Nacht {NightHours:0.#} h · WE {WeekendHours:0.#} h · Feiertag {HolidayHours:0.#} h)";
}

/// <summary>
/// Zuschlagsberechnung je Einsatz. Nacht = 23:00–06:00. Es gilt der
/// höchste zutreffende Satz je Stunde (keine Doppelzählung); die
/// Stundenanteile Nacht/WE/Feiertag werden getrennt ausgewiesen.
/// </summary>
public static class SurchargeCalculator
{
    public static bool IsNightHour(DateTime moment) => moment.Hour >= 23 || moment.Hour < 6;

    public static SurchargeResult Calculate(
        IEnumerable<(DateTime Date, TimeSpan Start, TimeSpan End, int BreakMinutes)> assignments,
        SurchargeSettings settings,
        Func<DateTime, bool> isHoliday,
        double? hourlyRate = null)
    {
        settings = settings.Normalized();
        double total = 0, night = 0, weekend = 0, holiday = 0, surcharge = 0;
        foreach (var (date, start, end, breakMinutes) in assignments)
        {
            var from = date.Date + start;
            var to = date.Date + end;
            if (to <= from) to = to.AddDays(1);
            var minutes = (to - from).TotalMinutes;
            if (minutes <= 0) continue;
            var breakFactor = Math.Max(0, minutes - Math.Max(0, breakMinutes)) / minutes;
            // In 15-Minuten-Schritten bewerten (genau genug, schnell).
            for (var t = from; t < to; t = t.AddMinutes(15))
            {
                var slice = Math.Min(15, (to - t).TotalMinutes) / 60d * breakFactor;
                total += slice;
                var isNight = IsNightHour(t);
                var isWeekend = t.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
                var isHol = isHoliday(t.Date);
                if (isNight) night += slice;
                if (isWeekend) weekend += slice;
                if (isHol) holiday += slice;
                var percent = Math.Max(isNight ? settings.NightPercent : 0,
                    Math.Max(isWeekend ? settings.WeekendPercent : 0,
                             isHol ? settings.HolidayPercent : 0));
                surcharge += slice * percent / 100d;
            }
        }
        return new SurchargeResult(total, night, weekend, holiday, surcharge,
            hourlyRate is > 0 ? surcharge * hourlyRate.Value : null);
    }
}

/// <summary>Einstellbare Arbeitsgrenzen (0 = keine Grenze, Default bisheriges Verhalten).</summary>
public sealed record WorkLimitSettings(int MaxConsecutiveDays = 0, double MaxWeeklyHours = 0);

public static class WorkLimits
{
    /// <summary>Warnungen für eine Person: zu viele Tage am Stück / Wochenstunden.</summary>
    public static List<string> Check(
        string employeeName,
        IEnumerable<(DateTime Date, double Hours)> days,
        WorkLimitSettings settings)
    {
        var warnings = new List<string>();
        var byDay = days.GroupBy(x => x.Date.Date)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Hours));
        if (settings.MaxConsecutiveDays > 0 && byDay.Count > 0)
        {
            var ordered = byDay.Keys.OrderBy(x => x).ToList();
            var run = 1; var longest = 1; var runEnd = ordered[0];
            for (var i = 1; i < ordered.Count; i++)
            {
                run = ordered[i] == ordered[i - 1].AddDays(1) ? run + 1 : 1;
                if (run > longest) { longest = run; runEnd = ordered[i]; }
            }
            if (longest > settings.MaxConsecutiveDays)
                warnings.Add($"{employeeName}: {longest} Tage am Stück bis {runEnd:dd.MM.} " +
                             $"(Maximum {settings.MaxConsecutiveDays}).");
        }
        if (settings.MaxWeeklyHours > 0)
        {
            foreach (var week in byDay.GroupBy(x => WeekStart(x.Key)))
            {
                var hours = week.Sum(x => x.Value);
                if (hours > settings.MaxWeeklyHours)
                    warnings.Add($"{employeeName}: {hours:0.#} h in der Woche ab {week.Key:dd.MM.} " +
                                 $"(Maximum {settings.MaxWeeklyHours:0.#} h).");
            }
        }
        return warnings;
    }

    public static DateTime WeekStart(DateTime date)
    {
        var day = date.Date;
        var offset = ((int)day.DayOfWeek + 6) % 7;
        return day.AddDays(-offset);
    }
}

/// <summary>Fairer Pikett-Vorschlag: wenigste Einsätze, dann längster Abstand.</summary>
public static class OnCallRotation
{
    public sealed record Candidate(int EmployeeId, string Name, int OnCallCount, DateTime? LastOnCall, bool Absent);

    public static Candidate? Suggest(IEnumerable<Candidate> candidates, DateTime forDate)
    {
        return candidates
            .Where(x => !x.Absent)
            .OrderBy(x => x.OnCallCount)
            .ThenBy(x => x.LastOnCall ?? DateTime.MinValue)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public static string ReasonText(Candidate candidate, DateTime forDate) =>
        $"{candidate.Name}: {candidate.OnCallCount}× Pikett bisher" +
        (candidate.LastOnCall.HasValue
            ? $", zuletzt {candidate.LastOnCall.Value:dd.MM.yyyy} ({(forDate.Date - candidate.LastOnCall.Value.Date).Days} Tage Abstand)"
            : ", noch nie Pikett") + ".";
}

/// <summary>Soll/Ist je Person und Woche (Pensum/Sollstunden einstellbar).</summary>
public static class TargetHours
{
    public sealed record Result(double Planned, double Target, double Difference, string Status)
    {
        public string Text => $"{Planned:0.#} / {Target:0.#} h ({Difference:+0.#;-0.#;0} h)";
    }

    public static Result Evaluate(double plannedHours, double weeklyTargetHours, double toleranceHours = 2)
    {
        var diff = plannedHours - weeklyTargetHours;
        var status = weeklyTargetHours <= 0 ? "Kein Soll"
            : diff > toleranceHours ? "Überstunden"
            : diff < -toleranceHours ? "Unterstunden"
            : "Im Soll";
        return new Result(plannedHours, weeklyTargetHours, diff, status);
    }
}

/// <summary>Prioritäten fürs Auto-Besetzen (Gewichte einstellbar, 0 = egal).</summary>
public sealed record AutoStaffPriorities(
    double FairnessWeight = 3, double TargetHoursWeight = 2, double RestWeight = 2,
    bool QualificationRequired = true)
{
    public static AutoStaffPriorities Default => new();
}

public sealed record AutoStaffSlot(
    DateTime Date, int WorkstationId, string WorkstationName,
    int? ShiftId, string ShiftName, TimeSpan Start, TimeSpan End, int BreakMinutes,
    int Missing, int? RequiredQualificationId = null, int RequiredLevel = 0);

public sealed record AutoStaffPerson(
    int EmployeeId, string Name, bool AbsentOnSlotDay,
    IReadOnlyDictionary<int, int> QualificationLevels,
    double PlannedWeekHours, double WeeklyTargetHours,
    IReadOnlyList<(DateTime Start, DateTime End)> ExistingIntervals,
    int AssignmentCount);

public sealed record AutoStaffProposal(
    AutoStaffSlot Slot, int EmployeeId, string EmployeeName, double Score, string Reason);

public sealed record AutoStaffResult(
    IReadOnlyList<AutoStaffProposal> Proposals, IReadOnlyList<string> Unfilled, IReadOnlyList<string> Warnings)
{
    public string SummaryText =>
        $"{Proposals.Count} Einsatz-Vorschläge, {Unfilled.Count} Lücken bleiben offen" +
        (Warnings.Count > 0 ? $", {Warnings.Count} Hinweise" : "") + ".";
}

/// <summary>
/// Auto-Besetzen für eine Woche: erzeugt nur einen Vorschlag (Vorschau),
/// übernommen wird erst nach Bestätigung. Harte Regeln: Abwesenheit,
/// Doppelbelegung/Überlappung, Pflichtqualifikation (wenn eingestellt).
/// Weiche Punkte fliessen als Score ein: Fairness, Sollstunden, Ruhezeit.
/// </summary>
public static class AutoStaffingPlanner
{
    public static AutoStaffResult Plan(
        IReadOnlyList<AutoStaffSlot> slots,
        Func<AutoStaffSlot, IReadOnlyList<AutoStaffPerson>> candidatesFor,
        AutoStaffPriorities priorities,
        double restHours = IndustryRules.MinimumRestHours)
    {
        var proposals = new List<AutoStaffProposal>();
        var unfilled = new List<string>();
        var warnings = new List<string>();
        // Laufende Belastung, damit die Verteilung innerhalb des Vorschlags fair bleibt.
        var addedHours = new Dictionary<int, double>();
        var addedCount = new Dictionary<int, int>();
        var addedIntervals = new Dictionary<int, List<(DateTime, DateTime)>>();

        foreach (var slot in slots.OrderBy(x => x.Date).ThenBy(x => x.Start).ThenBy(x => x.WorkstationName))
        {
            var slotStart = slot.Date.Date + slot.Start;
            var slotEnd = slot.Date.Date + slot.End;
            if (slotEnd <= slotStart) slotEnd = slotEnd.AddDays(1);
            var slotHours = Math.Max(0, (slotEnd - slotStart).TotalHours - slot.BreakMinutes / 60d);

            for (var seat = 0; seat < slot.Missing; seat++)
            {
                AutoStaffProposal? best = null;
                foreach (var person in candidatesFor(slot))
                {
                    if (person.AbsentOnSlotDay) continue;
                    if (priorities.QualificationRequired && slot.RequiredQualificationId.HasValue)
                    {
                        var level = person.QualificationLevels.TryGetValue(slot.RequiredQualificationId.Value, out var l) ? l : 0;
                        if (level < Math.Max(1, slot.RequiredLevel)) continue;
                    }
                    List<(DateTime Start, DateTime End)> intervals = person.ExistingIntervals
                        .Concat(addedIntervals.TryGetValue(person.EmployeeId, out var added)
                            ? added : Enumerable.Empty<(DateTime Start, DateTime End)>())
                        .ToList();
                    if (intervals.Any(x => slotStart < x.End && x.Start < slotEnd)) continue;

                    var planned = person.PlannedWeekHours + addedHours.GetValueOrDefault(person.EmployeeId);
                    var count = person.AssignmentCount + addedCount.GetValueOrDefault(person.EmployeeId);
                    var restPenalty = 0d;
                    foreach (var (s, e) in intervals)
                    {
                        var gap = slotStart >= e ? (slotStart - e).TotalHours
                            : s >= slotEnd ? (s - slotEnd).TotalHours : 0;
                        if (gap < restHours) restPenalty = Math.Max(restPenalty, restHours - gap);
                    }
                    var targetGap = person.WeeklyTargetHours > 0
                        ? Math.Max(0, person.WeeklyTargetHours - planned) : 0;
                    var score = priorities.FairnessWeight * -count
                                + priorities.TargetHoursWeight * Math.Min(targetGap, slotHours)
                                - priorities.RestWeight * restPenalty;
                    var reason = $"{count} Einsätze, {planned:0.#}/{person.WeeklyTargetHours:0.#} h" +
                                 (restPenalty > 0 ? $", Ruhezeit knapp (−{restPenalty:0.#} h)" : "");
                    if (best is null || score > best.Score)
                        best = new AutoStaffProposal(slot, person.EmployeeId, person.Name, score, reason);
                }

                if (best is null)
                {
                    unfilled.Add($"{slot.Date:ddd dd.MM.} · {slot.WorkstationName} · {slot.ShiftName}: " +
                                 "keine passende Person frei (Abwesenheit/Qualifikation/Überlappung).");
                    continue;
                }
                proposals.Add(best);
                addedHours[best.EmployeeId] = addedHours.GetValueOrDefault(best.EmployeeId) + slotHours;
                addedCount[best.EmployeeId] = addedCount.GetValueOrDefault(best.EmployeeId) + 1;
                if (!addedIntervals.TryGetValue(best.EmployeeId, out var list))
                    addedIntervals[best.EmployeeId] = list = new List<(DateTime, DateTime)>();
                list.Add((slotStart, slotEnd));
                if (best.Reason.Contains("Ruhezeit knapp"))
                    warnings.Add($"{best.Slot.Date:ddd dd.MM.} · {best.EmployeeName}: {best.Reason}.");
            }
        }
        return new AutoStaffResult(proposals, unfilled, warnings);
    }
}
