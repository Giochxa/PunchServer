using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public sealed class PunchTypeReview(IRepository _repo)
    {
        public sealed class PunchTypeChangeSuggestion
        {
            public int PunchId { get; set; }
            public int EmployeeId { get; set; }
            public string EmployeeName { get; set; } = "";
            public DateTime Timestamp { get; set; }
            public string CurrentType { get; set; } = "";
            public string ProposedType { get; set; } = "";
            public string Reason { get; set; } = "";
            public string? ScheduleType { get; set; }
            public TimeSpan? ShiftStart { get; set; }
            public TimeSpan? ShiftEnd { get; set; }
        }

        public static bool IsAutoPunch(Punch p)
        {
            return p.IsManualCreated == false && p.IsManualEdited == false;
        }

        public static DateTime GetEffectiveWorkDate(Schedule s, DateTime ts)
        {
            bool isNightShift = s.ShiftEnd < s.ShiftStart;

            if (!isNightShift)
                return ts.Date;

            var gap = s.ShiftStart - s.ShiftEnd;
            if (gap < TimeSpan.Zero)
                gap = gap.Add(TimeSpan.FromDays(1));

            var cutoff = s.ShiftEnd + TimeSpan.FromTicks(gap.Ticks / 2);

            if (ts.TimeOfDay < cutoff)
                return ts.AddDays(-1).Date;

            return ts.Date;
        }

        public static bool IsScheduleMatchForTimestamp(Schedule s, DateTime ts)
        {
            var effectiveDate = GetEffectiveWorkDate(s, ts);
            var effectiveDay = effectiveDate.DayOfWeek;

            if (s.Days != null && s.Days.Count > 0 && !s.Days.Contains(effectiveDay))
                return false;

            if (s.StartDate.Date > effectiveDate) return false;
            if (s.EndDate.Date < effectiveDate) return false;

            return true;
        }

        public static Dictionary<int, (string proposedType, string reason)> BuildProposedTypeMap(
            Schedule schedule,
            List<Punch> punches,
            Dictionary<(int EmployeeId, DateTime Date), HourAdjustment>? hourAdjustmentsByEmployeeDate = null)
        {
            var map = new Dictionary<int, (string proposedType, string reason)>();
            bool isNightShift = schedule.ShiftEnd < schedule.ShiftStart;

            foreach (var p in punches.OrderBy(x => x.Timestamp))
            {
                string proposedType;
                string reason;

                if (!isNightShift)
                {
                    var previousWasIn = string.Equals(punches.Where(previous => previous.Timestamp.Date == p.Timestamp.Date &&
                            previous.Timestamp < p.Timestamp)
                        .OrderByDescending(previous => previous.Timestamp).FirstOrDefault()?.PunchType,
                        "In", StringComparison.OrdinalIgnoreCase);
                    // A late arrival is still an In, even after the shift midpoint.
                    if (string.Equals(p.PunchType, "In", StringComparison.OrdinalIgnoreCase) &&
                        p.Timestamp.TimeOfDay >= schedule.ShiftStart &&
                        p.Timestamp.TimeOfDay < schedule.ShiftEnd &&
                        !previousWasIn)
                    {
                        map[p.Id] = ("In", "Day shift: arrival during scheduled hours");
                        continue;
                    }

                    var shiftLength = schedule.ShiftEnd - schedule.ShiftStart;
                    // A negative adjustment can represent an early exit rather than a late arrival.
                    if (previousWasIn && string.Equals(p.PunchType, "Out", StringComparison.OrdinalIgnoreCase))
                    {
                        var deduction = GetLateComingAdjustmentForShift(schedule.EmployeeId,
                            p.Timestamp.Date, p.Timestamp.Date, hourAdjustmentsByEmployeeDate);
                        if (deduction > 0 && deduction < shiftLength.TotalHours)
                            shiftLength -= TimeSpan.FromHours(deduction);
                    }
                    var midpoint = schedule.ShiftStart.Add(TimeSpan.FromTicks(shiftLength.Ticks / 2));

                    if (p.Timestamp.TimeOfDay < midpoint)
                    {
                        proposedType = "In";
                        reason = $"Day shift: before midpoint {midpoint:hh\\:mm}";
                    }
                    else
                    {
                        proposedType = "Out";
                        reason = $"Day shift: from midpoint {midpoint:hh\\:mm}";
                    }
                }
                else
                {
                    var effectiveDate = GetEffectiveWorkDate(schedule, p.Timestamp).Date;
                    var shiftStart = effectiveDate + schedule.ShiftStart;
                    var shiftEnd = effectiveDate.AddDays(1) + schedule.ShiftEnd;
                    var lateAdjustment = GetLateComingAdjustmentForShift(
                        schedule.EmployeeId,
                        effectiveDate,
                        shiftEnd.Date,
                        hourAdjustmentsByEmployeeDate);

                    if (lateAdjustment > 0)
                    {
                        var adjustedShiftEnd = shiftEnd.AddHours(-lateAdjustment);
                        if (adjustedShiftEnd > shiftStart)
                        {
                            var adjustedMidpoint = shiftStart.AddTicks((adjustedShiftEnd - shiftStart).Ticks / 2);
                            if (p.Timestamp < adjustedMidpoint)
                            {
                                proposedType = "In";
                                reason = $"Night shift with late adjustment: before adjusted midpoint {adjustedMidpoint:dd.MM HH:mm}";
                            }
                            else
                            {
                                proposedType = "Out";
                                reason = $"Night shift with late adjustment: from adjusted midpoint {adjustedMidpoint:dd.MM HH:mm}";
                            }

                            map[p.Id] = (proposedType, reason);
                            continue;
                        }
                    }

                    var gap = schedule.ShiftStart - schedule.ShiftEnd;
                    if (gap < TimeSpan.Zero)
                        gap = gap.Add(TimeSpan.FromDays(1));

                    var cutoff = schedule.ShiftEnd + TimeSpan.FromTicks(gap.Ticks / 2);

                    if (p.Timestamp.TimeOfDay < cutoff)
                    {
                        proposedType = "Out";
                        reason = $"Night shift: morning side (< {cutoff:hh\\:mm})";
                    }
                    else
                    {
                        proposedType = "In";
                        reason = $"Night shift: evening side (>= {cutoff:hh\\:mm})";
                    }
                }

                map[p.Id] = (proposedType, reason);
            }

            return map;
        }

        private static int GetLateComingAdjustmentForShift(
            int employeeId,
            DateTime shiftStartDate,
            DateTime shiftEndDate,
            Dictionary<(int EmployeeId, DateTime Date), HourAdjustment>? hourAdjustmentsByEmployeeDate)
        {
            if (hourAdjustmentsByEmployeeDate == null)
                return 0;

            var lateHours = 0;
            if (hourAdjustmentsByEmployeeDate.TryGetValue((employeeId, shiftStartDate.Date), out var startAdjustment) &&
                startAdjustment.LateComingHours.HasValue)
            {
                lateHours = Math.Max(lateHours, startAdjustment.LateComingHours.Value);
            }

            if (shiftEndDate.Date != shiftStartDate.Date &&
                hourAdjustmentsByEmployeeDate.TryGetValue((employeeId, shiftEndDate.Date), out var endAdjustment) &&
                endAdjustment.LateComingHours.HasValue)
            {
                lateHours = Math.Max(lateHours, endAdjustment.LateComingHours.Value);
            }

            return lateHours;
        }

        private HashSet<DateTime> GetHolidayDateSet(DateTime fromDate, DateTime toDate)
        {
            return _repo.GetHolidaysInRange(fromDate, toDate)
                .Select(h => h.Date.Date)
                .ToHashSet();
        }

        public Dictionary<int, HashSet<DateTime>> GetVacationDatesByEmployee(HashSet<int> employeeIds, DateTime fromDate, DateTime toDate)
        {
            var result = new Dictionary<int, HashSet<DateTime>>();

            var vacations = _repo.GetVacationsInRange(fromDate, toDate)
                .Where(v => employeeIds.Contains(v.EmployeeId))
                .ToList();

            foreach (var vacation in vacations)
            {
                var start = vacation.StartDate.Date < fromDate.Date ? fromDate.Date : vacation.StartDate.Date;
                var end = vacation.EndDate.Date > toDate.Date ? toDate.Date : vacation.EndDate.Date;

                if (!result.TryGetValue(vacation.EmployeeId, out var dates))
                {
                    dates = new HashSet<DateTime>();
                    result[vacation.EmployeeId] = dates;
                }

                for (var day = start; day <= end; day = day.AddDays(1))
                    dates.Add(day.Date);
            }

            return result;
        }

        public List<PunchTypeChangeSuggestion> BuildPunchTypeChangeSuggestions(
            IEnumerable<Employee> employees,
            DateTime fromDate,
            DateTime toDate,
            IEnumerable<Punch>? punchSource = null,
            IEnumerable<Schedule>? scheduleSource = null)
        {
            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            var holidayDates = GetHolidayDateSet(fromDate, toDate);
            var vacationDatesByEmployee = GetVacationDatesByEmployee(employeeIds, fromDate, toDate);
            var employeesById = employees.ToDictionary(e => e.Id);

            var punchWindowFrom = fromDate.Date.AddDays(-1);
            var punchWindowToExclusive = toDate.Date.AddDays(2);

            var punches = (punchSource ?? _repo.GetPunches())
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= punchWindowFrom && p.Timestamp < punchWindowToExclusive)
                .ToLookup(p => p.EmployeeId);

            var hourAdjustmentsByEmployeeDate = _repo.GetHourAdjustmentsInRange(punchWindowFrom, punchWindowToExclusive)
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .GroupBy(a => (a.EmployeeId, Date: a.Date.Date))
                .ToDictionary(g => g.Key, g => g.First());

            var schedules = (scheduleSource ?? _repo.GetSchedules())
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= toDate.Date && s.EndDate.Date >= fromDate.Date)
                .ToList();

            var suggestions = new List<PunchTypeChangeSuggestion>();
            var acceptedCells = _repo.GetVarianceResolutionsInRange(fromDate.Date, toDate.Date)
                .Where(r => string.Equals(r.Status, "Ok", StringComparison.OrdinalIgnoreCase))
                .Select(r => (r.EmployeeId, r.Date.Date, Type: r.PunchType.ToUpperInvariant()))
                .ToHashSet();

            foreach (var schedule in schedules)
            {
                if (!employeesById.TryGetValue(schedule.EmployeeId, out var employee))
                    continue;

                vacationDatesByEmployee.TryGetValue(schedule.EmployeeId, out var empVacationDates);

                var schedulePunches = punches[schedule.EmployeeId]
                    .Where(IsAutoPunch)
                    .Where(p => IsScheduleMatchForTimestamp(schedule, p.Timestamp))
                    .Where(p =>
                    {
                        var effectiveDate = GetEffectiveWorkDate(schedule, p.Timestamp).Date;
                        if (effectiveDate < fromDate.Date || effectiveDate > toDate.Date)
                            return false;
                        if (holidayDates.Contains(effectiveDate))
                            return false;
                        if (empVacationDates != null && empVacationDates.Contains(effectiveDate))
                            return false;
                        return true;
                    })
                    .ToList();

                if (schedulePunches.Count == 0)
                    continue;

                var proposedMap = BuildProposedTypeMap(schedule, schedulePunches, hourAdjustmentsByEmployeeDate);

                foreach (var punch in schedulePunches.OrderBy(p => p.Timestamp))
                {
                    var currentType = punch.PunchType ?? string.Empty;
                    if (acceptedCells.Contains((punch.EmployeeId,
                        GetEffectiveWorkDate(schedule, punch.Timestamp).Date, currentType.ToUpperInvariant())))
                        continue;
                    if (!proposedMap.TryGetValue(punch.Id, out var proposed))
                        continue;

                    if (string.Equals(currentType, proposed.proposedType, StringComparison.OrdinalIgnoreCase))
                        continue;

                    suggestions.Add(new PunchTypeChangeSuggestion
                    {
                        PunchId = punch.Id,
                        EmployeeId = punch.EmployeeId,
                        EmployeeName = employee.FullName,
                        Timestamp = punch.Timestamp,
                        CurrentType = currentType,
                        ProposedType = proposed.proposedType,
                        Reason = proposed.reason,
                        ScheduleType = schedule.ScheduleType,
                        ShiftStart = schedule.ShiftStart,
                        ShiftEnd = schedule.ShiftEnd
                    });
                }
            }

            return suggestions
                .OrderBy(s => s.EmployeeName)
                .ThenBy(s => s.Timestamp)
                .ToList();
        }
    }
}
