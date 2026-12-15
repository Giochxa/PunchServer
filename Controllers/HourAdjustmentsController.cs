using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
    public class HourAdjustmentsController : Controller
    {
        private readonly IRepository _repo;
        private readonly UserAccessService _userAccessService;
        private readonly AuditLogService _auditLogService;
        private readonly AuthDbContext _authDb;

        public HourAdjustmentsController(
            IRepository repo,
            UserAccessService userAccessService,
            AuditLogService auditLogService,
            AuthDbContext authDb)
        {
            _repo = repo;
            _userAccessService = userAccessService;
            _auditLogService = auditLogService;
            _authDb = authDb;
        }

        public async Task<IActionResult> Index(int? organisationId, int? departmentId, int? employeeId, string? monthValue)
        {
            var now = DateTime.Now;
            var year = now.Year;
            var month = now.Month;
            if (!string.IsNullOrWhiteSpace(monthValue) && monthValue.Length >= 7)
            {
                if (int.TryParse(monthValue.Substring(0, 4), out var parsedYear))
                    year = Math.Clamp(parsedYear, 1, 9999);
                if (int.TryParse(monthValue.Substring(5, 2), out var parsedMonth))
                    month = Math.Clamp(parsedMonth, 1, 12);
            }

            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var accessibleDepartments = await _userAccessService.GetAccessibleDepartmentsAsync(User);
            var employees = accessibleEmployees.AsEnumerable();
            if (organisationId.HasValue)
                employees = employees.Where(e => e.OrganisationId == organisationId.Value);
            if (departmentId.HasValue)
                employees = employees.Where(e => e.DepartmentId == departmentId.Value);
            if (employeeId.HasValue)
                employees = employees.Where(e => e.Id == employeeId.Value);

            var employeeList = employees.ToList();
            var vm = new MonthlyPunchReportViewModel
            {
                ActiveTab = "houradjustments",
                Organisations = _repo.GetOrganisations(),
                Departments = accessibleDepartments,
                Employees = accessibleEmployees,
                OrganisationId = organisationId,
                DepartmentId = departmentId,
                EmployeeId = employeeId,
                Year = year,
                Month = month,
                HourAdjustmentRows = await BuildRowsAsync(employeeList, accessibleDepartments, year, month)
            };

            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(
            int? id,
            DateTime date,
            string adjustmentType,
            int hours,
            List<int> employeeIds,
            string? note,
            int? organisationId,
            int? departmentId,
            int? employeeId,
            string? monthValue)
        {
            var normalizedType = string.Equals(adjustmentType, "LateComing", StringComparison.OrdinalIgnoreCase)
                ? "LateComing"
                : "Overtime";
            var maxHours = GetMaxAdjustmentHours(normalizedType);
            if (hours < 1 || hours > maxHours || employeeIds == null || employeeIds.Count == 0)
                return RedirectToAction(nameof(Index), new { organisationId, departmentId, employeeId, monthValue });

            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var accessibleEmployeeIds = accessibleEmployees.Select(e => e.Id).ToHashSet();

            if (OneCExchangeState.IsAdjustmentDateLocked(_repo, date))
                return OneCExchangeState.ShowPayrollLockedPopup(this,
                    RedirectToAction(nameof(Index), new { organisationId, departmentId, employeeId, monthValue }));

            if (id.HasValue)
            {
                var existing = _repo.GetHourAdjustmentById(id.Value);
                if (existing == null)
                    return NotFound();
                if (!accessibleEmployeeIds.Contains(existing.EmployeeId))
                    return Forbid();

                var selectedEmployeeId = employeeIds.First();
                if (!accessibleEmployeeIds.Contains(selectedEmployeeId))
                    return Forbid();

                if (OneCExchangeState.IsAdjustmentDateLocked(_repo, existing.Date))
                    return OneCExchangeState.ShowPayrollLockedPopup(this,
                        RedirectToAction(nameof(Index), new { organisationId, departmentId, employeeId, monthValue }));

                existing.EmployeeId = selectedEmployeeId;
                existing.Date = date.Date;
                existing.OvertimeHours = normalizedType == "Overtime" ? hours : null;
                existing.LateComingHours = normalizedType == "LateComing" ? hours : null;
                existing.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
                existing.UpdatedAt = DateTime.UtcNow;
                _repo.UpdateHourAdjustment(existing);

                var employee = accessibleEmployees.FirstOrDefault(e => e.Id == selectedEmployeeId);
                await LogAsync("UpdateHourAdjustment", existing, employee?.FullName ?? $"Employee #{selectedEmployeeId}", normalizedType, hours);
            }
            else
            {
                foreach (var selectedEmployeeId in employeeIds.Distinct())
                {
                    if (!accessibleEmployeeIds.Contains(selectedEmployeeId))
                        continue;

                    var existing = _repo.GetHourAdjustment(selectedEmployeeId, date);
                    var isNewAdjustment = existing == null;
                    existing ??= new HourAdjustment
                    {
                        EmployeeId = selectedEmployeeId,
                        Date = date.Date,
                        CreatedAt = DateTime.UtcNow
                    };

                    existing.OvertimeHours = normalizedType == "Overtime" ? hours : null;
                    existing.LateComingHours = normalizedType == "LateComing" ? hours : null;
                    existing.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
                    existing.UpdatedAt = isNewAdjustment ? null : DateTime.UtcNow;

                    if (isNewAdjustment)
                        _repo.AddHourAdjustment(existing);
                    else
                        _repo.UpdateHourAdjustment(existing);

                    var employee = accessibleEmployees.FirstOrDefault(e => e.Id == selectedEmployeeId);
                    await LogAsync(isNewAdjustment ? "AddHourAdjustment" : "UpdateHourAdjustment", existing, employee?.FullName ?? $"Employee #{selectedEmployeeId}", normalizedType, hours);
                }
            }

            return RedirectToAction(nameof(Index), new { organisationId, departmentId, employeeId, monthValue });
        }

        private static int GetMaxAdjustmentHours(string adjustmentType)
        {
            return string.Equals(adjustmentType, "LateComing", StringComparison.OrdinalIgnoreCase) ? 15 : 9;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id, int? organisationId, int? departmentId, int? employeeId, string? monthValue)
        {
            var adjustment = _repo.GetHourAdjustmentById(id);
            if (adjustment == null)
                return RedirectToAction(nameof(Index), new { organisationId, departmentId, employeeId, monthValue });

            if (!await _userAccessService.CanAccessEmployeeAsync(User, adjustment.EmployeeId))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == adjustment.EmployeeId);
            if (OneCExchangeState.IsAdjustmentDateLocked(_repo, adjustment.Date))
                return OneCExchangeState.ShowPayrollLockedPopup(this,
                    RedirectToAction(nameof(Index), new { organisationId, departmentId, employeeId, monthValue }));

            _repo.DeleteHourAdjustment(id);
            await _auditLogService.LogAsync(
                User,
                "DeleteHourAdjustment",
                adjustment.EmployeeId.ToString(),
                employee?.FullName ?? $"Employee #{adjustment.EmployeeId}",
                $"Deleted hour adjustment on {adjustment.Date:dd.MM.yyyy}.");

            return RedirectToAction(nameof(Index), new { organisationId, departmentId, employeeId, monthValue });
        }

        private async Task<List<HourAdjustmentReportRow>> BuildRowsAsync(List<Employee> employees, List<Department> departments, int year, int month)
        {
            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            var employeesById = employees.ToDictionary(e => e.Id);
            var departmentsById = departments.ToDictionary(d => d.Id, d => d.Name);
            var monthStart = new DateTime(year, month, 1);
            var monthEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            var logs = await _authDb.AuditLogs
                .AsNoTracking()
                .Where(a => a.Action == "AddHourAdjustment" || a.Action == "UpdateHourAdjustment" || a.Action == "DeleteHourAdjustment")
                .Where(a => a.TimestampUtc >= monthStart.AddMonths(-1).ToUniversalTime())
                .OrderByDescending(a => a.TimestampUtc)
                .ToListAsync();

            return _repo.GetHourAdjustmentsInRange(monthStart, monthEnd)
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .Select(a =>
                {
                    employeesById.TryGetValue(a.EmployeeId, out var employee);
                    var departmentName = employee?.DepartmentId.HasValue == true &&
                                         departmentsById.TryGetValue(employee.DepartmentId.Value, out var name)
                        ? name
                        : string.Empty;
                    var dateText = a.Date.ToString("dd.MM.yyyy");

                    return new HourAdjustmentReportRow
                    {
                        Id = a.Id,
                        Date = a.Date.Date,
                        EmployeeId = a.EmployeeId,
                        EmployeeName = employee?.FullName ?? $"Employee #{a.EmployeeId}",
                        DepartmentName = departmentName,
                        OvertimeHours = a.OvertimeHours,
                        LateComingHours = a.LateComingHours,
                        Note = a.Note ?? string.Empty,
                        History = logs
                            .Where(log => log.TargetUserId == a.EmployeeId.ToString() && log.Details.Contains(dateText))
                            .Select(log => new HourAdjustmentHistoryItem
                            {
                                TimestampUtc = log.TimestampUtc,
                                ActorName = log.ActorName,
                                Action = log.Action,
                                Details = log.Details
                            })
                            .ToList()
                    };
                })
                .OrderBy(r => r.Date)
                .ThenBy(r => r.EmployeeName)
                .ToList();
        }

        private async Task LogAsync(string action, HourAdjustment adjustment, string employeeName, string type, int hours)
        {
            await _auditLogService.LogAsync(
                User,
                action,
                adjustment.EmployeeId.ToString(),
                employeeName,
                $"{type}: {hours} hour(s) on {adjustment.Date:dd.MM.yyyy}. Note: {adjustment.Note ?? "-"}");
        }
    }
}
