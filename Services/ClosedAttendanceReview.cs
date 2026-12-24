using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;

namespace PunchServerMVC.Services;

public record AttendanceFinding(int EmployeeId, string Employee, DateTime Date, string Category, string Detail);
public record AttendanceMonth(DateTime From, DateTime Through, List<AttendanceFinding> Findings);

public sealed class ClosedAttendanceReview(IRepository repo)
{
    public const int ThresholdMinutes = 30;
    private readonly Lazy<List<Punch>> allPunches = new(() => repo.GetPunches().ToList());
    private readonly Lazy<List<Schedule>> allSchedules = new(() => repo.GetSchedules().ToList());

    public void Refresh(OneCSyncStatus status, DateTime now, CancellationToken token)
    {
        if (status.StartDate is not DateTime start || status.LockDate is not DateTime end ||
            start.Date > end.Date || start.Date > now.Date)
        {
            status.AttendanceCheck = null;
            return;
        }
        start = start.Date;
        end = end.Date > now.Date ? now.Date : end.Date;
        var prior = status.AttendanceCheck;
        if (prior != null && !prior.Failed && prior.From == start && prior.Through == end &&
            prior.CheckedAt.Date == now.Date) return;

        var summary = new ClosedAttendanceSummary { From = start, Through = end, CheckedAt = now, Failed = true };
        status.AttendanceCheck = summary;
        for (var month = new DateTime(start.Year, start.Month, 1); month <= end; month = month.AddMonths(1))
        {
            token.ThrowIfCancellationRequested();
            var report = ReadMonth(summary, month, now);
            summary.MonthlyCounts[month.ToString("yyyy-MM", CultureInfo.InvariantCulture)] = report.Findings.Count;
        }
        summary.Failed = false;
    }

    public AttendanceMonth ReadMonth(ClosedAttendanceSummary summary, DateTime month, DateTime now)
    {
        var first = new DateTime(month.Year, month.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var from = first < summary.From ? summary.From : first;
        var to = last > summary.Through ? summary.Through : last;
        if (from > to) throw new ArgumentOutOfRangeException(nameof(month));

        var rows = new List<AttendanceFinding>();
        var employees = repo.GetEmployees().ToDictionary(e => e.Id);
        var scheduled = employees.Values.Where(e => !e.DoesNotNeedSchedule &&
            (e.EmploymentStartDate == null || e.EmploymentStartDate.Value.Date <= to) &&
            (e.EmploymentEndDate == null || e.EmploymentEndDate.Value.Date >= from)).ToList();
        var schedules = allSchedules.Value.Where(s => s.StartDate.Date <= to && s.EndDate.Date >= from.AddDays(-1)).ToList();
        var punches = allPunches.Value.Where(p => p.Timestamp >= from.AddDays(-1) && p.Timestamp < to.AddDays(2)).ToList();
        void Add(int id, DateTime date, string category, string detail = "")
        {
            rows.Add(new(id, employees.GetValueOrDefault(id)?.FullName ?? $"#{id}", date, category, detail));
        }

        foreach (var item in AttendanceDetectionService.BuildMissingPunchSuggestions(scheduled, schedules, punches,
            repo.GetVacationsInRange(from, to), repo.GetHolidaysInRange(from, to), from, to, true, true, now,
            repo.GetAdministrationSettings().MissingInLookbackMinutes))
            Add(item.EmployeeId, item.SuggestedTimestamp, item.MissingType.Equals("In", StringComparison.OrdinalIgnoreCase)
                ? "Missing In" : "Missing Out");

        var extra = AttendanceDetectionService.ExtraPunchIds(repo.GetCalendarEntriesForMonth(first.Year, first.Month, null, null, null));
        foreach (var p in punches.Where(p => p.Timestamp.Date >= from && p.Timestamp.Date <= to && extra.Contains(p.Id)))
            Add(p.EmployeeId, p.Timestamp, "ExtraPunches", p.PunchType ?? "");

        foreach (var p in new PunchTypeReview(repo).BuildPunchTypeChangeSuggestions(scheduled, from, to, punches, schedules).DistinctBy(p => p.PunchId))
            Add(p.EmployeeId, p.Timestamp, "Wrong Punch Types", $"{p.CurrentType} → {p.ProposedType}");

        var byEmployee = punches.GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Timestamp).ToList());
        var adjustments = repo.GetHourAdjustmentsInRange(from, to.AddDays(1))
            .GroupBy(a => (a.EmployeeId, a.Date.Date)).ToDictionary(g => g.Key, g => g.First());
        var resolutions = repo.GetVarianceResolutionsInRange(from, to)
            .GroupBy(r => (r.EmployeeId, r.Date.Date, r.PunchType)).ToDictionary(g => g.Key, g => g.First());
        var shifts = schedules.ToLookup(s => s.EmployeeId);
        foreach (var employee in scheduled.Where(e => byEmployee.ContainsKey(e.Id)))
        {
            var employeeShifts = shifts[employee.Id].ToList();
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                var result = VarianceCalculator.BuildDay(employee.Id, day, employeeShifts, byEmployee,
                    adjustments, resolutions, ThresholdMinutes);
                Check(result.PunchIn);
                Check(result.PunchOut);
            }
        }
        void Check(VarianceReportCell cell)
        {
            if (VarianceCalculator.ShouldIncludeCell(cell, "unresolved") && !cell.AppliedAdjustmentHours.HasValue)
                Add(cell.EmployeeId, cell.PunchTime!.Value, "Variance", $"{cell.PunchType} {cell.DifferenceMinutes:+0;-0;0} min");
        }

        foreach (var request in repo.GetMissingPunchRequestsInRange(from, to).Where(r => r.Status == RequestStatuses.Pending))
            Add(request.EmployeeId, request.RequestedTimestamp, "MissingPunchRequests", request.PunchType);
        foreach (var request in repo.GetVacationRequestsInRange(from, to).Where(r => r.Status == VacationRequestStatuses.Pending))
            Add(request.EmployeeId, request.StartDate < from ? from : request.StartDate, "VacationRequests",
                $"{request.StartDate:dd.MM.yyyy} - {request.EndDate:dd.MM.yyyy}");
        return new(from, to, rows.OrderBy(r => r.Date).ThenBy(r => r.Employee).ToList());
    }
}
