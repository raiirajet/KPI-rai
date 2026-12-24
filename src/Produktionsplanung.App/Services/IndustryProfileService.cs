using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;

namespace Produktionsplanung.App.Services;

/// <summary>
/// Branchenprofil einer Installation. Das Profil steuert nur Begriffe,
/// sichtbare Module und Vorlagen – es löscht oder verändert keine Daten.
/// Bestehende Installationen bleiben mit dem Standard „Produktion“ unverändert.
/// </summary>
public sealed class IndustryProfile
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }

    /// <summary>Begriff für die Arbeitsplatz-Liste, z. B. „Maschinen &amp; Anlagen“.</summary>
    public required string WorkplacesLabel { get; init; }

    /// <summary>Begriff für das Bereichsfeld eines Arbeitsplatzes.</summary>
    public required string AreaLabel { get; init; }

    /// <summary>Überschrift der bisherigen Produktionsgruppe in der Navigation.</summary>
    public required string OperationsGroupTitle { get; init; }

    /// <summary>
    /// Produktionsmodule (Aufträge, Chargen, Artikel, Auftragscockpit, Ist-Produktion/OEE)
    /// sind nur im Produktionsprofil sichtbar.
    /// </summary>
    public required bool ShowProductionModules { get; init; }

    /// <summary>Vorgeschlagene Arbeitsplatz-Typen für den Editor (freie Eingabe bleibt möglich).</summary>
    public required IReadOnlyList<string> WorkstationTypes { get; init; }

    public required IReadOnlyList<string> DefaultQualifications { get; init; }
    public required IReadOnlyList<IndustryShiftTemplate> DefaultShifts { get; init; }
    public required IReadOnlyList<IndustryWorkstationTemplate> DefaultWorkstations { get; init; }

    /// <summary>Vorlagen-Arbeitsplätze erhalten Schichtregeln für alle sieben Wochentage (z. B. Spital).</summary>
    public bool TemplateWorkstationsSevenDays { get; init; }

    public string TemplateSummary =>
        $"{DefaultQualifications.Count} Qualifikationen und {DefaultShifts.Count} Schichten als Vorlage verfügbar. " +
        $"{WorkplacesLabel} erstellen Sie selbst mit eigenen Vorgaben (keine festen Beispiel-Stationen).";
}

public sealed record IndustryShiftTemplate(string Name, TimeSpan StartTime, TimeSpan EndTime, int BreakMinutes);

/// <summary>
/// Beispiel-Arbeitsplatz einer Branche. ParentName verknüpft ihn in der
/// Hierarchie unter einem anderen Beispiel-Arbeitsplatz (z. B. Zimmer unter
/// Station, Bett unter Zimmer); Eltern stehen in der Liste immer vor Kindern.
/// </summary>
public sealed record IndustryWorkstationTemplate(
    string Name, string Area, string Type, int MinimumStaff, int OptimalStaff, int MaximumStaff,
    string? ParentName = null);

public sealed record IndustryTemplateResult(
    int QualificationsCreated,
    int ShiftsCreated,
    int WorkstationsCreated,
    IReadOnlyList<string> CreatedNames,
    int HierarchiesLinked = 0)
{
    public int TotalCreated => QualificationsCreated + ShiftsCreated + WorkstationsCreated;

    public string Summary => TotalCreated == 0 && HierarchiesLinked == 0
        ? "Alle Branchen-Vorlagen sind bereits vorhanden – es wurde nichts angelegt."
        : $"Branchen-Vorlagen übernommen: {QualificationsCreated} Qualifikation(en), " +
          $"{ShiftsCreated} Schicht(en), {WorkstationsCreated} Arbeitsplatz/Arbeitsplätze neu angelegt" +
          (HierarchiesLinked > 0
              ? $", {HierarchiesLinked} bestehende Arbeitsplätze in die Hierarchie eingeordnet"
              : string.Empty) +
          (CreatedNames.Count > 0 ? $" ({string.Join(", ", CreatedNames)})" : string.Empty) +
          ". Bestehende Daten wurden nicht verändert.";
}

public static class IndustryProfiles
{
    public const string ProductionId = "produktion";
    public const string HospitalId = "spital";
    public const string OfficeId = "buero";

    /// <summary>Standard für bestehende Installationen ohne gespeichertes Profil.</summary>
    public const string DefaultId = ProductionId;

    public static IReadOnlyList<IndustryProfile> All { get; } = new[]
    {
        new IndustryProfile
        {
            Id = ProductionId,
            DisplayName = "Produktion",
            Description = "Für Produktionsfirmen: Arbeitsplätze sind Maschinen, Anlagen und Linien. " +
                          "Produktionsaufträge, Chargen, Artikel, Auftragscockpit und Ist-Produktion/OEE sind sichtbar.",
            WorkplacesLabel = "Maschinen & Anlagen",
            AreaLabel = "Bereich / Halle",
            OperationsGroupTitle = "PRODUKTION",
            ShowProductionModules = true,
            WorkstationTypes = new[] { "Maschine", "Anlage", "Linie", "Arbeitsplatz" },
            DefaultQualifications = new[]
            {
                "Anlagenführer", "Qualitätskontrolle", "Verpackung", "Instandhaltung", "Staplerfahrer"
            },
            DefaultShifts = new[]
            {
                new IndustryShiftTemplate("Frühschicht", new TimeSpan(6, 0, 0), new TimeSpan(14, 0, 0), 30),
                new IndustryShiftTemplate("Spätschicht", new TimeSpan(14, 0, 0), new TimeSpan(22, 0, 0), 30),
                new IndustryShiftTemplate("Nachtschicht", new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), 30)
            },
            DefaultWorkstations = new[]
            {
                new IndustryWorkstationTemplate("Linie 1", "Produktion", "Linie", 3, 4, 5),
                new IndustryWorkstationTemplate("Maschine 1", "Produktion", "Maschine", 1, 1, 2, "Linie 1"),
                new IndustryWorkstationTemplate("Verpackungsanlage", "Produktion", "Anlage", 1, 2, 3, "Linie 1"),
                new IndustryWorkstationTemplate("Verpackung", "Verpackung", "Arbeitsplatz", 3, 5, 6),
                new IndustryWorkstationTemplate("Qualitätskontrolle", "Qualität", "Arbeitsplatz", 1, 1, 2)
            }
        },
        new IndustryProfile
        {
            Id = HospitalId,
            DisplayName = "Spital / Gesundheit",
            Description = "Für Spitäler und Gesundheitseinrichtungen: Arbeitsplätze sind Stationen, Zimmer, Betten, " +
                          "OP-Säle, Notfall und Ambulanz. Produktionsmodule werden ausgeblendet; Planung, " +
                          "Schichtübergabe, Abwesenheiten und Auswertungen bleiben sichtbar.",
            WorkplacesLabel = "Stationen & Zimmer",
            AreaLabel = "Station / Abteilung",
            OperationsGroupTitle = "BETRIEB",
            ShowProductionModules = false,
            WorkstationTypes = new[] { "Station", "Zimmer", "Bett", "OP-Saal", "Notfall", "Ambulanz" },
            DefaultQualifications = new[]
            {
                "Pflegefachperson", "Fachperson Gesundheit", "Arzt / Ärztin",
                "Hebamme", "Physiotherapie", "Labor", "Pikett"
            },
            DefaultShifts = new[]
            {
                new IndustryShiftTemplate("Frühdienst", new TimeSpan(7, 0, 0), new TimeSpan(15, 30, 0), 30),
                new IndustryShiftTemplate("Spätdienst", new TimeSpan(13, 30, 0), new TimeSpan(22, 0, 0), 30),
                new IndustryShiftTemplate("Nachtdienst", new TimeSpan(21, 30, 0), new TimeSpan(7, 30, 0), 45),
                new IndustryShiftTemplate("Tagdienst", new TimeSpan(8, 0, 0), new TimeSpan(17, 0, 0), 60),
                new IndustryShiftTemplate("Pikett Nacht", new TimeSpan(22, 0, 0), new TimeSpan(7, 0, 0), 0)
            },
            DefaultWorkstations = new[]
            {
                new IndustryWorkstationTemplate("Station A", "Pflege", "Station", 4, 6, 8),
                new IndustryWorkstationTemplate("Zimmer 101", "Station A", "Zimmer", 1, 1, 2, "Station A"),
                new IndustryWorkstationTemplate("Bett 101.1", "Station A", "Bett", 0, 1, 1, "Zimmer 101"),
                new IndustryWorkstationTemplate("Zimmer 102", "Station A", "Zimmer", 1, 1, 2, "Station A"),
                new IndustryWorkstationTemplate("Bett 102.1", "Station A", "Bett", 0, 1, 1, "Zimmer 102"),
                new IndustryWorkstationTemplate("Notfall", "Notfall", "Notfall", 3, 5, 7),
                new IndustryWorkstationTemplate("OP-Saal 1", "OP", "OP-Saal", 3, 4, 6)
            },
            TemplateWorkstationsSevenDays = true
        },
        new IndustryProfile
        {
            Id = OfficeId,
            DisplayName = "Büro / Dienstleistung",
            Description = "Für Büro- und Dienstleistungsbetriebe: Arbeitsplätze sind Teams, Arbeitsplätze, " +
                          "Besprechungsräume und Homeoffice. Produktionsmodule werden ausgeblendet; Planung, " +
                          "Arbeitszeit, Abwesenheiten und Auswertungen bleiben sichtbar.",
            WorkplacesLabel = "Arbeitsplätze & Teams",
            AreaLabel = "Abteilung / Standort",
            OperationsGroupTitle = "BETRIEB",
            ShowProductionModules = false,
            WorkstationTypes = new[] { "Team", "Arbeitsplatz", "Besprechungsraum", "Homeoffice" },
            DefaultQualifications = new[]
            {
                "Projektleitung", "Buchhaltung", "Personalwesen", "IT-Support", "Verkauf", "Empfang"
            },
            DefaultShifts = new[]
            {
                new IndustryShiftTemplate("Bürozeit", new TimeSpan(8, 0, 0), new TimeSpan(17, 0, 0), 60),
                new IndustryShiftTemplate("Frühdienst Büro", new TimeSpan(7, 0, 0), new TimeSpan(16, 0, 0), 60),
                new IndustryShiftTemplate("Spätdienst Büro", new TimeSpan(9, 0, 0), new TimeSpan(18, 0, 0), 60)
            },
            DefaultWorkstations = new[]
            {
                new IndustryWorkstationTemplate("Team Administration", "Büro", "Team", 2, 4, 8),
                new IndustryWorkstationTemplate("Empfang", "Büro", "Arbeitsplatz", 1, 1, 2, "Team Administration"),
                new IndustryWorkstationTemplate("Arbeitsplatz Administration 1", "Büro", "Arbeitsplatz", 1, 1, 1, "Team Administration"),
                new IndustryWorkstationTemplate("Besprechungsraum 1", "Büro", "Besprechungsraum", 0, 1, 10),
                new IndustryWorkstationTemplate("Homeoffice", "Remote", "Homeoffice", 0, 5, 20)
            }
        }
    };

    public static IndustryProfile Default => All[0];

    /// <summary>
    /// Löst eine gespeicherte Profilangabe (Id oder Anzeigename) auf.
    /// Unbekannte oder leere Werte fallen auf „Produktion“ zurück, damit
    /// bestehende Installationen unverändert weiterlaufen.
    /// </summary>
    public static IndustryProfile Resolve(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            foreach (var profile in All)
            {
                if (string.Equals(profile.Id, trimmed, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(profile.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
                    return profile;
            }
        }
        return Default;
    }

    /// <summary>Aktives Profil aus den gespeicherten Einstellungen.</summary>
    public static IndustryProfile Current => Resolve(AppSettingsService.Load().IndustryProfile);
}

public static class IndustryProfileService
{
    /// <summary>Assistent nur bei neuer Installation (Flag false); Bestand (null) gilt als eingerichtet.</summary>
    public static bool NeedsSetup(AppSettings settings) => settings.IndustrySetupCompleted == false;

    /// <summary>
    /// V16: Produktions-Demo-Daten nur, wenn die Einrichtung abgeschlossen
    /// ist und das Profil Produktion aktiv ist. Vor der Branchenwahl
    /// (frische Installation, Assistent offen) wird nichts geseedet.
    /// </summary>
    public static bool ShouldSeedProductionDemo(AppSettings settings) =>
        !NeedsSetup(settings) &&
        IndustryProfiles.Resolve(settings.IndustryProfile).Id == IndustryProfiles.ProductionId;

    /// <summary>
    /// Wechselt das aktive Branchenprofil sofort und speichert es. Nur Anzeige,
    /// Begriffe und Module ändern sich – keine Daten werden angefasst, der
    /// Wechsel ist jederzeit verlustfrei umkehrbar. Liefert das bisherige Profil.
    /// </summary>
    public static IndustryProfile SwitchProfile(IndustryProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var previous = IndustryProfiles.Current;
        AppSettingsService.Update(settings =>
        {
            settings.IndustryProfile = profile.Id;
            settings.IndustrySetupCompleted = true;
        });
        return previous;
    }

    /// <summary>Schliesst den Einrichtungs-Assistenten ab (Profil + optional Firmenname).</summary>
    public static void CompleteSetup(IndustryProfile profile, string? companyName)
    {
        ArgumentNullException.ThrowIfNull(profile);
        AppSettingsService.Update(settings =>
        {
            settings.IndustryProfile = profile.Id;
            settings.IndustrySetupCompleted = true;
            if (!string.IsNullOrWhiteSpace(companyName))
                settings.CompanyName = companyName.Trim();
        });
    }

    /// <summary>
    /// Legt fehlende Standard-Qualifikationen und Standard-Schichten des
    /// Profils an. Stationen/Arbeitsplätze werden seit V10 vom Nutzer selbst
    /// mit eigenen Vorgaben erstellt; Beispiel-Arbeitsplätze gibt es nur noch
    /// auf ausdrücklichen Wunsch (<paramref name="includeExampleWorkstations"/>).
    /// Vorhandene Datensätze bleiben unverändert, nichts wird gelöscht.
    /// </summary>
    public static IndustryTemplateResult ApplyTemplates(
        IndustryProfile profile, bool includeExampleWorkstations = false)
    {
        ArgumentNullException.ThrowIfNull(profile);

        using var db = new AppDbContext();
        var created = new List<string>();

        // V16: Eindeutigkeit pro Branche – gleiche Namen in anderen
        // Branchen blockieren die Vorlage nicht und werden nicht verändert.
        var existingQualifications = IndustryScope.Visible(db.Qualifications, profile.Id)
            .AsNoTracking()
            .Select(x => x.Name)
            .ToList()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var qualificationsCreated = 0;
        foreach (var name in profile.DefaultQualifications)
        {
            if (!existingQualifications.Add(name))
                continue;
            db.Qualifications.Add(new Qualification { Name = name, IndustryProfileId = profile.Id });
            qualificationsCreated++;
            created.Add(name);
        }

        var shiftsByName = IndustryScope.Visible(db.Shifts, profile.Id)
            .ToList()
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var shiftsCreated = 0;
        foreach (var template in profile.DefaultShifts)
        {
            if (shiftsByName.ContainsKey(template.Name))
                continue;
            var shift = new Shift
            {
                IndustryProfileId = profile.Id,
                Name = template.Name,
                StartTime = template.StartTime,
                EndTime = template.EndTime,
                BreakMinutes = template.BreakMinutes
            };
            db.Shifts.Add(shift);
            shiftsByName[template.Name] = shift;
            shiftsCreated++;
            created.Add(template.Name);
        }

        // Neue Schichten brauchen ihre Id für die Schichtregeln der Beispiel-Arbeitsplätze.
        db.SaveChanges();

        // Bestehende Arbeitsplätze (getrackt), damit Beispiel-Hierarchien auch
        // dann verknüpft werden, wenn Eltern/Kinder schon vorhanden sind.
        var workstationsByName = IndustryScope.Visible(db.Workstations, profile.Id)
            .ToList()
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var workstationsCreated = 0;
        var hierarchiesLinked = 0;
        foreach (var template in includeExampleWorkstations
                     ? profile.DefaultWorkstations
                     : Array.Empty<IndustryWorkstationTemplate>())
        {
            Workstation? parent = null;
            if (template.ParentName is not null)
                workstationsByName.TryGetValue(template.ParentName, out parent);

            if (workstationsByName.TryGetValue(template.Name, out var existing))
            {
                // Nur einordnen, wenn noch kein Eltern-Arbeitsplatz gesetzt ist;
                // eine bewusst gesetzte Hierarchie wird nie überschrieben.
                if (existing.ParentWorkstationId is null && parent is not null &&
                    !WorkstationHierarchy.WouldCreateCycle(
                        workstationsByName.Values.ToList(), existing.Id, parent.Id))
                {
                    existing.ParentWorkstationId = parent.Id;
                    hierarchiesLinked++;
                }
                continue;
            }

            var workstation = new Workstation
            {
                IndustryProfileId = profile.Id,
                Name = template.Name,
                Area = template.Area,
                Type = template.Type,
                ParentWorkstationId = parent?.Id,
                MinimumStaff = template.MinimumStaff,
                OptimalStaff = template.OptimalStaff,
                MaximumStaff = template.MaximumStaff,
                IsActive = true
            };
            db.Workstations.Add(workstation);
            db.SaveChanges();
            workstationsByName[template.Name] = workstation;

            foreach (var shiftTemplate in profile.DefaultShifts)
            {
                if (!shiftsByName.TryGetValue(shiftTemplate.Name, out var shift))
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
                    Saturday = profile.TemplateWorkstationsSevenDays,
                    Sunday = profile.TemplateWorkstationsSevenDays
                });
            }
            workstationsCreated++;
            created.Add(template.Name);
        }

        db.SaveChanges();
        return new IndustryTemplateResult(
            qualificationsCreated, shiftsCreated, workstationsCreated, created, hierarchiesLinked);
    }
}
