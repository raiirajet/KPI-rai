using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.Data;

public static class DemoDataSeeder
{
    public static void Seed(AppDbContext db)
    {
        // V16: Keine Produktions-Demo vor der Branchenwahl und nicht in
        // Spital/Büro. Bestehende Daten bleiben unverändert bestehen.
        if (!IndustryProfileService.ShouldSeedProductionDemo(AppSettingsService.Load()))
            return;

        // Demo-/Startdaten dürfen ausschliesslich eine wirklich leere Erstinstallation befüllen.
        // Bestehende Datenbanken werden bewusst nicht "repariert" oder nachgefüllt: fehlende
        // Schichtregeln können eine absichtliche Deaktivierung sein, und leere Auftragslisten
        // können vom Anwender bewusst erzeugt worden sein.
        if (ShouldCreateInitialDemoData(db))
        {
            SeedBaseData(db);
            EnsureInitialWorkstationShiftRules(db);
            SeedProductionOrders(db);
        }

        ProductionScheduleService.EnsureMissingRunSlots(db);
    }

    private static bool ShouldCreateInitialDemoData(AppDbContext db) =>
        !db.Employees.Any() &&
        !db.Workstations.Any() &&
        !db.Shifts.Any() &&
        !db.Qualifications.Any() &&
        !db.ProductionOrders.Any() &&
        !db.UserAccounts.Any();

    private static void SeedBaseData(AppDbContext db)
    {
        var line1 = new Qualification { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Linie 1" };
        var line2 = new Qualification { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Linie 2" };
        var packaging = new Qualification { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Verpackung" };
        var qc = new Qualification { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Qualitätskontrolle" };
        var operatorQualification = new Qualification { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Anlagenführer" };
        var peter = new Employee { PersonnelNumber = "1001", FirstName = "Peter", LastName = "Müller", Role = "Anlagenführer", Department = "Produktion" };
        var anna = new Employee { PersonnelNumber = "1002", FirstName = "Anna", LastName = "Keller", Role = "Produktionsmitarbeiterin", Department = "Produktion" };
        var marco = new Employee { PersonnelNumber = "1003", FirstName = "Marco", LastName = "Meier", Role = "Produktionsmitarbeiter", Department = "Produktion" };
        var sarah = new Employee { PersonnelNumber = "1004", FirstName = "Sarah", LastName = "Frei", Role = "Teamleiterin", Department = "Produktion" };
        db.AddRange(line1, line2, packaging, qc, operatorQualification);
        db.AddRange(peter, anna, marco, sarah);
        db.SaveChanges();

        db.EmployeeQualifications.AddRange(
            new EmployeeQualification { EmployeeId = peter.Id, QualificationId = line1.Id, Level = 3 },
            new EmployeeQualification { EmployeeId = peter.Id, QualificationId = line2.Id, Level = 2 },
            new EmployeeQualification { EmployeeId = peter.Id, QualificationId = operatorQualification.Id, Level = 3 },
            new EmployeeQualification { EmployeeId = anna.Id, QualificationId = line1.Id, Level = 2 },
            new EmployeeQualification { EmployeeId = anna.Id, QualificationId = packaging.Id, Level = 3 },
            new EmployeeQualification { EmployeeId = marco.Id, QualificationId = line2.Id, Level = 3 },
            new EmployeeQualification { EmployeeId = marco.Id, QualificationId = packaging.Id, Level = 2 },
            new EmployeeQualification { EmployeeId = sarah.Id, QualificationId = line1.Id, Level = 3 },
            new EmployeeQualification { EmployeeId = sarah.Id, QualificationId = line2.Id, Level = 3 },
            new EmployeeQualification { EmployeeId = sarah.Id, QualificationId = qc.Id, Level = 3 });

        db.Workstations.AddRange(
            new Workstation { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Linie 1", Area = "Produktion", MinimumStaff = 3, OptimalStaff = 4, MaximumStaff = 5 },
            new Workstation { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Linie 2", Area = "Produktion", MinimumStaff = 2, OptimalStaff = 3, MaximumStaff = 4 },
            new Workstation { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Verpackung", Area = "Verpackung", MinimumStaff = 3, OptimalStaff = 5, MaximumStaff = 6 },
            new Workstation { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Qualitätskontrolle", Area = "Qualität", MinimumStaff = 1, OptimalStaff = 1, MaximumStaff = 2 });

        db.Shifts.AddRange(
            new Shift { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Frühschicht", StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(14, 0, 0), BreakMinutes = 30 },
            new Shift { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Spätschicht", StartTime = new TimeSpan(14, 0, 0), EndTime = new TimeSpan(22, 0, 0), BreakMinutes = 30 },
            new Shift { IndustryProfileId = IndustryProfiles.ProductionId, Name = "Nachtschicht", StartTime = new TimeSpan(22, 0, 0), EndTime = new TimeSpan(6, 0, 0), BreakMinutes = 30 });
        db.SaveChanges();
    }

    private static void EnsureInitialWorkstationShiftRules(AppDbContext db)
    {
        var workstations = IndustryScope.Visible(db.Workstations, IndustryProfiles.ProductionId).ToList();
        var shifts = IndustryScope.Visible(db.Shifts, IndustryProfiles.ProductionId).ToList();
        var existing = db.WorkstationShiftRules
            .Select(x => new { x.WorkstationId, x.ShiftId })
            .ToList();

        foreach (var workstation in workstations)
        foreach (var shift in shifts)
        {
            if (existing.Any(x => x.WorkstationId == workstation.Id && x.ShiftId == shift.Id))
                continue;

            db.WorkstationShiftRules.Add(new WorkstationShiftRule
            {
                WorkstationId = workstation.Id,
                ShiftId = shift.Id,
                Monday = true,
                Tuesday = true,
                Wednesday = true,
                Thursday = true,
                Friday = true,
                Saturday = false,
                Sunday = false
            });
        }

        db.SaveChanges();
    }

    private static void SeedProductionOrders(AppDbContext db)
    {
        if (db.ProductionOrders.Any())
            return;

        var line1 = IndustryScope.Visible(db.Workstations, IndustryProfiles.ProductionId).FirstOrDefault(x => x.Name == "Linie 1");
        var line2 = IndustryScope.Visible(db.Workstations, IndustryProfiles.ProductionId).FirstOrDefault(x => x.Name == "Linie 2");
        var early = IndustryScope.Visible(db.Shifts, IndustryProfiles.ProductionId).FirstOrDefault(x => x.Name == "Frühschicht");
        var late = IndustryScope.Visible(db.Shifts, IndustryProfiles.ProductionId).FirstOrDefault(x => x.Name == "Spätschicht");
        if (line1 is null || line2 is null || early is null || late is null)
            return;

        var date = DateTime.Today;
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            date = date.AddDays(1);

        db.ProductionOrders.AddRange(
            new ProductionOrder
            {
                OrderNumber = "PO-1042",
                Product = "Produkt A",
                Quantity = 5000,
                Unit = "Stück",
                Priority = "Hoch",
                PlannedDate = date,
                PlannedStart = early.StartTime,
                PlannedEnd = early.EndTime,
                WorkstationId = line1.Id,
                ShiftId = early.Id,
                PlannedShiftCount = 1,
                RequiredStaff = 4,
                Status = "Bereit",
                Comment = "Demo-Auftrag für die Frühschicht"
            },
            new ProductionOrder
            {
                OrderNumber = "PO-1043",
                Product = "Produkt B",
                Quantity = 3200,
                Unit = "Stück",
                Priority = "Normal",
                PlannedDate = date,
                PlannedStart = late.StartTime,
                PlannedEnd = late.EndTime,
                WorkstationId = line2.Id,
                ShiftId = late.Id,
                PlannedShiftCount = 1,
                RequiredStaff = 3,
                Status = "Geplant",
                Comment = "Demo-Auftrag für die Spätschicht"
            });
        db.SaveChanges();
    }
}
