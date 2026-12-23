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
                x => x.OrderBy(y => y.SortOrder).ThenBy(y => y.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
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
                     .OrderBy(x => x.SortOrder)
                     .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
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
    /// Pfad je Arbeitsplatz-Id für Anzeigen ausserhalb der Arbeitsplatzliste
    /// (Planung, Dashboard, Übergabe). Oberste Ebene = nur der Name, darunter
    /// der volle Pfad, damit gleichnamige Zimmer/Betten unterscheidbar sind.
    /// </summary>
    public static IReadOnlyDictionary<int, string> BuildPathLookup(
        IReadOnlyCollection<Workstation> workstations)
    {
        Annotate(workstations);
        return workstations
            .GroupBy(x => x.Id)
            .ToDictionary(x => x.Key, x => x.First().HierarchyPath);
    }

    /// <summary>
    /// Oberste Ebene (Station/Linie/Team) je Arbeitsplatz-Id, für die
    /// Gruppierung der Konfliktzentrale und den Bereichsfilter der Planung
    /// (V6). Arbeitsplätze mit fehlendem oder zyklischem Elternverweis sind
    /// ihre eigene oberste Ebene, damit nichts verschwindet.
    /// </summary>
    public static IReadOnlyDictionary<int, WorkstationRootRef> BuildRootLookup(
        IReadOnlyCollection<Workstation> workstations)
    {
        var byId = workstations
            .GroupBy(x => x.Id)
            .ToDictionary(x => x.Key, x => x.First());
        var result = new Dictionary<int, WorkstationRootRef>();
        foreach (var workstation in workstations)
        {
            var visited = new HashSet<int> { workstation.Id };
            var current = workstation;
            while (current.ParentWorkstationId is int parentId &&
                   byId.TryGetValue(parentId, out var parent) &&
                   visited.Add(parent.Id))
            {
                current = parent;
            }
            result[workstation.Id] = new WorkstationRootRef(current.Id, current.Name);
        }
        return result;
    }

    /// <summary>Pfad aus einem Lookup, mit Namens-Fallback für unbekannte Ids.</summary>
    public static string PathOrName(
        IReadOnlyDictionary<int, string> pathLookup, int workstationId, string fallbackName)
        => pathLookup.TryGetValue(workstationId, out var path) && !string.IsNullOrWhiteSpace(path)
            ? path
            : fallbackName;

    /// <summary>
    /// Besetzung je oberster Ebene (Station, Linie, Team …): Eingeplante
    /// Mitarbeiter werden über den ganzen Teilbaum gezählt (jede Person je
    /// oberster Ebene nur einmal, auch wenn sie an zwei Unterebenen geplant
    /// ist). Der Bedarf ist das Maximum aus dem eigenen Wert der obersten
    /// Ebene und der Summe der Unterebenen – so zählt eine Station mit
    /// eigener Mindestbesetzung nicht doppelt zu ihren Zimmern, und eine
    /// oberste Ebene ohne eigenen Wert erbt den Bedarf ihrer Kinder.
    /// </summary>
    public static List<WorkstationRootStaffing> AggregateRootStaffing(
        IReadOnlyCollection<Workstation> workstations,
        IEnumerable<(int WorkstationId, int EmployeeId)> assignments)
        => AggregateStaffingTree(workstations, assignments)
            .Select(root => new WorkstationRootStaffing
            {
                RootWorkstationId = root.WorkstationId,
                RootName = root.Name,
                RootType = root.Type,
                WorkstationCount = root.WorkstationCount,
                PlannedStaff = root.PlannedStaff,
                MinimumStaff = root.MinimumStaff,
                OptimalStaff = root.OptimalStaff,
                MaximumStaff = root.MaximumStaff,
                StatusText = root.StatusText
            })
            .ToList();

    /// <summary>
    /// Besetzung als aufklappbarer Baum (V5): Jeder Knoten aggregiert seinen
    /// ganzen Teilbaum wie <see cref="AggregateRootStaffing"/> – eingeplante
    /// Personen je Teilbaum nur einmal, Bedarf rekursiv als Maximum aus
    /// eigenem Wert und Summe der Kinder-Bedarfe (keine Doppelzählung von
    /// Station und Zimmer). Kinder sind nach Problem-Schwere, dann Name
    /// sortiert, damit Probleme oben stehen. Produktions-Infos (Läufe,
    /// Auftragsabdeckung, Lauf-Status aus dem früheren Arbeitsplatzstatus-
    /// Grid) werden je Teilbaum summiert bzw. als schlechtester Status
    /// übernommen; ohne Angaben bleibt der Lauf-Status „Kein Lauf“.
    /// Zyklus-/Waisen-sicher wie <see cref="SortTree"/>.
    /// </summary>
    public static List<WorkstationStaffingNode> AggregateStaffingTree(
        IReadOnlyCollection<Workstation> workstations,
        IEnumerable<(int WorkstationId, int EmployeeId)> assignments,
        IReadOnlyDictionary<int, WorkstationProductionInfo>? productionByWorkstation = null)
    {
        var sorted = SortTree(workstations);
        var byId = sorted.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First());
        var plannedByWorkstation = assignments
            .GroupBy(x => x.WorkstationId)
            .ToDictionary(x => x.Key, x => x.Select(y => y.EmployeeId).ToHashSet());

        bool IsRoot(Workstation workstation) =>
            workstation.ParentWorkstationId is not int parentId ||
            parentId == workstation.Id ||
            !byId.ContainsKey(parentId) ||
            WouldCreateCycle(workstations, workstation.Id, parentId);

        var children = sorted
            .Where(x => !IsRoot(x))
            .GroupBy(x => x.ParentWorkstationId!.Value)
            .ToDictionary(x => x.Key, x => x.ToList());

        WorkstationStaffingNode Build(
            Workstation workstation, HashSet<int> visited,
            Workstation root, HashSet<int> ancestorEmployees)
        {
            var ownEmployees = plannedByWorkstation.TryGetValue(workstation.Id, out var own)
                ? own
                : new HashSet<int>();
            var childAncestors = new HashSet<int>(ancestorEmployees);
            childAncestors.UnionWith(ownEmployees);

            var childNodes = new List<WorkstationStaffingNode>();
            if (children.TryGetValue(workstation.Id, out var kids))
                foreach (var kid in kids)
                    if (visited.Add(kid.Id))
                        childNodes.Add(Build(kid, visited, root, childAncestors));

            var plannedEmployees = new HashSet<int>(ownEmployees);
            foreach (var child in childNodes)
                plannedEmployees.UnionWith(child.PlannedEmployeeIds);

            // Explizite Vererbung: Personen, die an übergeordneten Ebenen
            // (z. B. der Station) geplant sind, zählen für die oberste Ebene,
            // aber nicht für den eigenen Bedarf dieses Knotens. Sie werden
            // ausgewiesen statt stillschweigend mitgezählt oder versteckt.
            var inheritedStaff = ancestorEmployees.Count(
                employeeId => !plannedEmployees.Contains(employeeId));

            var minimum = Math.Max(workstation.MinimumStaff, childNodes.Sum(x => x.MinimumStaff));
            var optimal = Math.Max(workstation.OptimalStaff, childNodes.Sum(x => x.OptimalStaff));
            var maximum = Math.Max(workstation.MaximumStaff, childNodes.Sum(x => x.MaximumStaff));
            var planned = plannedEmployees.Count;
            var status = planned < minimum
                ? "Unterbesetzt"
                : planned < optimal
                    ? "Knapp besetzt"
                    : maximum > 0 && planned > maximum
                        ? "Überbesetzt"
                        : "OK";

            var ownProduction = productionByWorkstation is not null &&
                                productionByWorkstation.TryGetValue(workstation.Id, out var info)
                ? info
                : WorkstationProductionInfo.None;
            var productionStatus = WorstProductionStatus(
                ownProduction.StatusText,
                childNodes.Select(x => x.ProductionStatusText));

            var node = new WorkstationStaffingNode
            {
                WorkstationId = workstation.Id,
                Name = workstation.Name,
                Type = workstation.Type,
                Area = workstation.Area,
                Path = workstation.HierarchyPath,
                Level = workstation.HierarchyLevel,
                WorkstationCount = 1 + childNodes.Sum(x => x.WorkstationCount),
                PlannedStaff = planned,
                RootWorkstationId = root.Id,
                RootName = root.Name,
                InheritedPlannedStaff = inheritedStaff,
                MinimumStaff = minimum,
                OptimalStaff = optimal,
                MaximumStaff = maximum,
                StatusText = status,
                OrderCount = ownProduction.OrderCount + childNodes.Sum(x => x.OrderCount),
                OpenOrderCount = ownProduction.OpenOrderCount + childNodes.Sum(x => x.OpenOrderCount),
                ProductionPlannedStaff = ownProduction.PlannedStaff +
                    childNodes.Sum(x => x.ProductionPlannedStaff),
                ProductionRequiredStaff = ownProduction.RequiredStaff +
                    childNodes.Sum(x => x.ProductionRequiredStaff),
                ProductionStatusText = productionStatus,
                PlannedEmployeeIds = plannedEmployees,
                Children = childNodes
                    .OrderBy(x => StaffingStatusRank(x.StatusText))
                    .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList()
            };
            node.HasProblemDescendant = node.Children.Any(
                x => x.IsProblem || x.HasProblemDescendant);
            return node;
        }

        static void CollectIds(WorkstationStaffingNode node, HashSet<int> ids)
        {
            if (!ids.Add(node.WorkstationId))
                return;
            foreach (var child in node.Children)
                CollectIds(child, ids);
        }

        var roots = new List<WorkstationStaffingNode>();
        // Alle bereits als Knoten gebauten Arbeitsplätze (Wurzeln und
        // Nachfahren), damit Unterebenen nicht zusätzlich als eigene
        // Wurzel erscheinen.
        var visitedAll = new HashSet<int>();
        foreach (var root in sorted.Where(IsRoot))
            if (!visitedAll.Contains(root.Id))
            {
                var node = Build(root, new HashSet<int> { root.Id }, root, new HashSet<int>());
                CollectIds(node, visitedAll);
                roots.Add(node);
            }
        // Reiner Zyklus ohne Wurzel: nichts verlieren, Rest als Wurzeln zeigen.
        foreach (var rest in sorted)
            if (!visitedAll.Contains(rest.Id))
            {
                var node = Build(rest, new HashSet<int> { rest.Id }, rest, new HashSet<int>());
                CollectIds(node, visitedAll);
                roots.Add(node);
            }
        return roots;
    }

    /// <summary>Sortier-Rang der Besetzungs-Status: Probleme zuerst.</summary>
    public static int StaffingStatusRank(string? statusText) => statusText switch
    {
        "Unterbesetzt" => 0,
        "Knapp besetzt" => 1,
        "Überbesetzt" => 2,
        _ => 3
    };

    private static string WorstProductionStatus(string own, IEnumerable<string> childStatuses)
    {
        static int Rank(string? status) => status switch
        {
            "Problem" => 0,
            "Personal fehlt" => 1,
            "Bereit" => 2,
            "Abgeschlossen" => 3,
            _ => 4
        };

        return childStatuses.Append(own)
            .OrderBy(Rank)
            .FirstOrDefault() ?? "Kein Lauf";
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

    /// <summary>
    /// Arbeitsplatz-Ids, deren Elternverweis gelöscht werden muss, um alle
    /// Hierarchie-Zyklen aufzubrechen (je Zyklus deterministisch die kleinste
    /// Id, Selbstverweis eingeschlossen). Für den Cloud-Abgleich (V7), falls
    /// ein fremder/älterer Datenstand einen Kreis enthält. Verweise auf
    /// fehlende Arbeitsplätze (Waisen) sind kein Zyklus und bleiben stehen.
    /// </summary>
    public static List<int> FindCycleBreakIds(IReadOnlyDictionary<int, int?> parentById)
    {
        var breaks = new List<int>();
        var done = new HashSet<int>();
        foreach (var start in parentById.Keys.OrderBy(x => x))
        {
            if (done.Contains(start))
                continue;
            var path = new List<int>();
            var position = new Dictionary<int, int>();
            int? current = start;
            while (current is int id && parentById.ContainsKey(id) && !done.Contains(id))
            {
                if (position.TryGetValue(id, out var index))
                {
                    breaks.Add(path.Skip(index).Min());
                    break;
                }
                position[id] = path.Count;
                path.Add(id);
                current = parentById[id];
            }
            foreach (var node in path)
                done.Add(node);
        }
        return breaks;
    }
}

/// <summary>Aggregierte Besetzung einer obersten Hierarchie-Ebene inkl. aller Unterebenen.</summary>
public sealed class WorkstationRootStaffing
{
    public int RootWorkstationId { get; init; }
    public string RootName { get; init; } = string.Empty;
    public string RootType { get; init; } = string.Empty;

    /// <summary>Anzahl Arbeitsplätze im Teilbaum inkl. oberster Ebene.</summary>
    public int WorkstationCount { get; init; }

    /// <summary>Unterschiedliche eingeplante Mitarbeiter im Teilbaum.</summary>
    public int PlannedStaff { get; init; }
    public int MinimumStaff { get; init; }
    public int OptimalStaff { get; init; }
    public int MaximumStaff { get; init; }
    public string StatusText { get; init; } = string.Empty;
    public bool IsUnderstaffed => StatusText == "Unterbesetzt";
}

/// <summary>
/// Produktions-Info eines einzelnen Arbeitsplatzes (Läufe heute), wie sie
/// früher das Arbeitsplatzstatus-Grid im Dashboard gezeigt hat. Wird in
/// der Besetzungsansicht (V5) je Teilbaum aggregiert.
/// </summary>
public sealed record WorkstationProductionInfo(
    int OrderCount,
    int OpenOrderCount,
    int PlannedStaff,
    int RequiredStaff,
    string StatusText)
{
    public static readonly WorkstationProductionInfo None = new(0, 0, 0, 0, "Kein Lauf");
}

/// <summary>
/// Knoten der aufklappbaren Besetzungsansicht (V5): aggregierte Besetzung
/// des Teilbaums inkl. Kinder, Pfad und Produktions-Status.
/// </summary>
public sealed class WorkstationStaffingNode
{
    public int WorkstationId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string Area { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public int Level { get; init; }

    /// <summary>Anzahl Arbeitsplätze im Teilbaum inkl. diesem Knoten.</summary>
    public int WorkstationCount { get; init; }

    /// <summary>Unterschiedliche eingeplante Mitarbeiter im Teilbaum.</summary>
    public int PlannedStaff { get; init; }

    /// <summary>Oberste Ebene dieses Knotens (Station/Linie/Team).</summary>
    public int RootWorkstationId { get; init; }
    public string RootName { get; init; } = string.Empty;

    /// <summary>
    /// Mitarbeiter, die an übergeordneten Ebenen geplant sind und nicht im
    /// eigenen Teilbaum. Sie zählen für die oberste Ebene, nicht für den
    /// Bedarf dieses Knotens – ausgewiesen als explizite Vererbung.
    /// </summary>
    public int InheritedPlannedStaff { get; init; }

    /// <summary>Anzeigetext zur Vererbung, leer an der obersten Ebene.</summary>
    public string InheritanceText => Level > 0 && InheritedPlannedStaff > 0
        ? $"{InheritedPlannedStaff} an übergeordneten Ebenen geplant (oberste Ebene: {RootName})"
        : string.Empty;

    public int MinimumStaff { get; init; }
    public int OptimalStaff { get; init; }
    public int MaximumStaff { get; init; }
    public string StatusText { get; init; } = string.Empty;

    /// <summary>Läufe heute im Teilbaum (Produktion, inkl. Unterebenen).</summary>
    public int OrderCount { get; init; }
    public int OpenOrderCount { get; init; }
    public int ProductionPlannedStaff { get; init; }
    public int ProductionRequiredStaff { get; init; }
    public string ProductionStatusText { get; init; } = "Kein Lauf";

    /// <summary>Eingeplante Mitarbeiter des Teilbaums (für die Aggregation der Eltern).</summary>
    public HashSet<int> PlannedEmployeeIds { get; init; } = new();

    public List<WorkstationStaffingNode> Children { get; init; } = new();
    public bool HasChildren => Children.Count > 0;

    /// <summary>
    /// Problem an diesem Knoten selbst: Besetzungs-Warnung oder
    /// Produktions-Problem („Problem“/„Personal fehlt“).
    /// </summary>
    public bool IsProblem =>
        DashboardOverview.IsStaffingProblem(StatusText) ||
        DashboardOverview.IsStaffingProblem(ProductionStatusText);

    /// <summary>Mindestens ein Nachfahre hat ein Problem (Eltern bleiben im Filter sichtbar).</summary>
    public bool HasProblemDescendant { get; set; }
}

/// <summary>Oberste Ebene eines Arbeitsplatzes (Id + Name) für Gruppierung/Filter (V6).</summary>
public sealed record WorkstationRootRef(int RootWorkstationId, string RootName);
