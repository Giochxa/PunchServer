using System;
using System.Linq;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;
using System.Threading.Tasks;

namespace PunchServerMVC.Controllers
{
    public class ReportsController : Controller
    {
        private readonly IRepository _repo;
        private readonly UserAccessService _userAccessService;
        private readonly AuditLogService _auditLogService;

        public ReportsController(IRepository repo, UserAccessService userAccessService, AuditLogService auditLogService)
        {
            _repo = repo;
            _userAccessService = userAccessService;
            _auditLogService = auditLogService;
        }

        public async Task<IActionResult> MonthlyPunchReport(
            string? activeTab,
            int? organisationId,
            int? departmentId,
            int? subDepartmentId,
            int? employeeId,
            int? year,
            int? month,
            int? day,
            double? minDifferenceHours,
            DateTime? vacationFrom,
            DateTime? vacationTo,
            DateTime? lateFrom,
            DateTime? lateTo,
            int? lateInMinutes,
            int? earlyOutMinutes,
            int? overtimeMinutes,
            string? payType,
            string? salaryMonthValue)
        {
            // ✅ Sanitize date inputs (prevents ArgumentOutOfRangeException)
            var now = DateTime.Now;

            if (string.Equals(activeTab, "houradjustments", StringComparison.OrdinalIgnoreCase))
                return RedirectToAction("Index", "HourAdjustments", new { organisationId, departmentId, employeeId, monthValue = salaryMonthValue });

            if (!string.IsNullOrWhiteSpace(salaryMonthValue) && salaryMonthValue.Length >= 7)
            {
                if (int.TryParse(salaryMonthValue.Substring(0, 4), out var parsedYear))
                    year = parsedYear;
                if (int.TryParse(salaryMonthValue.Substring(5, 2), out var parsedMonth))
                    month = parsedMonth;
            }

            int safeYear = year ?? now.Year;
            if (safeYear < 1) safeYear = 1;
            if (safeYear > 9999) safeYear = 9999;

            int safeMonth = month ?? now.Month;
            if (safeMonth < 1) safeMonth = 1;
            if (safeMonth > 12) safeMonth = 12;

            int daysInMonth = DateTime.DaysInMonth(safeYear, safeMonth);

            // If day is provided but invalid (e.g. 31 in Feb), clamp it into the valid range
            int? safeDay = day;
            if (safeDay.HasValue)
            {
                if (safeDay.Value < 1) safeDay = 1;
                if (safeDay.Value > daysInMonth) safeDay = daysInMonth;
            }

            var canViewPrivilegedReports = User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
            if ((string.Equals(activeTab, "salary", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(activeTab, "worksheet", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(activeTab, "houradjustments", StringComparison.OrdinalIgnoreCase)) &&
                !canViewPrivilegedReports)
            {
                activeTab = "monthly";
            }

            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var accessibleDepartments = await _userAccessService.GetAccessibleDepartmentsAsync(User);

            var vm = new MonthlyPunchReportViewModel
            {
                ActiveTab = string.IsNullOrWhiteSpace(activeTab) ? "monthly" : activeTab,
                Organisations = _repo.GetOrganisations(),
                Departments = accessibleDepartments,
                SubDepartments = _repo.GetSubDepartments()
                    .Where(s => !s.DepartmentId.HasValue || accessibleDepartments.Any(d => d.Id == s.DepartmentId.Value))
                    .OrderBy(s => s.Name)
                    .ToList(),
                Employees = accessibleEmployees,
                OrganisationId = organisationId,
                DepartmentId = departmentId,
                SubDepartmentId = subDepartmentId,
                EmployeeId = employeeId,
                Year = safeYear,
                Month = safeMonth,
                Day = safeDay,
                MinDifferenceHours = minDifferenceHours,
                VacationFrom = (vacationFrom ?? new DateTime(now.Year, 1, 1)).Date,
                VacationTo = (vacationTo ?? new DateTime(now.Year, 12, 31)).Date,
                LateFrom = (lateFrom ?? new DateTime(now.Year, now.Month, 1)).Date,
                LateTo = (lateTo ?? new DateTime(now.Year, now.Month, DateTime.DaysInMonth(now.Year, now.Month))).Date,
                LateInMinutes = lateInMinutes,
                EarlyOutMinutes = earlyOutMinutes,
                OvertimeMinutes = overtimeMinutes,
                PayType = NormalizePayTypeFilter(payType)
            };

            var employees = vm.Employees.AsEnumerable();
            if (organisationId.HasValue)
                employees = employees.Where(e => e.OrganisationId == organisationId);
            if (departmentId.HasValue)
                employees = employees.Where(e => e.DepartmentId == departmentId);
            if (subDepartmentId.HasValue)
                employees = employees.Where(e => e.SubDepartmentId == subDepartmentId);
            if (employeeId.HasValue)
                employees = employees.Where(e => e.Id == employeeId);

            var monthStart = new DateTime(vm.Year, vm.Month, 1);
            var monthEndExclusive = monthStart.AddMonths(1);

            int startDay = vm.Day ?? 1;
            int endDay = vm.Day ?? DateTime.DaysInMonth(vm.Year, vm.Month);

            // Extra safety (in case something changes later)
            int maxDay = DateTime.DaysInMonth(vm.Year, vm.Month);
            if (startDay < 1) startDay = 1;
            if (startDay > maxDay) startDay = maxDay;
            if (endDay < 1) endDay = 1;
            if (endDay > maxDay) endDay = maxDay;
            if (endDay < startDay) endDay = startDay;

            var reportStartDate = new DateTime(vm.Year, vm.Month, startDay);
            var reportEndDate = new DateTime(vm.Year, vm.Month, endDay);

            employees = employees.Where(e =>
                !e.DoesNotNeedSchedule &&
                (!e.EmploymentStartDate.HasValue || e.EmploymentStartDate.Value.Date <= reportEndDate.Date) &&
                (!e.EmploymentEndDate.HasValue || e.EmploymentEndDate.Value.Date >= reportStartDate.Date));

            var employeeList = employees.ToList();

            if (vm.ActiveTab == "vacations")
            {
                vm.VacationRows = BuildVacationRows(employeeList, vm);
                return View(vm);
            }

            if (vm.ActiveTab == "late")
            {
                vm.LateRows = BuildLateRows(employeeList, vm);
                return View(vm);
            }

            if (vm.ActiveTab == "houradjustments" && canViewPrivilegedReports)
            {
                vm.HourAdjustmentRows = BuildHourAdjustmentRows(employeeList, vm);
                return View(vm);
            }

            if (vm.ActiveTab == "salary")
            {
                if (!string.IsNullOrWhiteSpace(vm.PayType))
                    employeeList = employeeList.Where(e => string.Equals(NormalizeEmployeePayType(e), vm.PayType, StringComparison.OrdinalIgnoreCase)).ToList();

                vm.SalaryRows = BuildSalaryRows(employeeList, vm);
                return View(vm);
            }

            if (!employeeList.Any())
                return View(vm);

            var loadStart = reportStartDate.AddDays(-1);
            var loadEndExclusive = monthEndExclusive.AddDays(1);

            var punches = _repo.GetPunches()
                .Where(p => p.Timestamp >= loadStart && p.Timestamp < loadEndExclusive)
                .OrderBy(p => p.Timestamp)
                .ToList();
            var monthlyEmployeeIds = employeeList.Select(e => e.Id).ToHashSet();
            var schedules = _repo.GetSchedules()
                .Where(s => monthlyEmployeeIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= reportEndDate.Date && s.EndDate.Date >= reportStartDate.Date)
                .ToList();

            foreach (var emp in employeeList)
            {
                var empPunches = punches.Where(p => p.EmployeeId == emp.Id).ToList();
                var empSchedules = schedules
                    .Where(s => s.EmployeeId == emp.Id)
                    .ToList();

                var row = new MonthlyPunchRow
                {
                    OrganisationName = vm.Organisations.FirstOrDefault(o => o.Id == emp.OrganisationId)?.Name ?? "",
                    DepartmentName = vm.Departments.FirstOrDefault(d => d.Id == emp.DepartmentId)?.Name ?? "",
                    EmployeeName = emp.FullName,
                    PersonalId = emp.PersonalId
                };

                var usedInPunches = new HashSet<int>();
                var usedOutPunches = new HashSet<int>();

                // Seed: consume cross-day OUT that belongs to previous day
                {
                    var prevDate = reportStartDate.AddDays(-1);

                    var prevDayPunches = empPunches
                        .Where(p => p.Timestamp.Date == prevDate.Date)
                        .OrderBy(p => p.Timestamp)
                        .ToList();

                    var prevIn = prevDayPunches
                        .FirstOrDefault(p => p.PunchType.Equals("In", StringComparison.OrdinalIgnoreCase));

                    if (prevIn != null)
                    {
                        bool prevHasAnyOutSameDay = prevDayPunches
                            .Any(p => p.PunchType.Equals("Out", StringComparison.OrdinalIgnoreCase));

                        if (!prevHasAnyOutSameDay)
                        {
                            var outAfterPrevIn = empPunches
                                .Where(p =>
                                    p.PunchType.Equals("Out", StringComparison.OrdinalIgnoreCase) &&
                                    p.Timestamp > prevIn.Timestamp)
                                .OrderBy(p => p.Timestamp)
                                .FirstOrDefault();

                            if (outAfterPrevIn != null && outAfterPrevIn.Timestamp.Date == reportStartDate.Date)
                                usedOutPunches.Add(outAfterPrevIn.Id);
                        }
                    }
                }

                for (int d = startDay; d <= endDay; d++)
                {
                    // Now guaranteed valid
                    var date = new DateTime(vm.Year, vm.Month, d);

                    var todayPunches = empPunches
                        .Where(p => p.Timestamp.Date == date.Date)
                        .OrderBy(p => p.Timestamp)
                        .ToList();

                    DateTime? punchIn = null;
                    DateTime? punchOut = null;
                    var schedule = empSchedules
                        .Where(s => MatchesScheduleDay(s, date))
                        .OrderBy(s => s.ShiftStart)
                        .FirstOrDefault();

                    if (schedule != null)
                    {
                        var isNightShift = schedule.ShiftEnd <= schedule.ShiftStart;
                        var shiftStart = date.Date + schedule.ShiftStart;
                        var shiftEnd = isNightShift ? date.Date.AddDays(1) + schedule.ShiftEnd : date.Date + schedule.ShiftEnd;
                        var shiftPunches = empPunches
                            .Where(p => p.Timestamp >= shiftStart.AddHours(-4) && p.Timestamp <= shiftEnd.AddHours(8))
                            .OrderBy(p => p.Timestamp)
                            .ToList();

                        var inPunch = shiftPunches
                            .FirstOrDefault(p =>
                                p.PunchType.Equals("In", StringComparison.OrdinalIgnoreCase) &&
                                !usedInPunches.Contains(p.Id));

                        if (inPunch != null)
                        {
                            punchIn = inPunch.Timestamp;
                            usedInPunches.Add(inPunch.Id);
                        }

                        var outPunch = shiftPunches
                            .Where(p =>
                                p.PunchType.Equals("Out", StringComparison.OrdinalIgnoreCase) &&
                                (!punchIn.HasValue || p.Timestamp > punchIn.Value) &&
                                !usedOutPunches.Contains(p.Id))
                            .LastOrDefault();

                        if (outPunch != null)
                        {
                            punchOut = outPunch.Timestamp;
                            usedOutPunches.Add(outPunch.Id);
                        }
                    }
                    else
                    {
                        var inPunch = todayPunches
                            .FirstOrDefault(p =>
                                p.PunchType.Equals("In", StringComparison.OrdinalIgnoreCase) &&
                                !usedInPunches.Contains(p.Id));

                        if (inPunch != null)
                        {
                            punchIn = inPunch.Timestamp;
                            usedInPunches.Add(inPunch.Id);
                        }

                        var outPunchToday = todayPunches
                            .Where(p =>
                                p.PunchType.Equals("Out", StringComparison.OrdinalIgnoreCase) &&
                                !usedOutPunches.Contains(p.Id))
                            .LastOrDefault();

                        if (outPunchToday != null)
                        {
                            punchOut = outPunchToday.Timestamp;
                            usedOutPunches.Add(outPunchToday.Id);
                        }
                        else if (punchIn.HasValue)
                        {
                            var nextOut = empPunches
                                .Where(p =>
                                    p.PunchType.Equals("Out", StringComparison.OrdinalIgnoreCase) &&
                                    p.Timestamp > punchIn.Value &&
                                    !usedOutPunches.Contains(p.Id))
                                .OrderBy(p => p.Timestamp)
                                .FirstOrDefault();

                            if (nextOut != null)
                            {
                                punchOut = nextOut.Timestamp;
                                usedOutPunches.Add(nextOut.Id);
                            }
                        }
                    }

                    double? diff = null;
                    if (punchIn.HasValue && punchOut.HasValue)
                        diff = Math.Round((punchOut.Value - punchIn.Value).TotalHours, 2);

                    row.Days.Add(new DailyPunch
                    {
                        DayNumber = d,
                        PunchIn = punchIn,
                        PunchOut = punchOut,
                        DifferenceHours = diff
                    });
                }

                bool passesDifferenceFilter = !vm.MinDifferenceHours.HasValue
                    || row.Days.Any(d =>
                        d.DifferenceHours.HasValue &&
                        (vm.MinDifferenceHours.Value < 0
                            ? d.DifferenceHours.Value < vm.MinDifferenceHours.Value
                            : d.DifferenceHours.Value > vm.MinDifferenceHours.Value));

                if (passesDifferenceFilter)
                {
                    vm.Rows.Add(row);
                }
            }

            return View(vm);
        }

        private List<VacationReportRow> BuildVacationRows(List<Employee> employees, MonthlyPunchReportViewModel vm)
        {
            var departments = vm.Departments.ToDictionary(d => d.Id, d => d.Name);
            var departmentsById = vm.Departments.ToDictionary(d => d.Id);
            var reportYear = vm.VacationFrom.Year;
            var vacationTypesById = _repo.GetVacationTypes().ToDictionary(v => v.Id);
            var holidays = _repo.GetHolidaysInRange(vm.VacationFrom, vm.VacationTo).ToList();
            var oneCExchangeEnabled = _repo.GetAdministrationSettings().OneCExchangeEnabled;

            return employees.Select(employee =>
                {
                    var usedDays = _repo.GetVacations()
                        .Where(v => v.EmployeeId == employee.Id && v.IsActive)
                        .Where(v => !vacationTypesById.TryGetValue(v.VacationTypeId, out var type) || !type.DoesNotCountAsUsedVacations)
                        .Select(v =>
                        {
                            var overlapStart = v.StartDate.Date < vm.VacationFrom.Date ? vm.VacationFrom.Date : v.StartDate.Date;
                            var overlapEnd = v.EndDate.Date > vm.VacationTo.Date ? vm.VacationTo.Date : v.EndDate.Date;
                            if (overlapEnd < overlapStart)
                                return 0;

                            if (v.VacationDays.HasValue && overlapStart == v.StartDate.Date && overlapEnd == v.EndDate.Date)
                                return v.VacationDays.Value;

                            return VacationDayCalculator.CalculateVacationDays(
                                employee,
                                vm.Departments,
                                holidays,
                                overlapStart,
                                overlapEnd);
                        })
                        .Sum();

                    var employmentStartYear = employee.EmploymentStartDate?.Year;
                    var remainingVacationsFromYear = employee.RemainingVacationsFrom?.Year;
                    var baseAnnualLimit =
                        employee.VacationsPerYear ??
                        (employee.DepartmentId.HasValue && departmentsById.TryGetValue(employee.DepartmentId.Value, out var department)
                            ? department.VacationsPerYear
                            : null) ??
                        24;

                    var annualLimit =
                        remainingVacationsFromYear.HasValue &&
                        remainingVacationsFromYear.Value == reportYear &&
                        employee.RemainingVacations.HasValue
                            ? employee.RemainingVacations.Value
                            : employmentStartYear.HasValue &&
                              employmentStartYear.Value == reportYear &&
                              employee.RemainingVacations.HasValue
                                ? employee.RemainingVacations.Value
                            : baseAnnualLimit;

                    var remaining = OneCLeaveBalance.RemainingDays(employee, reportYear, oneCExchangeEnabled)
                        ?? Math.Max(annualLimit - usedDays, 0);

                    return new VacationReportRow
                    {
                        EmployeeName = employee.FullName,
                        DepartmentName = employee.DepartmentId.HasValue && departments.TryGetValue(employee.DepartmentId.Value, out var name) ? name : string.Empty,
                        UsedVacationDays = usedDays,
                        AnnualVacationLimit = annualLimit,
                        RemainingVacationDays = remaining
                    };
                })
                .OrderBy(r => r.EmployeeName)
                .ToList();
        }

        private static bool MatchesScheduleDay(Schedule schedule, DateTime date)
        {
            if (schedule.StartDate.Date > date.Date || schedule.EndDate.Date < date.Date)
                return false;

            if (schedule.Days == null || schedule.Days.Count == 0)
                return true;

            return schedule.Days.Contains(date.DayOfWeek);
        }

        private List<LateEarlyReportRow> BuildLateRows(List<Employee> employees, MonthlyPunchReportViewModel vm)
        {
            var hasLateInFilter = vm.LateInMinutes.HasValue;
            var hasEarlyOutFilter = vm.EarlyOutMinutes.HasValue;
            var hasOvertimeFilter = vm.OvertimeMinutes.HasValue;

            if (!hasLateInFilter && !hasEarlyOutFilter && !hasOvertimeFilter)
                return new List<LateEarlyReportRow>();

            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            var departments = vm.Departments.ToDictionary(d => d.Id, d => d.Name);

            var punches = _repo.GetPunches()
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= vm.LateFrom.Date && p.Timestamp < vm.LateTo.Date.AddDays(1))
                .OrderBy(p => p.Timestamp)
                .ToList();

            var schedules = _repo.GetSchedules()
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= vm.LateTo.Date && s.EndDate.Date >= vm.LateFrom.Date)
                .ToList();

            var rows = new List<LateEarlyReportRow>();

            foreach (var employee in employees)
            {
                var employeePunches = punches.Where(p => p.EmployeeId == employee.Id).ToList();
                var employeeSchedules = schedules.Where(s => s.EmployeeId == employee.Id).ToList();

                for (var date = vm.LateFrom.Date; date <= vm.LateTo.Date; date = date.AddDays(1))
                {
                    var schedule = employeeSchedules.FirstOrDefault(s => MatchesScheduleDay(s, date));
                    if (schedule == null)
                        continue;

                    var isNightShift = schedule.ShiftEnd < schedule.ShiftStart;
                    var shiftStart = date.Date + schedule.ShiftStart;
                    var shiftEnd = isNightShift ? date.Date.AddDays(1) + schedule.ShiftEnd : date.Date + schedule.ShiftEnd;

                    var shiftPunches = employeePunches
                        .Where(p => p.Timestamp >= shiftStart.AddHours(-4) && p.Timestamp <= shiftEnd.AddHours(8))
                        .OrderBy(p => p.Timestamp)
                        .ToList();

                    var inPunch = shiftPunches.FirstOrDefault(p => p.PunchType.Equals("In", StringComparison.OrdinalIgnoreCase));
                    var outPunch = shiftPunches.LastOrDefault(p => p.PunchType.Equals("Out", StringComparison.OrdinalIgnoreCase));

                    var lateMinutes = inPunch != null ? Math.Max((int)Math.Round((inPunch.Timestamp - shiftStart).TotalMinutes), 0) : 0;
                    var earlyMinutes = outPunch != null ? Math.Max((int)Math.Round((shiftEnd - outPunch.Timestamp).TotalMinutes), 0) : 0;
                    var overtimeMinutes = outPunch != null ? Math.Max((int)Math.Round((outPunch.Timestamp - shiftEnd).TotalMinutes), 0) : 0;

                    var matches =
                        (hasLateInFilter && lateMinutes > vm.LateInMinutes!.Value) ||
                        (hasEarlyOutFilter && earlyMinutes > vm.EarlyOutMinutes!.Value) ||
                        (hasOvertimeFilter && overtimeMinutes > vm.OvertimeMinutes!.Value);

                    if (!matches)
                        continue;

                    rows.Add(new LateEarlyReportRow
                    {
                        WorkDate = date,
                        EmployeeName = employee.FullName,
                        DepartmentName = employee.DepartmentId.HasValue && departments.TryGetValue(employee.DepartmentId.Value, out var departmentName) ? departmentName : string.Empty,
                        ScheduleText = $"{schedule.ShiftStart:hh\\:mm} - {schedule.ShiftEnd:hh\\:mm}",
                        PunchIn = inPunch?.Timestamp,
                        PunchOut = outPunch?.Timestamp,
                        LateInMinutes = lateMinutes,
                        EarlyOutMinutes = earlyMinutes,
                        OvertimeMinutes = overtimeMinutes
                    });
                }
            }

            return rows
                .OrderBy(r => r.WorkDate)
                .ThenBy(r => r.EmployeeName)
                .ToList();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveHourAdjustments(
            DateTime date,
            string adjustmentType,
            int hours,
            List<int> employeeIds,
            string? note,
            int? organisationId,
            int? departmentId,
            int? employeeId,
            string? salaryMonthValue)
        {
            if (!User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR))
                return Forbid();

            var normalizedType = string.Equals(adjustmentType, "LateComing", StringComparison.OrdinalIgnoreCase)
                ? "LateComing"
                : "Overtime";
            var maxHours = GetMaxAdjustmentHours(normalizedType);
            if (hours < 1 || hours > maxHours || employeeIds == null || employeeIds.Count == 0)
                return RedirectToAction(nameof(MonthlyPunchReport), new { activeTab = "houradjustments", organisationId, departmentId, employeeId, salaryMonthValue });

            if (OneCExchangeState.IsAdjustmentDateLocked(_repo, date))
                return OneCExchangeState.ShowPayrollLockedPopup(this,
                    RedirectToAction(nameof(MonthlyPunchReport), new { activeTab = "houradjustments", organisationId, departmentId, employeeId, salaryMonthValue }));

            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var accessibleEmployeeIds = accessibleEmployees.Select(e => e.Id).ToHashSet();

            foreach (var selectedEmployeeId in employeeIds.Distinct())
            {
                if (!accessibleEmployeeIds.Contains(selectedEmployeeId))
                    continue;

                var employee = accessibleEmployees.FirstOrDefault(e => e.Id == selectedEmployeeId);
                if (employee == null)
                    continue;

                var existing = _repo.GetHourAdjustment(selectedEmployeeId, date);
                var isNewAdjustment = existing == null;
                if (existing == null)
                {
                    existing = new HourAdjustment
                    {
                        EmployeeId = selectedEmployeeId,
                        Date = date.Date,
                        CreatedAt = DateTime.UtcNow
                    };
                }

                existing.OvertimeHours = normalizedType == "Overtime" ? hours : null;
                existing.LateComingHours = normalizedType == "LateComing" ? hours : null;
                existing.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
                existing.UpdatedAt = isNewAdjustment ? null : DateTime.UtcNow;

                if (isNewAdjustment)
                    _repo.AddHourAdjustment(existing);
                else
                    _repo.UpdateHourAdjustment(existing);

                await _auditLogService.LogAsync(
                    User,
                    isNewAdjustment ? "AddHourAdjustment" : "UpdateHourAdjustment",
                    selectedEmployeeId.ToString(),
                    employee.FullName,
                    $"{normalizedType}: {hours} hour(s) on {date:dd.MM.yyyy}. Note: {existing.Note ?? "-"}");
            }

            return RedirectToAction(nameof(MonthlyPunchReport), new { activeTab = "houradjustments", organisationId, departmentId, employeeId, salaryMonthValue });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteHourAdjustment(
            int id,
            int? organisationId,
            int? departmentId,
            int? employeeId,
            string? salaryMonthValue)
        {
            if (!User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR))
                return Forbid();

            var adjustment = _repo.GetHourAdjustmentById(id);
            if (adjustment == null)
                return RedirectToAction(nameof(MonthlyPunchReport), new { activeTab = "houradjustments", organisationId, departmentId, employeeId, salaryMonthValue });

            if (!await _userAccessService.CanAccessEmployeeAsync(User, adjustment.EmployeeId))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == adjustment.EmployeeId);
            if (OneCExchangeState.IsAdjustmentDateLocked(_repo, adjustment.Date))
                return OneCExchangeState.ShowPayrollLockedPopup(this,
                    RedirectToAction(nameof(MonthlyPunchReport), new { activeTab = "houradjustments", organisationId, departmentId, employeeId, salaryMonthValue }));

            _repo.DeleteHourAdjustment(id);

            await _auditLogService.LogAsync(
                User,
                "DeleteHourAdjustment",
                adjustment.EmployeeId.ToString(),
                employee?.FullName ?? $"Employee #{adjustment.EmployeeId}",
                $"Deleted hour adjustment on {adjustment.Date:dd.MM.yyyy}.");

            return RedirectToAction(nameof(MonthlyPunchReport), new { activeTab = "houradjustments", organisationId, departmentId, employeeId, salaryMonthValue });
        }

        private List<HourAdjustmentReportRow> BuildHourAdjustmentRows(List<Employee> employees, MonthlyPunchReportViewModel vm)
        {
            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            var employeesById = employees.ToDictionary(e => e.Id);
            var departmentsById = vm.Departments.ToDictionary(d => d.Id, d => d.Name);
            var monthStart = new DateTime(vm.Year, vm.Month, 1);
            var monthEnd = new DateTime(vm.Year, vm.Month, DateTime.DaysInMonth(vm.Year, vm.Month));

            return _repo.GetHourAdjustmentsInRange(monthStart, monthEnd)
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .Select(a =>
                {
                    employeesById.TryGetValue(a.EmployeeId, out var employee);
                    var departmentName = employee?.DepartmentId.HasValue == true &&
                                         departmentsById.TryGetValue(employee.DepartmentId.Value, out var name)
                        ? name
                        : string.Empty;

                    return new HourAdjustmentReportRow
                    {
                        Id = a.Id,
                        Date = a.Date.Date,
                        EmployeeId = a.EmployeeId,
                        EmployeeName = employee?.FullName ?? $"Employee #{a.EmployeeId}",
                        DepartmentName = departmentName,
                        OvertimeHours = a.OvertimeHours,
                        LateComingHours = a.LateComingHours,
                        Note = a.Note ?? string.Empty
                    };
                })
                .OrderBy(r => r.Date)
                .ThenBy(r => r.EmployeeName)
                .ToList();
        }

        private List<SalaryExportRow> BuildSalaryRows(List<Employee> employees, MonthlyPunchReportViewModel vm)
        {
            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            var monthStart = new DateTime(vm.Year, vm.Month, 1);
            var monthEnd = new DateTime(vm.Year, vm.Month, DateTime.DaysInMonth(vm.Year, vm.Month));
            var reportEnd = monthEnd.AddDays(1);

            var schedules = _repo.GetSchedules()
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= reportEnd.Date && s.EndDate.Date >= monthStart.Date)
                .ToList();

            var templatesById = _repo.GetTemplates().ToDictionary(t => t.Id);
            var vacationTypesById = _repo.GetVacationTypes().ToDictionary(v => v.Id);
            var holidays = _repo.GetHolidays().ToList();
            var vacations = _repo.GetVacationsInRange(monthStart, reportEnd)
                .Where(v => v.IsActive && employeeIds.Contains(v.EmployeeId))
                .ToList();
            var hourAdjustments = _repo.GetHourAdjustmentsInRange(monthStart, reportEnd)
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .ToList();

            var punches = _repo.GetPunches()
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= monthStart.AddDays(-1) && p.Timestamp < reportEnd.AddDays(1))
                .OrderBy(p => p.Timestamp)
                .ToList();

            var rows = new List<SalaryExportRow>();

            foreach (var employee in employees)
            {
                var employeeSchedules = schedules.Where(s => s.EmployeeId == employee.Id).ToList();
                var employeeVacations = vacations.Where(v => v.EmployeeId == employee.Id).ToList();
                var employeeVacationDates = BuildSalaryVacationDateMap(employee, employeeVacations, vm.Departments, holidays);
                var employeeHourAdjustments = hourAdjustments
                    .Where(a => a.EmployeeId == employee.Id)
                    .ToDictionary(a => a.Date.Date);
                var employeePunches = punches.Where(p => p.EmployeeId == employee.Id).ToList();
                var employeeRows = new List<SalaryExportRow>();
                var consumedNightShiftAdjustmentDates = new HashSet<DateTime>();

                for (var date = monthStart.Date; date <= monthEnd.Date; date = date.AddDays(1))
                {
                    var daySchedules = employeeSchedules
                        .Where(s => MatchesScheduleDay(s, date))
                        .OrderBy(s => s.ShiftStart)
                        .ToList();

                    employeeVacationDates.TryGetValue(date.Date, out var vacation);
                    employeeHourAdjustments.TryGetValue(date.Date, out var hourAdjustment);
                    if (consumedNightShiftAdjustmentDates.Contains(date.Date))
                        hourAdjustment = null;
                    var appliedHourAdjustment = false;

                    var hasScheduleRow = false;
                    var hasOutputRowForDay = false;
                    foreach (var schedule in daySchedules)
                    {
                        hasScheduleRow = true;
                        var isNightShift = schedule.ShiftEnd <= schedule.ShiftStart;
                        var shiftStart = date.Date + schedule.ShiftStart;
                        var shiftEnd = isNightShift ? date.Date.AddDays(1) + schedule.ShiftEnd : date.Date + schedule.ShiftEnd;
                        var totalHours = RoundSalaryHours((shiftEnd - shiftStart).TotalHours);
                        var breakHours = RoundSalaryHours(schedule.BreakMinutes / 60.0);
                        var workHours = RoundSalaryHours(Math.Max(totalHours - breakHours, 0));
                        var scheduleName = GetSalaryScheduleName(schedule, templatesById);
                        var hasPunchForShift = employeePunches.Any(p =>
                            p.Timestamp >= shiftStart.AddHours(-2) &&
                            p.Timestamp <= shiftEnd.AddHours(2));
                        var hasPunchOnShiftEndDate = employeePunches.Any(p =>
                            p.Timestamp.Date == shiftEnd.Date &&
                            p.Timestamp >= shiftStart.AddHours(-2) &&
                            p.Timestamp <= shiftEnd.AddHours(2));
                        var actualPunches = SalaryExportCalculator.FindActualPunchesForShift(employeePunches, shiftStart, shiftEnd);

                        if (!hasPunchForShift && vacation == null)
                            continue;

                        var adjustmentForRow = hourAdjustment;
                        DateTime? consumedAdjustmentDate = null;
                        if (isNightShift &&
                            adjustmentForRow == null &&
                            shiftEnd.Date != date.Date &&
                            employeeHourAdjustments.TryGetValue(shiftEnd.Date, out var shiftEndHourAdjustment) &&
                            HasOnlyNightShiftPunchOutOnDate(employeePunches, shiftEnd.Date, shiftStart, shiftEnd))
                        {
                            adjustmentForRow = shiftEndHourAdjustment;
                            consumedAdjustmentDate = shiftEnd.Date;
                        }

                        var row = CreateSalaryBaseRow(employee, date, vacation, vacationTypesById);
                        row.ActualPunchIn = actualPunches.In;
                        row.ActualPunchOut = actualPunches.Out;
                        if (!appliedHourAdjustment)
                        {
                            ApplyHourAdjustment(row, adjustmentForRow);
                            appliedHourAdjustment = adjustmentForRow != null;
                            if (consumedAdjustmentDate.HasValue)
                                consumedNightShiftAdjustmentDates.Add(consumedAdjustmentDate.Value);
                        }
                        double? nightShiftLateRemainder = null;
                        row.CalendarStart = shiftStart;
                        row.CalendarEnd = shiftEnd;
                        if (HasSalaryAbsenceValue(row))
                        {
                            row.CalendarStart = row.PeriodDate.Date;
                            row.CalendarEnd = row.PeriodDate.Date;
                        }

                        if (!HasSalaryAbsenceValue(row))
                        {
                            row.ScheduleName = scheduleName;
                            row.ScheduledHours = totalHours;
                            row.WorkHours = workHours;
                            row.BreakHours = breakHours;
                            row.CalendarHours = totalHours;
                            ApplySalaryLateHoursRule(row);
                            if (isNightShift)
                                nightShiftLateRemainder = SplitNightShiftLateHours(row);

                            if (isNightShift)
                                row.Part3 = scheduleName;
                            else
                                row.Part2 = scheduleName;
                        }

                        employeeRows.Add(row);
                        hasOutputRowForDay = true;

                        var shouldCreateNightShiftEndRow = hasPunchOnShiftEndDate || nightShiftLateRemainder.HasValue;
                        if (isNightShift &&
                            shouldCreateNightShiftEndRow &&
                            shiftEnd.Date >= monthStart.Date &&
                            shiftEnd.Date <= reportEnd.Date)
                        {
                            var endRow = CreateSalaryBaseRow(employee, shiftEnd.Date, null, vacationTypesById);
                            endRow.CalendarStart = shiftStart;
                            endRow.CalendarEnd = shiftEnd;

                            endRow.ScheduleName = scheduleName;
                            endRow.CalendarHours = totalHours;
                            endRow.Part1 = scheduleName;
                            if (nightShiftLateRemainder.HasValue)
                                endRow.LateHours = nightShiftLateRemainder.Value;

                            employeeRows.Add(endRow);
                        }
                    }

                    if (!hasScheduleRow && vacation != null)
                    {
                        var row = CreateSalaryBaseRow(employee, date, vacation, vacationTypesById);
                        ApplyHourAdjustment(row, hourAdjustment);
                        employeeRows.Add(row);
                        hasOutputRowForDay = true;
                    }

                    if (!hasOutputRowForDay && hourAdjustment != null)
                    {
                        var row = CreateSalaryBaseRow(employee, date, null, vacationTypesById);
                        ApplyHourAdjustment(row, hourAdjustment);
                        employeeRows.Add(row);
                    }
                }

                rows.AddRange(employeeRows);
            }

            return rows
                .OrderBy(r => r.PeriodDate)
                .ThenBy(r => r.EmployeeName)
                .ThenBy(r => r.CalendarStart ?? r.PeriodDate)
                .ToList();
        }

        private static void ApplyHourAdjustment(SalaryExportRow row, HourAdjustment? adjustment)
        {
            if (adjustment == null)
                return;

            row.OvertimeHours = adjustment.OvertimeHours;
            row.LateHours = adjustment.LateComingHours;
        }

        private static double? SplitNightShiftLateHours(SalaryExportRow row)
        {
            return SalaryExportCalculator.SplitNightShiftLateHours(row);
        }

        private static bool HasOnlyNightShiftPunchOutOnDate(List<Punch> punches, DateTime date, DateTime shiftStart, DateTime shiftEnd)
        {
            var dayPunches = punches
                .Where(p => p.Timestamp.Date == date.Date)
                .ToList();

            if (dayPunches.Count != 1)
                return false;

            var shiftWindowStart = shiftStart.AddHours(-2);
            var shiftWindowEnd = shiftEnd.AddHours(2);

            return dayPunches[0].Timestamp >= shiftWindowStart &&
                   dayPunches[0].Timestamp <= shiftWindowEnd;
        }

        private static void ApplySalaryLateHoursRule(SalaryExportRow row)
        {
            SalaryExportCalculator.ApplyLateHoursRule(row);
        }

        private static Dictionary<DateTime, Vacation> BuildSalaryVacationDateMap(
            Employee employee,
            List<Vacation> vacations,
            IEnumerable<Department> departments,
            IEnumerable<Holiday> holidays)
        {
            var map = new Dictionary<DateTime, Vacation>();

            foreach (var vacation in vacations.OrderBy(v => v.StartDate).ThenBy(v => v.Id))
            {
                var vacationDays = vacation.VacationDays ??
                    VacationDayCalculator.CalculateVacationDays(
                        employee,
                        departments,
                        holidays,
                        vacation.StartDate,
                        vacation.EndDate);

                var dates = VacationDayCalculator.GetVacationExportDates(
                    employee,
                    departments,
                    holidays,
                    vacation.StartDate,
                    vacation.EndDate,
                    vacationDays);

                foreach (var date in dates)
                {
                    map[date.Date] = vacation;
                }
            }

            return map;
        }

        private static SalaryExportRow CreateSalaryBaseRow(
            Employee employee,
            DateTime date,
            Vacation? vacation,
            Dictionary<int, VacationType> vacationTypesById)
        {
            var row = new SalaryExportRow
            {
                PeriodDate = date.Date,
                EmployeeName = employee.FullName,
                TimesheetNumber = employee.TimesheetNumber ?? string.Empty,
                Active = 1
            };

            if (vacation == null || !vacationTypesById.TryGetValue(vacation.VacationTypeId, out var vacationType))
                return row;

            var integrationValue = vacationType.IntegrationValue ?? string.Empty;
            var typeName = vacationType.Name ?? string.Empty;

            if (typeName.Contains("ანაზღაურებადი შვებულება", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("ანაზღაურების გარეშე შვებულება", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("დეკრეტული შვებულება", StringComparison.OrdinalIgnoreCase))
            {
                row.VacationValue = integrationValue;
            }
            else if (typeName.Contains("გაცდენა", StringComparison.OrdinalIgnoreCase))
            {
                row.AbsenceValue = integrationValue;
            }
            else if (typeName.Contains("საავადმყოფო ფურცელი", StringComparison.OrdinalIgnoreCase))
            {
                row.SickLeaveValue = integrationValue;
            }

            if (HasSalaryAbsenceValue(row))
            {
                row.CalendarStart = row.PeriodDate.Date;
                row.CalendarEnd = row.PeriodDate.Date;
            }

            return row;
        }

        private static bool HasSalaryAbsenceValue(SalaryExportRow row)
        {
            return !string.IsNullOrWhiteSpace(row.VacationValue) ||
                   !string.IsNullOrWhiteSpace(row.AbsenceValue) ||
                   !string.IsNullOrWhiteSpace(row.SickLeaveValue);
        }

        private static string NormalizeEmployeePayType(Employee employee)
        {
            if (string.Equals(employee.PayType, "HourlyPay", StringComparison.OrdinalIgnoreCase))
                return "HourlyPay";

            return string.Equals(employee.PayType, "FixedWithOvertime", StringComparison.OrdinalIgnoreCase)
                ? "FixedWithOvertime"
                : "FixedSalary";
        }

        private static string? NormalizePayTypeFilter(string? payType)
        {
            if (string.IsNullOrWhiteSpace(payType))
                return null;

            if (string.Equals(payType, "HourlyPay", StringComparison.OrdinalIgnoreCase))
                return "HourlyPay";

            return string.Equals(payType, "FixedWithOvertime", StringComparison.OrdinalIgnoreCase)
                ? "FixedWithOvertime"
                : "FixedSalary";
        }

        private static string GetSalaryScheduleName(Schedule schedule, Dictionary<int, ScheduleTemplate> templatesById)
        {
            if (schedule.ScheduleTemplateId.HasValue &&
                templatesById.TryGetValue(schedule.ScheduleTemplateId.Value, out var template) &&
                !string.IsNullOrWhiteSpace(template.Name))
            {
                return template.Name;
            }

            if (!string.IsNullOrWhiteSpace(schedule.ScheduleType))
                return schedule.ScheduleType;

            return $"{schedule.ShiftStart:hh\\:mm} - {schedule.ShiftEnd:hh\\:mm}";
        }

        private static double? GetSalaryLateHours(List<Punch> employeePunches, DateTime shiftStart, DateTime shiftEnd)
        {
            var inPunch = employeePunches
                .Where(p => p.PunchType.Equals("In", StringComparison.OrdinalIgnoreCase))
                .Where(p => p.Timestamp >= shiftStart.AddHours(-2) && p.Timestamp <= shiftEnd)
                .OrderBy(p => p.Timestamp)
                .FirstOrDefault();

            if (inPunch == null)
                return null;

            var lateMinutes = Math.Max((inPunch.Timestamp - shiftStart).TotalMinutes, 0);
            return lateMinutes > 60 ? RoundSalaryHours(lateMinutes / 60.0) : null;
        }

        private static void ApplyWeeklySalaryOvertime(List<SalaryExportRow> rows)
        {
            foreach (var weekGroup in rows
                .Where(r => r.WorkHours.HasValue && r.WorkHours.Value > 0)
                .GroupBy(r => GetMonday(r.PeriodDate)))
            {
                var totalHours = weekGroup.Sum(r => r.WorkHours ?? 0);
                var overtime = RoundSalaryHours(Math.Max(totalHours - 40, 0));
                if (overtime <= 0)
                    continue;

                var lastWorkedRow = weekGroup
                    .OrderBy(r => r.PeriodDate)
                    .ThenBy(r => r.CalendarStart ?? r.PeriodDate)
                    .Last();
                lastWorkedRow.OvertimeHours = overtime;
            }
        }

        private static DateTime GetMonday(DateTime date)
        {
            return date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        }

        private static double RoundSalaryHours(double value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        private static int GetMaxAdjustmentHours(string adjustmentType)
        {
            return string.Equals(adjustmentType, "LateComing", StringComparison.OrdinalIgnoreCase) ? 15 : 9;
        }
    }
}
