using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

internal static partial class Program
{
    private static void IndustryProfileCatalogAndTemplates()
    {
        // Katalog: drei Profile, Produktion ist der rückwärtskompatible Standard.
        Check(IndustryProfiles.All.Count == 3, "Industry catalog must contain three profiles");
        Check(IndustryProfiles.Default.Id == IndustryProfiles.ProductionId,
            "Default industry profile must stay Produktion for existing installations");
        Check(new AppSettings().IndustryProfile == IndustryProfiles.ProductionId,
            "New settings must default to the Produktion profile");
        Check(IndustryProfiles.Resolve(null).Id == IndustryProfiles.ProductionId,
            "Missing profile value must fall back to Produktion");
        Check(IndustryProfiles.Resolve("unbekannt").Id == IndustryProfiles.ProductionId,
            "Unknown profile value must fall back to Produktion");
        Check(IndustryProfiles.Resolve("Spital / Gesundheit").Id == IndustryProfiles.HospitalId,
            "Profile must resolve by display name");
        Check(IndustryProfiles.Resolve("BUERO").Id == IndustryProfiles.OfficeId,
            "Profile must resolve by id case-insensitively");

        var production = IndustryProfiles.Resolve(IndustryProfiles.ProductionId);
        var hospital = IndustryProfiles.Resolve(IndustryProfiles.HospitalId);
        var office = IndustryProfiles.Resolve(IndustryProfiles.OfficeId);
        Check(production.ShowProductionModules, "Produktion must show production modules");
        Check(!hospital.ShowProductionModules && !office.ShowProductionModules,
            "Spital and Büro must hide production modules");
        Check(hospital.WorkstationTypes.Contains("Zimmer") && hospital.WorkstationTypes.Contains("Station"),
            "Hospital workstation types must include Station and Zimmer");
        Check(production.WorkstationTypes.Contains("Maschine"),
            "Production workstation types must include Maschine");
        Check(office.WorkstationTypes.Contains("Team") && office.WorkstationTypes.Contains("Homeoffice"),
            "Office workstation types must include Team and Homeoffice");

        // Vorlagen: fehlende Einträge werden angelegt, ein zweiter Lauf legt nichts mehr an.
        var first = IndustryProfileService.ApplyTemplates(hospital);
        Check(first.QualificationsCreated == hospital.DefaultQualifications.Count,
            "Hospital template qualifications must be created");
        Check(first.ShiftsCreated == hospital.DefaultShifts.Count,
            "Hospital template shifts must be created");
        Check(first.WorkstationsCreated == hospital.DefaultWorkstations.Count,
            "Hospital template workstations must be created");

        using (var db = new AppDbContext())
        {
            var station = db.Workstations.AsNoTracking().Single(x => x.Name == "Station A");
            var room = db.Workstations.AsNoTracking().Single(x => x.Name == "Zimmer 101");
            var bed = db.Workstations.AsNoTracking().Single(x => x.Name == "Bett 101.1");
            Check(room.Type == "Zimmer", "Template workstation type must be persisted");
            Check(station.ParentWorkstationId is null,
                "Template station must be on the top hierarchy level");
            Check(room.ParentWorkstationId == station.Id,
                "Template room must hang under the template station");
            Check(bed.ParentWorkstationId == room.Id,
                "Template bed must hang under the template room");
            var all = db.Workstations.AsNoTracking().ToList();
            WorkstationHierarchy.Annotate(all);
            Check(all.Single(x => x.Name == "Bett 101.1").HierarchyPath ==
                  "Station A / Zimmer 101 / Bett 101.1",
                "Hierarchy path must read Station / Zimmer / Bett");
            Check(all.Single(x => x.Name == "Bett 101.1").HierarchyLevel == 2,
                "Bed must be on hierarchy level 2");
            var sortedNames = WorkstationHierarchy.SortTree(all).Select(x => x.Name).ToList();
            Check(sortedNames.IndexOf("Station A") < sortedNames.IndexOf("Zimmer 101") &&
                  sortedNames.IndexOf("Zimmer 101") < sortedNames.IndexOf("Bett 101.1"),
                "Tree sorting must place children under their parents");
            Check(db.WorkstationShiftRules.AsNoTracking()
                    .Count(x => x.WorkstationId == room.Id) == hospital.DefaultShifts.Count,
                "Template workstation must receive shift rules for the template shifts");
            Check(db.WorkstationShiftRules.AsNoTracking()
                    .Where(x => x.WorkstationId == room.Id)
                    .All(x => x.Saturday && x.Sunday),
                "Hospital template workstations must be enabled seven days a week");
        }

        var second = IndustryProfileService.ApplyTemplates(hospital);
        Check(second.TotalCreated == 0, "Applying templates twice must not create duplicates");
        Check(second.HierarchiesLinked == 0,
            "Applying templates twice must not relink hierarchies");
    }

    private static void WorkstationHierarchyRules()
    {
        // Reine Hierarchie-Logik: Pfad, Nachfahren, Zyklus-Schutz.
        var station = new Workstation { Id = 1, Name = "Station A", Type = "Station" };
        var room = new Workstation { Id = 2, Name = "Zimmer 101", Type = "Zimmer", ParentWorkstationId = 1 };
        var bed = new Workstation { Id = 3, Name = "Bett 101.1", Type = "Bett", ParentWorkstationId = 2 };
        var line = new Workstation { Id = 4, Name = "Linie 1", Type = "Linie" };
        var machine = new Workstation { Id = 5, Name = "Maschine 1", Type = "Maschine", ParentWorkstationId = 4 };
        var all = new List<Workstation> { bed, machine, room, line, station };

        Check(WorkstationHierarchy.BuildPath(bed, all.ToDictionary(x => x.Id)) ==
              "Station A / Zimmer 101 / Bett 101.1",
            "Path must join ancestors from top to bottom");
        Check(WorkstationHierarchy.GetDescendantIds(all, station.Id).SetEquals(new[] { 2, 3 }),
            "Descendants of the station must be room and bed");
        Check(WorkstationHierarchy.WouldCreateCycle(all, station.Id, bed.Id),
            "Making a descendant the parent must be a cycle");
        Check(WorkstationHierarchy.WouldCreateCycle(all, station.Id, station.Id),
            "A workstation must not be its own parent");
        Check(!WorkstationHierarchy.WouldCreateCycle(all, bed.Id, station.Id),
            "Reparenting a bed directly under the station must be allowed");
        Check(WorkstationHierarchy.ValidateParentSelection(all, station.Id, bed.Id) is not null,
            "Cycle selection must produce a German error message");
        Check(WorkstationHierarchy.ValidateParentSelection(all, bed.Id, null) is null,
            "Top level selection must be valid");
        Check(WorkstationHierarchy.ValidateParentSelection(all, bed.Id, 999) is not null,
            "Missing parent must produce an error message");

        var sorted = WorkstationHierarchy.SortTree(all).Select(x => x.Name).ToList();
        Check(sorted.IndexOf("Linie 1") < sorted.IndexOf("Maschine 1"),
            "Machine must sort under its line");

        // Vorlagen ordnen bereits vorhandene, noch flache Arbeitsplätze ein,
        // ohne sie zu überschreiben, und bleiben danach idempotent.
        var hospital = IndustryProfiles.Resolve(IndustryProfiles.HospitalId);
        using (var db = new AppDbContext())
        {
            db.Workstations.Add(new Workstation { Name = "Station A", Area = "Pflege", Type = "Station", IsActive = true });
            db.Workstations.Add(new Workstation { Name = "Zimmer 101", Area = "Station A", Type = "Zimmer", IsActive = true });
            db.SaveChanges();
        }

        var first = IndustryProfileService.ApplyTemplates(hospital);
        Check(first.HierarchiesLinked == 1,
            "Existing flat room must be linked under the existing station exactly once");
        using (var db = new AppDbContext())
        {
            var stationDb = db.Workstations.AsNoTracking().Single(x => x.Name == "Station A");
            var roomDb = db.Workstations.AsNoTracking().Single(x => x.Name == "Zimmer 101");
            var bedDb = db.Workstations.AsNoTracking().Single(x => x.Name == "Bett 101.1");
            Check(roomDb.ParentWorkstationId == stationDb.Id,
                "Existing room must be linked under the station by templates");
            Check(bedDb.ParentWorkstationId == roomDb.Id,
                "New template bed must hang under the existing room");
        }

        var second = IndustryProfileService.ApplyTemplates(hospital);
        Check(second.TotalCreated == 0 && second.HierarchiesLinked == 0,
            "Template hierarchy linking must be idempotent");
    }

    private static void WorkstationRootStaffingAggregation()
    {
        // Aggregation je oberster Ebene: Mitarbeiter über den Teilbaum zählen
        // (Person nur einmal), Bedarf ohne Doppelzählung der Station.
        var station = new Workstation
        {
            Id = 1, Name = "Station A", Type = "Station",
            MinimumStaff = 4, OptimalStaff = 6, MaximumStaff = 8
        };
        var room = new Workstation
        {
            Id = 2, Name = "Zimmer 101", Type = "Zimmer", ParentWorkstationId = 1,
            MinimumStaff = 1, OptimalStaff = 1, MaximumStaff = 2
        };
        var bed = new Workstation
        {
            Id = 3, Name = "Bett 101.1", Type = "Bett", ParentWorkstationId = 2,
            MinimumStaff = 0, OptimalStaff = 1, MaximumStaff = 1
        };
        var line = new Workstation
        {
            Id = 4, Name = "Linie 1", Type = "Linie",
            MinimumStaff = 0, OptimalStaff = 0, MaximumStaff = 0
        };
        var machine = new Workstation
        {
            Id = 5, Name = "Maschine 1", Type = "Maschine", ParentWorkstationId = 4,
            MinimumStaff = 2, OptimalStaff = 3, MaximumStaff = 4
        };
        var all = new List<Workstation> { bed, machine, room, line, station };

        // Person 10 ist an Zimmer und Bett geplant (zählt einmal für die
        // Station), Person 11 an der Station, Person 12 an der Maschine.
        var assignments = new[]
        {
            (WorkstationId: 2, EmployeeId: 10),
            (WorkstationId: 3, EmployeeId: 10),
            (WorkstationId: 1, EmployeeId: 11),
            (WorkstationId: 5, EmployeeId: 12)
        };
        var aggregates = WorkstationHierarchy.AggregateRootStaffing(all, assignments);
        Check(aggregates.Count == 2, "Aggregation must produce one row per root workstation");

        var stationRow = aggregates.Single(x => x.RootWorkstationId == 1);
        Check(stationRow.WorkstationCount == 3,
            "Station subtree must contain station, room and bed");
        Check(stationRow.PlannedStaff == 2,
            "Employee planned at room and bed must count once for the station");
        Check(stationRow.MinimumStaff == 4,
            "Station minimum must not double count room/bed minimums");
        Check(stationRow.OptimalStaff == 6,
            "Station optimal must stay the station value when it exceeds child sums");
        Check(stationRow.StatusText == "Unterbesetzt" && stationRow.IsUnderstaffed,
            "Station with 2 of 4 minimum staff must be understaffed");

        var lineRow = aggregates.Single(x => x.RootWorkstationId == 4);
        Check(lineRow.MinimumStaff == 2 && lineRow.OptimalStaff == 3,
            "Root without own demand must inherit summed child demand");
        Check(lineRow.PlannedStaff == 1 && lineRow.StatusText == "Unterbesetzt",
            "Line with 1 of 2 minimum staff must be understaffed");

        // Genug Personal an Unterebenen hebt die oberste Ebene auf OK.
        var full = WorkstationHierarchy.AggregateRootStaffing(all, new[]
        {
            (WorkstationId: 2, EmployeeId: 10),
            (WorkstationId: 3, EmployeeId: 11),
            (WorkstationId: 1, EmployeeId: 12),
            (WorkstationId: 1, EmployeeId: 13),
            (WorkstationId: 1, EmployeeId: 14),
            (WorkstationId: 1, EmployeeId: 15)
        });
        Check(full.Single(x => x.RootWorkstationId == 1).StatusText == "OK",
            "Station at optimal staffing must be OK");

        var lookup = WorkstationHierarchy.BuildPathLookup(all);
        Check(lookup[3] == "Station A / Zimmer 101 / Bett 101.1",
            "Path lookup must contain the full hierarchy path");
        Check(lookup[1] == "Station A",
            "Path lookup for a root must be just its name");
        Check(WorkstationHierarchy.PathOrName(lookup, 999, "Fallback") == "Fallback",
            "Path lookup must fall back to the plain name for unknown ids");
    }
}
