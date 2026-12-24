using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;

namespace Produktionsplanung.App.Services;

/// <summary>
/// V16 „Branchen sauber trennen“: Qualifikationen, Schichten und
/// Arbeitsplätze tragen eine Branchenzugehörigkeit
/// (<c>IndustryProfileId</c>: produktion / spital / buero / alle).
/// Sichtbar in einer Branche ist nur, was zu dieser Branche gehört oder
/// ausdrücklich für „alle Branchen“ freigegeben ist. Datensätze ohne
/// Zuordnung (null, Altbestand vor der Migration) gelten als sichtbar,
/// damit nichts verschwindet, bevor die Migration gelaufen ist.
/// Die Migration ordnet Altbestand einmalig zu und löscht nie etwas.
/// </summary>
public static class IndustryScope
{
    /// <summary>Zuordnung „in allen Branchen sichtbar“.</summary>
    public const string AllId = "alle";

    public static string CurrentId => IndustryProfiles.Current.Id;

    /// <summary>Normalisiert eine Zuordnung; unbekannt/leer ergibt null.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim().ToLowerInvariant();
        return trimmed is IndustryProfiles.ProductionId or IndustryProfiles.HospitalId
            or IndustryProfiles.OfficeId or AllId
            ? trimmed
            : null;
    }

    public static bool IsValid(string? value) => Normalize(value) is not null;

    /// <summary>Sichtbar = eigene Branche, „alle“ oder noch nicht zugeordnet.</summary>
    public static bool IsVisible(string? entityProfileId, string? activeProfileId)
    {
        var entity = Normalize(entityProfileId);
        if (entity is null || entity == AllId)
            return true;
        return entity == IndustryProfiles.Resolve(activeProfileId).Id;
    }

    public static bool IsVisible(string? entityProfileId) =>
        IsVisible(entityProfileId, CurrentId);

    public static bool IsVisible(Qualification? entity) =>
        entity is null || IsVisible(entity.IndustryProfileId);
    public static bool IsVisible(Shift? entity) =>
        entity is null || IsVisible(entity.IndustryProfileId);
    public static bool IsVisible(Workstation? entity) =>
        entity is null || IsVisible(entity.IndustryProfileId);

    // ---- EF-Abfragen (serverseitig übersetzbar) ----

    public static IQueryable<Qualification> Visible(
        IQueryable<Qualification> query, string? activeProfileId = null)
    {
        var active = IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id;
        return query.Where(x => x.IndustryProfileId == null ||
                                x.IndustryProfileId == AllId ||
                                x.IndustryProfileId == active);
    }

    public static IQueryable<Shift> Visible(
        IQueryable<Shift> query, string? activeProfileId = null)
    {
        var active = IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id;
        return query.Where(x => x.IndustryProfileId == null ||
                                x.IndustryProfileId == AllId ||
                                x.IndustryProfileId == active);
    }

    public static IQueryable<Workstation> Visible(
        IQueryable<Workstation> query, string? activeProfileId = null)
    {
        var active = IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id;
        return query.Where(x => x.IndustryProfileId == null ||
                                x.IndustryProfileId == AllId ||
                                x.IndustryProfileId == active);
    }

    // ---- In-Memory-Listen (z. B. aus Include-Navigationen) ----

    public static List<Qualification> Visible(
        IEnumerable<Qualification> items, string? activeProfileId = null) =>
        items.Where(x => IsVisible(x.IndustryProfileId, activeProfileId ?? CurrentId)).ToList();

    public static List<Shift> Visible(
        IEnumerable<Shift> items, string? activeProfileId = null) =>
        items.Where(x => IsVisible(x.IndustryProfileId, activeProfileId ?? CurrentId)).ToList();

    public static List<Workstation> Visible(
        IEnumerable<Workstation> items, string? activeProfileId = null) =>
        items.Where(x => IsVisible(x.IndustryProfileId, activeProfileId ?? CurrentId)).ToList();

    /// <summary>Stempelt neue Datensätze mit der aktiven Branche (nur wenn leer).</summary>
    public static Qualification Stamp(Qualification entity, string? profileId = null)
    {
        entity.IndustryProfileId ??= Normalize(profileId) ?? CurrentId;
        return entity;
    }

    public static Shift Stamp(Shift entity, string? profileId = null)
    {
        entity.IndustryProfileId ??= Normalize(profileId) ?? CurrentId;
        return entity;
    }

    public static Workstation Stamp(Workstation entity, string? profileId = null)
    {
        entity.IndustryProfileId ??= Normalize(profileId) ?? CurrentId;
        return entity;
    }

    // ---- Zuordnung von Altbestand (Migration) ----

    // Demo-Daten des früheren Produktions-Seeders gehören zu „Produktion“.
    private static readonly HashSet<string> DemoQualificationNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Linie 1", "Linie 2", "Verpackung", "Qualitätskontrolle", "Anlagenführer"
    };

    private static readonly HashSet<string> DemoWorkstationNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Linie 1", "Linie 2", "Verpackung", "Qualitätskontrolle"
    };

    private static string? TemplateOwner(
        string? name, Func<IndustryProfile, IEnumerable<string>> names)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        foreach (var profile in IndustryProfiles.All)
        {
            if (names(profile).Any(x =>
                    string.Equals(x, name.Trim(), StringComparison.OrdinalIgnoreCase)))
                return profile.Id;
        }
        return null;
    }

    /// <summary>Branche einer Qualifikation aus bekanntem Vorlagen-/Demo-Namen.</summary>
    public static string InferQualification(string? name, string? activeProfileId = null)
    {
        if (!string.IsNullOrWhiteSpace(name) && DemoQualificationNames.Contains(name.Trim()))
            return IndustryProfiles.ProductionId;
        return TemplateOwner(name, p => p.DefaultQualifications)
               ?? IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id;
    }

    /// <summary>Branche einer Schicht aus bekanntem Vorlagen-Namen.</summary>
    public static string InferShift(string? name, string? activeProfileId = null) =>
        TemplateOwner(name, p => p.DefaultShifts.Select(x => x.Name))
        ?? IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id;

    /// <summary>
    /// Branche eines Arbeitsplatzes: bekannter Vorlagen-/Demo-Name zuerst,
    /// dann der Typ (Maschine/Anlage/Linie → Produktion;
    /// Station/Zimmer/Bett/OP-Saal/Notfall/Ambulanz → Spital;
    /// Team/Besprechungsraum/Homeoffice → Büro). Unbekannt und der neutrale
    /// Typ „Arbeitsplatz“ fallen auf die aktive Branche zurück.
    /// </summary>
    public static string InferWorkstation(
        string? name, string? type, string? activeProfileId = null)
    {
        if (!string.IsNullOrWhiteSpace(name) && DemoWorkstationNames.Contains(name.Trim()))
            return IndustryProfiles.ProductionId;
        var byName = TemplateOwner(name, p => p.DefaultWorkstations.Select(x => x.Name));
        if (byName is not null)
            return byName;
        return (type ?? string.Empty).Trim() switch
        {
            "Maschine" or "Anlage" or "Linie" => IndustryProfiles.ProductionId,
            "Station" or "Zimmer" or "Bett" or "OP-Saal" or "Notfall" or "Ambulanz"
                => IndustryProfiles.HospitalId,
            "Team" or "Besprechungsraum" or "Homeoffice" => IndustryProfiles.OfficeId,
            _ => IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id
        };
    }

    /// <summary>
    /// Idempotente Migration beim Start: ordnet alle Datensätze ohne gültige
    /// Branchenzugehörigkeit zu (bekannte Vorlagen/Demo/Typen), Unbekannte
    /// zur aktiven Branche. Löscht und verändert sonst nichts; ein zweiter
    /// Lauf ändert nichts mehr. Liefert die Anzahl zugeordneter Datensätze.
    /// </summary>
    public static int MigrateUnassigned(AppDbContext db, string? activeProfileId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var active = IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id;
        var changed = 0;

        foreach (var qualification in db.Qualifications.ToList())
        {
            if (Normalize(qualification.IndustryProfileId) is not null)
                continue;
            qualification.IndustryProfileId = InferQualification(qualification.Name, active);
            changed++;
        }
        foreach (var shift in db.Shifts.ToList())
        {
            if (Normalize(shift.IndustryProfileId) is not null)
                continue;
            shift.IndustryProfileId = InferShift(shift.Name, active);
            changed++;
        }
        foreach (var workstation in db.Workstations.ToList())
        {
            if (Normalize(workstation.IndustryProfileId) is not null)
                continue;
            workstation.IndustryProfileId =
                InferWorkstation(workstation.Name, workstation.Type, active);
            changed++;
        }

        if (changed > 0)
            db.SaveChanges();
        return changed;
    }

    // ---- Routen-Guard (Navigation) ----

    /// <summary>Routen, die es nur im Produktionsprofil gibt.</summary>
    public static readonly IReadOnlySet<string> ProductionOnlyRoutes =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "ProductionOrders", "ManufacturingControl", "ProductionActual",
            "Batch", "Articles", "BatchArchive"
        };

    /// <summary>
    /// Darf eine Route im Profil geöffnet werden? Produktionsmodule nur in
    /// der Produktion, Pikett-Kalender nur im Spital (auch für Admins –
    /// Testen läuft über den Profilwechsel). Tages-/Wochenplanung sind in
    /// allen Branchen erlaubt.
    /// </summary>
    public static bool IsRouteAllowed(string? routeName, string? activeProfileId = null)
    {
        if (string.IsNullOrWhiteSpace(routeName))
            return false;
        var active = IndustryProfiles.Resolve(activeProfileId ?? CurrentId).Id;
        if (routeName == "OnCallCalendar")
            return active == IndustryProfiles.HospitalId;
        if (ProductionOnlyRoutes.Contains(routeName))
            return active == IndustryProfiles.ProductionId;
        return true;
    }

    // ---- Kleine Stabilitäts-Helfer (V16 Gesamtprüfung) ----

    /// <summary>Endliche Zahl oder Fallback – NaN/Infinity aus Eingaben abfangen.</summary>
    public static double FiniteOr(double value, double fallback = 0) =>
        double.IsFinite(value) ? value : fallback;

    public static bool TryParseFinite(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var normalized = text.Trim().Replace(',', '.');
        return double.TryParse(normalized,
                   System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out value)
               && double.IsFinite(value);
    }

    /// <summary>Datum sicher verschieben (kein Überlauf an den Rändern).</summary>
    public static DateTime AddDaysSafe(DateTime date, int days)
    {
        var min = new DateTime(2000, 1, 1);
        var max = new DateTime(2100, 12, 31);
        var clamped = date.Date < min ? min : date.Date > max ? max : date.Date;
        var result = clamped.AddDays(Math.Clamp(days, -3660, 3660));
        return result < min ? min : result > max ? max : result;
    }

    public static DateTime AddMonthsSafe(DateTime date, int months)
    {
        var min = new DateTime(2000, 1, 1);
        var max = new DateTime(2100, 12, 31);
        var clamped = date.Date < min ? min : date.Date > max ? max : date.Date;
        var result = clamped.AddMonths(Math.Clamp(months, -240, 240));
        return result < min ? min : result > max ? max : result;
    }
}
