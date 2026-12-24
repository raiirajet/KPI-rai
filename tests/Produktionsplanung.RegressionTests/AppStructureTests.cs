using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;
using System.Windows;
using System.Windows.Controls;

internal static partial class Program
{
    private static void ClearStructureNavigationDashboardAndFirstSteps()
    {
        // Navigation (V11): eine Gruppe pro Arbeitsbereich, klare Reihenfolge.
        Check(NavigationStructure.Groups.Select(x => x.Id).SequenceEqual(new[]
            {
                NavigationStructure.OverviewId, NavigationStructure.PlanningId,
                NavigationStructure.PeopleId, NavigationStructure.OperationsId,
                NavigationStructure.ProductionId, NavigationStructure.AdminId
            }),
            "Navigation groups must follow Übersicht/Planung/Personal/Betrieb/Produktion/Verwaltung");
        var allButtons = NavigationStructure.Groups.SelectMany(x => x.ButtonNames).ToList();
        Check(allButtons.Count == allButtons.Distinct().Count(),
            "Every navigation entry must belong to exactly one group");
        Check(NavigationStructure.Groups.Single(x => x.Id == NavigationStructure.PlanningId)
                .ButtonNames.Contains("ShiftHandoverButton"),
            "Shift handover belongs to Planung, not Produktion");
        Check(NavigationStructure.Groups.Single(x => x.Id == NavigationStructure.OverviewId)
                .ButtonNames.Contains("AnalyticsButton"),
            "Analytics belongs to Übersicht");
        Check(NavigationStructure.Groups.Single(x => x.Id == NavigationStructure.ProductionId)
                .ButtonNames.Contains("ArticlesButton"),
            "Articles belong to Produktion");

        var hospital = IndustryProfiles.Resolve(IndustryProfiles.HospitalId);
        var production = IndustryProfiles.Resolve(IndustryProfiles.ProductionId);
        Check(NavigationStructure.VisibleGroups(hospital)
                .All(x => x.Id != NavigationStructure.ProductionId),
            "Spital must not show the Produktion group");
        Check(NavigationStructure.VisibleGroups(production)
                .Any(x => x.Id == NavigationStructure.ProductionId),
            "Produktion must show the Produktion group");
        Check(NavigationStructure.OperationsTitle(IndustryProfiles.HospitalId) == "STATIONEN" &&
              NavigationStructure.OperationsTitle(IndustryProfiles.OfficeId) == "TEAMS & RÄUME" &&
              NavigationStructure.OperationsTitle(IndustryProfiles.ProductionId) == "LINIEN & ANLAGEN",
            "Operations group title must follow the industry profile");
        Check(NavigationStructure.IsButtonVisible("OnCallCalendarButton", hospital, false),
            "Pikett calendar must be visible in the Spital profile");
        Check(!NavigationStructure.IsButtonVisible("OnCallCalendarButton", production, false),
            "Pikett calendar must stay hidden for non-admins outside Spital");
        // V16 bewusst geändert: Pikett nur Spital, auch für Admins
        // (Testen über Profilwechsel, keine gemischten Branchen mehr).
        Check(!NavigationStructure.IsButtonVisible("OnCallCalendarButton", production, true),
            "Pikett calendar stays hidden outside Spital even for admins (V16)");
        Check(!NavigationStructure.IsButtonVisible("ProductionOrdersButton", hospital, true),
            "Production modules stay hidden in Spital even for admins");

        // Dashboard (V11): nur Besetzung + Handlungsbedarf standardmässig offen.
        Check(DashboardSections.IsExpandedByDefault(DashboardSections.Staffing) &&
              DashboardSections.IsExpandedByDefault(DashboardSections.Issues) &&
              !DashboardSections.IsExpandedByDefault(DashboardSections.More),
            "Dashboard secondary sections must start collapsed under Mehr anzeigen");
        Check(DashboardSections.StatusSentence(2, 5, 1, 80)
                .Contains("2 kritische Punkte"),
            "Status sentence must lead with critical problems");
        Check(DashboardSections.StatusSentence(0, 0, 0, 100)
                .Contains("Alles besetzt"),
            "Status sentence must confirm a fully staffed day");

        // Erste Schritte: neu sichtbar, erledigt/weggeklickt unsichtbar.
        var fresh = FirstSteps.Build(false, false, false, false, false, "Station");
        Check(fresh.ShowChecklist && fresh.Items.Count == 4 &&
              fresh.ProgressText == "0 von 4 erledigt",
            "New users must see the Erste Schritte checklist");
        Check(fresh.Items[0].Title.Contains("Station"),
            "Checklist must use the profile root label");
        var done = FirstSteps.Build(true, true, true, true, false, "Station");
        Check(!done.ShowChecklist && done.ProgressText == "4 von 4 erledigt",
            "Checklist must disappear when everything is done");
        Check(!FirstSteps.Build(false, false, false, false, true, "Station").ShowChecklist,
            "Dismissed checklist must stay hidden until re-enabled in settings");
        Check(FirstSteps.Build(true, true, true, false, false, "Team").ShowChecklist,
            "Checklist stays while nothing is planned yet");

        // Assistent-Schritte: 8 Schritte mit Fortschritt.
        Check(SetupWizardSteps.Count == 8 &&
              SetupWizardSteps.All[0].Key == "branche" &&
              SetupWizardSteps.All[^1].Key == "zusammenfassung",
            "Setup wizard must run Branche to Zusammenfassung in 8 steps");
        Check(SetupWizardSteps.ProgressText(0) == "Schritt 1 von 8" &&
              SetupWizardSteps.ProgressText(7) == "Schritt 8 von 8",
            "Wizard progress text must name the current step");

        // Echte Navigation im Fenster: Gruppenköpfe vorhanden, Produktion
        // im Spital-Profil ausgeblendet, Stationen-Überschrift aktiv.
        SessionService.SignIn(new UserAccount
        {
            Id = 77, Username = "structure-admin", Role = UserRoles.Administrator
        });
        IndustryProfileService.SwitchProfile(hospital);
        var window = new Produktionsplanung.App.MainWindow();
        try
        {
            foreach (var name in new[]
                     {
                         "OverviewGroupHeader", "PlanningGroupHeader", "PeopleGroupHeader",
                         "OperationsGroupHeader", "ProductionGroupHeader", "SystemGroupHeader"
                     })
                Check(window.FindName(name) is Button, $"Navigation group header {name} missing");
            var operations = (Button)window.FindName("OperationsGroupHeader");
            Check(operations.Content?.ToString() == "STATIONEN",
                "Operations header must read STATIONEN in the Spital profile");
            var productionHeader = (Button)window.FindName("ProductionGroupHeader");
            Check(productionHeader.Visibility == Visibility.Collapsed,
                "Produktion group must be hidden in the Spital profile");
            var handover = (Button)window.FindName("ShiftHandoverButton");
            Check(handover.Visibility == Visibility.Visible,
                "Shift handover must stay reachable under Planung in Spital");
        }
        finally
        {
            window.Close();
            IndustryProfileService.SwitchProfile(production);
        }
    }

    private static void SetupWizardApplyIdempotentAndSkippable()
    {
        SessionService.SignIn(new UserAccount
        {
            Id = 78, Username = "wizard-admin", Role = UserRoles.Administrator
        });
        var hospital = IndustryProfiles.Resolve(IndustryProfiles.HospitalId);
        var draft = SetupWizardDraft.CreateDefault(hospital);
        draft.CompanyName = "Klinik Test";
        draft.SiteName = "Hauptstandort";
        // Eigene, eindeutige Einträge statt Demo-Namen, damit Zähler stimmen.
        draft.Shifts.Clear();
        draft.Shifts.Add(new SetupShiftDraft
        {
            Name = "Wizard Frühdienst", StartText = "06:30", EndText = "15:00", BreakMinutes = 30
        });
        draft.Shifts.Add(new SetupShiftDraft
        {
            Name = "Pikett Nacht", StartText = "22:00", EndText = "07:00", BreakMinutes = 0
        });
        draft.Shifts.Add(new SetupShiftDraft
        {
            Enabled = false, Name = "Wizard Ausgeschaltet", StartText = "08:00", EndText = "16:00"
        });
        draft.Qualifications.Clear();
        draft.Qualifications.Add(new SetupQualificationDraft { Name = "Wizard Pflege" });
        draft.Stations.Add(new SetupStationDraft
        {
            Name = "Station Wizard", Code = "STW", UnitCount = 2,
            SubUnitCountPerUnit = 1, MinimumStaff = 3, OptimalStaff = 5
        });
        draft.Rules.RequiresOnCall = true;
        draft.Rules.RestHours = 12;
        draft.Rules.MinimumStaffCritical = true;
        draft.Rules.RequiresHandover = true;
        draft.EmployeeNamesText = "Wanda Wizard\nWalter Wizard";

        var first = SetupWizardService.Apply(draft);
        Check(first.StationsCreated == 1 && first.SubUnitsCreated == 4,
            $"Wizard must create the station with rooms/beds, got {first.StationsCreated}/{first.SubUnitsCreated}");
        Check(first.EmployeesCreated == 2, "Wizard must create the quick-entered employees");
        Check(first.ShiftsCreated >= 1 && first.QualificationsCreated == 1,
            "Wizard must create enabled shifts and qualifications");

        using (var db = new AppDbContext())
        {
            var station = db.Workstations.Single(x => x.Name == "Station Wizard");
            Check(station.Code == "STW" && station.Type == "Station" &&
                  station.MinimumStaff == 3 && station.OptimalStaff == 5,
                "Wizard station must keep the user's own definitions");
            Check(station.RequiresOnCall && station.RestHours == 12 && station.RequiresHandover,
                "Wizard rules must land on the created station");
            Check(db.Workstations.Count(x => x.ParentWorkstationId == station.Id) == 2,
                "Wizard station must have its two rooms");
            Check(!db.Shifts.Any(x => x.Name == "Wizard Ausgeschaltet"),
                "Disabled shift suggestions must not be created");
            Check(db.WorkstationShiftRules.Any(x => x.WorkstationId == station.Id),
                "Wizard station must get shift rules for the enabled shifts");
        }
        var settings = AppSettingsService.Load();
        Check(settings.IndustryProfile == IndustryProfiles.HospitalId &&
              settings.IndustrySetupCompleted == true &&
              settings.CompanyName == "Klinik Test" && settings.SiteName == "Hauptstandort",
            "Wizard must persist profile, company and completed setup");
        Check(settings.DefaultRestHours == 12 && settings.DefaultRequiresOnCall,
            "Wizard rule defaults must be stored for future stations");

        // Zweite Übernahme (Assistent erneut): nichts doppelt, nichts gelöscht.
        int stationsBefore, employeesBefore, shiftsBefore;
        using (var db = new AppDbContext())
        {
            stationsBefore = db.Workstations.Count();
            employeesBefore = db.Employees.Count();
            shiftsBefore = db.Shifts.Count();
        }
        var second = SetupWizardService.Apply(draft);
        Check(second.StationsCreated == 0 && second.EmployeesCreated == 0 &&
              second.ShiftsCreated == 0 && second.QualificationsCreated == 0,
            "Re-running the wizard must be idempotent");
        Check(second.Skipped.Contains("Station Wizard"),
            "Existing stations must be reported as kept, not overwritten");
        using (var db = new AppDbContext())
        {
            Check(db.Workstations.Count() == stationsBefore &&
                  db.Employees.Count() == employeesBefore &&
                  db.Shifts.Count() == shiftsBefore,
                "Re-running the wizard must not duplicate or delete data");
        }

        // Überspringen: geleerte Bereiche legen nichts an und löschen nichts.
        var skippedDraft = SetupWizardDraft.CreateDefault(hospital);
        skippedDraft.Shifts.Clear();
        skippedDraft.Qualifications.Clear();
        skippedDraft.Stations.Clear();
        skippedDraft.EmployeeNamesText = string.Empty;
        var skipped = SetupWizardService.Apply(skippedDraft);
        Check(skipped.StationsCreated == 0 && skipped.EmployeesCreated == 0 &&
              skipped.ShiftsCreated == 0 && skipped.QualificationsCreated == 0,
            "Skipped wizard sections must create nothing");
        using (var db = new AppDbContext())
            Check(db.Workstations.Count() == stationsBefore,
                "Skipping must not delete existing stations");
    }
}
