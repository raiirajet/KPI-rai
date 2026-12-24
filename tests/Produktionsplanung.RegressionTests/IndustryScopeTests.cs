using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

internal static partial class Program
{
    // V16: Branchen sauber trennen. Vorlagen aller drei Profile anlegen,
    // danach darf jede Branche nur ihre eigenen Datensätze (+ „alle“) sehen.
    private static void IndustryScopeSeparatesBranches()
    {
        foreach (var profile in IndustryProfiles.All)
            IndustryProfileService.ApplyTemplates(profile, includeExampleWorkstations: true);

        using (var db = new AppDbContext())
        {
            db.Qualifications.Add(new Qualification
            {
                Name = "Erste Hilfe V16",
                IndustryProfileId = IndustryScope.AllId
            });
            db.SaveChanges();
        }

        foreach (var profile in IndustryProfiles.All)
        {
            IndustryProfileService.SwitchProfile(profile);
            using var db = new AppDbContext();
            var qualifications = IndustryScope.Visible(db.Qualifications)
                .AsNoTracking().ToList();
            var shifts = IndustryScope.Visible(db.Shifts).AsNoTracking().ToList();
            var workstations = IndustryScope.Visible(db.Workstations)
                .AsNoTracking().ToList();
            Check(qualifications.All(x => x.IndustryProfileId == profile.Id ||
                                          x.IndustryProfileId == IndustryScope.AllId),
                $"Qualifications leak into {profile.Id}");
            Check(shifts.All(x => x.IndustryProfileId == profile.Id ||
                                  x.IndustryProfileId == IndustryScope.AllId),
                $"Shifts leak into {profile.Id}");
            Check(workstations.All(x => x.IndustryProfileId == profile.Id ||
                                        x.IndustryProfileId == IndustryScope.AllId),
                $"Workstations leak into {profile.Id}");
            Check(qualifications.Any(x => x.Name == "Erste Hilfe V16"),
                $"Alle-Branchen qualification must stay visible in {profile.Id}");
            foreach (var name in profile.DefaultQualifications)
                Check(qualifications.Any(x => x.Name == name),
                    $"Own template qualification {name} missing in {profile.Id}");
            foreach (var other in IndustryProfiles.All.Where(x => x.Id != profile.Id))
            foreach (var name in other.DefaultQualifications
                         .Except(profile.DefaultQualifications))
                Check(qualifications.All(x => x.Name != name),
                    $"Foreign qualification {name} visible in {profile.Id}");
        }

        // Wortlisten: keine Spital-Begriffe in Produktion/Büro-Listen.
        IndustryProfileService.SwitchProfile(
            IndustryProfiles.Resolve(IndustryProfiles.ProductionId));
        using (var db = new AppDbContext())
        {
            var names = IndustryScope.Visible(db.Workstations).AsNoTracking()
                .Select(x => x.Name).ToList();
            Check(names.All(x => !x.Contains("Zimmer") && !x.Contains("Bett") &&
                                 !x.Contains("Station")),
                "Production workstation list must not contain hospital terms");
            var shiftNames = IndustryScope.Visible(db.Shifts).AsNoTracking()
                .Select(x => x.Name).ToList();
            Check(shiftNames.All(x => !x.Contains("Pikett")),
                "Production shift list must not contain Pikett shifts");
        }

        // Routen-Guard + Pikett auch für Admin nur Spital.
        Check(!IndustryScope.IsRouteAllowed("OnCallCalendar", IndustryProfiles.ProductionId) &&
              !IndustryScope.IsRouteAllowed("OnCallCalendar", IndustryProfiles.OfficeId) &&
              IndustryScope.IsRouteAllowed("OnCallCalendar", IndustryProfiles.HospitalId),
            "On-call route must be hospital-only");
        Check(!IndustryScope.IsRouteAllowed("Batch", IndustryProfiles.HospitalId) &&
              !IndustryScope.IsRouteAllowed("Articles", IndustryProfiles.OfficeId) &&
              IndustryScope.IsRouteAllowed("Batch", IndustryProfiles.ProductionId),
            "Production routes must be production-only");
        Check(IndustryScope.IsRouteAllowed("DayPlanning", IndustryProfiles.HospitalId) &&
              IndustryScope.IsRouteAllowed("WeekPlanning", IndustryProfiles.OfficeId),
            "Day/week planning must be available in every branch");
        Check(!NavigationStructure.IsButtonVisible("OnCallCalendarButton",
                  IndustryProfiles.Resolve(IndustryProfiles.ProductionId), true),
            "Admin must not see Pikett outside Spital (V16)");
        Check(NavigationStructure.Groups
                  .Single(x => x.Id == NavigationStructure.PlanningId).ButtonNames
                  .Contains("DayPlanningButton") &&
              NavigationStructure.Groups
                  .Single(x => x.Id == NavigationStructure.PlanningId).ButtonNames
                  .Contains("WeekPlanningButton"),
            "Day/week planning must be in the Planung navigation group");

        // Demo-Seed-Guard: frische Installation / Spital / Büro kein Seed.
        Check(!IndustryProfileService.ShouldSeedProductionDemo(new AppSettings
            {
                IndustryProfile = IndustryProfiles.ProductionId,
                IndustrySetupCompleted = false
            }),
            "No production demo before branch selection");
        Check(!IndustryProfileService.ShouldSeedProductionDemo(new AppSettings
            {
                IndustryProfile = IndustryProfiles.HospitalId,
                IndustrySetupCompleted = true
            }),
            "No production demo in hospital profile");
        Check(IndustryProfileService.ShouldSeedProductionDemo(new AppSettings
            {
                IndustryProfile = IndustryProfiles.ProductionId,
                IndustrySetupCompleted = null
            }),
            "Existing production installs keep demo seeding behaviour");
    }

    // V16: Migration ordnet Altbestand zu, ist idempotent, löscht nichts.
    private static void IndustryScopeMigrationIsIdempotent()
    {
        int before;
        using (var db = new AppDbContext())
        {
            db.Qualifications.AddRange(
                new Qualification { Name = "Pflegefachperson" },
                new Qualification { Name = "Anlagenführer" },
                new Qualification { Name = "Buchhaltung" },
                new Qualification { Name = "Eigene Spezialquali V16" });
            // Demo-Qualifikation wie Altbestand behandeln (ohne Zuordnung).
            foreach (var demo in db.Qualifications.Where(x => x.Name == "Linie 1"))
                demo.IndustryProfileId = null;
            db.Shifts.AddRange(
                new Shift { Name = "Pikett Nacht" },
                new Shift { Name = "Bürozeit" },
                new Shift { Name = "Eigene Schicht V16" });
            db.Workstations.AddRange(
                new Workstation { Name = "WS Maschine V16", Type = "Maschine" },
                new Workstation { Name = "WS Zimmer V16", Type = "Zimmer" },
                new Workstation { Name = "WS Team V16", Type = "Team" },
                new Workstation { Name = "WS Unbekannt V16", Type = "Arbeitsplatz" });
            db.SaveChanges();
            before = db.Qualifications.Count() + db.Shifts.Count() +
                     db.Workstations.Count();
        }

        using (var db = new AppDbContext())
        {
            var changed = IndustryScope.MigrateUnassigned(
                db, IndustryProfiles.OfficeId);
            Check(changed >= 12, "Migration must assign legacy rows");
            Check(db.Qualifications.Single(x => x.Name == "Pflegefachperson")
                      .IndustryProfileId == IndustryProfiles.HospitalId,
                "Hospital template qualification must migrate to spital");
            Check(db.Qualifications.Single(x => x.Name == "Anlagenführer")
                      .IndustryProfileId == IndustryProfiles.ProductionId,
                "Production template qualification must migrate to produktion");
            Check(db.Qualifications.Single(x => x.Name == "Buchhaltung")
                      .IndustryProfileId == IndustryProfiles.OfficeId,
                "Office template qualification must migrate to buero");
            Check(db.Qualifications.Single(x => x.Name == "Linie 1")
                      .IndustryProfileId == IndustryProfiles.ProductionId,
                "Demo qualification must migrate to produktion");
            Check(db.Qualifications.Single(x => x.Name == "Eigene Spezialquali V16")
                      .IndustryProfileId == IndustryProfiles.OfficeId,
                "Unknown qualification must migrate to the active branch");
            Check(db.Shifts.Single(x => x.Name == "Pikett Nacht")
                      .IndustryProfileId == IndustryProfiles.HospitalId,
                "Pikett shift must migrate to spital");
            Check(db.Workstations.Single(x => x.Name == "WS Maschine V16")
                      .IndustryProfileId == IndustryProfiles.ProductionId &&
                  db.Workstations.Single(x => x.Name == "WS Zimmer V16")
                      .IndustryProfileId == IndustryProfiles.HospitalId &&
                  db.Workstations.Single(x => x.Name == "WS Team V16")
                      .IndustryProfileId == IndustryProfiles.OfficeId &&
                  db.Workstations.Single(x => x.Name == "WS Unbekannt V16")
                      .IndustryProfileId == IndustryProfiles.OfficeId,
                "Workstation types must migrate to their branch");
            var after = db.Qualifications.Count() + db.Shifts.Count() +
                        db.Workstations.Count();
            Check(after == before, "Migration must not delete rows");
            Check(IndustryScope.MigrateUnassigned(db, IndustryProfiles.OfficeId) == 0,
                "Migration must be idempotent");
        }
    }

    // V16: Presets/CreateStation ohne Pikett, Vorgaben-Roundtrip,
    // Qualifikations-Mindestanzahl, NaN/Datum, Assistent-Zeitvalidierung.
    private static void IndustryScopeLogicAndStability()
    {
        var hospitalShifts = new[]
        {
            "Pikett Nacht", "Nachtdienst", "Frühdienst", "Spätdienst", "Tagdienst"
        };
        var preset = StationSetup.SelectPresetShiftNames(
            IndustryProfiles.HospitalId, 2, hospitalShifts);
        Check(preset.Count == 2 && preset.All(x => !x.Contains("Pikett")),
            "Preset must never pick the Pikett shift as normal staffing");
        Check(StationSetup.DefaultStationShiftNames(
                  IndustryProfiles.HospitalId, hospitalShifts)
                  .All(x => !x.Contains("Pikett")),
            "New station must not enable Pikett as normal shift");

        // Pro-Schicht-Vorgaben Roundtrip über JSON.
        var requirements = new StationRequirements(
            new[] { new StationShiftRequirement(7, "Frühdienst", 2, 3, 4) },
            new[] { new StationQualificationRequirement(9, "Pflegefachperson", 2) });
        var json = StationSetup.SerializeRequirements(requirements);
        var parsed = StationSetup.ParseRequirements(json);
        Check(parsed.Shifts.Single().MinimumStaff == 2 &&
              parsed.Shifts.Single().OptimalStaff == 3 &&
              parsed.Shifts.Single().MaximumStaff == 4,
            "Per-shift requirements must survive the roundtrip");
        Check(parsed.Qualifications.Single().MinimumCount == 2,
            "Qualification minimum must survive the roundtrip");

        // Qualifikations-Mindestanzahl + Mindestbesetzung Produktion,
        // Produktion ohne Pikett-Regel, Übergabe fehlt.
        var today = new DateTime(2026, 12, 23);
        var root = new IndustryRuleRoot(5, "Linie V16", 1, 3,
            QualificationRequirements: new[]
            {
                new StationQualificationRequirement(9, "Anlagenführer", 2)
            },
            RequiresHandover: true, HasHandoverToday: false);
        var issues = IndustryRules.Evaluate(
            IndustryProfiles.ProductionId, today, new[] { root }, new[]
            {
                new IndustryRuleAssignment(1, "Anna A", today,
                    new TimeSpan(6, 0, 0), new TimeSpan(14, 0, 0),
                    "Frühschicht", 5, "Linie", 5, new[] { 9 })
            });
        Check(issues.Any(x => x.Title.Contains("Mindestbesetzung")),
            "Production minimum staffing must warn (V16)");
        Check(issues.Any(x => x.Title.Contains("Qualifikation unter Mindestanzahl")),
            "Qualification minimum count must be evaluated (V16)");
        Check(issues.Any(x => x.Title.Contains("Schichtübergabe fehlt")),
            "Missing required handover must warn (V16)");
        Check(issues.All(x => !x.Title.Contains("Pikett")),
            "Production must not get Pikett warnings");

        // NaN/Infinity + Datum-Klemmung.
        Check(!IndustryScope.TryParseFinite("NaN", out _) &&
              !IndustryScope.TryParseFinite("Infinity", out _) &&
              IndustryScope.TryParseFinite("1,5", out var parsedNumber) &&
              Math.Abs(parsedNumber - 1.5) < 0.0001,
            "Finite parsing must reject NaN/Infinity and accept comma decimals");
        Check(IndustryScope.FiniteOr(double.NaN, 11) == 11,
            "FiniteOr must replace NaN with the fallback");
        Check(IndustryScope.AddMonthsSafe(new DateTime(2100, 12, 1), 5).Year == 2100 &&
              IndustryScope.AddDaysSafe(new DateTime(2000, 1, 1), -30).Year == 2000,
            "Date navigation must clamp instead of overflowing");

        // Assistent: strikte hh:mm-Validierung + Skip in der Zusammenfassung.
        Check(new SetupShiftDraft { StartText = "06:00", EndText = "14:00" }
                  .TryParseTimes(out _, out _) &&
              !new SetupShiftDraft { StartText = "25:00", EndText = "14:00" }
                  .TryParseTimes(out _, out _) &&
              !new SetupShiftDraft { StartText = "06:00", EndText = "06:00" }
                  .TryParseTimes(out _, out _) &&
              !new SetupShiftDraft { StartText = "6", EndText = "14" }
                  .TryParseTimes(out _, out _),
            "Wizard shift times must be strict hh:mm");
        var draft = SetupWizardDraft.CreateDefault(
            IndustryProfiles.Resolve(IndustryProfiles.OfficeId));
        draft.SkipShifts = true;
        draft.SkipStations = true;
        Check(draft.SummaryText.Contains("übersprungen") &&
              !draft.SummaryText.Contains("Pikett"),
            "Wizard summary must show skips and no Pikett outside Spital");
    }
}
