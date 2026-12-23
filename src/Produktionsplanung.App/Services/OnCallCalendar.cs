namespace Produktionsplanung.App.Services;

/// <summary>Ein Pikett-/Bereitschaftseinsatz (reine Daten, testbar).</summary>
public sealed record OnCallEntry(
    int AssignmentId, int EmployeeId, string EmployeeName, DateTime Date,
    string ShiftName, TimeSpan StartTime, TimeSpan EndTime, string WorkstationName)
{
    public string DisplayText => $"{EmployeeName} · {ShiftName}";
    public string TimeText => $"{StartTime:hh\\:mm}–{EndTime:hh\\:mm}";
}

/// <summary>Früh/Spät/Nacht-Besetzung eines Tages (ohne Pikett).</summary>
public sealed record DayShiftCoverage(int Early, int Late, int Night)
{
    public string SummaryText => $"Früh {Early} · Spät {Late} · Nacht {Night}";
}

/// <summary>Eine Zelle des Pikett-Monatskalenders.</summary>
public sealed record OnCallDay(
    DateTime Date, bool IsInMonth, bool IsToday, IReadOnlyList<OnCallEntry> Entries,
    DayShiftCoverage Coverage)
{
    /// <summary>Lücke: Tag im Monat ohne Pikett.</summary>
    public bool HasGap => IsInMonth && Entries.Count == 0;
    public bool IsWeekend => Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    public string DayNumberText => Date.Day.ToString();
    public string EntriesText => Entries.Count == 0
        ? (IsInMonth ? "⚠ Kein Pikett" : string.Empty)
        : string.Join("\n", Entries.Select(x => x.DisplayText));
}

/// <summary>Pikett-Einsätze pro Person im Monat (Fairness-Übersicht).</summary>
public sealed record OnCallCount(int EmployeeId, string EmployeeName, int Count)
{
    public string DisplayText => $"{EmployeeName}: {Count}× Pikett";
}

/// <summary>
/// Pikett-Kalender (V9, Spital): reine Logik für Monatsaufbau (Montag-Start,
/// 6 Wochen), Lücken, Fairness-Zählung, Früh/Spät/Nacht-Einordnung und
/// Ruhezeit-Warnungen nach Pikett. Keine Datenbank, keine UI.
/// </summary>
public static class OnCallCalendar
{
    /// <summary>Erster Tag des 6-Wochen-Rasters (Montag der Woche mit dem Monatsersten).</summary>
    public static DateTime GridStart(int year, int month)
    {
        var first = new DateTime(year, month, 1);
        var offset = ((int)first.DayOfWeek + 6) % 7; // Montag = 0
        return first.AddDays(-offset);
    }

    public static List<OnCallDay> BuildMonth(
        int year, int month, DateTime today,
        IReadOnlyList<OnCallEntry> entries,
        IReadOnlyDictionary<DateTime, DayShiftCoverage>? coverage = null)
    {
        var start = GridStart(year, month);
        var byDate = entries.GroupBy(x => x.Date.Date)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<OnCallEntry>)x
                .OrderBy(e => e.StartTime).ThenBy(e => e.EmployeeName).ToList());
        var days = new List<OnCallDay>(42);
        for (var i = 0; i < 42; i++)
        {
            var date = start.AddDays(i);
            days.Add(new OnCallDay(
                date,
                date.Month == month && date.Year == year,
                date.Date == today.Date,
                byDate.TryGetValue(date.Date, out var dayEntries)
                    ? dayEntries : Array.Empty<OnCallEntry>(),
                coverage is not null && coverage.TryGetValue(date.Date, out var cov)
                    ? cov : new DayShiftCoverage(0, 0, 0)));
        }
        return days;
    }

    /// <summary>Tage im Monat ohne Pikett (Lücken), aufsteigend.</summary>
    public static List<DateTime> GapDates(IReadOnlyList<OnCallDay> days) =>
        days.Where(x => x.HasGap).Select(x => x.Date).ToList();

    /// <summary>Zählung pro Person im Monat; alle übergebenen Personen erscheinen (auch 0×).</summary>
    public static List<OnCallCount> CountPerPerson(
        IReadOnlyList<OnCallEntry> entries, int year, int month,
        IReadOnlyList<(int EmployeeId, string EmployeeName)> people)
    {
        var counts = entries
            .Where(x => x.Date.Year == year && x.Date.Month == month)
            .GroupBy(x => x.EmployeeId)
            .ToDictionary(x => x.Key, x => x.Count());
        return people
            .Select(p => new OnCallCount(p.EmployeeId, p.EmployeeName,
                counts.TryGetValue(p.EmployeeId, out var c) ? c : 0))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.EmployeeName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Ordnet eine Schicht als Früh/Spät/Nacht ein (Pikett zählt separat).</summary>
    public static string ClassifyShift(string? shiftName, TimeSpan startTime)
    {
        if (IndustryRules.IsOnCallShift(shiftName)) return "Pikett";
        var name = shiftName ?? string.Empty;
        if (name.Contains("Früh", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Frueh", StringComparison.OrdinalIgnoreCase)) return "Früh";
        if (name.Contains("Spät", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Spaet", StringComparison.OrdinalIgnoreCase)) return "Spät";
        if (name.Contains("Nacht", StringComparison.OrdinalIgnoreCase)) return "Nacht";
        if (startTime < TimeSpan.FromHours(10)) return "Früh";
        if (startTime < TimeSpan.FromHours(18)) return "Spät";
        return "Nacht";
    }

    /// <summary>Früh/Spät/Nacht-Zählung je Tag aus allen Einsätzen (ohne Pikett).</summary>
    public static Dictionary<DateTime, DayShiftCoverage> CoverageByDate(
        IEnumerable<IndustryRuleAssignment> assignments)
    {
        var result = new Dictionary<DateTime, (int Early, int Late, int Night)>();
        foreach (var a in assignments)
        {
            var kind = ClassifyShift(a.ShiftName, a.StartTime);
            if (kind == "Pikett") continue;
            var key = a.Date.Date;
            result.TryGetValue(key, out var c);
            result[key] = kind switch
            {
                "Früh" => (c.Early + 1, c.Late, c.Night),
                "Spät" => (c.Early, c.Late + 1, c.Night),
                _ => (c.Early, c.Late, c.Night + 1)
            };
        }
        return result.ToDictionary(x => x.Key,
            x => new DayShiftCoverage(x.Value.Early, x.Value.Late, x.Value.Night));
    }

    /// <summary>
    /// Ruhezeit-Warnungen: nächster Einsatz derselben Person beginnt weniger
    /// als <see cref="IndustryRules.MinimumRestHours"/> Stunden nach Pikett-Ende.
    /// </summary>
    public static List<string> RestWarningsAfterOnCall(
        IReadOnlyList<OnCallEntry> onCallEntries,
        IReadOnlyList<IndustryRuleAssignment> allAssignments)
    {
        var warnings = new List<string>();
        foreach (var entry in onCallEntries.OrderBy(x => x.Date))
        {
            var end = entry.Date.Date + entry.EndTime +
                      (entry.EndTime <= entry.StartTime ? TimeSpan.FromDays(1) : TimeSpan.Zero);
            var next = allAssignments
                .Where(x => x.EmployeeId == entry.EmployeeId &&
                            !IndustryRules.IsOnCallShift(x.ShiftName))
                .Select(x => x.Date.Date + x.StartTime)
                .Where(start => start >= end)
                .OrderBy(start => start)
                .FirstOrDefault();
            if (next == default) continue;
            var rest = next - end;
            if (rest.TotalHours < IndustryRules.MinimumRestHours)
                warnings.Add(
                    $"Ruhezeit zu kurz · {entry.EmployeeName}: Pikett bis {end:dd.MM. HH:mm}, " +
                    $"nächster Einsatz {next:dd.MM. HH:mm} (nur {rest.TotalHours:0.#} h, " +
                    $"Minimum {IndustryRules.MinimumRestHours:0} h).");
        }
        return warnings;
    }
}
