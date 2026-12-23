using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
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
            var room = db.Workstations.AsNoTracking().Single(x => x.Name == "Zimmer 101");
            Check(room.Type == "Zimmer", "Template workstation type must be persisted");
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
    }
}
