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

        // Vorlagen (V10): Standard legt nur Qualifikationen/Schichten an –
        // Stationen erstellt der Nutzer selbst, keine Beispiel-Stationen.
        var first = IndustryProfileService.ApplyTemplates(hospital);
        Check(first.QualificationsCreated == hospital.DefaultQualifications.Count,
            "Hospital template qualifications must be created");
        Check(first.ShiftsCreated == hospital.DefaultShifts.Count,
            "Hospital template shifts must be created");
        Check(first.WorkstationsCreated == 0,
            "Templates must not create example stations by default (V10)");
        using (var db = new AppDbContext())
        {
            Check(!db.Workstations.AsNoTracking().Any(x => x.Name == "Station A"),
                "No example station must exist after default templates");
        }
        // Beispiel-Arbeitsplätze nur noch auf ausdrücklichen Wunsch.
        var withExamples = IndustryProfileService.ApplyTemplates(
            hospital, includeExampleWorkstations: true);
        Check(withExamples.WorkstationsCreated == hospital.DefaultWorkstations.Count,
            "Opt-in example workstations must be created when explicitly requested");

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

        var second = IndustryProfileService.ApplyTemplates(
            hospital, includeExampleWorkstations: true);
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

        var first = IndustryProfileService.ApplyTemplates(
            hospital, includeExampleWorkstations: true);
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

        var second = IndustryProfileService.ApplyTemplates(
            hospital, includeExampleWorkstations: true);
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
    private static void DashboardOverviewTrafficLightsAndProblemFilter()
    {
        // Ampel Besetzung: ab 95 % grün, ab 80 % gelb, darunter rot.
        Check(DashboardOverview.CoveragePercent(10, 10) == 100,
            "Full coverage must be 100 percent");
        Check(DashboardOverview.CoveragePercent(12, 10) == 100,
            "Over-coverage must be capped at 100 percent");
        Check(DashboardOverview.CoveragePercent(0, 0) == 100,
            "Missing demand must count as fully covered");
        Check(DashboardOverview.CoverageSeverity(100) == DashboardOverview.Ok,
            "100 percent coverage must be green");
        Check(DashboardOverview.CoverageSeverity(95) == DashboardOverview.Ok,
            "95 percent coverage must still be green");
        Check(DashboardOverview.CoverageSeverity(94) == DashboardOverview.Yellow,
            "94 percent coverage must be yellow");
        Check(DashboardOverview.CoverageSeverity(80) == DashboardOverview.Yellow,
            "80 percent coverage must still be yellow");
        Check(DashboardOverview.CoverageSeverity(79) == DashboardOverview.Red,
            "79 percent coverage must be red");

        // Besetzungsgrad über oberste Ebenen: Überdeckung einer Station
        // darf eine unterbesetzte nicht schönrechnen.
        var roots = new[]
        {
            new WorkstationRootStaffing
            {
                RootWorkstationId = 1, RootName = "Station A",
                PlannedStaff = 8, MinimumStaff = 4, OptimalStaff = 6
            },
            new WorkstationRootStaffing
            {
                RootWorkstationId = 2, RootName = "Station B",
                PlannedStaff = 2, MinimumStaff = 4, OptimalStaff = 6
            }
        };
        Check(DashboardOverview.RootCoveragePercent(roots) == 75,
            "Root coverage must cap each root at its minimum (4+2 of 8)");
        Check(DashboardOverview.RootCoveragePercent(Array.Empty<WorkstationRootStaffing>()) == 100,
            "No roots must count as fully covered");

        // Ampeln Handlungsbedarf / Abwesenheit / unterbesetzte Bereiche.
        Check(DashboardOverview.ProblemsSeverity(0, 0) == DashboardOverview.Ok,
            "No open problems must be green");
        Check(DashboardOverview.ProblemsSeverity(3, 0) == DashboardOverview.Yellow,
            "Warnings only must be yellow");
        Check(DashboardOverview.ProblemsSeverity(3, 1) == DashboardOverview.Red,
            "A critical problem must be red");
        Check(DashboardOverview.AbsenceSeverity(1, 20) == DashboardOverview.Ok,
            "5 percent absence must be green");
        Check(DashboardOverview.AbsenceSeverity(3, 20) == DashboardOverview.Yellow,
            "15 percent absence must be yellow");
        Check(DashboardOverview.AbsenceSeverity(5, 20) == DashboardOverview.Red,
            "25 percent absence must be red");
        Check(DashboardOverview.AbsenceSeverity(0, 0) == DashboardOverview.Ok,
            "No active employees must not turn absence red");
        Check(DashboardOverview.UnderstaffedSeverity(0) == DashboardOverview.Ok,
            "No understaffed root must be green");
        Check(DashboardOverview.UnderstaffedSeverity(1) == DashboardOverview.Yellow,
            "One understaffed root must be yellow");
        Check(DashboardOverview.UnderstaffedSeverity(2) == DashboardOverview.Red,
            "Two understaffed roots must be red");

        // „Nur Probleme“-Filter: Warnungen bleiben, ruhige Zeilen fallen weg.
        var statuses = new[]
        {
            "OK", "Bereit", "Abgeschlossen", "Kein Lauf",
            "Unterbesetzt", "Knapp besetzt", "Überbesetzt",
            "Nicht freigegeben", "Personal fehlt", "Problem"
        };
        var problems = DashboardOverview.FilterProblems(statuses, x => x, onlyProblems: true);
        Check(problems.Count == 6 && !problems.Contains("OK") && problems.Contains("Knapp besetzt"),
            "Problem filter must keep warnings and drop calm rows");
        Check(DashboardOverview.FilterProblems(statuses, x => x, onlyProblems: false).Count == statuses.Length,
            "Disabled problem filter must keep every row");
        Check(!DashboardOverview.IsStaffingProblem(null),
            "Missing status must not count as a problem");

        // Profil-Sichtbarkeit der Produktionsinhalte im Dashboard.
        Check(DashboardOverview.ShowProductionContent(
                IndustryProfiles.Resolve(IndustryProfiles.ProductionId)),
            "Produktion dashboard must show production content");
        Check(!DashboardOverview.ShowProductionContent(
                IndustryProfiles.Resolve(IndustryProfiles.HospitalId)),
            "Spital dashboard must hide production content");
        Check(!DashboardOverview.ShowProductionContent(
                IndustryProfiles.Resolve(IndustryProfiles.OfficeId)),
            "Büro dashboard must hide production content");

        // Schalter-Standards: Dashboard an, Planung aus.
        var preferences = new UserUiPreferences();
        Check(preferences.DashboardOnlyProblems,
            "Dashboard problem filter must default to on");
        Check(!preferences.DayPlanningOnlyProblems && !preferences.WeekPlanningOnlyProblems,
            "Planning problem filters must default to off");
    }

    private static void DashboardStaffingTreeVisibility()
    {
        // Station A ist selbst OK (4/4), aber Zimmer 101 ist unterbesetzt:
        // die Station muss im „Nur Probleme“-Filter als Eltern sichtbar
        // bleiben und standardmässig aufgeklappt sein.
        var station = new Workstation
        {
            Id = 1, Name = "Station A", Type = "Station",
            MinimumStaff = 4, OptimalStaff = 4, MaximumStaff = 8
        };
        var room = new Workstation
        {
            Id = 2, Name = "Zimmer 101", Type = "Zimmer", ParentWorkstationId = 1,
            MinimumStaff = 2, OptimalStaff = 2, MaximumStaff = 3
        };
        var bed = new Workstation
        {
            Id = 3, Name = "Bett 101.1", Type = "Bett", ParentWorkstationId = 2,
            MinimumStaff = 0, OptimalStaff = 0, MaximumStaff = 1
        };
        var quietStation = new Workstation
        {
            Id = 4, Name = "Station B", Type = "Station",
            MinimumStaff = 1, OptimalStaff = 1, MaximumStaff = 2
        };
        var quietRoom = new Workstation
        {
            Id = 5, Name = "Zimmer 201", Type = "Zimmer", ParentWorkstationId = 4,
            MinimumStaff = 1, OptimalStaff = 1, MaximumStaff = 2
        };
        var all = new List<Workstation> { bed, quietRoom, room, quietStation, station };

        // 4 Personen an der Station (OK), keine im Zimmer (unterbesetzt),
        // 1 Person im ruhigen Zimmer (Station B OK).
        var assignments = new[]
        {
            (WorkstationId: 1, EmployeeId: 10),
            (WorkstationId: 1, EmployeeId: 11),
            (WorkstationId: 1, EmployeeId: 12),
            (WorkstationId: 1, EmployeeId: 13),
            (WorkstationId: 5, EmployeeId: 14)
        };
        var production = new Dictionary<int, WorkstationProductionInfo>
        {
            [3] = new(1, 1, 0, 2, "Personal fehlt"),
            [5] = new(1, 1, 1, 1, "Bereit")
        };
        var roots = WorkstationHierarchy.AggregateStaffingTree(all, assignments, production);
        Check(roots.Count == 2, "Staffing tree must have one root per top-level workstation");

        var stationNode = roots.Single(x => x.WorkstationId == 1);
        var roomNode = stationNode.Children.Single();
        var bedNode = roomNode.Children.Single();
        Check(stationNode.StatusText == "OK" && stationNode.PlannedStaff == 4,
            "Station with 4 of 4 planned must be OK at root level");
        Check(roomNode.StatusText == "Unterbesetzt" && roomNode.Path == "Station A / Zimmer 101",
            "Room without staff must be understaffed with full path");
        Check(bedNode.Level == 2 && bedNode.Path == "Station A / Zimmer 101 / Bett 101.1",
            "Bed node must carry level and full path");
        Check(stationNode.HasProblemDescendant && roomNode.HasProblemDescendant,
            "Parents of problem children must flag the descendant problem");

        // Vererbung bleibt explizit: Die 4 an der Station geplanten Personen
        // zählen für die oberste Ebene, nicht für den Zimmer-Bedarf, werden
        // am Kind aber ausgewiesen statt versteckt.
        Check(stationNode.InheritedPlannedStaff == 0 && stationNode.InheritanceText == string.Empty,
            "Root staffing must be independent without inherited staff");
        Check(roomNode.InheritedPlannedStaff == 4 && roomNode.RootWorkstationId == 1 &&
              roomNode.RootName == "Station A" && roomNode.InheritanceText.Contains("Station A"),
            "Child workstation did not show root staffing inheritance");
        Check(bedNode.InheritedPlannedStaff == 4,
            "Grandchild must inherit ancestor staffing explicitly");
        Check(stationNode.OrderCount == 1 && stationNode.ProductionStatusText == "Personal fehlt",
            "Production info must aggregate to the root with worst status");
        Check(bedNode.IsProblem,
            "Production problem at a leaf must count as a staffing problem");

        var quietNode = roots.Single(x => x.WorkstationId == 4);
        Check(!quietNode.IsProblem && !quietNode.HasProblemDescendant,
            "Fully staffed station must have no problem in its subtree");

        // Sichtbarkeit: Eltern von Problemen bleiben, OK-Bereiche fallen weg.
        Check(DashboardOverview.IsStaffingNodeVisible(stationNode, onlyProblems: true),
            "OK parent of a problem child must stay visible in problem filter");
        Check(!DashboardOverview.IsStaffingNodeVisible(quietNode, onlyProblems: true),
            "OK root without problems must be hidden in problem filter");
        Check(DashboardOverview.IsStaffingNodeVisible(quietNode, onlyProblems: false),
            "Disabled problem filter must show every root");

        // Standard-Aufklappzustand: Problem-Ebenen auf, OK-Ebenen zu, Blätter nie.
        Check(DashboardOverview.ShouldExpandByDefault(stationNode),
            "Root with problem descendant must expand by default");
        Check(!DashboardOverview.ShouldExpandByDefault(quietNode),
            "OK root must stay collapsed by default");
        Check(!DashboardOverview.ShouldExpandByDefault(bedNode),
            "Leaf nodes must never expand");

        // Flache Anzeige: aufgeklappte Problem-Station zeigt Zimmer und Bett,
        // ruhige Station ist im Filter weg; eingeklappt bleibt nur die Wurzel.
        var expanded = DashboardOverview.FlattenStaffingTree(
            roots, onlyProblems: true, DashboardOverview.ShouldExpandByDefault);
        Check(expanded.Select(x => x.WorkstationId).SequenceEqual(new[] { 1, 2, 3 }),
            "Problem filter must flatten to problem root with its children");
        var collapsed = DashboardOverview.FlattenStaffingTree(
            roots, onlyProblems: true, _ => false);
        Check(collapsed.Select(x => x.WorkstationId).SequenceEqual(new[] { 1 }),
            "Collapsed problem root must show only the root row");
        var allRows = DashboardOverview.FlattenStaffingTree(
            roots, onlyProblems: false, _ => true);
        Check(allRows.Count == 5,
            "Expand-all without filter must show every workstation once");

        // Aufklapp-Overrides sind pro Nutzer persistierbar und leer im Standard.
        var preferences = new UserUiPreferences();
        Check(preferences.DashboardStaffingExpandedIds.Count == 0 &&
              preferences.DashboardStaffingCollapsedIds.Count == 0,
            "Staffing expansion overrides must default to empty");
    }


    private static void DashboardIssueGroupingAndRootFilter()
    {
        // Oberste Ebene je Arbeitsplatz: Bett/Zimmer gehören zu Station A,
        // ein Arbeitsplatz ohne Eltern ist seine eigene Wurzel, ein
        // fehlender Elternverweis verschwindet nicht.
        var station = new Workstation { Id = 1, Name = "Station A", Type = "Station" };
        var room = new Workstation { Id = 2, Name = "Zimmer 101", Type = "Zimmer", ParentWorkstationId = 1 };
        var bed = new Workstation { Id = 3, Name = "Bett 101.1", Type = "Bett", ParentWorkstationId = 2 };
        var line = new Workstation { Id = 4, Name = "Linie 1", Type = "Linie" };
        var orphan = new Workstation { Id = 5, Name = "Aussenstelle", ParentWorkstationId = 99 };
        var roots = WorkstationHierarchy.BuildRootLookup(
            new List<Workstation> { bed, room, station, line, orphan });
        Check(roots[3].RootWorkstationId == 1 && roots[3].RootName == "Station A",
            "Bed must resolve to its station as root");
        Check(roots[2].RootWorkstationId == 1, "Room must resolve to its station as root");
        Check(roots[4].RootWorkstationId == 4, "Root workstation must be its own root");
        Check(roots[5].RootWorkstationId == 5,
            "Workstation with missing parent must stay its own root");

        // Gruppierung: kritisch zuerst in der Gruppe, Gruppen mit kritischen
        // Einträgen oben, Hinweise ohne Arbeitsplatz in „Allgemein“.
        var issues = new[]
        {
            (Severity: "Gelb", Key: "root:4", Title: "Linie 1", Text: "Linie Warnung"),
            (Severity: "Gelb", Key: "root:1", Title: "Station A", Text: "Station Warnung"),
            (Severity: "Rot", Key: "root:1", Title: "Station A", Text: "Station kritisch"),
            (Severity: "Rot", Key: (string?)null, Title: (string?)null, Text: "Backup fehlt"),
            (Severity: "Rot", Key: "root:1", Title: "Station A", Text: "Station kritisch 2")
        };
        var groups = DashboardOverview.GroupIssues(
            issues, x => x.Severity, x => x.Key, x => x.Title,
            DashboardOverview.IssueFilterAll);
        Check(groups.Count == 3, "Issues must group into station, line and Allgemein");
        Check(groups[0].Title == "Station A" && groups[0].CriticalCount == 2 &&
              groups[0].WarningCount == 1 && groups[0].Items.Count == 3,
            "Group with most critical issues must come first with counts");
        Check(groups[0].Items[0].Severity == "Rot" && groups[0].Items[2].Severity == "Gelb",
            "Critical issues must sort before warnings inside a group");
        Check(groups[0].HeaderText == "Station A: 3 Probleme (2 kritisch)",
            "Group header must show total and critical count");
        Check(groups[1].Title == DashboardOverview.GeneralIssueGroupTitle &&
              groups[1].HasCritical,
            "Issue without workstation must land in Allgemein, critical groups before warnings");
        Check(groups[2].Title == "Linie 1" && !groups[2].HasCritical,
            "Warning-only group must come after critical groups");

        // Schweregrad-Filter wirkt vor der Gruppierung, nichts geht verloren:
        // Alle = kritisch + Warnungen.
        var critical = DashboardOverview.GroupIssues(
            issues, x => x.Severity, x => x.Key, x => x.Title,
            DashboardOverview.IssueFilterCritical);
        Check(critical.Sum(x => x.Items.Count) == 3 &&
              critical.All(x => x.WarningCount == 0),
            "Critical filter must keep only critical issues");
        var warnings = DashboardOverview.GroupIssues(
            issues, x => x.Severity, x => x.Key, x => x.Title,
            DashboardOverview.IssueFilterWarnings);
        Check(warnings.Sum(x => x.Items.Count) == 2 &&
              warnings.All(x => x.CriticalCount == 0),
            "Warning filter must keep only warnings");
        Check(DashboardOverview.MatchesIssueFilter("Rot", "unbekannt") &&
              DashboardOverview.MatchesIssueFilter("Gelb", null),
            "Unknown severity filter must behave like Alle");
        Check(DashboardOverview.DefaultVisibleIssueGroups == 5,
            "Conflict center must show top 5 groups by default");

        // Bereichsfilter der Planung: nur gewählte Wurzel, ohne Auswahl alles.
        var rows = new[]
        {
            (Root: (int?)1, Text: "Station A / Zimmer"),
            (Root: (int?)4, Text: "Linie 1"),
            (Root: (int?)null, Text: "Ohne Bereich")
        };
        Check(DashboardOverview.FilterByRootWorkstation(rows, x => x.Root, null).Count == 3,
            "No root selection must keep every planning row");
        var stationOnly = DashboardOverview.FilterByRootWorkstation(rows, x => x.Root, 1);
        Check(stationOnly.Count == 1 && stationOnly[0].Text.StartsWith("Station A"),
            "Root filter must keep only rows of the selected root");
    }

    private static void IndustryProfileSwitchAndSetup()
    {
        // Assistent-Flag: neu (false) zeigt Assistent, Bestand (null) und fertig (true) nicht.
        Check(IndustryProfileService.NeedsSetup(new AppSettings { IndustrySetupCompleted = false }),
            "New installation must show the setup wizard");
        Check(!IndustryProfileService.NeedsSetup(new AppSettings { IndustrySetupCompleted = null }),
            "Existing installation without the flag must not see the wizard");
        Check(!IndustryProfileService.NeedsSetup(new AppSettings { IndustrySetupCompleted = true }),
            "Completed setup must not show the wizard again");

        // Bestand anlegen, dann hin- und zurückwechseln: nichts darf sich ändern.
        using (var db = new AppDbContext())
        {
            db.Workstations.Add(new Workstation
            {
                Name = "Linie Test", Area = "Halle", Type = "Linie",
                MinimumStaff = 2, OptimalStaff = 3, MaximumStaff = 4, IsActive = true
            });
            db.SaveChanges();
        }
        int CountWorkstations()
        {
            using var db = new AppDbContext();
            return db.Workstations.Count();
        }
        var before = CountWorkstations();

        var previous = IndustryProfileService.SwitchProfile(
            IndustryProfiles.Resolve(IndustryProfiles.HospitalId));
        Check(previous.Id == IndustryProfiles.ProductionId, "Switch must report the previous profile");
        Check(IndustryProfiles.Current.Id == IndustryProfiles.HospitalId,
            "Switch to Spital must persist immediately");
        Check(AppSettingsService.Load().IndustrySetupCompleted == true,
            "Switching counts as completed setup");
        IndustryProfileService.SwitchProfile(IndustryProfiles.Resolve(IndustryProfiles.OfficeId));
        Check(IndustryProfiles.Current.Id == IndustryProfiles.OfficeId, "Switch to Büro must persist");
        IndustryProfileService.SwitchProfile(IndustryProfiles.Default);
        Check(IndustryProfiles.Current.Id == IndustryProfiles.ProductionId,
            "Switching back to Produktion must persist");
        Check(CountWorkstations() == before,
            "Profile switching must not create or delete workstations");

        // Assistent-Abschluss setzt Profil und Firmenname.
        IndustryProfileService.CompleteSetup(
            IndustryProfiles.Resolve(IndustryProfiles.HospitalId), "Spital Test");
        var settings = AppSettingsService.Load();
        Check(settings.IndustryProfile == IndustryProfiles.HospitalId &&
              settings.CompanyName == "Spital Test" &&
              settings.IndustrySetupCompleted == true,
            "Setup completion must store profile, company name and flag");
    }

    private static void IndustryRulesWarnings()
    {
        var today = new DateTime(2026, 12, 23);
        var roots = new[] { new IndustryRuleRoot(1, "Station A", 2, 4) };
        IndustryRuleAssignment Assignment(
            int employee, DateTime date, int startHour, int endHour,
            string? shift = "Frühdienst", string? type = "Station") =>
            new(employee, $"Person {employee}", date,
                new TimeSpan(startHour, 0, 0), new TimeSpan(endHour, 0, 0),
                shift, 1, type);

        // Spital: Mindestbesetzung kritisch, kein Pikett, Ruhezeit 8 h.
        var hospital = IndustryRules.Evaluate(IndustryProfiles.HospitalId, today, roots, new[]
        {
            Assignment(1, today, 7, 15),
            Assignment(1, today, 23, 7, "Nachtdienst")
        });
        Check(hospital.Any(x => x.Severity == "Rot" && x.Title.Contains("Mindestbesetzung")),
            "Hospital root below minimum must be critical");
        Check(hospital.Any(x => x.Title.Contains("Pikett")),
            "Missing on-call duty must warn in hospital profile");
        Check(hospital.Any(x => x.Title.Contains("Ruhezeit")),
            "Rest time below 11 hours must warn in hospital profile");

        // Mit Pikett und genug Ruhezeit bleiben nur die Mindestbesetzung.
        var covered = IndustryRules.Evaluate(IndustryProfiles.HospitalId, today,
            new[] { new IndustryRuleRoot(1, "Station A", 4, 4) }, new[]
            {
                Assignment(1, today, 7, 15),
                Assignment(2, today, 22, 7, "Pikett Nacht")
            });
        Check(covered.Count == 0, "Covered hospital day must produce no rule warnings");
        Check(IndustryRules.IsOnCallShift("Pikett Nacht") &&
              IndustryRules.IsOnCallShift("Bereitschaftsdienst") &&
              !IndustryRules.IsOnCallShift("Frühdienst"),
            "On-call shifts must be recognized by name");

        // Büro: Homeoffice-Anteil > 50 % warnt, Team-Mindestbesetzung kritisch.
        var office = IndustryRules.Evaluate(IndustryProfiles.OfficeId, today,
            new[] { new IndustryRuleRoot(2, "Team Administration", 1, 2) }, new[]
            {
                Assignment(1, today, 8, 17, "Bürozeit", "Homeoffice"),
                Assignment(2, today, 8, 17, "Bürozeit", "Homeoffice"),
                Assignment(3, today, 8, 17, "Bürozeit", "Arbeitsplatz")
            });
        Check(office.Any(x => x.Title.Contains("Homeoffice")),
            "High homeoffice share must warn in office profile");
        Check(office.Any(x => x.Severity == "Rot" && x.Title.Contains("Mindestbesetzung")),
            "Office team below minimum must be critical");

        // V16 bewusst geändert: Mindestbesetzung gilt auch in der
        // Produktion, aber ohne Pikett-/Ruhezeit-/Homeoffice-Regeln.
        var productionIssues = IndustryRules.Evaluate(
            IndustryProfiles.ProductionId, today, roots,
            Array.Empty<IndustryRuleAssignment>());
        Check(productionIssues.Any(x => x.Title.Contains("Mindestbesetzung")),
            "Production minimum staffing must warn (V16)");
        Check(productionIssues.All(x => !x.Title.Contains("Pikett") &&
                                        !x.Title.Contains("Ruhezeit") &&
                                        !x.Title.Contains("Homeoffice")),
            "Production must not get hospital/office rule warnings");
    }

    private static void OnCallCalendarMonthGapsAndFairness()
    {
        // Dezember 2026: 1.12. ist Dienstag, Raster startet Montag 30.11.
        var today = new DateTime(2026, 12, 23);
        Check(OnCallCalendar.GridStart(2026, 12) == new DateTime(2026, 11, 30),
            "On-call grid must start on the Monday of the first week");
        var entries = new List<OnCallEntry>
        {
            new(1, 1, "Anna A", new DateTime(2026, 12, 23), "Pikett Nacht",
                new TimeSpan(22, 0, 0), new TimeSpan(7, 0, 0), "Station A"),
            new(2, 1, "Anna A", new DateTime(2026, 12, 24), "Pikett Nacht",
                new TimeSpan(22, 0, 0), new TimeSpan(7, 0, 0), "Station A"),
            new(3, 2, "Beat B", new DateTime(2026, 12, 25), "Bereitschaft",
                new TimeSpan(18, 0, 0), new TimeSpan(6, 0, 0), "Station A")
        };
        var coverage = OnCallCalendar.CoverageByDate(new[]
        {
            new IndustryRuleAssignment(1, "Anna A", today, new TimeSpan(7, 0, 0),
                new TimeSpan(15, 0, 0), "Frühdienst", 1, "Station"),
            new IndustryRuleAssignment(2, "Beat B", today, new TimeSpan(14, 0, 0),
                new TimeSpan(22, 0, 0), "Spätdienst", 1, "Station"),
            new IndustryRuleAssignment(3, "Cora C", today, new TimeSpan(22, 0, 0),
                new TimeSpan(7, 0, 0), "Nachtdienst", 1, "Station"),
            new IndustryRuleAssignment(1, "Anna A", today, new TimeSpan(22, 0, 0),
                new TimeSpan(7, 0, 0), "Pikett Nacht", 1, "Station")
        });
        var days = OnCallCalendar.BuildMonth(2026, 12, today, entries, coverage);
        Check(days.Count == 42, "On-call month must render 6 weeks");
        Check(days.Count(x => x.IsInMonth) == 31, "December must show 31 in-month days");
        var todayCell = days.Single(x => x.IsToday);
        Check(todayCell.Date == today && !todayCell.HasGap && todayCell.Entries.Count == 1,
            "Today cell must be highlighted and carry its on-call entry");
        Check(todayCell.Coverage == new DayShiftCoverage(1, 1, 1),
            "Early/late/night coverage must exclude on-call shifts");
        Check(OnCallCalendar.GapDates(days).Count == 28,
            "Days without on-call in December must be gaps (31 - 3 covered)");
        Check(days.Where(x => !x.IsInMonth).All(x => !x.HasGap),
            "Out-of-month days must never count as gaps");

        var fairness = OnCallCalendar.CountPerPerson(entries, 2026, 12,
            new[] { (1, "Anna A"), (2, "Beat B"), (3, "Cora C") });
        Check(fairness[0].EmployeeName == "Anna A" && fairness[0].Count == 2 &&
              fairness[1].Count == 1 && fairness[2].Count == 0,
            "Fairness count must sort desc and include people with zero on-call duties");

        Check(OnCallCalendar.ClassifyShift("Frühdienst", new TimeSpan(14, 0, 0)) == "Früh" &&
              OnCallCalendar.ClassifyShift(null, new TimeSpan(6, 0, 0)) == "Früh" &&
              OnCallCalendar.ClassifyShift(null, new TimeSpan(14, 0, 0)) == "Spät" &&
              OnCallCalendar.ClassifyShift(null, new TimeSpan(23, 0, 0)) == "Nacht" &&
              OnCallCalendar.ClassifyShift("Pikett Nacht", new TimeSpan(22, 0, 0)) == "Pikett",
            "Shift classification must prefer names and fall back to start time");

        // Ruhezeit: Pikett bis 24.12. 07:00, Frühdienst 24.12. 14:00 = 7 h -> Warnung.
        var rest = OnCallCalendar.RestWarningsAfterOnCall(entries, new[]
        {
            new IndustryRuleAssignment(1, "Anna A", new DateTime(2026, 12, 24),
                new TimeSpan(14, 0, 0), new TimeSpan(22, 0, 0), "Spätdienst", 1, "Station"),
            new IndustryRuleAssignment(2, "Beat B", new DateTime(2026, 12, 27),
                new TimeSpan(7, 0, 0), new TimeSpan(15, 0, 0), "Frühdienst", 1, "Station")
        });
        Check(rest.Count == 1 && rest[0].Contains("Anna A"),
            "Rest below 11 h after on-call must warn exactly once");
    }

    private static void StationSetupOwnDefinitions()
    {
        // Struktur-Generierung: Zimmer 101..103 mit je 2 Betten, Duplikate
        // werden übersprungen statt doppelt angelegt.
        var options = new StationStructureOptions(
            3, "Zimmer {n}", "Zimmer", 101, 2, "Bett {zimmer}.{n}", "Bett");
        var preview = StationSetup.BuildStructure(
            "Station B", options, new[] { "Zimmer 102" });
        Check(preview.Units.Count == 2 && preview.TotalCount == 6,
            "Structure preview must skip the existing room and count rooms plus beds");
        Check(preview.Units[0].Name == "Zimmer 101" &&
              preview.Units[0].Children.Select(x => x.Name)
                  .SequenceEqual(new[] { "Bett 101.1", "Bett 101.2" }),
            "Bed names must use the room number pattern");
        Check(preview.SkippedDuplicates.Contains("Zimmer 102"),
            "Skipped duplicate names must be reported");
        Check(StationSetup.BuildStructure("Linie 2",
                new StationStructureOptions(2, "Maschine {n}", "Maschine", 1, 0, "", ""),
                Array.Empty<string>()).Units.Select(x => x.Name)
                .SequenceEqual(new[] { "Maschine 1", "Maschine 2" }),
            "Generic sub-units must work for production lines too");

        // Identität: Name/Code eindeutig.
        var existing = new[]
        {
            new Workstation { Id = 1, Name = "Station A", Code = "STA" }
        };
        Check(StationSetup.ValidateIdentity("", "", existing, null) is not null,
            "Station name must be required");
        Check(StationSetup.ValidateIdentity("station a", "", existing, null) is not null,
            "Duplicate station name must be rejected case-insensitively");
        Check(StationSetup.ValidateIdentity("Station B", "sta", existing, null) is not null,
            "Duplicate station code must be rejected");
        Check(StationSetup.ValidateIdentity("Station A", "STA", existing, 1) is null,
            "Editing the same station must keep its own name and code");

        // Vorgaben speichern/lesen: pro Schicht + Qualifikation, robust bei Müll.
        var requirements = new StationRequirements(
            new[] { new StationShiftRequirement(7, "Nachtdienst", 2, 2, 3) },
            new[] { new StationQualificationRequirement(3, "Pflegefachperson", 2) });
        var json = StationSetup.SerializeRequirements(requirements);
        var parsed = StationSetup.ParseRequirements(json);
        Check(parsed.Shifts.Single().MinimumStaff == 2 &&
              parsed.Qualifications.Single().MinimumCount == 2,
            "Station requirements must round-trip through JSON");
        Check(StationSetup.ParseRequirements("{kaputt").Shifts.Count == 0,
            "Broken requirement JSON must fall back to empty");
        Check(StationSetup.SerializeRequirements(StationRequirements.Empty) == string.Empty,
            "Empty requirements must serialize to empty");

        // Station mit allen Vorgaben in der DB, Vorgaben kopieren, Duplikat-Name.
        int stationId;
        using (var db = new AppDbContext())
        {
            var station = new Workstation
            {
                Name = "Station B", Code = "STB", Type = "Station", Area = "Pflege",
                Color = "#2563EB", Location = "Haus 1, Etage 2", Notes = "Teststation",
                MinimumStaff = 4, OptimalStaff = 6, MaximumStaff = 8,
                RequiresOnCall = true, RestHours = 12, MinimumStaffCritical = false,
                RequiresHandover = true, ShowInPlanning = true,
                OperatingDaysMask = StationSetup.WeekdaysMask,
                StaffingRequirementsJson = json, IsActive = true
            };
            db.Workstations.Add(station);
            db.SaveChanges();
            stationId = station.Id;
        }
        using (var db = new AppDbContext())
        {
            var loaded = db.Workstations.AsNoTracking().Single(x => x.Id == stationId);
            Check(loaded.Code == "STB" && loaded.Color == "#2563EB" &&
                  loaded.RequiresOnCall && loaded.RestHours == 12 &&
                  !loaded.MinimumStaffCritical && loaded.RequiresHandover &&
                  loaded.OperatingDaysMask == StationSetup.WeekdaysMask,
                "Station settings must persist");
            Check(loaded.DisplayLabel == "STB · Station B",
                "Display label must combine code and name");
            Check(StationSetup.MinimumStaffForShift(loaded, 7) == 2 &&
                  StationSetup.MinimumStaffForShift(loaded, 99) == 4,
                "Per-shift minimum must override the general minimum");

            var copy = new Workstation { Name = "Station C" };
            StationSetup.CopySettings(loaded, copy);
            Check(copy.RequiresOnCall && copy.RestHours == 12 &&
                  copy.StaffingRequirementsJson == json && copy.Code == string.Empty,
                "Copying settings must copy requirements but not the code");
            Check(StationSetup.UniqueCopyName("Station B",
                      new[] { "Station B", "Station B (Kopie)" }) == "Station B (Kopie 2)",
                "Duplicate name must be made unique");
        }

        // Regeln nutzen Stations-Vorgaben: Pikett pro Station, Ruhezeit 12 h,
        // Mindestbesetzung nur Warnung, Betriebstage Mo-Fr (23.12.2026 = Mi,
        // 26.12.2026 = Sa -> keine Mindestbesetzungs-Warnung).
        var wednesday = new DateTime(2026, 12, 23);
        var saturday = new DateTime(2026, 12, 26);
        var root = new IndustryRuleRoot(
            stationId, "STB · Station B", 2, 4,
            RequiresOnCall: true, MinimumCritical: false, RestHours: 12,
            OperatingDaysMask: StationSetup.WeekdaysMask,
            OnCallShiftName: "Pikett Nacht");
        var issues = IndustryRules.Evaluate(
            IndustryProfiles.HospitalId, wednesday, new[] { root }, new[]
            {
                new IndustryRuleAssignment(1, "Anna A", wednesday,
                    new TimeSpan(7, 0, 0), new TimeSpan(15, 0, 0),
                    "Frühdienst", stationId, "Station", stationId),
                new IndustryRuleAssignment(1, "Anna A", wednesday.AddDays(1),
                    new TimeSpan(2, 0, 0), new TimeSpan(10, 0, 0),
                    "Nachtdienst", stationId, "Station", stationId)
            });
        Check(issues.Any(x => x.Title.Contains("Kein Pikett geplant") &&
                              x.WorkstationId == stationId),
            "Station on-call requirement must warn per station");
        Check(issues.Any(x => x.Severity == "Gelb" && x.Title.Contains("Mindestbesetzung")),
            "Non-critical minimum staffing must warn yellow, not red");
        Check(issues.Any(x => x.Title.Contains("Ruhezeit") && x.Message.Contains("12")),
            "Station rest-hours setting must drive the rest warning");
        var weekend = IndustryRules.Evaluate(
            IndustryProfiles.HospitalId, saturday, new[] { root },
            Array.Empty<IndustryRuleAssignment>());
        Check(!weekend.Any(x => x.Title.Contains("Mindestbesetzung")),
            "Operating days must suppress minimum staffing warnings on closed days");
        Check(StationSetup.OperatingDaysText(StationSetup.WeekdaysMask) == "Mo–Fr" &&
              StationSetup.OperatingDaysText(StationSetup.AllDaysMask) == "7 Tage",
            "Operating days text must summarize masks");
    }
}
