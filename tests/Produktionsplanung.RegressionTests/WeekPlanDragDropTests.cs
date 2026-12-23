using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;
using Produktionsplanung.App.ViewModels;

internal static partial class Program
{
    private static void WeekPlanDragDropValidationAndMatrix()
    {
        var monday = WeekPlanDragDrop.MondayOf(new DateTime(2026, 12, 23));
        Check(monday.DayOfWeek == DayOfWeek.Monday, "MondayOf must return Monday");
        Check(WeekPlanDragDrop.WeekDays(monday).Count == 7, "Week must have seven days");
        Check(WeekPlanDragDrop.DayStatus(1, 2, 3) == "Rot", "Day below minimum is red");
        Check(WeekPlanDragDrop.DayStatus(2, 2, 3) == "Gelb", "Day below optimal is yellow");
        Check(WeekPlanDragDrop.DayStatus(3, 2, 3) == "Grün", "Day at optimal is green");

        var existing = new List<WeekPlanSlot>
        {
            new(1, 7, 10, 3, monday, TimeSpan.FromHours(6), TimeSpan.FromHours(14), "Frühschicht"),
            new(2, 7, 10, 4, monday.AddDays(1), TimeSpan.FromHours(22), TimeSpan.FromHours(6), "Nachtschicht")
        };
        var noAbsence = new List<WeekPlanAbsence>();

        // Doppelbelegung blockiert.
        var overlap = WeekPlanDragDrop.Validate(
            new WeekPlanSlot(0, 7, 11, 3, monday, TimeSpan.FromHours(7), TimeSpan.FromHours(15)),
            existing, noAbsence, true, null, true, "Station B", "Frühschicht");
        Check(!overlap.CanDrop && overlap.HardConflicts.Any(x => x.Contains("Doppelbelegung")),
            "Overlapping drop must be blocked");

        // Verschieben des eigenen Einsatzes ist kein Konflikt mit sich selbst.
        var moveSelf = WeekPlanDragDrop.Validate(
            new WeekPlanSlot(1, 7, 10, 3, monday.AddDays(3), TimeSpan.FromHours(6), TimeSpan.FromHours(14)),
            existing, noAbsence, true, null, true, "Station A", "Frühschicht");
        Check(moveSelf.CanDrop, "Moving own assignment must not conflict with itself");

        // Abwesenheit, Qualifikation und nicht freigegebene Schicht blockieren.
        var absent = WeekPlanDragDrop.Validate(
            new WeekPlanSlot(0, 7, 10, 3, monday.AddDays(2), TimeSpan.FromHours(6), TimeSpan.FromHours(14)),
            existing,
            new List<WeekPlanAbsence> { new(7, monday.AddDays(2), monday.AddDays(4), "Ferien") },
            true, null, true, "Station A", "Frühschicht");
        Check(!absent.CanDrop && absent.HardConflicts.Any(x => x.Contains("Ferien")),
            "Absence must block the drop");
        var unqualified = WeekPlanDragDrop.Validate(
            new WeekPlanSlot(0, 7, 10, 3, monday.AddDays(3), TimeSpan.FromHours(6), TimeSpan.FromHours(14)),
            existing, noAbsence, false, "Level 2 nötig.", true, "Station A", "Frühschicht");
        Check(!unqualified.CanDrop, "Missing qualification must block the drop");
        var notAllowed = WeekPlanDragDrop.Validate(
            new WeekPlanSlot(0, 7, 10, 3, monday.AddDays(3), TimeSpan.FromHours(6), TimeSpan.FromHours(14)),
            existing, noAbsence, true, null, false, "Station A", "Frühschicht");
        Check(!notAllowed.CanDrop, "Shift not allowed on that date must block the drop");

        // Ruhezeit ist nur eine Warnung (Nachtschicht endet Mi 06:00, Früh Mi 07:00 = 1 h).
        var rest = WeekPlanDragDrop.Validate(
            new WeekPlanSlot(0, 7, 10, 3, monday.AddDays(2), TimeSpan.FromHours(7), TimeSpan.FromHours(15)),
            existing, noAbsence, true, null, true, "Station A", "Frühschicht");
        Check(rest.CanDrop && rest.Warnings.Any(x => x.Contains("Ruhezeit")),
            "Short rest must warn but not block");

        // Integration: Matrix aufbauen, Einsatz ziehen, kopieren, löschen, Undo.
        SessionService.SignIn(new UserAccount { Id = 1, Username = "week-test", Role = UserRoles.Planner });
        int employeeId, workstationId, shiftId, assignmentId;
        using (var db = new AppDbContext())
        {
            var employee = db.Employees.First(x => x.IsActive);
            // Station/Schicht wählen, die Mo+Mi freigegeben ist und keine
            // Pflichtqualifikation verlangt, die der Mitarbeiter nicht hat.
            Workstation? workstation = null;
            Shift? shift = null;
            foreach (var ws in db.Workstations.Where(x => x.IsActive).ToList())
            {
                if (!QualificationPlanningService.CheckEmployee(db, employee.Id, ws.Id).IsQualified) continue;
                var candidate = db.Shifts.AsEnumerable().OrderBy(x => x.StartTime).FirstOrDefault(x =>
                    ProductionScheduleService.IsShiftAllowedOnDate(db, ws.Id, x.Id, monday)
                    && ProductionScheduleService.IsShiftAllowedOnDate(db, ws.Id, x.Id, monday.AddDays(2))
                    && ProductionScheduleService.IsShiftAllowedOnDate(db, ws.Id, x.Id, monday.AddDays(3)));
                if (candidate is null) continue;
                workstation = ws; shift = candidate; break;
            }
            Check(workstation is not null && shift is not null, "Seed data must offer an allowed shift");
            employeeId = employee.Id; workstationId = workstation!.Id; shiftId = shift!.Id;
            // Saubere Ausgangslage für diese Person in der Testwoche.
            db.PlanningAssignments.RemoveRange(db.PlanningAssignments.Where(x =>
                x.EmployeeId == employeeId && x.Date >= monday.AddDays(-2) && x.Date <= monday.AddDays(9)));
            db.Absences.RemoveRange(db.Absences.Where(x => x.EmployeeId == employeeId));
            var assignment = new PlanningAssignment
            {
                EmployeeId = employeeId, WorkstationId = workstationId, ShiftId = shiftId,
                Date = monday, StartTime = shift!.StartTime, EndTime = shift.EndTime,
                BreakMinutes = shift.BreakMinutes
            };
            db.PlanningAssignments.Add(assignment);
            db.SaveChanges();
            assignmentId = assignment.Id;
        }

        var vm = new WeekPlanningViewModel { WeekStart = monday };
        Check(vm.MatrixRows.Count > 0, "Week matrix must have employee rows");
        Check(vm.DaySummaries.Count == 7, "Week matrix must have seven day summaries");
        var chip = vm.MatrixRows.SelectMany(r => r.Cells).SelectMany(c => c.Chips)
            .FirstOrDefault(x => x.AssignmentId == assignmentId);
        Check(chip is not null, "Planned assignment must appear as chip in the matrix");

        var wednesday = new WeekMatrixCell { Date = monday.AddDays(2), EmployeeId = employeeId };
        var preview = vm.PreviewDrop(chip, null, wednesday);
        Check(preview.CanDrop, "Preview for a free target day must allow the drop: " + preview.Summary);
        Check(vm.DropChip(chip!, wednesday, copy: false), "Moving the chip to Wednesday must succeed");
        using (var db = new AppDbContext())
            Check(db.PlanningAssignments.Single(x => x.Id == assignmentId).Date == monday.AddDays(2),
                "Moved assignment must be stored on Wednesday");

        // Kopieren auf Donnerstag, dann Undo entfernt die Kopie wieder.
        chip = vm.MatrixRows.SelectMany(r => r.Cells).SelectMany(c => c.Chips)
            .First(x => x.AssignmentId == assignmentId);
        var thursday = new WeekMatrixCell { Date = monday.AddDays(3), EmployeeId = employeeId };
        Check(vm.DropChip(chip, thursday, copy: true), "Copying the chip must succeed");
        using (var db = new AppDbContext())
            Check(db.PlanningAssignments.Count(x => x.EmployeeId == employeeId
                && x.Date >= monday && x.Date <= monday.AddDays(6)) == 2,
                "Copy must create a second assignment");
        vm.UndoLastCommand.Execute(null);
        using (var db = new AppDbContext())
            Check(db.PlanningAssignments.Count(x => x.EmployeeId == employeeId
                && x.Date >= monday && x.Date <= monday.AddDays(6)) == 1,
                "Undo must remove the copy");

        // Löschen + Undo stellt wieder her.
        chip = vm.MatrixRows.SelectMany(r => r.Cells).SelectMany(c => c.Chips)
            .First(x => x.AssignmentId == assignmentId);
        Check(vm.DeleteChip(chip), "Deleting the chip must succeed");
        vm.UndoLastCommand.Execute(null);
        using (var db = new AppDbContext())
            Check(db.PlanningAssignments.Any(x => x.EmployeeId == employeeId && x.Date == monday.AddDays(2)),
                "Undo must restore the deleted assignment");

        // Stationen-Ansicht umschaltbar.
        vm.ShowStationsCommand.Execute(null);
        Check(vm.MatrixRows.Any(r => r.WorkstationId == workstationId),
            "Station mode must list the workstation as row");
        SessionService.SignOut();
    }
}
