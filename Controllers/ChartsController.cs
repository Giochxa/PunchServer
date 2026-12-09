using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    public class ChartsController : Controller
    {
        private const int DefaultVarianceThresholdMinutes = 60;
        private readonly IRepository _repo;
        private readonly UserAccessService _userAccessService;
        private readonly AuthDbContext _authDb;

        public ChartsController(IRepository repo, UserAccessService userAccessService, AuthDbContext authDb)
        {
            _repo = repo;
            _userAccessService = userAccessService;
            _authDb = authDb;
        }

        public async Task<IActionResult> Index(
            string? monthValue,
            int? organisationId,
            int? departmentId,
            int? subDepartmentId,
            int? employeeId)
        {
            var today = DateTime.Today;
            var monthStart = ParseMonth(monthValue) ?? new DateTime(today.Year, today.Month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var activeForMonth = accessibleEmployees
                .Where(e => e.IsActive)
                .Where(e => !e.EmploymentStartDate.HasValue || e.EmploymentStartDate.Value.Date <= monthEnd)
                .Where(e => !e.EmploymentEndDate.HasValue || e.EmploymentEndDate.Value.Date >= monthStart)
                .OrderBy(e => e.FullName)
                .ToList();

            var employees = activeForMonth.AsEnumerable();
            if (organisationId.HasValue)
                employees = employees.Where(e => e.OrganisationId == organisationId.Value);
            if (departmentId.HasValue)
                employees = employees.Where(e => e.DepartmentId == departmentId.Value);
            if (subDepartmentId.HasValue)
                employees = employees.Where(e => e.SubDepartmentId == subDepartmentId.Value);
            if (employeeId.HasValue)
                employees = employees.Where(e => e.Id == employeeId.Value);

            var selectedEmployees = employees.ToList();
            var selectedIds = selectedEmployees.Select(e => e.Id).ToHashSet();
            var schedules = _repo.GetSchedules()
                .Where(s => selectedIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= monthEnd && s.EndDate.Date >= monthStart)
                .ToList();
            var punches = _repo.GetPunches()
                .Where(p => selectedIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= monthStart.AddDays(-1) && p.Timestamp < monthEnd.AddDays(2))
                .GroupBy(p => p.EmployeeId)
                .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Timestamp).ToList());
            var yearStart = new DateTime(monthStart.Year, 1, 1);
            var yearEnd = new DateTime(monthStart.Year, 12, 31);
            var vacations = _repo.GetVacationsInRange(yearStart, yearEnd)
                .Where(v => v.IsActive && selectedIds.Contains(v.EmployeeId))
                .ToList();
            var countedVacationTypeIds = _repo.GetVacationTypes()
                .Where(type => !type.DoesNotCountAsUsedVacations)
                .Select(type => type.Id)
                .ToHashSet();
            var vacationTypesById = _repo.GetVacationTypes().ToDictionary(type => type.Id);
            var adjustments = _repo.GetHourAdjustmentsInRange(monthStart, monthEnd)
                .Where(a => selectedIds.Contains(a.EmployeeId))
                .ToList();
            var varianceResolutions = _repo.GetVarianceResolutionsInRange(monthStart, monthEnd)
                .Where(r => selectedIds.Contains(r.EmployeeId))
                .ToList();
            var canViewAllAutoPunchOutRuns = User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
            var includeAutoPunchOutRunsWithoutAddedPunches = canViewAllAutoPunchOutRuns &&
                !organisationId.HasValue &&
                !departmentId.HasValue &&
                !subDepartmentId.HasValue &&
                !employeeId.HasValue;
            var autoPunchOutRuns = _repo.GetAutoPunchOutRunLogs(500)
                .Where(r => r.FinishedAt.Date >= monthStart.Date && r.FinishedAt.Date <= monthEnd.Date)
                .ToList();
            var manualPunches = _repo.GetPunches()
                .Where(p => selectedIds.Contains(p.EmployeeId))
                .Where(p => (p.IsManualCreated || p.IsManualEdited) &&
                    p.Timestamp.Date >= monthStart.Date &&
                    p.Timestamp.Date <= monthEnd.Date)
                .ToList();
            var holidayDates = _repo.GetHolidaysInRange(monthStart, monthEnd)
                .Select(holiday => holiday.Date.Date)
                .ToHashSet();
            var yearHolidays = _repo.GetHolidaysInRange(yearStart, yearEnd).ToList();
            var departments = _repo.GetDepartments();
            var departmentById = departments.ToDictionary(d => d.Id);
            var days = Enumerable.Range(0, DateTime.DaysInMonth(monthStart.Year, monthStart.Month))
                .Select(offset => monthStart.AddDays(offset))
                .ToList();

            var vm = new ChartsViewModel
            {
                MonthValue = monthStart.ToString("yyyy-MM"),
                OrganisationId = organisationId,
                DepartmentId = departmentId,
                SubDepartmentId = subDepartmentId,
                EmployeeId = employeeId,
                DayLabels = days.Select(d => d.ToString("dd")).ToList(),
                Organisations = BuildOrganisationOptions(activeForMonth),
                Departments = BuildDepartmentOptions(activeForMonth),
                SubDepartments = BuildSubDepartmentOptions(activeForMonth),
                Employees = activeForMonth
            };

            foreach (var day in days)
                AddDailyAttendance(vm, day, today, selectedEmployees, schedules, punches, vacations, holidayDates);

            vm.OvertimeHoursByDay = days.Select(day => adjustments
                .Where(a => a.Date.Date == day.Date)
                .Sum(a => a.OvertimeHours ?? 0)).ToList();
            vm.LateComingHoursByDay = days.Select(day => adjustments
                .Where(a => a.Date.Date == day.Date)
                .Sum(a => a.LateComingHours ?? 0)).ToList();

            BuildPunchVariance(vm, selectedEmployees, days, schedules, punches);
            BuildMonthlyAbsenceTypes(vm, selectedEmployees, days, vacations, vacationTypesById, departments, yearHolidays);
            BuildVarianceSummaryCharts(vm, selectedEmployees, days, schedules, punches, varianceResolutions, DefaultVarianceThresholdMinutes);
            BuildAutoPunchOutResults(vm, days, selectedIds, autoPunchOutRuns, includeAutoPunchOutRunsWithoutAddedPunches);
            BuildManualPunchResults(vm, days, manualPunches);
            BuildDepartmentHours(vm, selectedEmployees, days, schedules, punches, vacations, holidayDates, departmentById);
            BuildTodaySnapshot(vm, today, selectedEmployees, schedules, punches, vacations);
            BuildVacationUsage(vm, monthStart.Year, today, selectedEmployees, vacations, departments, yearHolidays, departmentById, countedVacationTypeIds, _repo.GetAdministrationSettings().OneCExchangeEnabled);

            return View(vm);
        }

        public async Task<IActionResult> ScheduledWorkedDetails(
            string? monthValue,
            int? organisationId,
            int? departmentId,
            int? subDepartmentId,
            int? employeeId)
        {
            var today = DateTime.Today;
            var monthStart = ParseMonth(monthValue) ?? new DateTime(today.Year, today.Month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            var employees = (await _userAccessService.GetAccessibleEmployeesAsync(User))
                .Where(e => e.IsActive)
                .Where(e => !e.EmploymentStartDate.HasValue || e.EmploymentStartDate.Value.Date <= monthEnd)
                .Where(e => !e.EmploymentEndDate.HasValue || e.EmploymentEndDate.Value.Date >= monthStart)
                .AsEnumerable();

            if (organisationId.HasValue)
                employees = employees.Where(e => e.OrganisationId == organisationId.Value);
            if (departmentId.HasValue)
                employees = employees.Where(e => e.DepartmentId == departmentId.Value);
            if (subDepartmentId.HasValue)
                employees = employees.Where(e => e.SubDepartmentId == subDepartmentId.Value);
            if (employeeId.HasValue)
                employees = employees.Where(e => e.Id == employeeId.Value);

            var selectedEmployees = employees.OrderBy(e => e.FullName).ToList();
            var employeeIds = selectedEmployees.Select(e => e.Id).ToHashSet();
            var schedules = _repo.GetSchedules()
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= monthEnd && s.EndDate.Date >= monthStart)
                .ToList();
            var punches = _repo.GetPunches()
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= monthStart.AddDays(-1) && p.Timestamp < monthEnd.AddDays(2))
                .GroupBy(p => p.EmployeeId)
                .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Timestamp).ToList());
            var vacations = _repo.GetVacationsInRange(monthStart, monthEnd)
                .Where(v => v.IsActive && employeeIds.Contains(v.EmployeeId))
                .ToList();
            var holidayDates = _repo.GetHolidaysInRange(monthStart, monthEnd)
                .Select(holiday => holiday.Date.Date)
                .ToHashSet();
            var departmentById = _repo.GetDepartments().ToDictionary(d => d.Id);
            var days = Enumerable.Range(0, DateTime.DaysInMonth(monthStart.Year, monthStart.Month))
                .Select(offset => monthStart.AddDays(offset));
            var rows = new List<ScheduledWorkedDetailRow>();

            foreach (var employee in selectedEmployees)
            {
                foreach (var day in days.Where(d => IsEmployedOn(employee, d)))
                {
                    var schedule = GetSchedule(employee.Id, day, schedules);
                    if (schedule == null)
                        continue;

                    var (expectedIn, expectedOut) = GetShiftRange(day, schedule);
                    var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                    var shouldCountScheduledHours = !IsOnVacation(employee.Id, day, vacations) &&
                        (!holidayDates.Contains(day.Date) || shiftPunches.Count > 0);
                    var scheduledHours = shouldCountScheduledHours
                        ? Math.Max(0, (expectedOut - expectedIn).TotalHours)
                        : 0;
                    var punchIn = shiftPunches
                        .Where(p => IsType(p, "In"))
                        .OrderBy(p => Math.Abs((p.Timestamp - expectedIn).Ticks))
                        .FirstOrDefault();
                    var punchOut = shiftPunches
                        .Where(p => IsType(p, "Out"))
                        .OrderBy(p => Math.Abs((p.Timestamp - expectedOut).Ticks))
                        .FirstOrDefault();
                    var workedHours = punchIn != null && punchOut != null && punchOut.Timestamp > punchIn.Timestamp
                        ? Math.Max(0, (punchOut.Timestamp - punchIn.Timestamp).TotalHours)
                        : 0;

                    rows.Add(new ScheduledWorkedDetailRow
                    {
                        Date = day,
                        DepartmentName = employee.DepartmentId.HasValue && departmentById.TryGetValue(employee.DepartmentId.Value, out var department)
                            ? department.Name
                            : "-",
                        EmployeeName = employee.FullName,
                        ScheduledHours = scheduledHours,
                        PunchIn = punchIn?.Timestamp,
                        PunchOut = punchOut?.Timestamp,
                        WorkedHours = workedHours
                    });
                }
            }

            return View(new ScheduledWorkedDetailsViewModel
            {
                MonthValue = monthStart.ToString("yyyy-MM"),
                OrganisationId = organisationId,
                DepartmentId = departmentId,
                SubDepartmentId = subDepartmentId,
                EmployeeId = employeeId,
                Rows = rows
                    .OrderBy(row => row.DepartmentName)
                    .ThenBy(row => row.EmployeeName)
                    .ThenBy(row => row.Date)
                    .ToList()
            });
        }

        public async Task<IActionResult> Details(
            string chartKey,
            string? monthValue,
            int? organisationId,
            int? departmentId,
            int? subDepartmentId,
            int? employeeId)
        {
            var today = DateTime.Today;
            var monthStart = ParseMonth(monthValue) ?? new DateTime(today.Year, today.Month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            var employees = (await _userAccessService.GetAccessibleEmployeesAsync(User))
                .Where(e => e.IsActive)
                .Where(e => !e.EmploymentStartDate.HasValue || e.EmploymentStartDate.Value.Date <= monthEnd)
                .Where(e => !e.EmploymentEndDate.HasValue || e.EmploymentEndDate.Value.Date >= monthStart)
                .AsEnumerable();

            if (organisationId.HasValue)
                employees = employees.Where(e => e.OrganisationId == organisationId.Value);
            if (departmentId.HasValue)
                employees = employees.Where(e => e.DepartmentId == departmentId.Value);
            if (subDepartmentId.HasValue)
                employees = employees.Where(e => e.SubDepartmentId == subDepartmentId.Value);
            if (employeeId.HasValue)
                employees = employees.Where(e => e.Id == employeeId.Value);

            var selectedEmployees = employees.OrderBy(e => e.FullName).ToList();
            var employeeIds = selectedEmployees.Select(e => e.Id).ToHashSet();
            var employeeById = selectedEmployees.ToDictionary(e => e.Id);
            var departmentById = _repo.GetDepartments().ToDictionary(d => d.Id);
            var rows = new List<ChartDetailRow>();
            var vm = new ChartDetailsViewModel
            {
                ChartKey = chartKey,
                MonthValue = monthStart.ToString("yyyy-MM"),
                OrganisationId = organisationId,
                DepartmentId = departmentId,
                SubDepartmentId = subDepartmentId,
                EmployeeId = employeeId
            };

            if (string.Equals(chartKey, "adjustments", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "LateComingAndOvertimeDetails";
                vm.ColumnKeys = new() { "Date", "Department", "Employee", "Overtime", "LateComing", "Note" };
                foreach (var adjustment in _repo.GetHourAdjustmentsInRange(monthStart, monthEnd)
                    .Where(a => employeeIds.Contains(a.EmployeeId))
                    .OrderBy(a => a.Date))
                {
                    var employee = employeeById[adjustment.EmployeeId];
                    rows.Add(DetailRow(
                        Cell(adjustment.Date.ToString("dd.MM.yyyy")),
                        Cell(GetDepartmentName(employee, departmentById)),
                        Cell(employee.FullName),
                        Cell((adjustment.OvertimeHours ?? 0).ToString()),
                        Cell((adjustment.LateComingHours ?? 0).ToString()),
                        Cell(adjustment.Note ?? "-")));
                }
            }
            else if (string.Equals(chartKey, "punchVariance", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "ActualPunchesVsScheduleDetails";
                vm.ColumnKeys = new() { "Date", "Department", "Employee", "ExpectedIn", "ActualIn", "InDifferenceMinutes", "ExpectedOut", "ActualOut", "OutDifferenceMinutes" };
                var schedules = GetSchedules(employeeIds, monthStart, monthEnd);
                var punches = GetPunchesByEmployee(employeeIds, monthStart.AddDays(-1), monthEnd.AddDays(2));
                foreach (var employee in selectedEmployees)
                {
                    foreach (var day in MonthDays(monthStart).Where(d => IsEmployedOn(employee, d)))
                    {
                        var schedule = GetSchedule(employee.Id, day, schedules);
                        if (schedule == null)
                            continue;
                        var (expectedIn, expectedOut) = GetShiftRange(day, schedule);
                        var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                        var punchIn = NearestPunch(shiftPunches, "In", expectedIn);
                        var punchOut = NearestPunch(shiftPunches, "Out", expectedOut);
                        if (punchIn == null && punchOut == null)
                            continue;
                        rows.Add(DetailRow(
                            Cell(day.ToString("dd.MM.yyyy")),
                            Cell(GetDepartmentName(employee, departmentById)),
                            Cell(employee.FullName),
                            Cell(expectedIn.ToString("dd.MM.yyyy HH:mm")),
                            Cell(punchIn?.Timestamp.ToString("dd.MM.yyyy HH:mm") ?? "-"),
                            DifferenceCell(punchIn == null ? null : (punchIn.Timestamp - expectedIn).TotalMinutes),
                            Cell(expectedOut.ToString("dd.MM.yyyy HH:mm")),
                            Cell(punchOut?.Timestamp.ToString("dd.MM.yyyy HH:mm") ?? "-"),
                            DifferenceCell(punchOut == null ? null : (punchOut.Timestamp - expectedOut).TotalMinutes)));
                    }
                }
            }
            else if (string.Equals(chartKey, "today", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "AttendanceStatusTodayDetails";
                vm.ColumnKeys = new() { "Department", "Employee", "Status", "LastPunch" };
                var schedules = GetSchedules(employeeIds, today, today);
                var punches = GetPunchesByEmployee(employeeIds, today.AddDays(-1), today.AddDays(1));
                var vacations = _repo.GetVacationsInRange(today, today).Where(v => v.IsActive && employeeIds.Contains(v.EmployeeId)).ToList();
                foreach (var employee in selectedEmployees.Where(e => IsEmployedOn(e, today)))
                {
                    var schedule = GetSchedule(employee.Id, today, schedules);
                    var employeePunches = punches.TryGetValue(employee.Id, out var list)
                        ? list.Where(p => p.Timestamp <= DateTime.Now).OrderBy(p => p.Timestamp).ToList()
                        : new List<Punch>();
                    var latest = employeePunches.LastOrDefault();
                    var status = IsOnVacation(employee.Id, today, vacations)
                        ? "Vacation"
                        : latest != null && IsType(latest, "In")
                            ? "CurrentlyIn"
                            : GetShiftPunches(employee.Id, today, schedule, punches).Any(p => IsType(p, "Out"))
                                ? "CompletedShift"
                                : schedule != null ? "Absent" : "DayOff";
                    rows.Add(DetailRow(
                        Cell(GetDepartmentName(employee, departmentById)),
                        Cell(employee.FullName),
                        Cell(status, localize: true),
                        Cell(latest == null ? "-" : $"{latest.Timestamp:dd.MM.yyyy HH:mm} {latest.PunchType}")));
                }
            }
            else if (string.Equals(chartKey, "vacation", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "VacationUsageDetails";
                vm.ColumnKeys = new() { "Department", "Employee", "Used", "Planned", "Remaining" };
                var yearStart = new DateTime(monthStart.Year, 1, 1);
                var yearEnd = new DateTime(monthStart.Year, 12, 31);
                var vacations = _repo.GetVacationsInRange(yearStart, yearEnd)
                    .Where(v => v.IsActive && employeeIds.Contains(v.EmployeeId)).ToList();
                var holidays = _repo.GetHolidaysInRange(yearStart, yearEnd).ToList();
                var allDepartments = _repo.GetDepartments();
                var allDepartmentsById = allDepartments.ToDictionary(d => d.Id);
                var countedTypeIds = _repo.GetVacationTypes().Where(t => !t.DoesNotCountAsUsedVacations).Select(t => t.Id).ToHashSet();
                foreach (var employee in selectedEmployees)
                {
                    var employeeVacations = vacations.Where(v => v.EmployeeId == employee.Id && countedTypeIds.Contains(v.VacationTypeId)).ToList();
                    var used = employeeVacations.Where(v => v.StartDate.Date <= today).Sum(v => CalculateVacationDaysForReport(v, employee, allDepartments, holidays, yearStart, yearEnd));
                    var planned = employeeVacations.Where(v => v.StartDate.Date > today).Sum(v => CalculateVacationDaysForReport(v, employee, allDepartments, holidays, yearStart, yearEnd));
                    var annualLimit = CalculateAnnualVacationLimit(employee, allDepartmentsById, monthStart.Year);
                    var remaining = Math.Max(annualLimit - used - planned, 0);
                    rows.Add(DetailRow(Cell(GetDepartmentName(employee, departmentById)), Cell(employee.FullName), Cell(used.ToString()), Cell(planned.ToString()), Cell(remaining.ToString())));
                }
            }
            else if (string.Equals(chartKey, "absenceTypes", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "MonthlyAbsenceTypesDetails";
                vm.ColumnKeys = new() { "Date", "Department", "Employee", "AbsenceType", "VacationDays" };
                var vacations = _repo.GetVacationsInRange(monthStart, monthEnd)
                    .Where(v => v.IsActive && employeeIds.Contains(v.EmployeeId))
                    .ToList();
                var vacationTypesById = _repo.GetVacationTypes().ToDictionary(t => t.Id);
                var holidays = _repo.GetHolidaysInRange(monthStart, monthEnd).ToList();
                var allDepartments = _repo.GetDepartments();

                foreach (var vacation in vacations.OrderBy(v => v.StartDate))
                {
                    if (!employeeById.TryGetValue(vacation.EmployeeId, out var employee) ||
                        !vacationTypesById.TryGetValue(vacation.VacationTypeId, out var vacationType))
                    {
                        continue;
                    }

                    var days = CalculateVacationDaysForReport(vacation, employee, allDepartments, holidays, monthStart, monthEnd);
                    if (days <= 0)
                        continue;

                    rows.Add(DetailRow(
                        Cell($"{vacation.StartDate:dd.MM.yyyy} - {vacation.EndDate:dd.MM.yyyy}"),
                        Cell(GetDepartmentName(employee, departmentById)),
                        Cell(employee.FullName),
                        Cell(ClassifyAbsenceType(vacationType) switch
                        {
                            "sick" => "SickLeave",
                            "absence" => "Absence",
                            _ => "Vacation"
                        }, localize: true),
                        Cell(days.ToString())));
                }
            }
            else if (string.Equals(chartKey, "averageVariance", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "AverageArrivalDepartureVarianceDetails";
                vm.ColumnKeys = new() { "Date", "Department", "Employee", "PunchType", "ExpectedTime", "ActualTime", "DifferenceMinutes" };
                var schedules = GetSchedules(employeeIds, monthStart, monthEnd);
                var punches = GetPunchesByEmployee(employeeIds, monthStart.AddDays(-1), monthEnd.AddDays(2));
                foreach (var employee in selectedEmployees)
                {
                    foreach (var day in MonthDays(monthStart).Where(d => IsEmployedOn(employee, d)))
                    {
                        var schedule = GetSchedule(employee.Id, day, schedules);
                        if (schedule == null)
                            continue;

                        var (expectedIn, expectedOut) = GetShiftRange(day, schedule);
                        var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                        var punchIn = NearestPunch(shiftPunches, "In", expectedIn);
                        var punchOut = NearestPunch(shiftPunches, "Out", expectedOut);

                        if (punchIn != null)
                            rows.Add(DetailRow(Cell(day.ToString("dd.MM.yyyy")), Cell(GetDepartmentName(employee, departmentById)), Cell(employee.FullName), Cell("PunchIn", localize: true), Cell(expectedIn.ToString("HH:mm")), Cell(punchIn.Timestamp.ToString("HH:mm")), DifferenceCell((punchIn.Timestamp - expectedIn).TotalMinutes)));

                        if (punchOut != null)
                            rows.Add(DetailRow(Cell(day.ToString("dd.MM.yyyy")), Cell(GetDepartmentName(employee, departmentById)), Cell(employee.FullName), Cell("PunchOut", localize: true), Cell(expectedOut.ToString("HH:mm")), Cell(punchOut.Timestamp.ToString("HH:mm")), DifferenceCell((punchOut.Timestamp - expectedOut).TotalMinutes)));
                    }
                }
            }
            else if (string.Equals(chartKey, "unresolvedVariances", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "UnresolvedVariancesDetails";
                vm.ColumnKeys = new() { "Date", "Department", "Employee", "PunchType", "ExpectedTime", "ActualTime", "DifferenceMinutes" };
                var schedules = GetSchedules(employeeIds, monthStart, monthEnd);
                var punches = GetPunchesByEmployee(employeeIds, monthStart.AddDays(-1), monthEnd.AddDays(2));
                var resolutions = _repo.GetVarianceResolutionsInRange(monthStart, monthEnd)
                    .Where(r => employeeIds.Contains(r.EmployeeId))
                    .GroupBy(r => (r.EmployeeId, Date: r.Date.Date, PunchType: NormalizePunchType(r.PunchType)))
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.UpdatedAt ?? r.CreatedAt).First());

                foreach (var employee in selectedEmployees)
                {
                    foreach (var day in MonthDays(monthStart).Where(d => IsEmployedOn(employee, d)))
                    {
                        var schedule = GetSchedule(employee.Id, day, schedules);
                        if (schedule == null)
                            continue;

                        var (expectedIn, expectedOut) = GetShiftRange(day, schedule);
                        var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                        var punchIn = NearestPunch(shiftPunches, "In", expectedIn);
                        var punchOut = NearestPunch(shiftPunches, "Out", expectedOut);

                        if (punchIn != null)
                        {
                            var difference = (punchIn.Timestamp - expectedIn).TotalMinutes;
                            if (Math.Abs(difference) >= DefaultVarianceThresholdMinutes && !resolutions.ContainsKey((employee.Id, day.Date, "In")))
                                rows.Add(DetailRow(Cell(day.ToString("dd.MM.yyyy")), Cell(GetDepartmentName(employee, departmentById)), Cell(employee.FullName), Cell("PunchIn", localize: true), Cell(expectedIn.ToString("HH:mm")), Cell(punchIn.Timestamp.ToString("HH:mm")), DifferenceCell(difference)));
                        }

                        if (punchOut != null)
                        {
                            var difference = (punchOut.Timestamp - expectedOut).TotalMinutes;
                            if (Math.Abs(difference) >= DefaultVarianceThresholdMinutes && !resolutions.ContainsKey((employee.Id, day.Date, "Out")))
                                rows.Add(DetailRow(Cell(day.ToString("dd.MM.yyyy")), Cell(GetDepartmentName(employee, departmentById)), Cell(employee.FullName), Cell("PunchOut", localize: true), Cell(expectedOut.ToString("HH:mm")), Cell(punchOut.Timestamp.ToString("HH:mm")), DifferenceCell(difference)));
                        }
                    }
                }
            }
            else if (string.Equals(chartKey, "autoPunchOut", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "AutoPunchOutResultsDetails";
                vm.ColumnKeys = new() { "Date", "Status", "Count", "Employee", "PunchOut" };
                var canViewAllRuns = User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
                var includeRunsWithoutAddedPunches = canViewAllRuns &&
                    !organisationId.HasValue &&
                    !departmentId.HasValue &&
                    !subDepartmentId.HasValue &&
                    !employeeId.HasValue;
                foreach (var run in _repo.GetAutoPunchOutRunLogs(500)
                    .Where(r => r.FinishedAt.Date >= monthStart.Date && r.FinishedAt.Date <= monthEnd.Date)
                    .OrderBy(r => r.FinishedAt))
                {
                    var visibleItems = run.AddedPunches
                        .Where(item => employeeIds.Contains(item.EmployeeId))
                        .ToList();

                    if (visibleItems.Count == 0 && !includeRunsWithoutAddedPunches)
                        continue;

                    if (visibleItems.Count == 0)
                    {
                        rows.Add(DetailRow(
                            Cell(run.FinishedAt.ToString("dd.MM.yyyy HH:mm")),
                            Cell(run.Status),
                            Cell("0"),
                            Cell("-"),
                            Cell("-")));
                    }
                    else
                    {
                        foreach (var item in visibleItems)
                        {
                            rows.Add(DetailRow(
                                Cell(run.FinishedAt.ToString("dd.MM.yyyy HH:mm")),
                                Cell(run.Status),
                                Cell("1"),
                                Cell(item.EmployeeName),
                                Cell(item.PunchTimestamp.ToString("dd.MM.yyyy HH:mm"))));
                        }
                    }
                }
            }
            else if (string.Equals(chartKey, "punchChanges", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "PunchChangesOverTimeDetails";
                vm.ColumnKeys = new() { "PunchTime", "Source", "Department", "Employee", "PunchType", "Note" };

                var detailItems = new List<PunchChangeDetailItem>();
                foreach (var run in _repo.GetAutoPunchOutRunLogs(500)
                    .Where(r => r.FinishedAt.Date >= monthStart.Date && r.FinishedAt.Date <= monthEnd.Date))
                {
                    foreach (var item in run.AddedPunches.Where(item => employeeIds.Contains(item.EmployeeId)))
                    {
                        detailItems.Add(new PunchChangeDetailItem(
                            item.PunchTimestamp,
                            "AutoPunchOutAdded",
                            item.EmployeeId,
                            item.EmployeeName,
                            "Out",
                            "-"));
                    }
                }

                var manualPunches = _repo.GetPunches()
                    .Where(p => employeeIds.Contains(p.EmployeeId))
                    .Where(p => (p.IsManualCreated || p.IsManualEdited) &&
                        p.Timestamp.Date >= monthStart.Date &&
                        p.Timestamp.Date <= monthEnd.Date)
                    .ToList();

                foreach (var punch in manualPunches.SelectMany(BuildManualPunchDetailItems))
                {
                    if (!employeeById.TryGetValue(punch.Punch.EmployeeId, out var employee))
                        continue;

                    detailItems.Add(new PunchChangeDetailItem(
                        punch.Punch.Timestamp,
                        punch.ActionKey,
                        punch.Punch.EmployeeId,
                        employee.FullName,
                        punch.Punch.PunchType,
                        string.IsNullOrWhiteSpace(punch.Punch.Note) ? "-" : punch.Punch.Note));
                }

                foreach (var item in detailItems.OrderBy(item => item.PunchTime))
                {
                    var department = employeeById.TryGetValue(item.EmployeeId, out var employee)
                        ? GetDepartmentName(employee, departmentById)
                        : "-";

                    rows.Add(DetailRow(
                        Cell(item.PunchTime.ToString("dd.MM.yyyy HH:mm")),
                        Cell(item.SourceKey, localize: true),
                        Cell(department),
                        Cell(item.EmployeeName),
                        Cell(item.PunchType),
                        Cell(item.Note)));
                }
            }
            else if (string.Equals(chartKey, "manualPunches", StringComparison.OrdinalIgnoreCase))
            {
                vm.TitleKey = "ManualPunchesOverTimeDetails";
                vm.ColumnKeys = new() { "PunchTime", "Action", "Department", "Employee", "PunchType", "Note" };
                var manualPunches = _repo.GetPunches()
                    .Where(p => employeeIds.Contains(p.EmployeeId))
                    .Where(p => (p.IsManualCreated || p.IsManualEdited) &&
                        p.Timestamp.Date >= monthStart.Date &&
                        p.Timestamp.Date <= monthEnd.Date)
                    .ToList();

                foreach (var punch in manualPunches
                    .SelectMany(punch => BuildManualPunchDetailItems(punch))
                    .OrderBy(item => item.Punch.Timestamp))
                {
                    if (!employeeById.TryGetValue(punch.Punch.EmployeeId, out var employee))
                        continue;

                    rows.Add(DetailRow(
                        Cell(punch.Punch.Timestamp.ToString("dd.MM.yyyy HH:mm")),
                        Cell(punch.ActionKey, localize: true),
                        Cell(GetDepartmentName(employee, departmentById)),
                        Cell(employee.FullName),
                        Cell(punch.Punch.PunchType),
                        Cell(string.IsNullOrWhiteSpace(punch.Punch.Note) ? "-" : punch.Punch.Note)));
                }
            }
            else
            {
                vm.ChartKey = "attendance";
                vm.TitleKey = "DailyAttendanceTrendDetails";
                vm.ColumnKeys = new() { "Date", "Department", "Employee", "Status", "PunchIn", "PunchOut" };
                var schedules = GetSchedules(employeeIds, monthStart, monthEnd);
                var punches = GetPunchesByEmployee(employeeIds, monthStart.AddDays(-1), monthEnd.AddDays(2));
                var vacations = _repo.GetVacationsInRange(monthStart, monthEnd).Where(v => v.IsActive && employeeIds.Contains(v.EmployeeId)).ToList();
                var holidayDates = _repo.GetHolidaysInRange(monthStart, monthEnd).Select(h => h.Date.Date).ToHashSet();
                foreach (var employee in selectedEmployees)
                {
                    foreach (var day in MonthDays(monthStart).Where(d => IsEmployedOn(employee, d)))
                    {
                        var schedule = GetSchedule(employee.Id, day, schedules);
                        var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                        var punchIn = shiftPunches.Where(p => IsType(p, "In")).OrderBy(p => p.Timestamp).FirstOrDefault();
                        var punchOut = shiftPunches.Where(p => IsType(p, "Out")).OrderByDescending(p => p.Timestamp).FirstOrDefault();
                        var status = IsOnVacation(employee.Id, day, vacations)
                            ? "Vacation"
                            : punchOut != null ? "CompletedShift"
                            : punchIn != null ? "CurrentlyIn"
                            : schedule != null && day <= today && !holidayDates.Contains(day.Date) ? "Absent" : string.Empty;
                        if (string.IsNullOrEmpty(status))
                            continue;
                        rows.Add(DetailRow(
                            Cell(day.ToString("dd.MM.yyyy")), Cell(GetDepartmentName(employee, departmentById)), Cell(employee.FullName), Cell(status, localize: true),
                            Cell(punchIn?.Timestamp.ToString("dd.MM.yyyy HH:mm") ?? "-"), Cell(punchOut?.Timestamp.ToString("dd.MM.yyyy HH:mm") ?? "-")));
                    }
                }
            }

            vm.Rows = rows;
            return View(vm);
        }

        private List<Schedule> GetSchedules(HashSet<int> employeeIds, DateTime from, DateTime to) => _repo.GetSchedules()
            .Where(s => employeeIds.Contains(s.EmployeeId) && s.StartDate.Date <= to.Date && s.EndDate.Date >= from.Date).ToList();

        private Dictionary<int, List<Punch>> GetPunchesByEmployee(HashSet<int> employeeIds, DateTime from, DateTime to) => _repo.GetPunches()
            .Where(p => employeeIds.Contains(p.EmployeeId) && p.Timestamp >= from && p.Timestamp < to)
            .GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Timestamp).ToList());

        private static IEnumerable<DateTime> MonthDays(DateTime monthStart) => Enumerable.Range(0, DateTime.DaysInMonth(monthStart.Year, monthStart.Month)).Select(offset => monthStart.AddDays(offset));
        private static Punch? NearestPunch(List<Punch> punches, string type, DateTime expected) => punches.Where(p => IsType(p, type)).OrderBy(p => Math.Abs((p.Timestamp - expected).Ticks)).FirstOrDefault();
        private static string GetDepartmentName(Employee employee, Dictionary<int, Department> departments) => employee.DepartmentId.HasValue && departments.TryGetValue(employee.DepartmentId.Value, out var department) ? department.Name : "-";
        private static ChartDetailRow DetailRow(params ChartDetailCell[] cells) => new() { Cells = cells.ToList() };
        private static ChartDetailCell Cell(string value, bool localize = false, string cssClass = "") => new() { Value = value, Localize = localize, CssClass = cssClass };
        private static ChartDetailCell DifferenceCell(double? minutes)
        {
            if (!minutes.HasValue)
                return Cell("-");
            var rounded = (int)Math.Round(minutes.Value);
            return Cell(rounded.ToString("+0;-0;0"), cssClass: rounded < 0 ? "text-danger" : rounded > 0 ? "text-success" : "");
        }

        private List<Organisation> BuildOrganisationOptions(List<Employee> employees)
        {
            var ids = employees.Where(e => e.OrganisationId.HasValue).Select(e => e.OrganisationId!.Value).ToHashSet();
            return _repo.GetOrganisations().Where(o => ids.Contains(o.Id)).OrderBy(o => o.Name).ToList();
        }

        private List<Department> BuildDepartmentOptions(List<Employee> employees)
        {
            var ids = employees.Where(e => e.DepartmentId.HasValue).Select(e => e.DepartmentId!.Value).ToHashSet();
            return _repo.GetDepartments().Where(d => ids.Contains(d.Id)).OrderBy(d => d.Name).ToList();
        }

        private List<SubDepartment> BuildSubDepartmentOptions(List<Employee> employees)
        {
            var ids = employees.Where(e => e.SubDepartmentId.HasValue).Select(e => e.SubDepartmentId!.Value).ToHashSet();
            return _repo.GetSubDepartments().Where(s => ids.Contains(s.Id)).OrderBy(s => s.Name).ToList();
        }

        private static void BuildPunchVariance(
            ChartsViewModel vm,
            List<Employee> employees,
            List<DateTime> days,
            List<Schedule> schedules,
            Dictionary<int, List<Punch>> punches)
        {
            foreach (var day in days)
            {
                var earlyIn = 0;
                var lateIn = 0;
                var earlyOut = 0;
                var lateOut = 0;

                foreach (var employee in employees.Where(e => IsEmployedOn(e, day)))
                {
                    var schedule = GetSchedule(employee.Id, day, schedules);
                    if (schedule == null)
                        continue;

                    var (expectedIn, expectedOut) = GetShiftRange(day, schedule);
                    var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                    var punchIn = shiftPunches
                        .Where(p => IsType(p, "In"))
                        .OrderBy(p => Math.Abs((p.Timestamp - expectedIn).Ticks))
                        .FirstOrDefault();
                    var punchOut = shiftPunches
                        .Where(p => IsType(p, "Out"))
                        .OrderBy(p => Math.Abs((p.Timestamp - expectedOut).Ticks))
                        .FirstOrDefault();

                    if (punchIn != null)
                    {
                        var difference = (int)Math.Round((punchIn.Timestamp - expectedIn).TotalMinutes);
                        if (difference < 0)
                            earlyIn += Math.Abs(difference);
                        else
                            lateIn += difference;
                    }

                    if (punchOut != null)
                    {
                        var difference = (int)Math.Round((punchOut.Timestamp - expectedOut).TotalMinutes);
                        if (difference < 0)
                            earlyOut += Math.Abs(difference);
                        else
                            lateOut += difference;
                    }
                }

                vm.EarlyInMinutesByDay.Add(earlyIn);
                vm.LateInMinutesByDay.Add(lateIn);
                vm.EarlyOutMinutesByDay.Add(earlyOut);
                vm.LateOutMinutesByDay.Add(lateOut);
            }
        }

        private static void BuildMonthlyAbsenceTypes(
            ChartsViewModel vm,
            List<Employee> employees,
            List<DateTime> days,
            List<Vacation> vacations,
            Dictionary<int, VacationType> vacationTypesById,
            List<Department> departments,
            List<Holiday> holidays)
        {
            var employeeById = employees.ToDictionary(e => e.Id);
            var vacationCounts = days.ToDictionary(day => day.Date, _ => 0);
            var sickCounts = days.ToDictionary(day => day.Date, _ => 0);
            var absenceCounts = days.ToDictionary(day => day.Date, _ => 0);
            var from = days.First().Date;
            var to = days.Last().Date;

            foreach (var vacation in vacations)
            {
                if (!employeeById.TryGetValue(vacation.EmployeeId, out var employee) ||
                    !vacationTypesById.TryGetValue(vacation.VacationTypeId, out var vacationType))
                {
                    continue;
                }

                var vacationDays = CalculateVacationDaysForReport(vacation, employee, departments, holidays, vacation.StartDate, vacation.EndDate);
                var exportDates = VacationDayCalculator.GetVacationExportDates(
                    employee,
                    departments,
                    holidays,
                    vacation.StartDate,
                    vacation.EndDate,
                    vacationDays);

                foreach (var date in exportDates.Where(d => d.Date >= from && d.Date <= to))
                {
                    var target = ClassifyAbsenceType(vacationType) switch
                    {
                        "sick" => sickCounts,
                        "absence" => absenceCounts,
                        _ => vacationCounts
                    };
                    target[date.Date]++;
                }
            }

            foreach (var day in days)
            {
                vm.VacationAbsenceDaysByDay.Add(vacationCounts[day.Date]);
                vm.SickLeaveAbsenceDaysByDay.Add(sickCounts[day.Date]);
                vm.OtherAbsenceDaysByDay.Add(absenceCounts[day.Date]);
            }
        }

        private static void BuildVarianceSummaryCharts(
            ChartsViewModel vm,
            List<Employee> employees,
            List<DateTime> days,
            List<Schedule> schedules,
            Dictionary<int, List<Punch>> punches,
            List<VarianceResolution> resolutions,
            int thresholdMinutes)
        {
            var unresolvedByEmployee = employees.ToDictionary(e => e.Id, _ => 0);
            var resolutionsByCell = resolutions
                .GroupBy(r => (r.EmployeeId, Date: r.Date.Date, PunchType: NormalizePunchType(r.PunchType)))
                .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.UpdatedAt ?? r.CreatedAt).First());

            foreach (var day in days)
            {
                var arrivalDifferences = new List<double>();
                var departureDifferences = new List<double>();

                foreach (var employee in employees.Where(e => IsEmployedOn(e, day)))
                {
                    var schedule = GetSchedule(employee.Id, day, schedules);
                    if (schedule == null)
                        continue;

                    var (expectedIn, expectedOut) = GetShiftRange(day, schedule);
                    var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                    var punchIn = NearestPunch(shiftPunches, "In", expectedIn);
                    var punchOut = NearestPunch(shiftPunches, "Out", expectedOut);

                    if (punchIn != null)
                    {
                        var difference = (punchIn.Timestamp - expectedIn).TotalMinutes;
                        arrivalDifferences.Add(difference);
                        if (Math.Abs(difference) >= thresholdMinutes &&
                            !resolutionsByCell.ContainsKey((employee.Id, day.Date, "In")))
                        {
                            unresolvedByEmployee[employee.Id]++;
                        }
                    }

                    if (punchOut != null)
                    {
                        var difference = (punchOut.Timestamp - expectedOut).TotalMinutes;
                        departureDifferences.Add(difference);
                        if (Math.Abs(difference) >= thresholdMinutes &&
                            !resolutionsByCell.ContainsKey((employee.Id, day.Date, "Out")))
                        {
                            unresolvedByEmployee[employee.Id]++;
                        }
                    }
                }

                vm.AverageArrivalVarianceByDay.Add(arrivalDifferences.Count == 0 ? 0 : Math.Round(arrivalDifferences.Average(), 1));
                vm.AverageDepartureVarianceByDay.Add(departureDifferences.Count == 0 ? 0 : Math.Round(departureDifferences.Average(), 1));
            }

            foreach (var item in unresolvedByEmployee
                .Where(item => item.Value > 0)
                .OrderByDescending(item => item.Value)
                .ThenBy(item => employees.First(e => e.Id == item.Key).FullName)
                .Take(10))
            {
                vm.UnresolvedVarianceEmployeeLabels.Add(employees.First(e => e.Id == item.Key).FullName);
                vm.UnresolvedVarianceCounts.Add(item.Value);
            }
        }

        private static void BuildAutoPunchOutResults(
            ChartsViewModel vm,
            List<DateTime> days,
            HashSet<int> selectedEmployeeIds,
            List<AutoPunchOutRunLog> runLogs,
            bool includeRunsWithoutAddedPunches)
        {
            foreach (var day in days)
            {
                var dayRuns = runLogs.Where(run => run.FinishedAt.Date == day.Date).ToList();
                var visibleRuns = dayRuns
                    .Where(run => RunMatchesSelectedEmployees(run, selectedEmployeeIds, includeRunsWithoutAddedPunches))
                    .ToList();
                var addedPunches = visibleRuns.Sum(run => run.AddedPunches.Count(item => selectedEmployeeIds.Contains(item.EmployeeId)));

                vm.AutoPunchOutRunsByDay.Add(visibleRuns.Count);
                vm.AutoPunchOutAddedPunchesByDay.Add(addedPunches);
            }
        }

        private static bool RunMatchesSelectedEmployees(
            AutoPunchOutRunLog run,
            HashSet<int> selectedEmployeeIds,
            bool includeRunsWithoutAddedPunches)
        {
            return run.AddedPunches.Any(item => selectedEmployeeIds.Contains(item.EmployeeId)) ||
                (includeRunsWithoutAddedPunches && run.AddedPunches.Count == 0);
        }

        private static void BuildManualPunchResults(
            ChartsViewModel vm,
            List<DateTime> days,
            List<Punch> punches)
        {
            foreach (var day in days)
            {
                vm.ManualAddedPunchesByDay.Add(punches.Count(punch =>
                    punch.IsManualCreated && punch.Timestamp.Date == day.Date));
                vm.ManualEditedPunchesByDay.Add(punches.Count(punch =>
                    punch.IsManualEdited && punch.Timestamp.Date == day.Date));
            }
        }

        private async Task<List<AuditLog>> GetPunchAuditLogsAsync(
            DateTime monthStart,
            DateTime monthEnd,
            HashSet<int> selectedEmployeeIds)
        {
            var fromUtc = monthStart.Date.ToUniversalTime().AddDays(-1);
            var toUtc = monthEnd.Date.AddDays(1).ToUniversalTime().AddDays(1);
            var logs = await _authDb.AuditLogs
                .AsNoTracking()
                .Where(log => (log.Action == "AddPunch" || log.Action == "EditPunch") &&
                    log.TimestampUtc >= fromUtc &&
                    log.TimestampUtc < toUtc)
                .ToListAsync();

            return logs
                .Where(log => log.TimestampUtc.ToLocalTime().Date >= monthStart.Date &&
                    log.TimestampUtc.ToLocalTime().Date <= monthEnd.Date)
                .Where(log => int.TryParse(log.TargetUserId, out var employeeId) && selectedEmployeeIds.Contains(employeeId))
                .ToList();
        }

        private static IEnumerable<ManualPunchDetailItem> BuildManualPunchDetailItems(Punch punch)
        {
            if (punch.IsManualCreated)
                yield return new ManualPunchDetailItem(punch.CreatedAt, "AddedManually", punch);

            if (punch.IsManualEdited && punch.UpdatedAt.HasValue)
                yield return new ManualPunchDetailItem(punch.UpdatedAt.Value, "EditedManually", punch);
        }

        private sealed record ManualPunchDetailItem(DateTime EventTime, string ActionKey, Punch Punch);

        private sealed record PunchChangeDetailItem(
            DateTime PunchTime,
            string SourceKey,
            int EmployeeId,
            string EmployeeName,
            string PunchType,
            string Note);

        private static void AddDailyAttendance(
            ChartsViewModel vm,
            DateTime day,
            DateTime today,
            List<Employee> employees,
            List<Schedule> schedules,
            Dictionary<int, List<Punch>> punches,
            List<Vacation> vacations,
            HashSet<DateTime> holidayDates)
        {
            var currentlyIn = 0;
            var completed = 0;
            var absent = 0;
            var vacation = 0;

            foreach (var employee in employees.Where(e => IsEmployedOn(e, day)))
            {
                if (IsOnVacation(employee.Id, day, vacations))
                {
                    vacation++;
                    continue;
                }

                var schedule = GetSchedule(employee.Id, day, schedules);
                var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                if (shiftPunches.Any(p => IsType(p, "Out")))
                    completed++;
                else if (shiftPunches.Any(p => IsType(p, "In")))
                    currentlyIn++;
                else if (schedule != null && day.Date <= today.Date && !holidayDates.Contains(day.Date))
                    absent++;
            }

            vm.CurrentlyInByDay.Add(currentlyIn);
            vm.CompletedByDay.Add(completed);
            vm.AbsentByDay.Add(absent);
            vm.VacationByDay.Add(vacation);
        }

        private static void BuildDepartmentHours(
            ChartsViewModel vm,
            List<Employee> employees,
            List<DateTime> days,
            List<Schedule> schedules,
            Dictionary<int, List<Punch>> punches,
            List<Vacation> vacations,
            HashSet<DateTime> holidayDates,
            Dictionary<int, Department> departments)
        {
            foreach (var group in employees.GroupBy(e => e.DepartmentId).OrderBy(g => g.Key.HasValue && departments.TryGetValue(g.Key.Value, out var d) ? d.Name : string.Empty))
            {
                var scheduledHours = 0d;
                var workedHours = 0d;
                foreach (var employee in group)
                {
                    foreach (var day in days.Where(d => IsEmployedOn(employee, d)))
                    {
                        var schedule = GetSchedule(employee.Id, day, schedules);
                        if (schedule == null)
                            continue;

                        var (expectedIn, expectedOut) = GetShiftRange(day, schedule);
                        var shiftPunches = GetShiftPunches(employee.Id, day, schedule, punches);
                        var shouldCountScheduledHours = !IsOnVacation(employee.Id, day, vacations) &&
                            (!holidayDates.Contains(day.Date) || shiftPunches.Count > 0);
                        if (shouldCountScheduledHours)
                            scheduledHours += Math.Max(0, (expectedOut - expectedIn).TotalHours);
                        var punchIn = shiftPunches.Where(p => IsType(p, "In")).OrderBy(p => Math.Abs((p.Timestamp - expectedIn).Ticks)).FirstOrDefault();
                        var punchOut = shiftPunches.Where(p => IsType(p, "Out")).OrderBy(p => Math.Abs((p.Timestamp - expectedOut).Ticks)).FirstOrDefault();
                        if (punchIn != null && punchOut != null && punchOut.Timestamp > punchIn.Timestamp)
                            workedHours += Math.Max(0, (punchOut.Timestamp - punchIn.Timestamp).TotalHours);
                    }
                }

                var label = group.Key.HasValue && departments.TryGetValue(group.Key.Value, out var department)
                    ? department.Name
                    : "-";
                vm.DepartmentLabels.Add(label);
                vm.ScheduledHoursByDepartment.Add(Math.Round(scheduledHours, 1));
                vm.WorkedHoursByDepartment.Add(Math.Round(workedHours, 1));
            }
        }

        private static void BuildTodaySnapshot(
            ChartsViewModel vm,
            DateTime today,
            List<Employee> employees,
            List<Schedule> schedules,
            Dictionary<int, List<Punch>> punches,
            List<Vacation> vacations)
        {
            foreach (var employee in employees.Where(e => IsEmployedOn(e, today)))
            {
                if (IsOnVacation(employee.Id, today, vacations))
                {
                    vm.TodayVacation++;
                    continue;
                }

                var schedule = GetSchedule(employee.Id, today, schedules);
                var employeePunches = punches.TryGetValue(employee.Id, out var list)
                    ? list.Where(p => p.Timestamp <= DateTime.Now && p.Timestamp >= today.AddDays(-1)).OrderBy(p => p.Timestamp).ToList()
                    : new List<Punch>();
                var latest = employeePunches.LastOrDefault();
                if (latest != null && IsType(latest, "In"))
                    vm.TodayCurrentlyIn++;
                else if (GetShiftPunches(employee.Id, today, schedule, punches).Any(p => IsType(p, "Out")))
                    vm.TodayCompleted++;
                else if (schedule != null)
                    vm.TodayAbsent++;
                else
                    vm.TodayDayOff++;
            }
        }

        private static void BuildVacationUsage(
            ChartsViewModel vm,
            int year,
            DateTime today,
            List<Employee> employees,
            List<Vacation> vacations,
            List<Department> departments,
            List<Holiday> holidays,
            Dictionary<int, Department> departmentById,
            HashSet<int> countedVacationTypeIds,
            bool oneCExchangeEnabled)
        {
            foreach (var employee in employees)
            {
                var employeeVacations = vacations
                    .Where(v => v.EmployeeId == employee.Id && countedVacationTypeIds.Contains(v.VacationTypeId))
                    .ToList();
                var yearStart = new DateTime(year, 1, 1);
                var yearEnd = new DateTime(year, 12, 31);
                var used = employeeVacations
                    .Where(v => v.StartDate.Date <= today.Date)
                    .Sum(v => CalculateVacationDaysForReport(v, employee, departments, holidays, yearStart, yearEnd));
                var planned = employeeVacations
                    .Where(v => v.StartDate.Date > today.Date)
                    .Sum(v => CalculateVacationDaysForReport(v, employee, departments, holidays, yearStart, yearEnd));
                var annualLimit = CalculateAnnualVacationLimit(employee, departmentById, year);

                vm.UsedVacationDays += used;
                vm.PlannedVacationDays += planned;
                vm.RemainingVacationDays += OneCLeaveBalance.RemainingDays(employee, year, oneCExchangeEnabled)
                    ?? Math.Max(annualLimit - used - planned, 0);
            }
        }

        private static int CalculateVacationDaysForReport(
            Vacation vacation,
            Employee employee,
            IEnumerable<Department> departments,
            IEnumerable<Holiday> holidays,
            DateTime reportFrom,
            DateTime reportTo)
        {
            var overlapStart = vacation.StartDate.Date < reportFrom.Date ? reportFrom.Date : vacation.StartDate.Date;
            var overlapEnd = vacation.EndDate.Date > reportTo.Date ? reportTo.Date : vacation.EndDate.Date;
            if (overlapEnd < overlapStart)
                return 0;

            if (vacation.VacationDays.HasValue &&
                overlapStart == vacation.StartDate.Date &&
                overlapEnd == vacation.EndDate.Date)
            {
                return vacation.VacationDays.Value;
            }

            return VacationDayCalculator.CalculateVacationDays(
                employee,
                departments,
                holidays,
                overlapStart,
                overlapEnd);
        }

        private static int CalculateAnnualVacationLimit(Employee employee, Dictionary<int, Department> departmentById, int reportYear)
        {
            var employmentStartYear = employee.EmploymentStartDate?.Year;
            var remainingVacationsFromYear = employee.RemainingVacationsFrom?.Year;
            var baseAnnualLimit =
                employee.VacationsPerYear ??
                (employee.DepartmentId.HasValue && departmentById.TryGetValue(employee.DepartmentId.Value, out var department)
                    ? department.VacationsPerYear
                    : null) ??
                24;

            if (remainingVacationsFromYear.HasValue &&
                remainingVacationsFromYear.Value == reportYear &&
                employee.RemainingVacations.HasValue)
            {
                return employee.RemainingVacations.Value;
            }

            if (employmentStartYear.HasValue &&
                employmentStartYear.Value == reportYear &&
                employee.RemainingVacations.HasValue)
            {
                return employee.RemainingVacations.Value;
            }

            return baseAnnualLimit;
        }

        private static bool IsOnVacation(int employeeId, DateTime day, List<Vacation> vacations)
        {
            return vacations.Any(v => v.EmployeeId == employeeId && v.StartDate.Date <= day.Date && v.EndDate.Date >= day.Date);
        }

        private static Schedule? GetSchedule(int employeeId, DateTime day, List<Schedule> schedules)
        {
            return schedules
                .Where(s => s.EmployeeId == employeeId && ScheduleAppliesOn(s, day))
                .OrderByDescending(s => s.StartDate)
                .ThenByDescending(s => s.Id)
                .FirstOrDefault();
        }

        private static List<Punch> GetShiftPunches(
            int employeeId,
            DateTime day,
            Schedule? schedule,
            Dictionary<int, List<Punch>> punches)
        {
            if (!punches.TryGetValue(employeeId, out var employeePunches))
                return new List<Punch>();

            if (schedule == null)
                return employeePunches.Where(p => p.Timestamp.Date == day.Date).ToList();

            var (start, end) = GetShiftRange(day, schedule);
            return employeePunches.Where(p => p.Timestamp >= start.AddHours(-6) && p.Timestamp <= end.AddHours(6)).ToList();
        }

        private static (DateTime Start, DateTime End) GetShiftRange(DateTime day, Schedule schedule)
        {
            var start = day.Date + schedule.ShiftStart;
            var end = day.Date + schedule.ShiftEnd;
            if (schedule.ShiftEnd <= schedule.ShiftStart)
                end = end.AddDays(1);
            return (start, end);
        }

        private static bool ScheduleAppliesOn(Schedule schedule, DateTime day)
        {
            return schedule.StartDate.Date <= day.Date &&
                   schedule.EndDate.Date >= day.Date &&
                   (schedule.Days == null || schedule.Days.Count == 0 || schedule.Days.Contains(day.DayOfWeek));
        }

        private static bool IsEmployedOn(Employee employee, DateTime day)
        {
            return (!employee.EmploymentStartDate.HasValue || employee.EmploymentStartDate.Value.Date <= day.Date) &&
                   (!employee.EmploymentEndDate.HasValue || employee.EmploymentEndDate.Value.Date >= day.Date);
        }

        private static bool IsType(Punch punch, string type)
        {
            return string.Equals(punch.PunchType, type, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizePunchType(string? punchType)
        {
            return string.Equals(punchType, "Out", StringComparison.OrdinalIgnoreCase) ? "Out" : "In";
        }

        private static string ClassifyAbsenceType(VacationType vacationType)
        {
            var text = $"{vacationType.Name} {vacationType.Abbreviation} {vacationType.IntegrationValue}".ToLowerInvariant();
            if (text.Contains("sick") || text.Contains("bulletin") || text.Contains("ბიულეტ") || text.Contains("საავად"))
                return "sick";

            if (text.Contains("absence") || text.Contains("abs") || text.Contains("გაცდენ"))
                return "absence";

            return "vacation";
        }

        private static DateTime? ParseMonth(string? monthValue)
        {
            return DateTime.TryParseExact(monthValue, "yyyy-MM", null, System.Globalization.DateTimeStyles.None, out var month)
                ? new DateTime(month.Year, month.Month, 1)
                : null;
        }
    }
}
