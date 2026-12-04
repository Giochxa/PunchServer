using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public static class VacationDayCalculator
    {
        public static readonly DayOfWeek[] DefaultWorkingDays =
        {
            DayOfWeek.Monday,
            DayOfWeek.Tuesday,
            DayOfWeek.Wednesday,
            DayOfWeek.Thursday,
            DayOfWeek.Friday
        };

        public static string SerializeWorkingDays(IEnumerable<DayOfWeek> days)
        {
            return string.Join(",", days.Distinct().OrderBy(d => ((int)d + 6) % 7));
        }

        public static HashSet<DayOfWeek> ParseWorkingDays(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return DefaultWorkingDays.ToHashSet();

            var days = value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => Enum.TryParse<DayOfWeek>(part, true, out var day) ? day : (DayOfWeek?)null)
                .Where(day => day.HasValue)
                .Select(day => day!.Value)
                .ToHashSet();

            return days.Count > 0 ? days : DefaultWorkingDays.ToHashSet();
        }

        public static HashSet<DayOfWeek> GetEffectiveWorkingDays(Employee employee, IEnumerable<Department> departments)
        {
            if (!string.IsNullOrWhiteSpace(employee.WorkingDaysOverride))
                return ParseWorkingDays(employee.WorkingDaysOverride);

            var department = employee.DepartmentId.HasValue
                ? departments.FirstOrDefault(d => d.Id == employee.DepartmentId.Value)
                : null;

            return ParseWorkingDays(department?.WorkingDays);
        }

        public static int CalculateVacationDays(
            Employee employee,
            IEnumerable<Department> departments,
            IEnumerable<Holiday> holidays,
            DateTime startDate,
            DateTime endDate)
        {
            var start = startDate.Date;
            var end = endDate.Date;
            if (end < start)
                return 0;
            if (start == end)
                return 1;

            var workingDays = GetEffectiveWorkingDays(employee, departments);
            var holidayDates = holidays.Select(h => h.Date.Date).ToHashSet();
            var count = 0;

            for (var date = start; date <= end; date = date.AddDays(1))
            {
                if (workingDays.Contains(date.DayOfWeek) && !holidayDates.Contains(date))
                    count++;
            }

            return count;
        }

        public static List<DateTime> GetVacationExportDates(
            Employee employee,
            IEnumerable<Department> departments,
            IEnumerable<Holiday> holidays,
            DateTime startDate,
            DateTime endDate,
            int vacationDays)
        {
            var start = startDate.Date;
            var end = endDate.Date;
            if (end < start || vacationDays <= 0)
                return new List<DateTime>();

            var workingDays = GetEffectiveWorkingDays(employee, departments);
            var holidayDates = holidays.Select(h => h.Date.Date).ToHashSet();
            var rangeDates = Enumerable.Range(0, (end - start).Days + 1)
                .Select(offset => start.AddDays(offset))
                .ToList();

            var countedDates = rangeDates
                .Where(date => workingDays.Contains(date.DayOfWeek) && !holidayDates.Contains(date))
                .ToList();

            var remainingDates = rangeDates
                .Except(countedDates)
                .ToList();

            return countedDates
                .Concat(remainingDates)
                .Take(Math.Min(vacationDays, rangeDates.Count))
                .OrderBy(date => date)
                .ToList();
        }

        public static int CountCalendarDays(DateTime startDate, DateTime endDate)
        {
            var start = startDate.Date;
            var end = endDate.Date;
            return end < start ? 0 : (end - start).Days + 1;
        }
    }
}
