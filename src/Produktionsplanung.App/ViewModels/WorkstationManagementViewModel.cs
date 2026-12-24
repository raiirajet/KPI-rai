using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

public partial class WorkstationManagementViewModel : ObservableObject
{
    public ObservableCollection<Workstation> Workstations { get; } = new();
    public ObservableCollection<WorkstationParentOption> ParentOptions { get; } = new();
    public ObservableCollection<WorkstationQualificationOption> Qualifications { get; } = new();
    public ObservableCollection<WorkstationShiftRuleRow> ShiftRules { get; } = new();
    public ObservableCollection<WorkstationEmployeeOption> Employees { get; } = new();
    public ObservableCollection<WorkstationShiftOption> ShiftOptions { get; } = new();
    public ObservableCollection<StationQualificationRequirementRow> QualificationRequirements { get; } = new();
    public ObservableCollection<WorkstationParentOption> CopySourceOptions { get; } = new();
    public IReadOnlyList<string> ColorPalette => StationSetup.ColorPalette;
    public IReadOnlyList<QualificationLevelOption> SkillLevels { get; } = QualificationLevelCatalog.RequirementChoices;

    // Branchenprofil: Begriffe und Typ-Vorschläge folgen der aktiven Branche.
    public IndustryProfile Profile { get; } = IndustryProfiles.Current;
    public IReadOnlyList<string> WorkstationTypeOptions => Profile.WorkstationTypes;
    public string WorkplacesLabel => Profile.WorkplacesLabel;
    public string AreaLabel => Profile.AreaLabel;

    /// <summary>Oberste Ebene je Profil: Station / Linie / Team (V10).</summary>
    public string RootLabel => StationSetup.RootLabel(Profile.Id);

    /// <summary>Pikett-Felder gibt es nur im Spital-Profil (V16).</summary>
    public bool ShowOnCallFields => Profile.Id == IndustryProfiles.HospitalId;

    /// <summary>Struktur-Hinweis ohne fremde Branchenbegriffe.</summary>
    public string StructureHint => Profile.Id switch
    {
        IndustryProfiles.HospitalId => "optional Zimmer/Betten generieren",
        IndustryProfiles.OfficeId => "optional Arbeitsplätze generieren",
        _ => "optional Maschinen/Untereinheiten generieren"
    };
    public string CreateStationLabel => $"{RootLabel} erstellen";
    public string EditorSubtitle => Profile.Id switch
    {
        IndustryProfiles.HospitalId => "Stationen selbst erstellen: Struktur (Zimmer/Betten), Besetzung pro Schicht, Qualifikationen, Pikett, Ruhezeit, Verantwortliche. Keine festen Beispiel-Vorlagen.",
        IndustryProfiles.OfficeId => "Teams selbst erstellen: Struktur (Arbeitsplätze), Besetzung pro Schicht, Qualifikationen, Ruhezeit, Verantwortliche. Keine festen Beispiel-Vorlagen.",
        _ => "Linien selbst erstellen: Struktur (Maschinen/Untereinheiten), Besetzung pro Schicht, Qualifikationen, Ruhezeit, Verantwortliche. Keine festen Beispiel-Vorlagen."
    };
    public string HierarchyHint => Profile.Id switch
    {
        IndustryProfiles.HospitalId => "Hierarchie z. B. Station → Zimmer → Bett. Sich selbst und eigene untergeordnete Arbeitsplätze stehen nicht zur Auswahl.",
        IndustryProfiles.OfficeId => "Hierarchie z. B. Team → Arbeitsplatz. Sich selbst und eigene untergeordnete Arbeitsplätze stehen nicht zur Auswahl.",
        _ => "Hierarchie z. B. Linie → Maschine → Arbeitsplatz. Sich selbst und eigene untergeordnete Arbeitsplätze stehen nicht zur Auswahl."
    };
    public string StructureTitle => Profile.Id switch
    {
        IndustryProfiles.HospitalId => "Struktur selbst definieren (Zimmer/Betten)",
        IndustryProfiles.OfficeId => "Struktur selbst definieren (Arbeitsplätze)",
        _ => "Struktur selbst definieren (Maschinen/Untereinheiten)"
    };
    public string StructurePatternHint => Profile.Id switch
    {
        IndustryProfiles.HospitalId => "Anzahl und Namensmuster eingeben – {n} = laufende Nummer, {zimmer} = Zimmernummer, {station} = Stationsname. Vorschau prüfen, beim Speichern werden die Untereinheiten angelegt. Vorhandene Namen werden übersprungen.",
        IndustryProfiles.OfficeId => "Anzahl und Namensmuster eingeben – {n} = laufende Nummer, {station} = Teamname. Vorschau prüfen, beim Speichern werden die Untereinheiten angelegt. Vorhandene Namen werden übersprungen.",
        _ => "Anzahl und Namensmuster eingeben – {n} = laufende Nummer, {station} = Linienname. Vorschau prüfen, beim Speichern werden die Untereinheiten angelegt. Vorhandene Namen werden übersprungen."
    };
    public string SubUnitPatternLabel => Profile.Id == IndustryProfiles.HospitalId
        ? "Muster Unter-Einheit (z. B. Bett {zimmer}.{n})"
        : "Muster Unter-Einheit (z. B. Untereinheit {n})";
    public string ShiftReleaseHint => Profile.Id == IndustryProfiles.ProductionId
        ? "Nur freigegebene Schichten werden bei neuen Produktionsläufen verwendet. Wochentage können je Schicht unterschiedlich sein."
        : "Nur freigegebene Schichten werden in der Dienstplanung verwendet. Wochentage können je Schicht unterschiedlich sein.";
    public string ShiftModelWarning => Profile.Id == IndustryProfiles.ProductionId
        ? "Bestehende Produktionsschichten werden beim Ändern dieses Modells nicht automatisch verschoben. SolutionCompakt warnt stattdessen beim Speichern."
        : "Bestehende Einsätze werden beim Ändern dieses Modells nicht automatisch verschoben. SolutionCompakt warnt stattdessen beim Speichern.";
    public string QualificationRequirementHint =>
        $"Welche Qualifikationen auf dieser {RootLabel} mindestens vertreten sein müssen. Auswertung in Dashboard/Konflikten.";
    public string StationRulesTitle => $"Regeln dieser {RootLabel}";
    public string StationRulesHint => Profile.Id == IndustryProfiles.HospitalId
        ? "Diese Vorgaben steuern die Warnungen in Dashboard/Konfliktzentrale und im Pikett-Kalender."
        : "Diese Vorgaben steuern die Warnungen in Dashboard/Konfliktzentrale.";
    public string ResponsibleLabel => Profile.Id switch
    {
        IndustryProfiles.HospitalId => "Stationsleitung / Ansprechperson",
        IndustryProfiles.OfficeId => "Teamleitung / Ansprechperson",
        _ => "Linienleitung / Ansprechperson"
    };
    public string EditorTitle => SelectedWorkstation is null
        ? $"{RootLabel} erstellen – eigene Vorgaben definieren"
        : $"{RootLabel} / Arbeitsplatz bearbeiten";

    [ObservableProperty] private Workstation? selectedWorkstation;
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string area = string.Empty;
    [ObservableProperty] private string type = "Arbeitsplatz";
    [ObservableProperty] private WorkstationParentOption? selectedParentWorkstation;
    [ObservableProperty] private int minimumStaff = 1;
    [ObservableProperty] private int optimalStaff = 1;
    [ObservableProperty] private int maximumStaff = 1;
    [ObservableProperty] private WorkstationQualificationOption? selectedRequiredQualification;
    [ObservableProperty] private QualificationLevelOption? selectedRequiredQualificationLevel;
    [ObservableProperty] private bool isActive = true;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string shiftModelText = "Nicht konfiguriert";

    // V10: selbst definierte Stations-Vorgaben.
    [ObservableProperty] private string code = string.Empty;
    [ObservableProperty] private string color = string.Empty;
    [ObservableProperty] private string location = string.Empty;
    [ObservableProperty] private string notes = string.Empty;
    [ObservableProperty] private WorkstationEmployeeOption? selectedResponsible;
    [ObservableProperty] private WorkstationEmployeeOption? selectedDeputy;
    [ObservableProperty] private bool requiresOnCall;
    [ObservableProperty] private WorkstationShiftOption? selectedOnCallShift;
    [ObservableProperty] private double restHours = IndustryRules.MinimumRestHours;
    [ObservableProperty] private bool minimumStaffCritical = true;
    [ObservableProperty] private bool requiresHandover;
    [ObservableProperty] private bool showInPlanning = true;
    [ObservableProperty] private int sortOrder;
    [ObservableProperty] private bool operatingMonday = true;
    [ObservableProperty] private bool operatingTuesday = true;
    [ObservableProperty] private bool operatingWednesday = true;
    [ObservableProperty] private bool operatingThursday = true;
    [ObservableProperty] private bool operatingFriday = true;
    [ObservableProperty] private bool operatingSaturday = true;
    [ObservableProperty] private bool operatingSunday = true;
    [ObservableProperty] private string newQualificationName = string.Empty;
    /// <summary>Neue Qualifikation für alle Branchen freigeben (V16).</summary>
    [ObservableProperty] private bool newQualificationForAllBranches;
    [ObservableProperty] private WorkstationParentOption? selectedCopySource;

    // Struktur-Generierung (Zimmer/Betten bzw. Untereinheiten).
    [ObservableProperty] private int structureUnitCount;
    [ObservableProperty] private string structureUnitPattern = string.Empty;
    [ObservableProperty] private string structureUnitType = string.Empty;
    [ObservableProperty] private int structureUnitStartNumber = 1;
    [ObservableProperty] private int structureSubUnitCount;
    [ObservableProperty] private string structureSubUnitPattern = string.Empty;
    [ObservableProperty] private string structureSubUnitType = string.Empty;
    [ObservableProperty] private string structurePreviewText = string.Empty;


    public WorkstationManagementViewModel() => Load();

    partial void OnSelectedWorkstationChanged(Workstation? value)
    {
        OnPropertyChanged(nameof(EditorTitle));
        if (value is null) return;
        Name = value.Name;
        Area = value.Area;
        Type = string.IsNullOrWhiteSpace(value.Type) ? "Arbeitsplatz" : value.Type;
        MinimumStaff = value.MinimumStaff;
        OptimalStaff = value.OptimalStaff;
        MaximumStaff = value.MaximumStaff;
        SelectedRequiredQualification = Qualifications.FirstOrDefault(x => x.Id == value.RequiredQualificationId)
                                        ?? Qualifications.FirstOrDefault(x => x.Id is null);
        SelectedRequiredQualificationLevel = SkillLevels.FirstOrDefault(x => x.Level == Math.Clamp(value.RequiredQualificationLevel, 1, QualificationLevelCatalog.MaxLevel))
                                             ?? SkillLevels.First(x => x.Level == QualificationLevelCatalog.Qualified);
        IsActive = value.IsActive;
        Code = value.Code;
        Color = value.Color;
        Location = value.Location;
        Notes = value.Notes ?? string.Empty;
        SelectedResponsible = Employees.FirstOrDefault(x => x.Id == value.ResponsibleEmployeeId)
                              ?? Employees.FirstOrDefault(x => x.Id is null);
        SelectedDeputy = Employees.FirstOrDefault(x => x.Id == value.DeputyEmployeeId)
                         ?? Employees.FirstOrDefault(x => x.Id is null);
        RequiresOnCall = value.RequiresOnCall;
        SelectedOnCallShift = ShiftOptions.FirstOrDefault(x => x.Id == value.OnCallShiftId)
                              ?? ShiftOptions.FirstOrDefault(x => x.Id is null);
        RestHours = value.RestHours > 0 ? value.RestHours : IndustryRules.MinimumRestHours;
        MinimumStaffCritical = value.MinimumStaffCritical;
        RequiresHandover = value.RequiresHandover;
        ShowInPlanning = value.ShowInPlanning;
        SortOrder = value.SortOrder;
        SetOperatingDays(value.OperatingDaysMask);
        ApplyRequirementsToRows(StationSetup.ParseRequirements(value.StaffingRequirementsJson));
        ResetStructureInputs();
        RebuildParentOptions(value.Id, value.ParentWorkstationId);
        LoadShiftRules(value.Id, StationSetup.ParseRequirements(value.StaffingRequirementsJson));
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void NewWorkstation()
    {
        SelectedWorkstation = null;
        Name = string.Empty;
        Area = string.Empty;
        Type = Profile.WorkstationTypes.FirstOrDefault() ?? "Arbeitsplatz";
        MinimumStaff = 1;
        OptimalStaff = 1;
        MaximumStaff = 1;
        SelectedRequiredQualification = Qualifications.FirstOrDefault(x => x.Id is null);
        SelectedRequiredQualificationLevel = SkillLevels.First(x => x.Level == QualificationLevelCatalog.Qualified);
        IsActive = true;
        ResetStationSettings();
        RebuildParentOptions(null, null);
        LoadShiftRules(null);
        ApplyShiftPreset("1");
        StatusMessage = string.Empty;
    }

    /// <summary>
    /// V10: Neue Station/Linie/Team selbst erstellen – leerer Editor mit
    /// allen Vorgaben, Struktur-Generierung und Schichtmodell. Keine
    /// festen Beispiel-Daten; nur Muster-Vorschläge für Namen/Typen.
    /// </summary>
    [RelayCommand]
    private void CreateStation()
    {
        NewWorkstation();
        Type = RootLabel;
        MinimumStaff = Profile.Id == IndustryProfiles.HospitalId ? 4 : 1;
        OptimalStaff = Profile.Id == IndustryProfiles.HospitalId ? 6 : 2;
        MaximumStaff = Profile.Id == IndustryProfiles.HospitalId ? 8 : 4;
        RequiresOnCall = Profile.Id == IndustryProfiles.HospitalId;
        RequiresHandover = Profile.Id == IndustryProfiles.HospitalId;
        SetOperatingDays(Profile.Id == IndustryProfiles.HospitalId
            ? StationSetup.AllDaysMask
            : StationSetup.WeekdaysMask);
        // Nur Schichten der eigenen Branche freigeben (V16); Pikett ist
        // keine normale Besetzung und bleibt deaktiviert.
        var defaultShifts = StationSetup.DefaultStationShiftNames(
            Profile.Id, ShiftRules.Select(x => x.ShiftName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ShiftRules)
        {
            row.IsEnabled = defaultShifts.Contains(row.ShiftName);
            row.Monday = OperatingMonday;
            row.Tuesday = OperatingTuesday;
            row.Wednesday = OperatingWednesday;
            row.Thursday = OperatingThursday;
            row.Friday = OperatingFriday;
            row.Saturday = OperatingSaturday;
            row.Sunday = OperatingSunday;
        }
        RefreshShiftModelText();
        StatusMessage = $"Neue {RootLabel}: Name und Vorgaben definieren, {StructureHint}, " +
                        "dann speichern.";
    }

    private void ResetStationSettings()
    {
        Code = string.Empty;
        Color = string.Empty;
        Location = string.Empty;
        Notes = string.Empty;
        SelectedResponsible = Employees.FirstOrDefault(x => x.Id is null);
        SelectedDeputy = Employees.FirstOrDefault(x => x.Id is null);
        RequiresOnCall = false;
        SelectedOnCallShift = ShiftOptions.FirstOrDefault(x => x.Id is null);
        RestHours = IndustryRules.MinimumRestHours;
        MinimumStaffCritical = true;
        RequiresHandover = false;
        ShowInPlanning = true;
        SortOrder = 0;
        SetOperatingDays(StationSetup.AllDaysMask);
        ApplyRequirementsToRows(StationRequirements.Empty);
        ResetStructureInputs();
    }

    private void ResetStructureInputs()
    {
        var defaults = StationSetup.DefaultStructure(Profile.Id);
        StructureUnitCount = 0;
        StructureUnitPattern = defaults.UnitNamePattern;
        StructureUnitType = defaults.UnitType;
        StructureUnitStartNumber = defaults.UnitStartNumber;
        StructureSubUnitCount = 0;
        StructureSubUnitPattern = defaults.SubUnitNamePattern;
        StructureSubUnitType = defaults.SubUnitType;
        StructurePreviewText = string.Empty;
    }

    private void SetOperatingDays(int mask)
    {
        OperatingMonday = StationSetup.IsOperatingDay(mask, DayOfWeek.Monday);
        OperatingTuesday = StationSetup.IsOperatingDay(mask, DayOfWeek.Tuesday);
        OperatingWednesday = StationSetup.IsOperatingDay(mask, DayOfWeek.Wednesday);
        OperatingThursday = StationSetup.IsOperatingDay(mask, DayOfWeek.Thursday);
        OperatingFriday = StationSetup.IsOperatingDay(mask, DayOfWeek.Friday);
        OperatingSaturday = StationSetup.IsOperatingDay(mask, DayOfWeek.Saturday);
        OperatingSunday = StationSetup.IsOperatingDay(mask, DayOfWeek.Sunday);
    }

    private int OperatingDaysMask =>
        (OperatingMonday ? StationSetup.DayBit(DayOfWeek.Monday) : 0) |
        (OperatingTuesday ? StationSetup.DayBit(DayOfWeek.Tuesday) : 0) |
        (OperatingWednesday ? StationSetup.DayBit(DayOfWeek.Wednesday) : 0) |
        (OperatingThursday ? StationSetup.DayBit(DayOfWeek.Thursday) : 0) |
        (OperatingFriday ? StationSetup.DayBit(DayOfWeek.Friday) : 0) |
        (OperatingSaturday ? StationSetup.DayBit(DayOfWeek.Saturday) : 0) |
        (OperatingSunday ? StationSetup.DayBit(DayOfWeek.Sunday) : 0);

    private StationStructureOptions CurrentStructureOptions() => new(
        StructureUnitCount, StructureUnitPattern, StructureUnitType,
        StructureUnitStartNumber, StructureSubUnitCount,
        StructureSubUnitPattern, StructureSubUnitType);

    [RelayCommand]
    private void PreviewStructure()
    {
        var preview = StationSetup.BuildStructure(
            string.IsNullOrWhiteSpace(Name) ? RootLabel : Name.Trim(),
            CurrentStructureOptions(),
            Workstations.Select(x => x.Name));
        StructurePreviewText = preview.Summary;
    }

    [RelayCommand]
    private void ApplyColor(string? color)
    {
        if (!string.IsNullOrWhiteSpace(color))
            Color = color;
    }

    [RelayCommand]
    private void AddQualification()
    {
        if (string.IsNullOrWhiteSpace(NewQualificationName))
        {
            StatusMessage = "Bitte einen Namen für die neue Qualifikation eingeben.";
            return;
        }
        using var db = new AppDbContext();
        var name = NewQualificationName.Trim();
        if (IndustryScope.Visible(db.Qualifications).Any(x => x.Name.ToLower() == name.ToLower()))
        {
            StatusMessage = $"Qualifikation „{name}“ existiert bereits.";
            return;
        }
        db.Qualifications.Add(new Qualification
        {
            Name = name,
            IndustryProfileId = NewQualificationForAllBranches
                ? IndustryScope.AllId
                : Profile.Id
        });
        db.SaveChanges();
        NewQualificationName = string.Empty;
        NewQualificationForAllBranches = false;
        Load(SelectedWorkstation?.Id);
        StatusMessage = $"Qualifikation „{name}“ angelegt und steht jetzt zur Auswahl.";
    }

    /// <summary>Vorgaben einer bestehenden Station als Startwert übernehmen.</summary>
    [RelayCommand]
    private void CopySettingsFromSource()
    {
        if (SelectedCopySource?.Id is not int sourceId)
        {
            StatusMessage = "Bitte zuerst eine Station auswählen, deren Vorgaben übernommen werden sollen.";
            return;
        }
        using var db = new AppDbContext();
        var source = IndustryScope.Visible(db.Workstations).AsNoTracking().FirstOrDefault(x => x.Id == sourceId);
        if (source is null)
        {
            StatusMessage = "Die ausgewählte Station wurde nicht gefunden.";
            return;
        }
        var draft = new Workstation();
        StationSetup.CopySettings(source, draft);
        Area = draft.Area;
        Type = draft.Type;
        Color = draft.Color;
        Location = draft.Location;
        Notes = draft.Notes ?? string.Empty;
        MinimumStaff = draft.MinimumStaff;
        OptimalStaff = draft.OptimalStaff;
        MaximumStaff = draft.MaximumStaff;
        SelectedRequiredQualification = Qualifications.FirstOrDefault(x => x.Id == draft.RequiredQualificationId)
                                        ?? Qualifications.FirstOrDefault(x => x.Id is null);
        SelectedResponsible = Employees.FirstOrDefault(x => x.Id == draft.ResponsibleEmployeeId)
                              ?? Employees.FirstOrDefault(x => x.Id is null);
        SelectedDeputy = Employees.FirstOrDefault(x => x.Id == draft.DeputyEmployeeId)
                         ?? Employees.FirstOrDefault(x => x.Id is null);
        RequiresOnCall = draft.RequiresOnCall;
        SelectedOnCallShift = ShiftOptions.FirstOrDefault(x => x.Id == draft.OnCallShiftId)
                              ?? ShiftOptions.FirstOrDefault(x => x.Id is null);
        RestHours = draft.RestHours;
        MinimumStaffCritical = draft.MinimumStaffCritical;
        RequiresHandover = draft.RequiresHandover;
        ShowInPlanning = draft.ShowInPlanning;
        SetOperatingDays(draft.OperatingDaysMask);
        var requirements = StationSetup.ParseRequirements(draft.StaffingRequirementsJson);
        ApplyRequirementsToRows(requirements);
        LoadShiftRules(SelectedWorkstation?.Id, requirements);
        // Schichtmodell der Quelle übernehmen.
        var sourceRules = db.WorkstationShiftRules.AsNoTracking()
            .Where(x => x.WorkstationId == sourceId).ToList();
        foreach (var row in ShiftRules)
        {
            var rule = sourceRules.FirstOrDefault(x => x.ShiftId == row.ShiftId);
            row.IsEnabled = rule is not null;
            row.Monday = rule?.Monday ?? false;
            row.Tuesday = rule?.Tuesday ?? false;
            row.Wednesday = rule?.Wednesday ?? false;
            row.Thursday = rule?.Thursday ?? false;
            row.Friday = rule?.Friday ?? false;
            row.Saturday = rule?.Saturday ?? false;
            row.Sunday = rule?.Sunday ?? false;
        }
        RefreshShiftModelText();
        StatusMessage = $"Vorgaben von „{source.Name}“ übernommen – jetzt frei anpassen und speichern. " +
                        "Name und Kurzcode wurden bewusst nicht kopiert.";
    }

    /// <summary>Station duplizieren, wahlweise mit Untereinheiten.</summary>
    [RelayCommand]
    private void DuplicateStation()
    {
        if (SelectedWorkstation is null)
        {
            StatusMessage = $"Bitte zuerst eine {RootLabel} in der Liste auswählen.";
            return;
        }
        var answer = MessageBox.Show(
            $"„{SelectedWorkstation.Name}“ duplizieren?\n\n" +
            $"Ja = mit Untereinheiten, Nein = nur die {RootLabel} mit ihren Vorgaben, " +
            "Abbrechen = nichts tun. Planungen werden nicht kopiert.",
            $"{RootLabel} duplizieren",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel)
            return;
        var withChildren = answer == MessageBoxResult.Yes;

        using var db = new AppDbContext();
        var all = IndustryScope.Visible(db.Workstations).ToList();
        var source = all.FirstOrDefault(x => x.Id == SelectedWorkstation.Id);
        if (source is null)
        {
            StatusMessage = "Die ausgewählte Station wurde nicht mehr gefunden. Bitte Liste aktualisieren.";
            Load();
            return;
        }
        var copy = new Workstation
        {
            Name = StationSetup.UniqueCopyName(source.Name, all.Select(x => x.Name)),
            Code = string.Empty,
            ParentWorkstationId = source.ParentWorkstationId,
            IsActive = source.IsActive,
            SortOrder = source.SortOrder
        };
        StationSetup.CopySettings(source, copy);
        db.Workstations.Add(copy);
        db.SaveChanges();
        CopyShiftRules(db, source.Id, copy.Id);

        var copiedChildren = 0;
        if (withChildren)
        {
            var takenNames = all.Select(x => x.Name).Append(copy.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            copiedChildren = CopyChildren(db, all, source.Id, copy, takenNames);
        }
        db.SaveChanges();
        Load(copy.Id);
        StatusMessage = $"„{copy.Name}“ angelegt" +
                        (withChildren ? $" inkl. {copiedChildren} Untereinheit(en)" : " ohne Untereinheiten") +
                        ". Kurzcode bitte neu vergeben, Vorgaben frei anpassbar.";
    }

    private static void CopyShiftRules(AppDbContext db, int sourceId, int targetId)
    {
        foreach (var rule in db.WorkstationShiftRules.AsNoTracking()
                     .Where(x => x.WorkstationId == sourceId).ToList())
        {
            db.WorkstationShiftRules.Add(new WorkstationShiftRule
            {
                WorkstationId = targetId,
                ShiftId = rule.ShiftId,
                Monday = rule.Monday, Tuesday = rule.Tuesday, Wednesday = rule.Wednesday,
                Thursday = rule.Thursday, Friday = rule.Friday,
                Saturday = rule.Saturday, Sunday = rule.Sunday
            });
        }
    }

    private int CopyChildren(
        AppDbContext db, List<Workstation> all, int sourceParentId,
        Workstation targetParent, HashSet<string> takenNames)
    {
        var count = 0;
        foreach (var child in all.Where(x => x.ParentWorkstationId == sourceParentId)
                     .OrderBy(x => x.SortOrder).ThenBy(x => x.Name))
        {
            var name = child.Name;
            if (!takenNames.Add(name))
            {
                name = StationSetup.UniqueCopyName(child.Name, takenNames);
                takenNames.Add(name);
            }
            var copy = new Workstation
            {
                Name = name,
                Code = string.Empty,
                ParentWorkstationId = targetParent.Id,
                IsActive = child.IsActive,
                SortOrder = child.SortOrder
            };
            StationSetup.CopySettings(child, copy);
            db.Workstations.Add(copy);
            db.SaveChanges();
            CopyShiftRules(db, child.Id, copy.Id);
            count += 1 + CopyChildren(db, all, child.Id, copy, takenNames);
        }
        return count;
    }

    /// <summary>Weitere Untereinheiten an eine bestehende Station anhängen.</summary>
    [RelayCommand]
    private void AddStructureToStation()
    {
        if (SelectedWorkstation is null)
        {
            StatusMessage = $"Bitte zuerst eine {RootLabel} auswählen oder neu erstellen und speichern.";
            return;
        }
        if (StructureUnitCount <= 0)
        {
            StatusMessage = "Bitte die Anzahl Untereinheiten (z. B. Zimmer) eingeben.";
            return;
        }
        using var db = new AppDbContext();
        var station = IndustryScope.Visible(db.Workstations).FirstOrDefault(x => x.Id == SelectedWorkstation.Id);
        if (station is null)
        {
            StatusMessage = "Die ausgewählte Station wurde nicht mehr gefunden. Bitte Liste aktualisieren.";
            Load();
            return;
        }
        var preview = StationSetup.BuildStructure(
            station.Name, CurrentStructureOptions(),
            IndustryScope.Visible(db.Workstations).AsNoTracking().Select(x => x.Name).ToList());
        var created = CreateChildren(db, station, preview.Units);
        db.SaveChanges();
        Load(station.Id);
        StatusMessage = $"{created} Untereinheit(en) zu „{station.Name}“ hinzugefügt." +
                        (preview.SkippedDuplicates.Count > 0
                            ? $" Übersprungen (existiert bereits): {string.Join(", ", preview.SkippedDuplicates)}."
                            : string.Empty);
    }

    private int CreateChildren(
        AppDbContext db, Workstation parent, IReadOnlyList<StationChildSpec> specs)
    {
        var count = 0;
        foreach (var spec in specs)
        {
            var child = new Workstation
            {
                IndustryProfileId = parent.IndustryProfileId ?? Profile.Id,
                Name = spec.Name,
                Type = spec.Type,
                Area = parent.Area,
                Color = parent.Color,
                Location = parent.Location,
                ParentWorkstationId = parent.Id,
                MinimumStaff = 0,
                OptimalStaff = 1,
                MaximumStaff = Math.Max(1, parent.MaximumStaff),
                IsActive = true,
                OperatingDaysMask = parent.OperatingDaysMask,
                ShowInPlanning = parent.ShowInPlanning
            };
            db.Workstations.Add(child);
            db.SaveChanges();
            CopyShiftRules(db, parent.Id, child.Id);
            db.SaveChanges();
            count += 1 + CreateChildren(db, child, spec.Children);
        }
        return count;
    }

    [RelayCommand]
    private void ToggleStationActive()
    {
        if (SelectedWorkstation is null) return;
        using var db = new AppDbContext();
        var station = IndustryScope.Visible(db.Workstations).FirstOrDefault(x => x.Id == SelectedWorkstation.Id);
        if (station is null)
        {
            StatusMessage = "Die ausgewählte Station wurde nicht mehr gefunden. Bitte Liste aktualisieren.";
            Load();
            return;
        }
        station.IsActive = !station.IsActive;
        db.SaveChanges();
        Load(station.Id);
        StatusMessage = station.IsActive
            ? $"„{station.Name}“ ist wieder aktiv."
            : $"„{station.Name}“ deaktiviert – Planungen und Untereinheiten bleiben erhalten.";
    }

    [RelayCommand]
    private void MoveStation(string? direction)
    {
        if (SelectedWorkstation is null) return;
        var delta = direction == "up" ? -1 : 1;
        using var db = new AppDbContext();
        var siblings = IndustryScope.Visible(db.Workstations)
            .Where(x => x.ParentWorkstationId == SelectedWorkstation.ParentWorkstationId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name)
            .ToList();
        var index = siblings.FindIndex(x => x.Id == SelectedWorkstation.Id);
        var swapIndex = index + delta;
        if (index < 0 || swapIndex < 0 || swapIndex >= siblings.Count)
        {
            StatusMessage = "Weiter in diese Richtung geht es nicht.";
            return;
        }
        // Reihenfolge explizit festschreiben, damit Sortierung stabil bleibt.
        for (var i = 0; i < siblings.Count; i++)
            siblings[i].SortOrder = (i + 1) * 10;
        (siblings[index].SortOrder, siblings[swapIndex].SortOrder) =
            (siblings[swapIndex].SortOrder, siblings[index].SortOrder);
        db.SaveChanges();
        Load(SelectedWorkstation.Id);
        StatusMessage = "Reihenfolge angepasst.";
    }

    // Vorgaben für Schichten/Qualifikationen ausserhalb der sichtbaren
    // Branche bleiben beim Speichern erhalten (V16, kein Datenverlust).
    private StationRequirements preservedRequirements = StationRequirements.Empty;

    private void ApplyRequirementsToRows(StationRequirements requirements)
    {
        preservedRequirements = requirements;
        foreach (var row in QualificationRequirements)
        {
            var requirement = requirements.Qualifications
                .FirstOrDefault(x => x.QualificationId == row.QualificationId);
            row.MinimumCount = requirement?.MinimumCount ?? 0;
            row.IsRequired = requirement is not null;
        }
    }

    private StationRequirements CollectRequirements()
    {
        var shiftRequirements = ShiftRules
            .Where(x => x.RequirementMinimum > 0 || x.RequirementOptimal > 0 || x.RequirementMaximum > 0)
            .Select(x => new StationShiftRequirement(
                x.ShiftId, x.ShiftName,
                x.RequirementMinimum,
                Math.Max(x.RequirementOptimal, x.RequirementMinimum),
                Math.Max(x.RequirementMaximum, Math.Max(x.RequirementOptimal, x.RequirementMinimum))))
            .ToList();
        var visibleShiftIds = ShiftRules.Select(x => x.ShiftId).ToHashSet();
        shiftRequirements.AddRange(preservedRequirements.Shifts
            .Where(x => !visibleShiftIds.Contains(x.ShiftId)));
        var qualificationRequirements = QualificationRequirements
            .Where(x => x.IsRequired && x.MinimumCount > 0)
            .Select(x => new StationQualificationRequirement(
                x.QualificationId, x.QualificationName, x.MinimumCount))
            .ToList();
        var visibleQualificationIds =
            QualificationRequirements.Select(x => x.QualificationId).ToHashSet();
        qualificationRequirements.AddRange(preservedRequirements.Qualifications
            .Where(x => !visibleQualificationIds.Contains(x.QualificationId)));
        return new StationRequirements(shiftRequirements, qualificationRequirements);
    }

    [RelayCommand]
    private void ApplyShiftPreset(string? preset)
    {
        if (ShiftRules.Count == 0)
            return;

        if (int.TryParse(preset, out var shiftCount))
        {
            shiftCount = Math.Clamp(shiftCount, 1, ShiftRules.Count);

            // V16: Schnellwahl folgt den Branchen-Vorlagen (Früh/Spät/Nacht
            // bzw. Früh-/Spätdienst), nicht der Startzeit; Pikett nie.
            var enabledNames = StationSetup.SelectPresetShiftNames(
                    Profile.Id, shiftCount, ShiftRules.Select(x => x.ShiftName))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var enabledShiftIds = ShiftRules
                .Where(x => enabledNames.Contains(x.ShiftName))
                .Select(x => x.ShiftId)
                .ToHashSet();

            foreach (var row in ShiftRules)
            {
                var enabled = enabledShiftIds.Contains(row.ShiftId);
                row.IsEnabled = enabled;
                row.Monday = row.Tuesday = row.Wednesday = row.Thursday = row.Friday = enabled;
                row.Saturday = row.Sunday = false;
            }
        }
        else if (string.Equals(preset, "MoFr", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var row in ShiftRules.Where(x => x.IsEnabled))
            {
                row.Monday = row.Tuesday = row.Wednesday = row.Thursday = row.Friday = true;
                row.Saturday = row.Sunday = false;
            }
        }
        else if (string.Equals(preset, "7Tage", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var row in ShiftRules.Where(x => x.IsEnabled))
                row.Monday = row.Tuesday = row.Wednesday = row.Thursday = row.Friday = row.Saturday = row.Sunday = true;
        }

        RefreshShiftModelText();
    }

    [RelayCommand]
    private void RefreshShiftModel() => RefreshShiftModelText();

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            StatusMessage = "Bitte einen Namen eingeben.";
            return;
        }

        if (MinimumStaff < 0 || OptimalStaff < MinimumStaff || MaximumStaff < OptimalStaff)
        {
            StatusMessage = "Besetzung muss gelten: Minimum ≤ Optimal ≤ Maximum.";
            return;
        }

        var configuredRules = ShiftRules
            .Where(x => x.IsEnabled && x.HasAnyDay)
            .ToList();
        if (IsActive && configuredRules.Count == 0)
        {
            StatusMessage = "Für einen aktiven Arbeitsplatz muss mindestens eine Schicht an mindestens einem Wochentag freigegeben sein.";
            return;
        }

        using var db = new AppDbContext();

        var identityError = StationSetup.ValidateIdentity(
            Name, Code,
            IndustryScope.Visible(db.Workstations).AsNoTracking().ToList(),
            SelectedWorkstation?.Id);
        if (identityError is not null)
        {
            StatusMessage = identityError;
            return;
        }
        if (!double.IsFinite(RestHours) || RestHours < 0 || RestHours > 24)
        {
            StatusMessage = "Ruhezeit muss zwischen 0 und 24 Stunden liegen.";
            return;
        }

        var parentWorkstationId = SelectedParentWorkstation?.Id;
        var allWorkstations = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Select(x => new { x.Id, x.Name, x.ParentWorkstationId })
            .ToList()
            .Select(x => new Workstation
            {
                Id = x.Id,
                Name = x.Name,
                ParentWorkstationId = x.ParentWorkstationId
            })
            .ToList();
        var parentError = WorkstationHierarchy.ValidateParentSelection(
            allWorkstations, SelectedWorkstation?.Id, parentWorkstationId);
        if (parentError is not null)
        {
            StatusMessage = parentError;
            return;
        }
        var childCount = SelectedWorkstation is null
            ? 0
            : allWorkstations.Count(x => x.ParentWorkstationId == SelectedWorkstation.Id);

        var incompatible = 0;
        if (SelectedWorkstation is not null &&
            HaveShiftRulesChanged(db, SelectedWorkstation.Id, configuredRules))
        {
            incompatible = CountIncompatibleFutureSlots(db, SelectedWorkstation.Id, configuredRules);
            if (incompatible > 0)
            {
                var answer = MessageBox.Show(
                    $"Durch dieses Schichtmodell liegen {incompatible} bereits geplante Produktionsschicht(en) künftig ausserhalb der Freigabe.\n\n" +
                    "Die bestehenden Produktionsschichten werden nicht automatisch verschoben. Schichtmodell trotzdem speichern?",
                    "Schichtmodell ändern",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes)
                {
                    StatusMessage = "Speichern abgebrochen. Das bisherige Schichtmodell bleibt unverändert.";
                    return;
                }
            }
        }

        using var tx = db.Database.BeginTransaction();
        Workstation entity;
        var createdChildren = 0;
        IReadOnlyList<string> skippedChildren = Array.Empty<string>();
        try
        {
            if (SelectedWorkstation is null)
            {
                entity = new Workstation();
                db.Workstations.Add(entity);
            }
            else
            {
                entity = IndustryScope.Visible(db.Workstations)
                    .FirstOrDefault(x => x.Id == SelectedWorkstation.Id)
                    ?? throw new InvalidOperationException(
                        "Die ausgewählte Station wurde nicht mehr gefunden. Bitte Liste aktualisieren.");
            }
            entity.IndustryProfileId ??= Profile.Id;

            entity.Name = Name.Trim();
            entity.Area = Area.Trim();
            entity.Type = string.IsNullOrWhiteSpace(Type) ? "Arbeitsplatz" : Type.Trim();
            entity.ParentWorkstationId = parentWorkstationId;
            entity.MinimumStaff = MinimumStaff;
            entity.OptimalStaff = OptimalStaff;
            entity.MaximumStaff = MaximumStaff;
            entity.RequiredQualificationId = SelectedRequiredQualification?.Id;
            entity.RequiredQualificationLevel = entity.RequiredQualificationId.HasValue
                ? SelectedRequiredQualificationLevel?.Level ?? 2
                : 0;
            entity.IsActive = IsActive;
            entity.Code = Code.Trim();
            entity.Color = Color.Trim();
            entity.Location = Location.Trim();
            entity.Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
            entity.ResponsibleEmployeeId = SelectedResponsible?.Id;
            entity.DeputyEmployeeId = SelectedDeputy?.Id;
            entity.RequiresOnCall = RequiresOnCall;
            entity.OnCallShiftId = SelectedOnCallShift?.Id;
            entity.RestHours = RestHours;
            entity.MinimumStaffCritical = MinimumStaffCritical;
            entity.RequiresHandover = RequiresHandover;
            entity.ShowInPlanning = ShowInPlanning;
            entity.SortOrder = SortOrder;
            entity.OperatingDaysMask = OperatingDaysMask;
            var requirementsJson = StationSetup.SerializeRequirements(CollectRequirements());
            entity.StaffingRequirementsJson =
                string.IsNullOrEmpty(requirementsJson) ? null : requirementsJson;

            // Bei Neuanlagen wird die Id für die nachfolgenden Schichtregeln benötigt.
            db.SaveChanges();

            // Nur Regeln sichtbarer Schichten ersetzen; Regeln anderer
            // Branchen bleiben erhalten (V16).
            var visibleShiftIds = ShiftRules.Select(x => x.ShiftId).ToList();
            var oldRules = db.WorkstationShiftRules
                .Where(x => x.WorkstationId == entity.Id &&
                            visibleShiftIds.Contains(x.ShiftId))
                .ToList();
            if (oldRules.Count > 0)
                db.WorkstationShiftRules.RemoveRange(oldRules);

            foreach (var row in configuredRules)
            {
                db.WorkstationShiftRules.Add(new WorkstationShiftRule
                {
                    WorkstationId = entity.Id,
                    ShiftId = row.ShiftId,
                    Monday = row.Monday,
                    Tuesday = row.Tuesday,
                    Wednesday = row.Wednesday,
                    Thursday = row.Thursday,
                    Friday = row.Friday,
                    Saturday = row.Saturday,
                    Sunday = row.Sunday
                });
            }

            db.SaveChanges();

            // V10: gewünschte Untereinheiten (Zimmer/Betten …) gleich mit
            // anlegen; vorhandene Namen werden übersprungen, nie dupliziert.
            if (StructureUnitCount > 0)
            {
                var preview = StationSetup.BuildStructure(
                    entity.Name, CurrentStructureOptions(),
                    IndustryScope.Visible(db.Workstations).AsNoTracking().Select(x => x.Name).ToList());
                createdChildren = CreateChildren(db, entity, preview.Units);
                skippedChildren = preview.SkippedDuplicates;
            }

            db.SaveChanges();
            tx.Commit();
        }
        catch (Exception ex)
        {
            tx.Rollback();
            StatusMessage = $"Arbeitsplatz und Schichtmodell wurden nicht gespeichert: {ex.Message}";
            return;
        }

        var entityId = entity.Id;
        var hasQualification = entity.RequiredQualificationId.HasValue;
        Load(entityId);
        var hierarchyNote = !IsActive && childCount > 0
            ? $" Hinweis: {childCount} untergeordnete Arbeitsplätze bleiben diesem deaktivierten Arbeitsplatz zugeordnet."
            : string.Empty;
        StatusMessage = (incompatible > 0
            ? $"Arbeitsplatz und Schichtmodell gespeichert. {incompatible} bestehende Produktionsschicht(en) liegen weiterhin ausserhalb des neuen Modells und wurden bewusst nicht verschoben."
            : hasQualification
                ? "Arbeitsplatz inklusive Qualifikationspflicht und Schichtmodell gespeichert."
                : "Arbeitsplatz inklusive Schichtmodell gespeichert.") + hierarchyNote;
    }

    [RelayCommand]
    private void Delete()
    {
        if (SelectedWorkstation is null) return;
        using var db = new AppDbContext();
        var id = SelectedWorkstation.Id;
        var childCount = IndustryScope.Visible(db.Workstations).Count(x => x.ParentWorkstationId == id);
        if (childCount > 0)
        {
            StatusMessage = $"Arbeitsplatz kann nicht entfernt werden, da ihm {childCount} untergeordnete Arbeitsplätze zugeordnet sind. " +
                            "Bitte diese zuerst einem anderen übergeordneten Arbeitsplatz zuordnen oder entfernen.";
            return;
        }
        if (db.PlanningAssignments.Any(x => x.WorkstationId == id) ||
            db.ProductionOrders.Any(x => x.WorkstationId == id))
        {
            StatusMessage = "Arbeitsplatz kann nicht entfernt werden, da Planungen oder Produktionsaufträge vorhanden sind. Bitte deaktivieren.";
            return;
        }

        if (MessageBox.Show(
                $"Arbeitsplatz „{SelectedWorkstation.Name}“ wirklich entfernen?\n\nDer Datensatz bleibt im Papierkorb und Audit-Log erhalten.",
                "Arbeitsplatz entfernen", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var entity = IndustryScope.Visible(db.Workstations).FirstOrDefault(x => x.Id == id);
        if (entity is null)
        {
            StatusMessage = "Der ausgewählte Arbeitsplatz wurde nicht mehr gefunden. Bitte Liste aktualisieren.";
            Load();
            return;
        }
        RecycleBinService.ArchiveDeletion(db, entity, id.ToString(), $"Arbeitsplatz {entity.Name} · {entity.Area}");
        db.Workstations.Remove(entity);
        db.SaveChanges();
        Load();
        NewWorkstation();
        StatusMessage = "Arbeitsplatz entfernt und im Papierkorb archiviert.";
    }

    private void Load(int? selectId = null)
    {
        using var db = new AppDbContext();

        var qualificationId = SelectedRequiredQualification?.Id;
        var responsibleId = SelectedResponsible?.Id;
        var deputyId = SelectedDeputy?.Id;
        var onCallShiftId = SelectedOnCallShift?.Id;
        var requirementState = QualificationRequirements
            .ToDictionary(x => x.QualificationId, x => (x.IsRequired, x.MinimumCount));

        Employees.Clear();
        Employees.Add(new WorkstationEmployeeOption(null, "— keine —"));
        foreach (var employee in db.Employees.AsNoTracking()
                     .Where(x => x.IsActive)
                     .OrderBy(x => x.LastName).ThenBy(x => x.FirstName))
            Employees.Add(new WorkstationEmployeeOption(
                employee.Id, $"{employee.LastName}, {employee.FirstName}"));
        SelectedResponsible = Employees.FirstOrDefault(x => x.Id == responsibleId)
                              ?? Employees.FirstOrDefault(x => x.Id is null);
        SelectedDeputy = Employees.FirstOrDefault(x => x.Id == deputyId)
                         ?? Employees.FirstOrDefault(x => x.Id is null);

        ShiftOptions.Clear();
        ShiftOptions.Add(new WorkstationShiftOption(null, "— keine (Pikett/Bereitschaft erkennen) —"));
        foreach (var shift in IndustryScope.Visible(db.Shifts).AsNoTracking().AsEnumerable()
                     .OrderBy(x => x.StartTime).ThenBy(x => x.Name))
            ShiftOptions.Add(new WorkstationShiftOption(shift.Id, shift.Name));
        SelectedOnCallShift = ShiftOptions.FirstOrDefault(x => x.Id == onCallShiftId)
                              ?? ShiftOptions.FirstOrDefault(x => x.Id is null);

        QualificationRequirements.Clear();
        foreach (var qualification in IndustryScope.Visible(db.Qualifications).AsNoTracking().OrderBy(x => x.Name))
        {
            requirementState.TryGetValue(qualification.Id, out var state);
            QualificationRequirements.Add(new StationQualificationRequirementRow
            {
                QualificationId = qualification.Id,
                QualificationName = qualification.Name,
                IsRequired = state.IsRequired,
                MinimumCount = state.MinimumCount
            });
        }

        Qualifications.Clear();
        Qualifications.Add(new WorkstationQualificationOption(null, "Keine Pflichtqualifikation"));
        foreach (var q in IndustryScope.Visible(db.Qualifications).AsNoTracking().OrderBy(x => x.Name))
            Qualifications.Add(new WorkstationQualificationOption(q.Id, q.Name));

        var items = IndustryScope.Visible(db.Workstations).AsNoTracking()
            .Include(x => x.RequiredQualification)
            .Include(x => x.ShiftRules)
                .ThenInclude(x => x.Shift)
            .ToList();
        Workstations.Clear();
        // Baum-Sortierung: Kinder direkt unter ihren Eltern, mit Pfad/Ebene.
        foreach (var item in WorkstationHierarchy.SortTree(items))
        {
            item.ShiftModelSummary = BuildShiftModelSummary(item.ShiftRules);
            Workstations.Add(item);
        }

        CopySourceOptions.Clear();
        CopySourceOptions.Add(new WorkstationParentOption(null, "— Vorgaben von … übernehmen —"));
        foreach (var candidate in Workstations
                     .OrderBy(x => x.HierarchyPath, StringComparer.CurrentCultureIgnoreCase))
            CopySourceOptions.Add(new WorkstationParentOption(
                candidate.Id, $"{candidate.HierarchyPath} ({candidate.Type})"));
        SelectedCopySource = CopySourceOptions[0];

        SelectedRequiredQualification = Qualifications.FirstOrDefault(x => x.Id == qualificationId)
                                        ?? Qualifications.FirstOrDefault(x => x.Id is null);
        SelectedRequiredQualificationLevel ??= SkillLevels.First(x => x.Level == QualificationLevelCatalog.Qualified);
        SelectedWorkstation = selectId is null ? null : Workstations.FirstOrDefault(x => x.Id == selectId);
        if (SelectedWorkstation is null)
            RebuildParentOptions(null, SelectedParentWorkstation?.Id);
        if (selectId is null && ShiftRules.Count == 0)
            LoadShiftRules(null);
    }

    /// <summary>
    /// Auswahl für den übergeordneten Arbeitsplatz: „keiner“ plus alle
    /// Arbeitsplätze ausser sich selbst und den eigenen Nachfahren
    /// (Zyklus-Schutz bereits in der Auswahl).
    /// </summary>
    private void RebuildParentOptions(int? forWorkstationId, int? selectedParentId)
    {
        var descendants = forWorkstationId is int id
            ? WorkstationHierarchy.GetDescendantIds(Workstations.ToList(), id)
            : new HashSet<int>();
        ParentOptions.Clear();
        ParentOptions.Add(new WorkstationParentOption(null, "— keiner (oberste Ebene) —"));
        foreach (var candidate in Workstations
                     .Where(x => x.Id != forWorkstationId && !descendants.Contains(x.Id))
                     .OrderBy(x => x.HierarchyPath, StringComparer.CurrentCultureIgnoreCase))
        {
            var label = string.IsNullOrWhiteSpace(candidate.Type)
                ? candidate.HierarchyPath
                : $"{candidate.HierarchyPath} ({candidate.Type})";
            ParentOptions.Add(new WorkstationParentOption(candidate.Id, label));
        }
        SelectedParentWorkstation = ParentOptions.FirstOrDefault(x => x.Id == selectedParentId)
                                    ?? ParentOptions[0];
    }

    private void LoadShiftRules(int? workstationId, StationRequirements? requirements = null)
    {
        using var db = new AppDbContext();
        var shifts = IndustryScope.Visible(db.Shifts).AsNoTracking()
            .AsEnumerable()
            .OrderBy(x => x.StartTime)
            .ThenBy(x => x.Name)
            .ToList();
        var saved = workstationId.HasValue
            ? db.WorkstationShiftRules.AsNoTracking().Where(x => x.WorkstationId == workstationId.Value).ToList()
            : new List<WorkstationShiftRule>();

        ShiftRules.Clear();
        foreach (var shift in shifts)
        {
            var rule = saved.FirstOrDefault(x => x.ShiftId == shift.Id);
            // V16: Pro-Schicht-Vorgaben laden statt sie zu verlieren.
            var requirement = requirements?.Shifts
                .FirstOrDefault(x => x.ShiftId == shift.Id);
            ShiftRules.Add(new WorkstationShiftRuleRow
            {
                ShiftId = shift.Id,
                ShiftName = shift.Name,
                TimeText = $"{shift.StartTime:hh\\:mm}–{shift.EndTime:hh\\:mm}",
                IsEnabled = rule is not null,
                Monday = rule?.Monday ?? false,
                Tuesday = rule?.Tuesday ?? false,
                Wednesday = rule?.Wednesday ?? false,
                Thursday = rule?.Thursday ?? false,
                Friday = rule?.Friday ?? false,
                Saturday = rule?.Saturday ?? false,
                Sunday = rule?.Sunday ?? false,
                RequirementMinimum = requirement?.MinimumStaff ?? 0,
                RequirementOptimal = requirement?.OptimalStaff ?? 0,
                RequirementMaximum = requirement?.MaximumStaff ?? 0
            });
        }
        RefreshShiftModelText();
    }

    private static bool HaveShiftRulesChanged(
        AppDbContext db,
        int workstationId,
        IReadOnlyCollection<WorkstationShiftRuleRow> configuredRules)
    {
        var configuredIds = configuredRules.Select(x => x.ShiftId).ToHashSet();
        var visibleIds = IndustryScope.Visible(db.Shifts).Select(s => s.Id).ToHashSet();
        var saved = db.WorkstationShiftRules.AsNoTracking()
            .Where(x => x.WorkstationId == workstationId)
            .ToList()
            .Where(x => configuredIds.Contains(x.ShiftId) || visibleIds.Contains(x.ShiftId))
            .ToList();
        if (saved.Count != configuredRules.Count)
            return true;

        foreach (var row in configuredRules)
        {
            var existing = saved.FirstOrDefault(x => x.ShiftId == row.ShiftId);
            if (existing is null ||
                existing.Monday != row.Monday ||
                existing.Tuesday != row.Tuesday ||
                existing.Wednesday != row.Wednesday ||
                existing.Thursday != row.Thursday ||
                existing.Friday != row.Friday ||
                existing.Saturday != row.Saturday ||
                existing.Sunday != row.Sunday)
                return true;
        }

        return false;
    }

    private static int CountIncompatibleFutureSlots(
        AppDbContext db,
        int workstationId,
        IReadOnlyCollection<WorkstationShiftRuleRow> configuredRules)
    {
        var futureSlots = db.ProductionRunSlots.AsNoTracking()
            .Include(x => x.ProductionOrder)
            .Where(x => x.ProductionOrder.WorkstationId == workstationId && x.Date.Date >= DateTime.Today)
            .ToList();

        return futureSlots.Count(slot =>
        {
            var rule = configuredRules.FirstOrDefault(x => x.ShiftId == slot.ShiftId);
            return rule is null || !rule.IsAllowed(slot.Date.DayOfWeek);
        });
    }

    private void RefreshShiftModelText() => ShiftModelText = BuildShiftModelSummary(ShiftRules);

    private static string BuildShiftModelSummary(IEnumerable<WorkstationShiftRule> rules)
    {
        var rows = rules.Select(x => new WorkstationShiftRuleRow
        {
            ShiftId = x.ShiftId,
            ShiftName = x.Shift?.Name ?? string.Empty,
            IsEnabled = true,
            Monday = x.Monday,
            Tuesday = x.Tuesday,
            Wednesday = x.Wednesday,
            Thursday = x.Thursday,
            Friday = x.Friday,
            Saturday = x.Saturday,
            Sunday = x.Sunday
        });
        return BuildShiftModelSummary(rows);
    }

    private static string BuildShiftModelSummary(IEnumerable<WorkstationShiftRuleRow> source)
    {
        var rows = source.Where(x => x.IsEnabled && x.HasAnyDay).ToList();
        if (rows.Count == 0)
            return "Nicht konfiguriert";

        var baseName = rows.Count == 1 && rows[0].ShiftName.Contains("tag", StringComparison.OrdinalIgnoreCase)
            ? "Tagschicht"
            : rows.Count == 1 ? "1-Schicht"
            : $"{rows.Count}-Schicht";

        var moFr = rows.All(x => x.Monday && x.Tuesday && x.Wednesday && x.Thursday && x.Friday && !x.Saturday && !x.Sunday);
        var allDays = rows.All(x => x.Monday && x.Tuesday && x.Wednesday && x.Thursday && x.Friday && x.Saturday && x.Sunday);
        var days = allDays ? "7 Tage" : moFr ? "Mo–Fr" : "individuell";
        return $"{baseName} · {days}";
    }
}

public sealed record WorkstationQualificationOption(int? Id, string Name);

public sealed record WorkstationParentOption(int? Id, string Label);

public sealed record WorkstationEmployeeOption(int? Id, string Name);

public sealed record WorkstationShiftOption(int? Id, string Name);

public partial class StationQualificationRequirementRow : ObservableObject
{
    public int QualificationId { get; set; }
    public string QualificationName { get; set; } = string.Empty;
    [ObservableProperty] private bool isRequired;
    [ObservableProperty] private int minimumCount;
}

public partial class WorkstationShiftRuleRow : ObservableObject
{
    public int ShiftId { get; set; }
    public string ShiftName { get; set; } = string.Empty;
    public string TimeText { get; set; } = string.Empty;
    [ObservableProperty] private bool isEnabled;
    [ObservableProperty] private bool monday;
    [ObservableProperty] private bool tuesday;
    [ObservableProperty] private bool wednesday;
    [ObservableProperty] private bool thursday;
    [ObservableProperty] private bool friday;
    [ObservableProperty] private bool saturday;
    [ObservableProperty] private bool sunday;

    // Besetzungs-Vorgabe dieser Station für diese Schicht (0 = keine Vorgabe).
    [ObservableProperty] private int requirementMinimum;
    [ObservableProperty] private int requirementOptimal;
    [ObservableProperty] private int requirementMaximum;

    public bool HasAnyDay => Monday || Tuesday || Wednesday || Thursday || Friday || Saturday || Sunday;

    public bool IsAllowed(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => Monday,
        DayOfWeek.Tuesday => Tuesday,
        DayOfWeek.Wednesday => Wednesday,
        DayOfWeek.Thursday => Thursday,
        DayOfWeek.Friday => Friday,
        DayOfWeek.Saturday => Saturday,
        DayOfWeek.Sunday => Sunday,
        _ => false
    };
}
