using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;

namespace PunchServerMVC.Services
{
    public static class AttendanceDetectionService
    {
        public static List<MissingPunchSuggestion> BuildMissingPunchSuggestions(
            IEnumerable<Employee> employees,
            IEnumerable<Schedule> schedules,
            IEnumerable<Punch> punches,
            IEnumerable<Vacation> vacations,
            IEnumerable<Holiday> holidays,
            DateTime fromDate,
            DateTime toDate,
            bool includeMissingIn,
            bool includeMissingOut,
            DateTime now,
            int missingInLookbackMinutes = 120)
        {
            var suggestions = new List<MissingPunchSuggestion>();
            var employeeList = employees.ToList();
            var employeeIds = employeeList.Select(e => e.Id).ToHashSet();
            var holidayDates = holidays.Select(h => h.Date.Date).ToHashSet();
            var vacationDatesByEmployee = GetVacationDatesByEmployee(employeeIds, vacations, fromDate, toDate);
            var punchesByEmployee = punches
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .OrderBy(p => p.Timestamp)
                .GroupBy(p => p.EmployeeId)
                .ToDictionary(g => g.Key, g => g.ToList());
            var scheduleList = schedules
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .ToList();

            var nearTolerance = TimeSpan.FromMinutes(5);
            var windowPadBefore = TimeSpan.FromMinutes(missingInLookbackMinutes > 0 ? missingInLookbackMinutes : 120);
            var windowPadAfterOut = TimeSpan.FromHours(6);

            foreach (var emp in employeeList)
            {
                punchesByEmployee.TryGetValue(emp.Id, out var empPunches);
                empPunches ??= new List<Punch>();

                var empSchedules = scheduleList
                    .Where(s => s.EmployeeId == emp.Id)
                    .Where(s => s.StartDate.Date <= toDate.Date && s.EndDate.Date >= fromDate.Date.AddDays(-1))
                    .ToList();

                foreach (var sched in empSchedules)
                {
                    var scheduleScanFrom = sched.ShiftEnd < sched.ShiftStart
                        ? fromDate.Date.AddDays(-1)
                        : fromDate.Date;
                    var activeFrom = sched.StartDate.Date < scheduleScanFrom ? scheduleScanFrom : sched.StartDate.Date;
                    var activeTo = sched.EndDate.Date > toDate.Date ? toDate.Date : sched.EndDate.Date;
                    vacationDatesByEmployee.TryGetValue(emp.Id, out var empVacationDates);

                    foreach (var day in EachDate(activeFrom, activeTo))
                    {
                        if (sched.Days != null && sched.Days.Count > 0 && !sched.Days.Contains(day.DayOfWeek))
                            continue;

                        var (shiftStart, shiftEnd) = GetShiftWindow(day, sched);
                        if (empVacationDates != null &&
                            (empVacationDates.Contains(day.Date) || empVacationDates.Contains(shiftEnd.Date)))
                        {
                            continue;
                        }

                        var windowStart = shiftStart - windowPadBefore;
                        var windowEnd = shiftEnd + windowPadAfterOut;
                        var punchesInShift = empPunches
                            .Where(p => p.Timestamp >= windowStart && p.Timestamp <= windowEnd)
                            .ToList();

                        if (holidayDates.Contains(day.Date) && punchesInShift.Count == 0)
                            continue;

                        var hasInInWindow = punchesInShift.Any(p => NormType(p.PunchType).Equals("In", StringComparison.OrdinalIgnoreCase));
                        var hasOutInWindow = punchesInShift.Any(p => NormType(p.PunchType).Equals("Out", StringComparison.OrdinalIgnoreCase));
                        var hasAnyPunch = punchesInShift.Any();

                        if (!hasAnyPunch)
                        {
                            AddMissingIfNeeded(suggestions, emp, sched, "In", shiftStart, fromDate, toDate, now, includeMissingIn, punchesInShift, nearTolerance, "No punches found in shift window (missing IN & OUT)");
                            AddMissingIfNeeded(suggestions, emp, sched, "Out", shiftEnd, fromDate, toDate, now, includeMissingOut, punchesInShift, nearTolerance, "No punches found in shift window (missing IN & OUT)");
                            continue;
                        }

                        if (includeMissingOut && !hasOutInWindow)
                            AddMissingIfNeeded(suggestions, emp, sched, "Out", shiftEnd, fromDate, toDate, now, true, punchesInShift, nearTolerance, "Missing OUT in shift window (day/night aware)");

                        if (includeMissingIn && !hasInInWindow)
                            AddMissingIfNeeded(suggestions, emp, sched, "In", shiftStart, fromDate, toDate, now, true, punchesInShift, nearTolerance, "Missing IN in shift window (day/night aware)");
                    }
                }
            }

            return suggestions
                .OrderBy(s => s.EmployeeName)
                .ThenBy(s => s.SuggestedTimestamp)
                .ToList();
        }

        public static Dictionary<DateTime, List<CalendarEntry>> FilterToExtraPunches(
            Dictionary<DateTime, List<CalendarEntry>> calendarEntries)
        {
            var extraPunchIds = ExtraPunchIds(calendarEntries);
            return EntriesForExtraPunches(calendarEntries, extraPunchIds);
        }

        public static HashSet<int> ExtraPunchIds(Dictionary<DateTime, List<CalendarEntry>> calendarEntries)
        {
            var extraPunchIds = new HashSet<int>();

            foreach (var dayEntry in calendarEntries)
            {
                foreach (var employeeGroup in dayEntry.Value
                    .Where(e => e.EmployeeId.HasValue)
                    .GroupBy(e => e.EmployeeId!.Value))
                {
                    var punches = employeeGroup
                        .Where(e => e.IsPunch && e.PunchId.HasValue)
                        .OrderBy(e => e.PunchTime)
                        .ToList();

                    if (punches.Count == 0)
                        continue;

                    if (employeeGroup.Any(e => e.IsVacation))
                    {
                        foreach (var vacationDayPunch in punches)
                            extraPunchIds.Add(vacationDayPunch.PunchId!.Value);
                        continue;
                    }

                    var schedules = employeeGroup
                        .Where(e => !e.IsPunch && !e.IsVacation)
                        .ToList();

                    if (schedules.Count == 0)
                    {
                        foreach (var punchWithoutSchedule in punches)
                            extraPunchIds.Add(punchWithoutSchedule.PunchId!.Value);
                        continue;
                    }

                    var hasNightShiftContinuation = schedules.Any(s => s.IsOvernightShift && s.IsScheduleContinuation);
                    var hasNightShiftStart = schedules.Any(s => s.IsOvernightShift && !s.IsScheduleContinuation);
                    var hasSameDayNightShiftEndByLateAdjustment = schedules
                        .Where(s => s.IsOvernightShift && !s.IsScheduleContinuation)
                        .Any(s => NightShiftLateAdjustmentEndsOnSameDay(s, employeeGroup, dayEntry.Key, calendarEntries));

                    var threshold =
                        hasNightShiftContinuation && hasNightShiftStart ? 2 :
                        hasSameDayNightShiftEndByLateAdjustment ? 2 :
                        schedules.Any(s => s.IsOvernightShift) ? 1 : 2;

                    if (punches.Count <= threshold)
                        continue;

                    foreach (var extraPunch in punches.Skip(threshold))
                        extraPunchIds.Add(extraPunch.PunchId!.Value);
                }
            }

            return extraPunchIds;
        }

        private static Dictionary<DateTime, List<CalendarEntry>> EntriesForExtraPunches(
            Dictionary<DateTime, List<CalendarEntry>> calendarEntries, HashSet<int> extraPunchIds)
        {
            return calendarEntries
                .Select(dayEntry =>
                {
                    var employeeIdsWithExtraPunches = dayEntry.Value
                        .Where(e => e.IsPunch && e.PunchId.HasValue && extraPunchIds.Contains(e.PunchId.Value))
                        .Where(e => e.EmployeeId.HasValue)
                        .Select(e => e.EmployeeId!.Value)
                        .ToHashSet();

                    var filteredEntries = dayEntry.Value
                        .Where(e => e.EmployeeId.HasValue && employeeIdsWithExtraPunches.Contains(e.EmployeeId.Value))
                        .ToList();

                    return new { dayEntry.Key, Entries = filteredEntries };
                })
                .Where(x => x.Entries.Count > 0)
                .ToDictionary(x => x.Key, x => x.Entries);
        }

        public static (DateTime shiftStart, DateTime shiftEnd) GetShiftWindow(DateTime date, Schedule schedule)
        {
            var start = date.Date + schedule.ShiftStart;
            var isNight = schedule.ShiftEnd < schedule.ShiftStart;
            var end = isNight ? date.Date.AddDays(1) + schedule.ShiftEnd : date.Date + schedule.ShiftEnd;
            return (start, end);
        }

        private static void AddMissingIfNeeded(
            List<MissingPunchSuggestion> suggestions,
            Employee employee,
            Schedule schedule,
            string type,
            DateTime suggested,
            DateTime fromDate,
            DateTime toDate,
            DateTime now,
            bool include,
            IEnumerable<Punch> punchesInShift,
            TimeSpan nearTolerance,
            string reason)
        {
            if (!include ||
                suggested.Date < fromDate.Date ||
                suggested.Date > toDate.Date ||
                suggested > now ||
                HasPunchNear(punchesInShift, type, suggested, nearTolerance))
            {
                return;
            }

            suggestions.Add(new MissingPunchSuggestion
            {
                Key = $"{employee.Id}|{type}|{suggested.Ticks}|0",
                EmployeeId = employee.Id,
                EmployeeName = employee.FullName,
                DepartmentId = employee.DepartmentId,
                MissingType = type,
                SuggestedTimestamp = suggested,
                Reason = reason,
                ScheduleType = schedule.ScheduleType,
                ShiftStart = schedule.ShiftStart,
                ShiftEnd = schedule.ShiftEnd
            });
        }

        private static Dictionary<int, HashSet<DateTime>> GetVacationDatesByEmployee(
            HashSet<int> employeeIds,
            IEnumerable<Vacation> vacations,
            DateTime fromDate,
            DateTime toDate)
        {
            var result = new Dictionary<int, HashSet<DateTime>>();

            foreach (var vacation in vacations.Where(v => v.IsActive && employeeIds.Contains(v.EmployeeId)))
            {
                var start = vacation.StartDate.Date < fromDate.Date ? fromDate.Date : vacation.StartDate.Date;
                var end = vacation.EndDate.Date > toDate.Date ? toDate.Date : vacation.EndDate.Date;

                if (end < start)
                    continue;

                if (!result.TryGetValue(vacation.EmployeeId, out var dates))
                    result[vacation.EmployeeId] = dates = new HashSet<DateTime>();

                foreach (var day in EachDate(start, end))
                    dates.Add(day.Date);
            }

            return result;
        }

        private static bool NightShiftLateAdjustmentEndsOnSameDay(
            CalendarEntry schedule,
            IGrouping<int, CalendarEntry> employeeGroup,
            DateTime date,
            Dictionary<DateTime, List<CalendarEntry>> calendarEntries)
        {
            var lateHours = employeeGroup
                .Where(e => e.IsHourAdjustment && e.LateComingHours.HasValue && e.Date.Date == date.Date)
                .Select(e => e.LateComingHours!.Value)
                .DefaultIfEmpty(0)
                .Max();

            if (lateHours <= 0)
                return false;

            var start = schedule.ScheduleStart;
            var end = schedule.ScheduleEnd;
            if (end <= start)
                end = end.Add(TimeSpan.FromDays(1));

            var adjustedEnd = end - TimeSpan.FromHours(lateHours);
            if (adjustedEnd >= TimeSpan.FromDays(1))
                adjustedEnd = adjustedEnd.Subtract(TimeSpan.FromDays(1));

            if (adjustedEnd.DatePart() != TimeSpan.Zero)
                return false;

            return true;
        }

        private static TimeSpan DatePart(this TimeSpan value)
        {
            return TimeSpan.FromDays(Math.Floor(value.TotalDays));
        }

        private static bool HasPunchNear(IEnumerable<Punch> punches, string punchType, DateTime ts, TimeSpan tolerance)
        {
            var from = ts - tolerance;
            var to = ts + tolerance;
            return punches.Any(p =>
                NormType(p.PunchType).Equals(punchType, StringComparison.OrdinalIgnoreCase) &&
                p.Timestamp >= from &&
                p.Timestamp <= to);
        }

        private static IEnumerable<DateTime> EachDate(DateTime from, DateTime toInclusive)
        {
            for (var d = from.Date; d <= toInclusive.Date; d = d.AddDays(1))
                yield return d;
        }

        private static string NormType(string? value) => (value ?? string.Empty).Trim();
    }
}
