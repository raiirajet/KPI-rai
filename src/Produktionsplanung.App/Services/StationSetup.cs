using System.Text.Json;
using Produktionsplanung.App.Models;

namespace Produktionsplanung.App.Services;

/// <summary>
/// V10: Stationen (Linien/Teams) werden vom Nutzer selbst erstellt und mit
/// eigenen Vorgaben versehen – keine festen Beispiel-Vorlagen. Diese Klasse
/// enthält die reine, testbare Logik: Struktur-Generierung (Zimmer/Betten
/// bzw. Untereinheiten nach Namensmuster), Besetzungs-Vorgaben pro Schicht
/// und Qualifikation, Betriebstage, Validierung und Kopieren von Vorgaben.
/// </summary>

/// <summary>Besetzungs-Vorgabe einer Station für eine Schicht (Früh/Spät/Nacht …).</summary>
public sealed record StationShiftRequirement(
    int ShiftId, string ShiftName, int MinimumStaff, int OptimalStaff, int MaximumStaff);

/// <summary>Mindestanzahl einer Qualifikation auf der Station.</summary>
public sealed record StationQualificationRequirement(
    int QualificationId, string QualificationName, int MinimumCount);

/// <summary>Alle strukturierten Vorgaben einer Station (als JSON in der DB).</summary>
public sealed record StationRequirements(
    IReadOnlyList<StationShiftRequirement> Shifts,
    IReadOnlyList<StationQualificationRequirement> Qualifications)
{
    public static StationRequirements Empty { get; } =
        new(Array.Empty<StationShiftRequirement>(), Array.Empty<StationQualificationRequirement>());
}

/// <summary>
/// Wunsch-Struktur beim Erstellen: Anzahl Untereinheiten (Zimmer/Maschinen/
/// Arbeitsplätze) und optional Unter-Untereinheiten je Einheit (Betten).
/// Namensmuster dürfen {n} (laufende Nummer), {zimmer}/{einheit} (Nummer der
/// übergeordneten Einheit) und {station} enthalten.
/// </summary>
public sealed record StationStructureOptions(
    int UnitCount,
    string UnitNamePattern,
    string UnitType,
    int UnitStartNumber,
    int SubUnitCountPerUnit,
    string SubUnitNamePattern,
    string SubUnitType);

/// <summary>Eine zu erzeugende Untereinheit (rekursiv, z. B. Zimmer mit Betten).</summary>
public sealed record StationChildSpec(
    string Name, string Type, IReadOnlyList<StationChildSpec> Children);

public sealed record StationStructurePreview(
    IReadOnlyList<StationChildSpec> Units,
    IReadOnlyList<string> SkippedDuplicates)
{
    public int TotalCount => Units.Sum(CountRecursive);
    private static int CountRecursive(StationChildSpec spec) =>
        1 + spec.Children.Sum(CountRecursive);

    public string Summary => Units.Count == 0
        ? "Keine Untereinheiten – die Station wird ohne Struktur angelegt."
        : $"{TotalCount} Untereinheit(en) werden angelegt: " +
          string.Join(", ", Units.Select(u => u.Children.Count == 0
              ? u.Name
              : $"{u.Name} ({string.Join(", ", u.Children.Select(c => c.Name))})")) +
          (SkippedDuplicates.Count > 0
              ? $". Übersprungen (Name existiert bereits): {string.Join(", ", SkippedDuplicates)}."
              : ".");
}

public static class StationSetup
{
    /// <summary>Farbvorschläge für Stationen (Planung/Dashboard), freie Eingabe bleibt möglich.</summary>
    public static IReadOnlyList<string> ColorPalette { get; } = new[]
    {
        "#2563EB", "#059669", "#D97706", "#DC2626", "#7C3AED",
        "#0891B2", "#DB2777", "#65A30D", "#475569", "#B45309"
    };

    // Betriebstage als Bitmaske: Mo=1, Di=2, Mi=4, Do=8, Fr=16, Sa=32, So=64.
    public const int AllDaysMask = 127;
    public const int WeekdaysMask = 31;

    public static int DayBit(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => 1,
        DayOfWeek.Tuesday => 2,
        DayOfWeek.Wednesday => 4,
        DayOfWeek.Thursday => 8,
        DayOfWeek.Friday => 16,
        DayOfWeek.Saturday => 32,
        DayOfWeek.Sunday => 64,
        _ => 0
    };

    public static bool IsOperatingDay(int mask, DayOfWeek day) =>
        mask <= 0 || (mask & DayBit(day)) != 0;

    public static string OperatingDaysText(int mask)
    {
        if (mask <= 0 || mask >= AllDaysMask) return "7 Tage";
        if (mask == WeekdaysMask) return "Mo–Fr";
        var names = new[] { "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So" };
        var days = new[]
        {
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
            DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
        };
        return string.Join(", ", days.Where(d => IsOperatingDay(mask, d))
            .Select(d => names[Array.IndexOf(days, d)]));
    }

    /// <summary>Profilabhängige Startwerte für die Struktur-Generierung (nur Muster, keine festen Daten).</summary>
    public static StationStructureOptions DefaultStructure(string profileId) =>
        IndustryProfiles.Resolve(profileId).Id switch
        {
            IndustryProfiles.HospitalId => new StationStructureOptions(
                0, "Zimmer {n}", "Zimmer", 101, 0, "Bett {zimmer}.{n}", "Bett"),
            IndustryProfiles.OfficeId => new StationStructureOptions(
                0, "Arbeitsplatz {n}", "Arbeitsplatz", 1, 0, "", "Arbeitsplatz"),
            _ => new StationStructureOptions(
                0, "Maschine {n}", "Maschine", 1, 0, "", "Arbeitsplatz")
        };

    /// <summary>Bezeichnung der obersten Ebene je Profil (Station/Linie/Team).</summary>
    public static string RootLabel(string profileId) =>
        IndustryProfiles.Resolve(profileId).Id switch
        {
            IndustryProfiles.HospitalId => "Station",
            IndustryProfiles.OfficeId => "Team",
            _ => "Linie"
        };

    private static string ApplyPattern(string pattern, int number, int unitNumber, string stationName) =>
        pattern
            .Replace("{zimmer}", unitNumber.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{einheit}", unitNumber.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{station}", stationName, StringComparison.OrdinalIgnoreCase)
            .Replace("{n}", number.ToString(), StringComparison.OrdinalIgnoreCase)
            .Trim();

    /// <summary>
    /// Erzeugt die Vorschau der Untereinheiten. Namen, die bereits existieren
    /// (oder doppelt erzeugt würden), werden übersprungen und gemeldet –
    /// es entstehen nie Duplikate.
    /// </summary>
    public static StationStructurePreview BuildStructure(
        string stationName,
        StationStructureOptions options,
        IEnumerable<string> existingNames)
    {
        var taken = existingNames
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        var units = new List<StationChildSpec>();

        var unitCount = Math.Clamp(options.UnitCount, 0, 200);
        var subCount = Math.Clamp(options.SubUnitCountPerUnit, 0, 50);
        for (var i = 0; i < unitCount; i++)
        {
            var unitNumber = options.UnitStartNumber + i;
            var unitName = ApplyPattern(
                string.IsNullOrWhiteSpace(options.UnitNamePattern) ? "Einheit {n}" : options.UnitNamePattern,
                unitNumber, unitNumber, stationName);
            if (string.IsNullOrWhiteSpace(unitName) || !taken.Add(unitName))
            {
                skipped.Add(unitName);
                continue;
            }

            var children = new List<StationChildSpec>();
            for (var j = 1; j <= subCount; j++)
            {
                // V16: neutrales Muster als Fallback – kein „Bett“ ausserhalb Spital.
                var subName = ApplyPattern(
                    string.IsNullOrWhiteSpace(options.SubUnitNamePattern) ? "Untereinheit {einheit}.{n}" : options.SubUnitNamePattern,
                    j, unitNumber, stationName);
                if (string.IsNullOrWhiteSpace(subName) || !taken.Add(subName))
                {
                    skipped.Add(subName);
                    continue;
                }
                children.Add(new StationChildSpec(
                    subName,
                    string.IsNullOrWhiteSpace(options.SubUnitType) ? "Arbeitsplatz" : options.SubUnitType.Trim(),
                    Array.Empty<StationChildSpec>()));
            }

            units.Add(new StationChildSpec(
                unitName,
                string.IsNullOrWhiteSpace(options.UnitType) ? "Arbeitsplatz" : options.UnitType.Trim(),
                children));
        }

        return new StationStructurePreview(units, skipped);
    }

    /// <summary>
    /// Validiert Name/Kurzcode einer Station: Name Pflicht und eindeutig,
    /// Kurzcode optional aber eindeutig. Liefert eine deutsche Meldung oder null.
    /// </summary>
    public static string? ValidateIdentity(
        string? name, string? code,
        IEnumerable<Workstation> existing, int? excludeWorkstationId)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Bitte einen Namen für die Station eingeben.";
        var others = existing.Where(x => x.Id != excludeWorkstationId).ToList();
        if (others.Any(x => string.Equals(x.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)))
            return $"Es gibt bereits einen Arbeitsplatz mit dem Namen „{name.Trim()}“. Bitte einen anderen Namen wählen.";
        if (!string.IsNullOrWhiteSpace(code) &&
            others.Any(x => string.Equals(x.Code.Trim(), code.Trim(), StringComparison.OrdinalIgnoreCase)))
            return $"Der Kurzcode „{code.Trim()}“ ist bereits vergeben. Bitte einen anderen Kurzcode wählen.";
        return null;
    }

    public static string SerializeRequirements(StationRequirements requirements)
    {
        var clean = new StationRequirements(
            requirements.Shifts
                .Where(x => x.MinimumStaff > 0 || x.OptimalStaff > 0 || x.MaximumStaff > 0)
                .ToList(),
            requirements.Qualifications
                .Where(x => x.MinimumCount > 0)
                .ToList());
        return clean.Shifts.Count == 0 && clean.Qualifications.Count == 0
            ? string.Empty
            : JsonSerializer.Serialize(clean);
    }

    public static StationRequirements ParseRequirements(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return StationRequirements.Empty;
        try
        {
            var parsed = JsonSerializer.Deserialize<StationRequirements>(json);
            return parsed is null
                ? StationRequirements.Empty
                : new StationRequirements(
                    parsed.Shifts ?? Array.Empty<StationShiftRequirement>(),
                    parsed.Qualifications ?? Array.Empty<StationQualificationRequirement>());
        }
        catch (JsonException)
        {
            // Beschädigte Vorgaben dürfen die App nie blockieren.
            return StationRequirements.Empty;
        }
    }

    /// <summary>
    /// Übernimmt alle Vorgaben einer bestehenden Station als Startwert
    /// (danach frei änderbar). Name, Kurzcode und Hierarchie werden bewusst
    /// nicht kopiert.
    /// </summary>
    public static void CopySettings(Workstation source, Workstation target)
    {
        target.Area = source.Area;
        target.Type = source.Type;
        target.Color = source.Color;
        target.Location = source.Location;
        target.Notes = source.Notes;
        target.MinimumStaff = source.MinimumStaff;
        target.OptimalStaff = source.OptimalStaff;
        target.MaximumStaff = source.MaximumStaff;
        target.RequiredQualificationId = source.RequiredQualificationId;
        target.RequiredQualificationLevel = source.RequiredQualificationLevel;
        target.ResponsibleEmployeeId = source.ResponsibleEmployeeId;
        target.DeputyEmployeeId = source.DeputyEmployeeId;
        target.RequiresOnCall = source.RequiresOnCall;
        target.OnCallShiftId = source.OnCallShiftId;
        target.RestHours = source.RestHours;
        target.MinimumStaffCritical = source.MinimumStaffCritical;
        target.RequiresHandover = source.RequiresHandover;
        target.ShowInPlanning = source.ShowInPlanning;
        target.OperatingDaysMask = source.OperatingDaysMask;
        target.StaffingRequirementsJson = source.StaffingRequirementsJson;
        target.IndustryProfileId = source.IndustryProfileId;
    }

    /// <summary>Eindeutiger Name für ein Duplikat („Station A (Kopie)“, „… (Kopie 2)“).</summary>
    public static string UniqueCopyName(string name, IEnumerable<string> existingNames)
    {
        var taken = existingNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = $"{name} (Kopie)";
        var counter = 2;
        while (taken.Contains(candidate))
            candidate = $"{name} (Kopie {counter++})";
        return candidate;
    }

    /// <summary>
    /// Mindestbesetzung einer Station für eine bestimmte Schicht aus den
    /// Vorgaben; ohne Schicht-Vorgabe gilt die allgemeine Mindestbesetzung.
    /// </summary>
    /// <summary>
    /// V16: Schicht-Schnellwahl (1-/2-/3-Schicht) folgt den Vorlagen der
    /// Branche statt der Startzeit-Sortierung. Pikett/Bereitschaft zählt
    /// nie als normale Besetzung. Fehlen Vorlagen-Namen (eigene Schichten),
    /// gelten die vorhandenen Nicht-Pikett-Schichten in Listenreihenfolge.
    /// </summary>
    public static IReadOnlyList<string> SelectPresetShiftNames(
        string profileId, int count, IEnumerable<string> availableNames)
    {
        var available = availableNames
            .Where(x => !string.IsNullOrWhiteSpace(x) && !IndustryRules.IsOnCallShift(x))
            .ToList();
        var templates = IndustryProfiles.Resolve(profileId).DefaultShifts
            .Select(x => x.Name)
            .Where(name => available.Any(x =>
                string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var ordered = templates.Count > 0
            ? templates.Concat(available.Where(x => !templates.Any(t =>
                string.Equals(t, x, StringComparison.OrdinalIgnoreCase)))).ToList()
            : available;
        return ordered.Take(Math.Clamp(count, 0, ordered.Count)).ToList();
    }

    /// <summary>Schichten, die eine neue Station der Branche standardmässig freigibt.</summary>
    public static IReadOnlyList<string> DefaultStationShiftNames(
        string profileId, IEnumerable<string> availableNames) =>
        SelectPresetShiftNames(profileId, int.MaxValue, availableNames);

    public static int MinimumStaffForShift(Workstation station, int? shiftId)
    {
        if (shiftId is int id)
        {
            var requirement = ParseRequirements(station.StaffingRequirementsJson).Shifts
                .FirstOrDefault(x => x.ShiftId == id);
            if (requirement is not null)
                return requirement.MinimumStaff;
        }
        return station.MinimumStaff;
    }
}
