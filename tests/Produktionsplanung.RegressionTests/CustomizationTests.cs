using Produktionsplanung.App.Services;

internal static partial class Program
{
    private static void CustomizationDesignRulesAndAutoStaff()
    {
        // Feiertage: Ostern 2026 = 05.04., CH-Bund, Kanton, DE/AT, eigene.
        Check(HolidayCalendar.EasterSunday(2026) == new DateTime(2026, 4, 5),
            "Easter 2026 must be 5 April");
        Check(HolidayCalendar.IsHoliday("CH", null, new DateTime(2026, 8, 1)),
            "Swiss national day must be a holiday");
        Check(HolidayCalendar.IsHoliday("CH-ZH", null, new DateTime(2026, 5, 1)),
            "Zurich must include 1 May");
        Check(!HolidayCalendar.IsHoliday("CH-BE", null, new DateTime(2026, 5, 1)),
            "Bern must not include 1 May in the base list");
        Check(HolidayCalendar.IsHoliday("DE", null, new DateTime(2026, 10, 3)),
            "German unity day must be a holiday");
        Check(HolidayCalendar.IsHoliday("AT", null, new DateTime(2026, 10, 26)),
            "Austrian national day must be a holiday");
        Check(HolidayCalendar.On("CH", new[] { "2026-12-24|Betriebsferien" },
                new DateTime(2026, 12, 24))?.IsCustom == true,
            "Custom holiday must be found");
        Check(!HolidayCalendar.IsHoliday("NONE", null, new DateTime(2026, 1, 1)),
            "NONE region must have no statutory holidays");

        // Zuschläge: Nachtschicht Sa 22–06, höchster Satz je Stunde.
        var saturday = new DateTime(2026, 12, 26); // Samstag
        var surcharge = SurchargeCalculator.Calculate(
            new[] { (saturday, TimeSpan.FromHours(22), TimeSpan.FromHours(6), 0) },
            SurchargeSettings.Default,
            day => day == new DateTime(2026, 12, 26),
            hourlyRate: 40);
        Check(Math.Abs(surcharge.TotalHours - 8) < 0.01, "Night shift must total 8 h");
        Check(surcharge.NightHours > 6.9 && surcharge.WeekendHours > 7.9,
            "Night and weekend hours must be reported");
        Check(surcharge.SurchargeHours > 4.9 && surcharge.SurchargeAmount > 199,
            "Surcharge must use the highest rate and the hourly rate");
        var noRate = SurchargeCalculator.Calculate(
            new[] { (saturday, TimeSpan.FromHours(22), TimeSpan.FromHours(6), 0) },
            SurchargeSettings.Default, _ => false);
        Check(noRate.SurchargeAmount is null, "Without hourly rate only hours are shown");

        // Arbeitsgrenzen.
        var days = Enumerable.Range(0, 8)
            .Select(i => (new DateTime(2026, 12, 21).AddDays(i), 9d)).ToList();
        var limitWarnings = WorkLimits.Check("Muster, Max", days,
            new WorkLimitSettings(MaxConsecutiveDays: 6, MaxWeeklyHours: 50));
        Check(limitWarnings.Count >= 2, "Consecutive days and weekly hours must warn");
        Check(WorkLimits.Check("Muster, Max", days, new WorkLimitSettings()).Count == 0,
            "Zero limits must disable warnings (previous behaviour)");

        // Pikett-Rotation: wenigste Einsätze, Abwesende ausgeschlossen.
        var suggestion = OnCallRotation.Suggest(new[]
        {
            new OnCallRotation.Candidate(1, "Anna", 3, new DateTime(2026, 12, 1), false),
            new OnCallRotation.Candidate(2, "Beat", 1, new DateTime(2026, 11, 1), false),
            new OnCallRotation.Candidate(3, "Clara", 0, null, true),
        }, new DateTime(2026, 12, 24));
        Check(suggestion?.EmployeeId == 2, "Rotation must pick fewest on-call duties, not absent");

        // Soll/Ist.
        Check(TargetHours.Evaluate(42, 40).Status == "Im Soll", "42/40 h is within tolerance");
        Check(TargetHours.Evaluate(48, 40).Status == "Überstunden", "48/40 h is overtime");
        Check(TargetHours.Evaluate(30, 40).Status == "Unterstunden", "30/40 h is undertime");

        // Auto-Besetzen: Qualifikation Pflicht, Abwesende und Überlappung hart,
        // Fairness verteilt auf die Person mit weniger Einsätzen.
        var monday = new DateTime(2026, 12, 21);
        var slot = new AutoStaffSlot(monday, 10, "Station A", 3, "Früh",
            TimeSpan.FromHours(7), TimeSpan.FromHours(15), 30, 1,
            RequiredQualificationId: 5, RequiredLevel: 2);
        var people = new List<AutoStaffPerson>
        {
            new(1, "Anna", false, new Dictionary<int, int> { [5] = 3 }, 30, 40,
                Array.Empty<(DateTime, DateTime)>(), 4),
            new(2, "Beat", false, new Dictionary<int, int> { [5] = 2 }, 10, 40,
                Array.Empty<(DateTime, DateTime)>(), 1),
            new(3, "Clara", false, new Dictionary<int, int> { [5] = 1 }, 0, 40,
                Array.Empty<(DateTime, DateTime)>(), 0),
            new(4, "David", true, new Dictionary<int, int> { [5] = 3 }, 0, 40,
                Array.Empty<(DateTime, DateTime)>(), 0),
        };
        var plan = AutoStaffingPlanner.Plan(new[] { slot }, _ => people,
            AutoStaffPriorities.Default);
        Check(plan.Proposals.Count == 1 && plan.Proposals[0].EmployeeId == 2,
            "Auto-staffing must respect qualification/absence and prefer fairness");
        var unfilled = AutoStaffingPlanner.Plan(new[] { slot },
            _ => people.Where(x => x.EmployeeId is 3 or 4).ToList(),
            AutoStaffPriorities.Default);
        Check(unfilled.Proposals.Count == 0 && unfilled.Unfilled.Count == 1,
            "Auto-staffing must report unfilled gaps instead of forcing");

        // Design-Helfer.
        Check(ThemeService.NormalizeHex("0e9594") == "#0E9594", "Hex must normalize");
        Check(ThemeService.NormalizeHex("kaputt") == "#2563EB", "Invalid hex falls back");
        Check(ThemeService.NormalizeMode("Dunkel") == "Dunkel"
              && ThemeService.NormalizeMode("x") == "Hell", "Theme mode must normalize");
        Check(ThemeService.FontScaleFactor("Gross") > 1
              && ThemeService.DensityFactor("Kompakt") < 1, "Scale factors must apply");
    }
}
