using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services;

public record PayrollReview(DateTime From, DateTime Through, int Employees, List<AttendanceFinding> Findings)
{
    public int Ready => Employees - Findings.Select(f => f.EmployeeId).Distinct().Count();
    public decimal? Percent => Employees == 0 ? null : Math.Floor(100m * Ready / Employees);

    public static PayrollReview Read(IRepository repo, IEnumerable<Employee> allowed, DateTime from, DateTime through, DateTime now,
        bool hourlyVariancesOnly = false)
    {
        var people = allowed.Where(e => (e.IsActive || e.EmploymentEndDate.HasValue)
            && (e.EmploymentStartDate == null || e.EmploymentStartDate.Value.Date <= through)
            && (e.EmploymentEndDate == null || e.EmploymentEndDate.Value.Date >= from)).ToDictionary(e => e.Id);
        var range = new ClosedAttendanceSummary { From = from, Through = through };
        var report = new ClosedAttendanceReview(repo).ReadMonth(range, from, now);
        var rows = report.Findings.Where(f => people.TryGetValue(f.EmployeeId, out var employee)
            && (!hourlyVariancesOnly || f.Category != "Variance" ||
                string.Equals(employee.PayType, "HourlyPay", StringComparison.OrdinalIgnoreCase))).ToList();
        if (repo.GetAdministrationSettings().OneCExchangeEnabled)
        {
            var start = repo.GetOneCSyncStatus().StartDate;
            var since = start.HasValue && start.Value > from ? start.Value.Date : from;
            if (since <= through)
            {
                foreach (var e in people.Values.Where(e => string.IsNullOrWhiteSpace(e.TimesheetNumber)))
                    rows.Add(new(e.Id, e.FullName, since, "MissingTimesheet", ""));
                var rejected = repo.GetOneCPunchSyncStates().Where(s => !s.Accepted).ToDictionary(s => s.Id);
                foreach (var p in repo.GetAllPunches().Where(p => p.Timestamp.Date >= since && p.Timestamp.Date <= through))
                    if (people.TryGetValue(p.EmployeeId, out var e) && rejected.TryGetValue(p.Id, out var state))
                        rows.Add(new(e.Id, e.FullName, p.Timestamp, "Rejected1C", $"{p.PunchType}: {state.Reason}"));
                foreach (var a in repo.GetOneCAdjustmentSyncStates().Where(a => !a.Accepted && a.Date >= since && a.Date.Date <= through))
                    if (people.TryGetValue(a.EmployeeId, out var e))
                        rows.Add(new(e.Id, e.FullName, a.Date, "Rejected1C", a.Reason ?? ""));
            }
        }
        return new(from, through, people.Count, rows.OrderBy(f => f.Date).ToList());
    }
}
