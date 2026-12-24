using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
    public class VarianceController : Controller
    {
        private readonly IRepository _repo;
        private readonly UserAccessService _userAccessService;
        private readonly AuditLogService _auditLogService;

        public VarianceController(
            IRepository repo,
            UserAccessService userAccessService,
            AuditLogService auditLogService)
        {
            _repo = repo;
            _userAccessService = userAccessService;
            _auditLogService = auditLogService;
        }

        public async Task<IActionResult> Index(
            string? monthValue,
            int? thresholdMinutes,
            string? displayMode,
            string? resolutionFilter,
            string? payType,
            int? organisationId,
            int[] departmentId,
            int[] subDepartmentId,
            int? employeeId)
        {
            var monthStart = ParseMonth(monthValue) ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            var monthEnd = new DateTime(monthStart.Year, monthStart.Month, DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
            var threshold = GetRememberedThreshold(thresholdMinutes);
            var normalizedDisplayMode = GetRememberedDisplayMode(displayMode);
            var normalizedResolutionFilter = resolutionFilter switch
            {
                "ok" => "ok",
                "adjusted" => "adjusted",
                "unresolved" => "unresolved",
                _ => "all"
            };
            var normalizedPayType = GetRememberedPayType(payType);

            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var employeeQuery = accessibleEmployees
                .Where(e => e.IsActive)
                .Where(e => !e.EmploymentStartDate.HasValue || e.EmploymentStartDate.Value.Date <= monthEnd)
                .Where(e => !e.EmploymentEndDate.HasValue || e.EmploymentEndDate.Value.Date >= monthStart);

            if (organisationId.HasValue)
                employeeQuery = employeeQuery.Where(e => e.OrganisationId == organisationId.Value);
            if (departmentId.Length > 0)
                employeeQuery = employeeQuery.Where(e => e.DepartmentId.HasValue && departmentId.Contains(e.DepartmentId.Value));
            if (subDepartmentId.Length > 0)
                employeeQuery = employeeQuery.Where(e => e.SubDepartmentId.HasValue && subDepartmentId.Contains(e.SubDepartmentId.Value));
            if (!string.IsNullOrWhiteSpace(normalizedPayType))
                employeeQuery = employeeQuery.Where(e => string.Equals(NormalizeEmployeePayType(e), normalizedPayType, StringComparison.OrdinalIgnoreCase));
            var employees = employeeQuery
                .OrderBy(e => e.DepartmentId)
                .ThenBy(e => e.FullName)
                .ToList();

            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            var departments = await _userAccessService.GetAccessibleDepartmentsAsync(User);
            var departmentById = departments.ToDictionary(d => d.Id, d => d.Name);
            var days = Enumerable.Range(0, (monthEnd - monthStart).Days + 1)
                .Select(offset => monthStart.AddDays(offset))
                .ToList();

            var schedules = _repo.GetSchedules()
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= monthEnd && s.EndDate.Date >= monthStart)
                .ToList();

            var punchWindowStart = monthStart.AddDays(-1);
            var punchWindowEnd = monthEnd.AddDays(2);
            var punchesByEmployee = _repo.GetPunches()
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= punchWindowStart && p.Timestamp < punchWindowEnd)
                .GroupBy(p => p.EmployeeId)
                .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Timestamp).ToList());

            var adjustmentsByEmployeeDate = _repo.GetHourAdjustmentsInRange(monthStart, monthEnd.AddDays(1))
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .GroupBy(a => (a.EmployeeId, a.Date.Date))
                .ToDictionary(g => g.Key, g => g.First());

            var resolutionsByCell = _repo.GetVarianceResolutionsInRange(monthStart, monthEnd)
                .Where(r => employeeIds.Contains(r.EmployeeId))
                .GroupBy(r => (r.EmployeeId, r.Date.Date, r.PunchType))
                .ToDictionary(g => g.Key, g => g.First());

            var rows = employees.Select((employee, index) => new VarianceReportRow
            {
                RowNumber = index + 1,
                EmployeeId = employee.Id,
                DepartmentName = employee.DepartmentId.HasValue && departmentById.TryGetValue(employee.DepartmentId.Value, out var departmentName)
                    ? departmentName
                    : string.Empty,
                EmployeeName = employee.FullName,
                Days = days
                    .Select(day => BuildDay(employee.Id, day, schedules, punchesByEmployee, adjustmentsByEmployeeDate, resolutionsByCell, threshold))
                    .ToList()
            }).ToList();

            if (normalizedDisplayMode != "all")
            {
                rows = rows
                    .Where(row => row.Days.Any(day =>
                        VarianceCalculator.ShouldIncludeCell(day.PunchIn, normalizedResolutionFilter, normalizedDisplayMode) ||
                        VarianceCalculator.ShouldIncludeCell(day.PunchOut, normalizedResolutionFilter, normalizedDisplayMode)))
                    .ToList();

                for (var index = 0; index < rows.Count; index++)
                    rows[index].RowNumber = index + 1;
            }

            var visibleEmployeeIds = rows.Select(row => row.EmployeeId).ToHashSet();
            var employeeOptions = normalizedDisplayMode != "all"
                ? accessibleEmployees.Where(e => visibleEmployeeIds.Contains(e.Id)).OrderBy(e => e.FullName).ToList()
                : accessibleEmployees.OrderBy(e => e.FullName).ToList();

            if (employeeId.HasValue)
                rows = rows.Where(row => row.EmployeeId == employeeId.Value).ToList();

            for (var index = 0; index < rows.Count; index++)
                rows[index].RowNumber = index + 1;

            var vm = new VarianceReportViewModel
            {
                MonthValue = monthStart.ToString("yyyy-MM"),
                ThresholdMinutes = threshold,
                DisplayMode = normalizedDisplayMode,
                ResolutionFilter = normalizedResolutionFilter,
                PayType = normalizedPayType,
                OrganisationId = organisationId,
                DepartmentIds = departmentId,
                SubDepartmentIds = subDepartmentId,
                EmployeeId = employeeId,
                Organisations = _repo.GetOrganisations().OrderBy(o => o.Name).ToList(),
                Departments = departments.OrderBy(d => d.Name).ToList(),
                SubDepartments = _repo.GetSubDepartments()
                    .Where(s => s.DepartmentId.HasValue ? departmentById.ContainsKey(s.DepartmentId.Value)
                        : accessibleEmployees.Any(e => e.SubDepartmentId == s.Id))
                    .OrderBy(s => s.Name).ToList(),
                Employees = employeeOptions,
                Days = days,
                Rows = rows
            };

            return View(vm);
        }

        private string GetRememberedDisplayMode(string? requested)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var key = $"PunchServer.VarianceDisplayMode.{userId}";
            var saved = string.IsNullOrEmpty(userId) ? null : Request.Cookies[key];
            var mode = (requested ?? saved)?.ToLowerInvariant() switch
            {
                "all" => "all",
                "latecoming" => "latecoming",
                "overtime" => "overtime",
                _ => "threshold"
            };
            if (!string.IsNullOrEmpty(userId) && requested != null && mode != saved)
                Response.Cookies.Append(key, mode, VarianceCookieOptions());
            return mode;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Resolve(
            int employeeId,
            DateTime date,
            DateTime? adjustmentDate,
            string punchType,
            string resolutionAction,
            string adjustmentType,
            int hours,
            string? note,
            string? monthValue,
            int? thresholdMinutes,
            string? displayMode,
            string? resolutionFilter,
            string? payType,
            int? organisationId,
            int[] departmentId,
            int[] subDepartmentId,
            int? employeeIdFilter)
        {
            if (!await _userAccessService.CanAccessEmployeeAsync(User, employeeId))
                return Forbid();

            var normalizedPunchType = string.Equals(punchType, "Out", StringComparison.OrdinalIgnoreCase) ? "Out" : "In";
            if (string.Equals(resolutionAction, "DeleteHourAdjustment", StringComparison.OrdinalIgnoreCase))
            {
                var deleteAdjustmentDate = adjustmentDate?.Date ?? date.Date;
                if (OneCExchangeState.IsAdjustmentDateLocked(_repo, deleteAdjustmentDate))
                    return OneCExchangeState.ShowPayrollLockedPopup(this,
                        RedirectToAction(nameof(Index), new { monthValue, thresholdMinutes, displayMode, resolutionFilter, payType, organisationId, departmentId, subDepartmentId, employeeId = employeeIdFilter }));

                var adjustment = _repo.GetHourAdjustment(employeeId, deleteAdjustmentDate);
                if (adjustment != null)
                {
                    _repo.DeleteHourAdjustment(adjustment.Id);

                    var employeeName = _repo.GetEmployees().FirstOrDefault(e => e.Id == employeeId)?.FullName ?? $"Employee #{employeeId}";
                    await _auditLogService.LogAsync(
                        User,
                        "DeleteHourAdjustment",
                        employeeId.ToString(),
                        employeeName,
                        $"Deleted hour adjustment on {adjustment.Date:dd.MM.yyyy}. Source: Variance. Punch: {normalizedPunchType}.");
                }

                var existingResolution = _repo.GetVarianceResolution(employeeId, date, normalizedPunchType);
                if (existingResolution != null &&
                    string.Equals(existingResolution.Status, "HourAdjustment", StringComparison.OrdinalIgnoreCase))
                {
                    _repo.DeleteVarianceResolution(existingResolution.Id);
                }

                return RedirectToAction(nameof(Index), new
                {
                    monthValue,
                    thresholdMinutes,
                    displayMode,
                    resolutionFilter,
                    payType,
                    organisationId,
                    departmentId,
                    subDepartmentId,
                    employeeId = employeeIdFilter
                });
            }

            if (string.Equals(resolutionAction, "UndoOk", StringComparison.OrdinalIgnoreCase))
            {
                var existingOk = _repo.GetVarianceResolution(employeeId, date, normalizedPunchType);
                if (existingOk != null && string.Equals(existingOk.Status, "Ok", StringComparison.OrdinalIgnoreCase))
                    _repo.DeleteVarianceResolution(existingOk.Id);

                return RedirectToAction(nameof(Index), new
                {
                    monthValue,
                    thresholdMinutes,
                    displayMode,
                    resolutionFilter,
                    payType,
                    organisationId,
                    departmentId,
                    subDepartmentId,
                    employeeId = employeeIdFilter
                });
            }

            var normalizedAction = string.Equals(resolutionAction, "HourAdjustment", StringComparison.OrdinalIgnoreCase)
                ? "HourAdjustment"
                : "Ok";
            var normalizedAdjustmentType = HourAdjustmentWorkflowService.NormalizeType(adjustmentType);
            var cleanNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            var effectiveAdjustmentDate = adjustmentDate?.Date ?? date.Date;
            var currentResolution = _repo.GetVarianceResolution(employeeId, date, normalizedPunchType);

            if (normalizedAction == "Ok")
            {
                var existingAdjustment = _repo.GetHourAdjustment(employeeId, effectiveAdjustmentDate);
                if (!VarianceCalculator.CanMarkOk(existingAdjustment, currentResolution))
                {
                    return RedirectToAction(nameof(Index), new
                    {
                        monthValue,
                        thresholdMinutes,
                        displayMode,
                        resolutionFilter,
                        payType,
                        organisationId,
                        departmentId,
                        subDepartmentId,
                        employeeId = employeeIdFilter
                    });
                }
            }

            if (normalizedAction == "HourAdjustment" &&
                !VarianceCalculator.CanSaveHourAdjustment(currentResolution))
            {
                return RedirectToAction(nameof(Index), new
                {
                    monthValue,
                    thresholdMinutes,
                    displayMode,
                    resolutionFilter,
                    payType,
                    organisationId,
                    departmentId,
                    subDepartmentId,
                    employeeId = employeeIdFilter
                });
            }

            if (normalizedAction == "HourAdjustment")
            {
                if (OneCExchangeState.IsAdjustmentDateLocked(_repo, effectiveAdjustmentDate))
                    return OneCExchangeState.ShowPayrollLockedPopup(this,
                        RedirectToAction(nameof(Index), new { monthValue, thresholdMinutes, displayMode, resolutionFilter, payType, organisationId, departmentId, subDepartmentId, employeeId = employeeIdFilter }));

                if (hours < 1)
                    return BadRequest("Enter the adjustment hours.");

                hours = HourAdjustmentWorkflowService.ClampHours(hours, normalizedAdjustmentType);
                var adjustment = _repo.GetHourAdjustment(employeeId, effectiveAdjustmentDate);
                var isNew = adjustment == null;
                adjustment ??= new HourAdjustment
                {
                    EmployeeId = employeeId,
                    Date = effectiveAdjustmentDate,
                    CreatedAt = DateTime.UtcNow
                };

                HourAdjustmentWorkflowService.Apply(adjustment, normalizedAdjustmentType, hours, cleanNote, DateTime.UtcNow);

                if (isNew)
                    _repo.AddHourAdjustment(adjustment);
                else
                    _repo.UpdateHourAdjustment(adjustment);

                var employeeName = _repo.GetEmployees().FirstOrDefault(e => e.Id == employeeId)?.FullName ?? $"Employee #{employeeId}";
                await _auditLogService.LogAsync(
                    User,
                    isNew ? "AddHourAdjustment" : "UpdateHourAdjustment",
                    employeeId.ToString(),
                    employeeName,
                    $"{normalizedAdjustmentType}: {hours} hour(s) on {effectiveAdjustmentDate:dd.MM.yyyy}. Source: Variance. Punch: {normalizedPunchType}. Note: {adjustment.Note ?? "-"}");
            }

            var resolution = currentResolution;
            var isNewResolution = resolution == null;
            resolution ??= new VarianceResolution
            {
                EmployeeId = employeeId,
                Date = date.Date,
                PunchType = normalizedPunchType,
                CreatedAt = DateTime.UtcNow
            };

            resolution.Status = normalizedAction;
            resolution.Note = cleanNote;
            resolution.UpdatedAt = isNewResolution ? null : DateTime.UtcNow;

            if (isNewResolution)
                _repo.AddVarianceResolution(resolution);
            else
                _repo.UpdateVarianceResolution(resolution);

            return RedirectToAction(nameof(Index), new
            {
                monthValue,
                thresholdMinutes,
                displayMode,
                resolutionFilter,
                payType,
                organisationId,
                departmentId,
                subDepartmentId,
                employeeId = employeeIdFilter
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Bulk([FromBody] BulkVarianceRequest request,
            [FromServices] Microsoft.Extensions.Localization.IStringLocalizer<PunchServer.SharedResource> localizer)
        {
            if (request == null || !ModelState.IsValid) return BadRequest(localizer["BulkInvalid"].Value);
            var people = (await _userAccessService.GetAccessibleEmployeesAsync(User)).ToDictionary(e => e.Id, e => e.FullName);
            BulkPlan plan = null!;
            try
            {
                _repo.InTransaction(() => plan = new BulkVariance(_repo).Process(request, people));
            }
            catch (BulkConflict ex) { return Conflict(localizer[ex.Message].Value); }
            if (request.Confirmation != null)
            {
                foreach (var row in plan.Changes)
                    await _auditLogService.LogAsync(User, "BulkVariance", row.Cell.EmployeeId.ToString(), row.Employee,
                        $"{row.Cell.Date:yyyy-MM-dd} {row.Cell.PunchType}: {request.Operation}, {request.Hours}h. Previous: {row.Resolution?.Status}");
            }
            return Json(new { plan.Fingerprint, rows = plan.Changes.Select(r => new {
                r.Employee, date = r.Cell.Date.ToString("dd.MM.yyyy"), type = r.Cell.PunchType,
                time = r.PunchTime.ToString("dd.MM HH:mm"), status = r.Resolution?.Status,
                hours = r.Existing?.OvertimeHours ?? r.Existing?.LateComingHours
            }) });
        }

        private static DateTime? ParseMonth(string? monthValue)
        {
            if (string.IsNullOrWhiteSpace(monthValue) || monthValue.Length < 7)
                return null;

            if (!int.TryParse(monthValue.Substring(0, 4), out var year) ||
                !int.TryParse(monthValue.Substring(5, 2), out var month) ||
                year < 1 ||
                year > 9999 ||
                month < 1 ||
                month > 12)
            {
                return null;
            }

            return new DateTime(year, month, 1);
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

        private static VarianceReportDay BuildDay(
            int employeeId,
            DateTime day,
            List<Schedule> schedules,
            Dictionary<int, List<Punch>> punchesByEmployee,
            Dictionary<(int EmployeeId, DateTime Date), HourAdjustment> adjustmentsByEmployeeDate,
            Dictionary<(int EmployeeId, DateTime Date, string PunchType), VarianceResolution> resolutionsByCell,
            int thresholdMinutes)
        {
            return VarianceCalculator.BuildDay(
                employeeId,
                day,
                schedules,
                punchesByEmployee,
                adjustmentsByEmployeeDate,
                resolutionsByCell,
                thresholdMinutes);
        }

        private static bool IsVarianceHourAdjustmentResolution(VarianceResolution? resolution)
        {
            return string.Equals(resolution?.Status, "HourAdjustment", StringComparison.OrdinalIgnoreCase);
        }

        private static DateTime ApplyAdjustmentToExpectedIn(DateTime expectedIn, HourAdjustment adjustment)
        {
            return expectedIn
                .AddHours(adjustment.LateComingHours ?? 0)
                .AddHours(-(adjustment.OvertimeHours ?? 0));
        }

        private static DateTime ApplyAdjustmentToExpectedOut(DateTime expectedOut, HourAdjustment adjustment)
        {
            return expectedOut
                .AddHours(adjustment.OvertimeHours ?? 0)
                .AddHours(-(adjustment.LateComingHours ?? 0));
        }

        private static string? GetAdjustmentType(HourAdjustment adjustment)
        {
            if (adjustment.LateComingHours.HasValue)
                return "LateComing";

            return adjustment.OvertimeHours.HasValue ? "Overtime" : null;
        }

        private static string? DetermineManualAdjustmentTarget(
            HourAdjustment? adjustment,
            List<Punch> punches,
            DateTime expectedIn,
            DateTime expectedOut)
        {
            if (adjustment == null)
                return null;

            var adjustmentType = GetAdjustmentType(adjustment);
            if (string.IsNullOrWhiteSpace(adjustmentType))
                return null;

            var candidates = new List<(string PunchType, int Weight)>();
            var inDifference = GetNearestPunchDifferenceMinutes(punches, "In", expectedIn);
            var outDifference = GetNearestPunchDifferenceMinutes(punches, "Out", expectedOut);

            if (string.Equals(adjustmentType, "Overtime", StringComparison.OrdinalIgnoreCase))
            {
                if (inDifference.HasValue && inDifference.Value < 0)
                    candidates.Add(("In", Math.Abs(inDifference.Value)));
                if (outDifference.HasValue && outDifference.Value > 0)
                    candidates.Add(("Out", Math.Abs(outDifference.Value)));
            }
            else
            {
                if (inDifference.HasValue && inDifference.Value > 0)
                    candidates.Add(("In", Math.Abs(inDifference.Value)));
                if (outDifference.HasValue && outDifference.Value < 0)
                    candidates.Add(("Out", Math.Abs(outDifference.Value)));
            }

            return candidates
                .OrderByDescending(c => c.Weight)
                .Select(c => c.PunchType)
                .FirstOrDefault();
        }

        private static int? GetNearestPunchDifferenceMinutes(List<Punch> punches, string punchType, DateTime expectedTime)
        {
            var punch = punches
                .Where(p => string.Equals(p.PunchType, punchType, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => Math.Abs((p.Timestamp - expectedTime).Ticks))
                .FirstOrDefault();

            return punch == null
                ? null
                : (int)Math.Round((punch.Timestamp - expectedTime).TotalMinutes);
        }

        private static VarianceReportCell BuildCell(
            int employeeId,
            DateTime date,
            string punchType,
            IEnumerable<Punch> punches,
            DateTime originalExpectedTime,
            DateTime adjustedExpectedTime,
            int? appliedAdjustmentHours,
            DateTime? appliedAdjustmentDate,
            string? appliedAdjustmentType,
            string? appliedAdjustmentNote,
            VarianceResolution? resolution,
            int scheduledWorkMinutes,
            int breakMinutes,
            int thresholdMinutes)
        {
            var punch = punches
                .OrderBy(p => Math.Abs((p.Timestamp - originalExpectedTime).Ticks))
                .FirstOrDefault();

            if (punch == null)
                return new VarianceReportCell
                {
                    EmployeeId = employeeId,
                    Date = date.Date,
                    PunchType = punchType,
                    ResolutionStatus = resolution?.Status ?? string.Empty,
                    ResolutionNote = resolution?.Note ?? string.Empty
                };

            var rawDifferenceMinutes = (int)Math.Round((punch.Timestamp - originalExpectedTime).TotalMinutes);
            var differenceMinutes = (int)Math.Round((punch.Timestamp - adjustedExpectedTime).TotalMinutes);
            var suggestedHours = VarianceCalculator.SuggestLateComingHours(
                punchType, (punch.Timestamp - originalExpectedTime).TotalMinutes);
            return new VarianceReportCell
            {
                EmployeeId = employeeId,
                Date = date.Date,
                PunchType = punchType,
                PunchTime = punch.Timestamp,
                DifferenceMinutes = differenceMinutes,
                RawDifferenceMinutes = rawDifferenceMinutes,
                AppliedAdjustmentHours = appliedAdjustmentHours,
                AppliedAdjustmentDate = appliedAdjustmentDate,
                AppliedAdjustmentType = appliedAdjustmentType,
                AppliedAdjustmentNote = appliedAdjustmentNote,
                SuggestedAdjustmentType = suggestedHours.HasValue ? "LateComing" : "Overtime",
                SuggestedAdjustmentHours = suggestedHours,
                ExceedsThreshold = Math.Abs(differenceMinutes) > thresholdMinutes,
                ResolutionStatus = resolution?.Status ?? string.Empty,
                ResolutionNote = resolution?.Note ?? string.Empty
            };
        }

        private string? GetRememberedPayType(string? payType)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return NormalizePayTypeFilter(payType);

            var key = $"PunchServer.VariancePayType.{userId}";
            // An empty query value explicitly selects all pay types.
            if (!Request.Query.ContainsKey(nameof(payType)))
                return NormalizePayTypeFilter(payType ?? Request.Cookies[key]);

            var selected = NormalizePayTypeFilter(payType);
            if (selected == null)
                Response.Cookies.Delete(key);
            else
                Response.Cookies.Append(key, selected, VarianceCookieOptions());

            return selected;
        }

        private CookieOptions VarianceCookieOptions() => new()
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromDays(365)
        };

        private int GetRememberedThreshold(int? requested)
        {
            const int defaultThreshold = 30;
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return requested is > 0 ? requested.Value : defaultThreshold;

            var key = $"PunchServer.VarianceThreshold.{userId}";
            if (requested is > 0)
            {
                Response.Cookies.Append(key, requested.Value.ToString(CultureInfo.InvariantCulture),
                    VarianceCookieOptions());
                return requested.Value;
            }

            return int.TryParse(Request.Cookies[key], NumberStyles.None, CultureInfo.InvariantCulture, out var saved) && saved > 0
                ? saved
                : defaultThreshold;
        }

        private static int GetMaxAdjustmentHours(string adjustmentType)
        {
            return string.Equals(adjustmentType, "LateComing", StringComparison.OrdinalIgnoreCase) ? 15 : 9;
        }

        private static bool ScheduleAppliesOn(Schedule schedule, DateTime date)
        {
            if (schedule.StartDate.Date > date.Date || schedule.EndDate.Date < date.Date)
                return false;

            return schedule.Days == null ||
                   schedule.Days.Count == 0 ||
                   schedule.Days.Contains(date.DayOfWeek);
        }
    }
}
