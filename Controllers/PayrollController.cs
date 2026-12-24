using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers;

[Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PayrollController(IRepository repo, UserAccessService access) : Controller
{
    private static DateTime? Month(string? value)
    {
        if (value == null) return new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        return DateTime.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            && start.Year is > 1900 and < 9999 ? start : null;
    }

    public async Task<IActionResult> Readiness(string? month, bool summary = false)
    {
        if (Month(month) is not DateTime start || start > DateTime.Today) return BadRequest();
        var last = start.AddMonths(1).AddDays(-1);
        var result = PayrollReview.Read(repo, await access.GetAccessibleEmployeesAsync(User), start,
            last > DateTime.Today ? DateTime.Today : last, DateTime.Now, hourlyVariancesOnly: true);
        if (summary) return PartialView("_Readiness", result);
        return View(result);
    }

    public record Entry(DateTime Time, string Category, string Detail, string? Status = null, string? Note = null);
    public record History(Employee Employee, DateTime Month, List<Entry> Rows);

    public async Task<IActionResult> Timeline(int id, string? month)
    {
        if (!await access.CanAccessEmployeeAsync(User, id)) return Forbid();
        var employee = repo.GetEmployees().FirstOrDefault(e => e.Id == id);
        if (employee == null) return NotFound();
        if (Month(month) is not DateTime start) return BadRequest();
        var end = start.AddMonths(1);
        var last = end.AddDays(-1);
        var rows = new List<Entry>();
        foreach (var shift in repo.GetSchedules().Where(s => s.EmployeeId == id && s.StartDate < end && s.EndDate.Date >= start.AddDays(-1)))
        {
            for (var day = start.AddDays(-1); day < end; day = day.AddDays(1))
            {
                if (day < shift.StartDate.Date || day > shift.EndDate.Date ||
                    (shift.Days?.Count > 0 && !shift.Days.Contains(day.DayOfWeek))) continue;
                var (from, to) = AttendanceDetectionService.GetShiftWindow(day, shift);
                if (to > start) rows.Add(new(from, "Schedules", $"{from:dd.MM HH:mm} - {to:dd.MM HH:mm}"));
            }
        }
        foreach (var p in repo.GetPunches().Where(p => p.EmployeeId == id && p.Timestamp >= start && p.Timestamp < end))
            rows.Add(new(p.Timestamp, p.PunchType == "In" ? "PunchIn" : "PunchOut", $"#{p.Id}", null, p.Note));
        foreach (var a in repo.GetHourAdjustmentsInRange(start, last).Where(a => a.EmployeeId == id))
            rows.Add(new(a.Date, a.LateComingHours.HasValue ? "LateComing" : "Overtime",
                $"{a.LateComingHours ?? a.OvertimeHours} h", null, a.Note));
        var types = repo.GetVacationTypes().ToDictionary(t => t.Id, t => t.Name);
        foreach (var v in repo.GetVacationsInRange(start, last).Where(v => v.EmployeeId == id && v.IsActive))
            rows.Add(new(v.StartDate, "Vacations", $"{types.GetValueOrDefault(v.VacationTypeId)}: {v.StartDate:dd.MM} - {v.EndDate:dd.MM}", null, v.Notes));
        foreach (var v in repo.GetVarianceResolutionsInRange(start, last).Where(v => v.EmployeeId == id))
            rows.Add(new(v.Date, "Variance", v.PunchType, v.Status, v.Note));
        foreach (var r in repo.GetMissingPunchRequests().Where(r => r.EmployeeId == id))
        {
            if (r.RequestedTimestamp >= start && r.RequestedTimestamp < end)
                rows.Add(new(r.RequestedTimestamp, "MissingPunchRequests", r.PunchType, r.Status, r.Notes));
            if (r.DecidedAt?.ToLocalTime() is DateTime decided && decided >= start && decided < end)
                rows.Add(new(decided, "PunchDecision", $"{r.PunchType} · {r.RequestedTimestamp:dd.MM.yyyy HH:mm}", r.Status, r.DecisionNotes));
        }
        foreach (var r in repo.GetVacationRequests().Where(r => r.EmployeeId == id))
        {
            var detail = $"{types.GetValueOrDefault(r.VacationTypeId)}: {r.StartDate:dd.MM.yyyy} - {r.EndDate:dd.MM.yyyy}";
            if (r.StartDate < end && r.EndDate.Date >= start)
                rows.Add(new(r.StartDate, "VacationRequests", detail, r.Status, r.Notes));
            if (r.DecidedAt?.ToLocalTime() is DateTime decided && decided >= start && decided < end)
                rows.Add(new(decided, "VacationDecision", detail, r.Status, r.DecisionNotes));
        }
        var issues = new ClosedAttendanceReview(repo).ReadMonth(new ClosedAttendanceSummary { From = start, Through = last }, start, DateTime.Now);
        foreach (var issue in issues.Findings.Where(f => f.EmployeeId == id && f.Category == "Variance"))
            rows.Add(new(issue.Date, issue.Category, issue.Detail, "Unresolved"));
        return View(new History(employee, start, rows.OrderBy(r => r.Time).ToList()));
    }
}
