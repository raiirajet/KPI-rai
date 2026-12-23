using Produktionsplanung.App.Models;

namespace Produktionsplanung.App.Services;

/// <summary>
/// Arbeitsplatz-Hierarchie (z. B. Station → Zimmer → Bett, Linie → Maschine,
/// Team → Arbeitsplatz). Reine Logik ohne Datenbankzugriff, damit Pfade,
/// Sortierung und Zyklus-Schutz testbar bleiben. Alle Methoden sind
/// zyklus-sicher: Bereits vorhandene fehlerhafte Verknüpfungen führen zu
/// keiner Endlosschleife, sondern werden wie eine oberste Ebene behandelt.
/// </summary>
public static class WorkstationHierarchy
{
    /// <summary>Pfad von der obersten Ebene bis zum Arbeitsplatz, z. B. „Station A / Zimmer 101 / Bett 101.1“.</summary>
    public static string BuildPath(Workstation workstation, IReadOnlyDictionary<int, Workstation> byId)
    {
        var names = new List<string>();
        var visited = new HashSet<int>();
        Workstation? current = workstation;
        while (current is not null && visited.Add(current.Id))
        {
            names.Add(current.Name);
            current = current.ParentWorkstationId is int parentId && byId.TryGetValue(parentId, out var parent)
                ? parent
                : null;
        }
        names.Reverse();
        return string.Join(" / ", names);
    }

    /// <summary>Ebene in der Hierarchie: 0 = oberste Ebene.</summary>
    public static int GetLevel(Workstation workstation, IReadOnlyDictionary<int, Workstation> byId)
    {
        var level = 0;
        var visited = new HashSet<int> { workstation.Id };
        var current = workstation;
        while (current.ParentWorkstationId is int parentId &&
               byId.TryGetValue(parentId, out var parent) &&
               visited.Add(parent.Id))
        {
            level++;
            current = parent;
        }
        return level;
    }

    /// <summary>Setzt HierarchyPath und HierarchyLevel für die Anzeige.</summary>
    public static void Annotate(IReadOnlyCollection<Workstation> workstations)
    {
        var byId = workstations
            .GroupBy(x => x.Id)
            .ToDictionary(x => x.Key, x => x.First());
        foreach (var workstation in workstations)
        {
            workstation.HierarchyPath = BuildPath(workstation, byId);
            workstation.HierarchyLevel = GetLevel(workstation, byId);
        }
    }

    /// <summary>
    /// Baum-Sortierung: Kinder stehen direkt unter ihrem Eltern-Arbeitsplatz,
    /// Geschwister alphabetisch. Arbeitsplätze mit fehlendem oder zyklischem
    /// Elternverweis erscheinen auf oberster Ebene, damit nichts verschwindet.
    /// </summary>
    public static List<Workstation> SortTree(IReadOnlyCollection<Workstation> workstations)
    {
        Annotate(workstations);
        var byId = workstations
            .GroupBy(x => x.Id)
            .ToDictionary(x => x.Key, x => x.First());
        var children = workstations
            .Where(x => x.ParentWorkstationId is int parentId &&
                        parentId != x.Id &&
                        byId.ContainsKey(parentId) &&
                        !WouldCreateCycle(workstations, x.Id, parentId))
            .GroupBy(x => x.ParentWorkstationId!.Value)
            .ToDictionary(
                x => x.Key,
                x => x.OrderBy(y => y.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
        var childIds = children.Values.SelectMany(x => x).Select(x => x.Id).ToHashSet();

        var result = new List<Workstation>();
        var visited = new HashSet<int>();
        void Append(Workstation workstation)
        {
            if (!visited.Add(workstation.Id))
                return;
            result.Add(workstation);
            if (children.TryGetValue(workstation.Id, out var kids))
                foreach (var kid in kids)
                    Append(kid);
        }

        foreach (var root in workstations
                     .Where(x => !childIds.Contains(x.Id))
                     .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            Append(root);
        // Falls doch ein Rest übrig bleibt (z. B. reiner Zyklus), nichts verlieren.
        foreach (var rest in workstations.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            Append(rest);
        return result;
    }

    /// <summary>Alle Nachfahren (Kinder, Enkel, …) eines Arbeitsplatzes.</summary>
    public static HashSet<int> GetDescendantIds(IReadOnlyCollection<Workstation> workstations, int workstationId)
    {
        var children = workstations
            .Where(x => x.ParentWorkstationId.HasValue)
            .GroupBy(x => x.ParentWorkstationId!.Value)
            .ToDictionary(x => x.Key, x => x.Select(y => y.Id).ToList());
        var result = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(workstationId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!children.TryGetValue(current, out var kids))
                continue;
            foreach (var kid in kids)
                if (result.Add(kid))
                    queue.Enqueue(kid);
        }
        result.Remove(workstationId);
        return result;
    }

    /// <summary>
    /// true, wenn das Setzen von <paramref name="parentWorkstationId"/> als
    /// Eltern-Arbeitsplatz von <paramref name="workstationId"/> einen Zyklus
    /// erzeugen würde (sich selbst oder ein eigener Nachfahre als Elternteil).
    /// </summary>
    public static bool WouldCreateCycle(
        IReadOnlyCollection<Workstation> workstations, int workstationId, int? parentWorkstationId)
    {
        if (parentWorkstationId is null)
            return false;
        if (parentWorkstationId.Value == workstationId)
            return true;

        var byId = workstations
            .GroupBy(x => x.Id)
            .ToDictionary(x => x.Key, x => x.First());
        var visited = new HashSet<int>();
        int? currentId = parentWorkstationId;
        while (currentId is int id && visited.Add(id))
        {
            if (id == workstationId)
                return true;
            currentId = byId.TryGetValue(id, out var current) ? current.ParentWorkstationId : null;
        }
        return false;
    }

    /// <summary>
    /// Prüft eine Eltern-Auswahl und liefert eine verständliche deutsche
    /// Fehlermeldung oder null, wenn die Auswahl gültig ist.
    /// </summary>
    public static string? ValidateParentSelection(
        IReadOnlyCollection<Workstation> workstations, int? workstationId, int? parentWorkstationId)
    {
        if (parentWorkstationId is null)
            return null;
        if (workstationId is int id && parentWorkstationId.Value == id)
            return "Ein Arbeitsplatz kann nicht sein eigener übergeordneter Arbeitsplatz sein.";
        if (workstations.All(x => x.Id != parentWorkstationId.Value))
            return "Der gewählte übergeordnete Arbeitsplatz wurde nicht gefunden. Bitte Auswahl prüfen.";
        if (workstationId is int selfId && WouldCreateCycle(workstations, selfId, parentWorkstationId))
            return "Diese Zuordnung würde einen Kreis in der Hierarchie erzeugen: " +
                   "Ein untergeordneter Arbeitsplatz kann nicht übergeordnet sein. " +
                   "Bitte einen anderen übergeordneten Arbeitsplatz wählen.";
        return null;
    }
}
