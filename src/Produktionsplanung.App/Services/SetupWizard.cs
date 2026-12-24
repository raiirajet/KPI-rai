using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;

namespace Produktionsplanung.App.Services;

/// <summary>
/// V11: Mehrschritt-Einrichtungs-Assistent. Alles Voreingestellte ist nur
/// ein Startwert und später änderbar. Die Übernahme ist idempotent:
/// Vorhandenes wird nie doppelt angelegt, Überspringen löscht nichts und
/// bestehende Stationen/Mitarbeitende werden nicht überschrieben.
/// </summary>

/// <summary>Editierbarer Schicht-Vorschlag im Assistenten (an/aus, Name, Zeiten).</summary>
public sealed class SetupShiftDraft
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = string.Empty;
    public string StartText { get; set; } = "07:00";
    public string EndText { get; set; } = "15:30";
    public int BreakMinutes { get; set; } = 30;

    /// <summary>Strenge HH:mm-Prüfung (00:00–23:59), keine Tages-/Sekunden-Angaben.</summary>
    public bool TryParseTimes(out TimeSpan start, out TimeSpan end)
    {
        start = default;
        end = default;
        return TryParseClock(StartText, out start) && TryParseClock(EndText, out end)
               && start != end;
    }

    public static bool TryParseClock(string? text, out TimeSpan value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var trimmed = text.Trim();
        return (TimeSpan.TryParseExact(trimmed, @"h\:mm",
                    System.Globalization.CultureInfo.InvariantCulture, out value) ||
                TimeSpan.TryParseExact(trimmed, @"hh\:mm",
                    System.Globalization.CultureInfo.InvariantCulture, out value))
               && value >= TimeSpan.Zero && value < TimeSpan.FromDays(1);
    }
}

/// <summary>Editierbarer Qualifikations-Vorschlag im Assistenten.</summary>
public sealed class SetupQualificationDraft
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = string.Empty;
}

/// <summary>Eine im Assistenten selbst erstellte Station/Linie/ein Team (kompakt).</summary>
public sealed class SetupStationDraft
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int UnitCount { get; set; }
    public int SubUnitCountPerUnit { get; set; }
    public int MinimumStaff { get; set; } = 1;
    public int OptimalStaff { get; set; } = 2;
}

/// <summary>Regel-Standards, die der Assistent für neue Stationen voreinstellt.</summary>
public sealed class SetupRulesDraft
{
    public bool RequiresOnCall { get; set; }
    public double RestHours { get; set; } = 11;
    public bool MinimumStaffCritical { get; set; } = true;
    public bool RequiresHandover { get; set; }
    // V13: Feiertagsregion und Firmenfarbe gleich mit voreinstellen.
    public string HolidayRegion { get; set; } = "CH";
    public string AccentColor { get; set; } = "#2563EB";
}

/// <summary>Gesamter Entwurf des Assistenten (alle Schritte).</summary>
public sealed class SetupWizardDraft
{
    public required IndustryProfile Profile { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public List<SetupShiftDraft> Shifts { get; } = new();
    public List<SetupQualificationDraft> Qualifications { get; } = new();
    public List<SetupStationDraft> Stations { get; } = new();
    public SetupRulesDraft Rules { get; } = new();
    /// <summary>Ein Name pro Zeile („Vorname Nachname“), optional.</summary>
    public string EmployeeNamesText { get; set; } = string.Empty;

    // V16: übersprungene Schritte werden weder in der Zusammenfassung
    // gezählt noch übernommen (früher erst beim Fertig-Klick geleert).
    public bool SkipShifts { get; set; }
    public bool SkipQualifications { get; set; }
    public bool SkipStations { get; set; }
    public bool SkipRules { get; set; }
    public bool SkipEmployees { get; set; }

    /// <summary>
    /// Startwerte je Branche: Schicht- und Qualifikations-Vorschläge als
    /// editierbare Liste (keine festen Vorlagen), Regel-Standards aus den
    /// gespeicherten Einstellungen.
    /// </summary>
    public static SetupWizardDraft CreateDefault(IndustryProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var settings = AppSettingsService.Load();
        var draft = new SetupWizardDraft
        {
            Profile = profile,
            CompanyName = string.Equals(settings.CompanyName, "SolutionCompakt",
                StringComparison.OrdinalIgnoreCase) ? string.Empty : settings.CompanyName,
            SiteName = settings.SiteName
        };
        draft.Rules.RequiresOnCall = settings.DefaultRequiresOnCall ||
            profile.Id == IndustryProfiles.HospitalId;
        draft.Rules.RestHours = settings.DefaultRestHours;
        draft.Rules.MinimumStaffCritical = settings.DefaultMinimumStaffCritical;
        draft.Rules.HolidayRegion = settings.HolidayRegion;
        draft.Rules.AccentColor = settings.AccentColor;
        draft.Rules.RequiresHandover = settings.DefaultRequiresHandover ||
            profile.Id == IndustryProfiles.HospitalId;
        draft.RefreshSuggestions(profile);
        return draft;
    }

    /// <summary>
    /// Vorschläge auf die gewählte Branche setzen. Bereits eingegebene
    /// Stationen/Mitarbeitende und Regel-Einstellungen bleiben erhalten.
    /// </summary>
    public void RefreshSuggestions(IndustryProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Profile = profile;
        Shifts.Clear();
        foreach (var shift in profile.DefaultShifts)
        {
            Shifts.Add(new SetupShiftDraft
            {
                Name = shift.Name,
                StartText = shift.StartTime.ToString(@"hh\:mm"),
                EndText = shift.EndTime.ToString(@"hh\:mm"),
                BreakMinutes = shift.BreakMinutes
            });
        }
        Qualifications.Clear();
        foreach (var name in profile.DefaultQualifications)
            Qualifications.Add(new SetupQualificationDraft { Name = name });
    }

    public IReadOnlyList<string> EmployeeNames => EmployeeNamesText
        .Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x.Trim())
        .Where(x => x.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>Kurze Zusammenfassung für den letzten Schritt.</summary>
    public string SummaryText
    {
        get
        {
            var stations = SkipStations
                ? new List<SetupStationDraft>()
                : Stations.Where(x => !string.IsNullOrWhiteSpace(x.Name)).ToList();
            return
                $"Branche: {Profile.DisplayName}\n" +
                $"Firma: {(string.IsNullOrWhiteSpace(CompanyName) ? "—" : CompanyName.Trim())}" +
                $"{(string.IsNullOrWhiteSpace(SiteName) ? string.Empty : $" · {SiteName.Trim()}")}\n" +
                $"Schichten: {(SkipShifts ? "übersprungen" : Shifts.Count(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Name)) + " aktiv")}\n" +
                $"Qualifikationen: {(SkipQualifications ? "übersprungen" : Qualifications.Count(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Name)).ToString())}\n" +
                $"{StationSetup.RootLabel(Profile.Id)}en: {stations.Count}" +
                (stations.Count > 0
                    ? $" ({string.Join(", ", stations.Select(x => x.Name.Trim()))})"
                    : string.Empty) + "\n" +
                (SkipRules
                    ? "Regeln: übersprungen (bisherige Standards bleiben)\n"
                    : $"Regeln: Pikett {(Rules.RequiresOnCall && Profile.Id == IndustryProfiles.HospitalId ? "ja" : "nein")} · Ruhezeit {IndustryScope.FiniteOr(Rules.RestHours, 11):0.#} h · " +
                      $"Mindestbesetzung {(Rules.MinimumStaffCritical ? "kritisch" : "Warnung")} · " +
                      $"Übergabe {(Rules.RequiresHandover ? "ja" : "nein")} · Feiertage {HolidayCalendar.Resolve(Rules.HolidayRegion).DisplayName} · Firmenfarbe {Rules.AccentColor}\n") +
                $"Mitarbeitende: {(SkipEmployees ? "übersprungen" : EmployeeNames.Count + " neu erfasst")}\n\n" +
                "Vorhandene Einträge werden nicht doppelt angelegt und nichts wird gelöscht. " +
                "Alles bleibt später in den Einstellungen und Stammdaten änderbar.";
        }
    }
}

public sealed record SetupWizardResult(
    int ShiftsCreated, int QualificationsCreated, int StationsCreated,
    int SubUnitsCreated, int EmployeesCreated, IReadOnlyList<string> Skipped)
{
    public string Summary =>
        $"Einrichtung abgeschlossen: {ShiftsCreated} Schicht(en), " +
        $"{QualificationsCreated} Qualifikation(en), {StationsCreated} Station(en) " +
        $"mit {SubUnitsCreated} Untereinheit(en) und {EmployeesCreated} Mitarbeitende neu angelegt." +
        (Skipped.Count > 0
            ? $" Bereits vorhanden und unverändert übernommen: {string.Join(", ", Skipped)}."
            : string.Empty);
}

public static class SetupWizardService
{
    /// <summary>
    /// Übernimmt den Entwurf idempotent in die Datenbank und schliesst die
    /// Einrichtung ab (Profil, Firma, Regel-Standards). Bestehende Stationen
    /// und Mitarbeitende bleiben unverändert; bei Schichten werden die im
    /// Assistenten ausdrücklich gesetzten Zeiten übernommen.
    /// </summary>
    public static SetupWizardResult Apply(SetupWizardDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var profile = draft.Profile;
        var skipped = new List<string>();

        using var db = new AppDbContext();

        // Schichten: fehlende anlegen, Zeiten der aktivierten übernehmen.
        // V16: nur die gewählte Branche betrachten/stempeln.
        var shiftsByName = IndustryScope.Visible(db.Shifts, profile.Id).ToList()
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var shiftsCreated = 0;
        var enabledShifts = new List<Shift>();
        foreach (var shiftDraft in (draft.SkipShifts
                     ? Enumerable.Empty<SetupShiftDraft>() : draft.Shifts).Where(x =>
                     x.Enabled && !string.IsNullOrWhiteSpace(x.Name)))
        {
            if (!shiftDraft.TryParseTimes(out var start, out var end))
                continue;
            var name = shiftDraft.Name.Trim();
            if (shiftsByName.TryGetValue(name, out var existing))
            {
                existing.StartTime = start;
                existing.EndTime = end;
                existing.BreakMinutes = Math.Clamp(shiftDraft.BreakMinutes, 0, 240);
                enabledShifts.Add(existing);
                continue;
            }
            var shift = new Shift
            {
                IndustryProfileId = profile.Id,
                Name = name, StartTime = start, EndTime = end,
                BreakMinutes = Math.Clamp(shiftDraft.BreakMinutes, 0, 240)
            };
            db.Shifts.Add(shift);
            shiftsByName[name] = shift;
            enabledShifts.Add(shift);
            shiftsCreated++;
        }

        // Qualifikationen: nur fehlende anlegen.
        var existingQualifications = IndustryScope.Visible(db.Qualifications, profile.Id).AsNoTracking()
            .Select(x => x.Name).ToList()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var qualificationsCreated = 0;
        foreach (var qualification in (draft.SkipQualifications
                     ? Enumerable.Empty<SetupQualificationDraft>() : draft.Qualifications).Where(x =>
                     x.Enabled && !string.IsNullOrWhiteSpace(x.Name)))
        {
            var name = qualification.Name.Trim();
            if (!existingQualifications.Add(name))
                continue;
            db.Qualifications.Add(new Qualification { Name = name, IndustryProfileId = profile.Id });
            qualificationsCreated++;
        }
        db.SaveChanges();

        // Stationen selbst erstellt: vorhandene Namen nie überschreiben.
        var workstations = IndustryScope.Visible(db.Workstations, profile.Id).ToList();
        var stationsCreated = 0;
        var subUnitsCreated = 0;
        var structureDefaults = StationSetup.DefaultStructure(profile.Id);
        var rootType = StationSetup.RootLabel(profile.Id);
        foreach (var stationDraft in (draft.SkipStations
                     ? Enumerable.Empty<SetupStationDraft>() : draft.Stations).Where(x =>
                     !string.IsNullOrWhiteSpace(x.Name)))
        {
            var name = stationDraft.Name.Trim();
            if (workstations.Any(x => string.Equals(
                    x.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            {
                skipped.Add(name);
                continue;
            }
            var code = stationDraft.Code.Trim();
            if (code.Length > 0 && workstations.Any(x => string.Equals(
                    x.Code.Trim(), code, StringComparison.OrdinalIgnoreCase)))
                code = string.Empty; // Kurzcode doppelt: Station trotzdem anlegen.

            var station = new Workstation
            {
                IndustryProfileId = profile.Id,
                Name = name,
                Code = code,
                // Bereich ist ein Wert, kein Feld-Label (V16): Standort oder Branche.
                Area = string.IsNullOrWhiteSpace(draft.SiteName)
                    ? profile.DisplayName
                    : draft.SiteName.Trim(),
                Type = rootType,
                MinimumStaff = Math.Max(0, stationDraft.MinimumStaff),
                OptimalStaff = Math.Max(Math.Max(0, stationDraft.MinimumStaff),
                    stationDraft.OptimalStaff),
                MaximumStaff = Math.Max(Math.Max(0, stationDraft.OptimalStaff),
                    stationDraft.MinimumStaff),
                IsActive = true,
                RequiresOnCall = !draft.SkipRules && draft.Rules.RequiresOnCall &&
                                 profile.Id == IndustryProfiles.HospitalId,
                RestHours = Math.Clamp(IndustryScope.FiniteOr(draft.Rules.RestHours, 11), 0, 24),
                MinimumStaffCritical = draft.Rules.MinimumStaffCritical,
                RequiresHandover = !draft.SkipRules && draft.Rules.RequiresHandover,
                OperatingDaysMask = profile.Id == IndustryProfiles.HospitalId
                    ? StationSetup.AllDaysMask
                    : StationSetup.WeekdaysMask,
                SortOrder = workstations.Count(x => x.ParentWorkstationId is null)
            };
            if (station.RequiresOnCall)
            {
                station.OnCallShiftId = enabledShifts
                    .FirstOrDefault(x => x.Name.Contains("Pikett",
                        StringComparison.OrdinalIgnoreCase))?.Id;
            }
            db.Workstations.Add(station);
            db.SaveChanges();
            workstations.Add(station);
            stationsCreated++;

            // Struktur (Zimmer/Betten bzw. Untereinheiten) nach Muster,
            // Duplikate werden übersprungen (V10-Logik).
            var preview = StationSetup.BuildStructure(name,
                structureDefaults with
                {
                    UnitCount = Math.Clamp(stationDraft.UnitCount, 0, 200),
                    SubUnitCountPerUnit = Math.Clamp(
                        stationDraft.SubUnitCountPerUnit, 0, 50)
                },
                workstations.Select(x => x.Name));
            foreach (var unit in preview.Units)
            {
                var unitEntity = new Workstation
                {
                    IndustryProfileId = profile.Id,
                    Name = unit.Name, Type = unit.Type, Area = name,
                    ParentWorkstationId = station.Id, IsActive = true,
                    MinimumStaff = 0, OptimalStaff = 1, MaximumStaff = 2
                };
                db.Workstations.Add(unitEntity);
                db.SaveChanges();
                workstations.Add(unitEntity);
                subUnitsCreated++;
                foreach (var child in unit.Children)
                {
                    var childEntity = new Workstation
                    {
                        IndustryProfileId = profile.Id,
                        Name = child.Name, Type = child.Type, Area = name,
                        ParentWorkstationId = unitEntity.Id, IsActive = true,
                        MinimumStaff = 0, OptimalStaff = 1, MaximumStaff = 1
                    };
                    db.Workstations.Add(childEntity);
                    workstations.Add(childEntity);
                    subUnitsCreated++;
                }
            }
            db.SaveChanges();

            // Schichtregeln: aktivierte Schichten an den Betriebstagen freigeben;
            // Pikett ist keine normale Besetzung (V16).
            foreach (var shift in enabledShifts.Where(x => !IndustryRules.IsOnCallShift(x.Name)))
            {
                if (db.WorkstationShiftRules.Any(x =>
                        x.WorkstationId == station.Id && x.ShiftId == shift.Id))
                    continue;
                var sevenDays = profile.Id == IndustryProfiles.HospitalId;
                db.WorkstationShiftRules.Add(new WorkstationShiftRule
                {
                    WorkstationId = station.Id, ShiftId = shift.Id,
                    Monday = true, Tuesday = true, Wednesday = true,
                    Thursday = true, Friday = true,
                    Saturday = sevenDays, Sunday = sevenDays
                });
            }
            db.SaveChanges();
        }

        // Mitarbeitende optional schnell erfassen (Name pro Zeile).
        var existingEmployeeRows = db.Employees.AsNoTracking()
            .Select(x => new { x.FirstName, x.LastName, x.PersonnelNumber }).ToList();
        var existingEmployees = existingEmployeeRows
            .Select(x => x.FirstName + " " + x.LastName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Personalnummer ist eindeutig: fortlaufend ab der höchsten
        // vorhandenen Nummer vergeben, Kollisionen überspringen.
        var usedPersonnelNumbers = existingEmployeeRows
            .Select(x => x.PersonnelNumber)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextPersonnelNumber = existingEmployeeRows
            .Select(x => int.TryParse(x.PersonnelNumber, out var number) ? number : 0)
            .DefaultIfEmpty(1000).Max();
        var employeesCreated = 0;
        foreach (var fullName in draft.SkipEmployees
                     ? Enumerable.Empty<string>() : draft.EmployeeNames)
        {
            if (!existingEmployees.Add(fullName))
            {
                skipped.Add(fullName);
                continue;
            }
            var parts = fullName.Split(' ', 2,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string personnelNumber;
            do
            {
                nextPersonnelNumber++;
                personnelNumber = nextPersonnelNumber.ToString();
            } while (!usedPersonnelNumbers.Add(personnelNumber));
            db.Employees.Add(new Employee
            {
                PersonnelNumber = personnelNumber,
                FirstName = parts[0],
                LastName = parts.Length > 1 ? parts[1] : string.Empty,
                // Standard-Abteilung folgt der Branche, nicht immer Produktion.
                Department = profile.Id switch
                {
                    IndustryProfiles.HospitalId => "Pflege",
                    IndustryProfiles.OfficeId => "Büro",
                    _ => "Produktion"
                },
                IsActive = true
            });
            employeesCreated++;
        }
        db.SaveChanges();

        // Profil, Firma und Regel-Standards speichern; Einrichtung abschliessen.
        AppSettingsService.Update(settings =>
        {
            settings.IndustryProfile = profile.Id;
            settings.IndustrySetupCompleted = true;
            if (!string.IsNullOrWhiteSpace(draft.CompanyName))
                settings.CompanyName = draft.CompanyName.Trim();
            if (!string.IsNullOrWhiteSpace(draft.SiteName))
                settings.SiteName = draft.SiteName.Trim();
            if (!draft.SkipRules)
            {
                settings.DefaultRequiresOnCall = draft.Rules.RequiresOnCall &&
                    profile.Id == IndustryProfiles.HospitalId;
                settings.DefaultRestHours =
                    Math.Clamp(IndustryScope.FiniteOr(draft.Rules.RestHours, 11), 0, 24);
                settings.DefaultMinimumStaffCritical = draft.Rules.MinimumStaffCritical;
                settings.DefaultRequiresHandover = draft.Rules.RequiresHandover;
                settings.HolidayRegion = HolidayCalendar.Resolve(draft.Rules.HolidayRegion).Id;
                settings.AccentColor = ThemeService.NormalizeHex(draft.Rules.AccentColor);
            }
        });

        return new SetupWizardResult(
            shiftsCreated, qualificationsCreated, stationsCreated,
            subUnitsCreated, employeesCreated, skipped);
    }
}
