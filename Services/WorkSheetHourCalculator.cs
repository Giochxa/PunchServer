using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PunchServerMVC.Services
{
    public static class WorkSheetHourCalculator
    {
        public static double ApplyBreakRule(double rawHours, bool isNightShift)
        {
            if (rawHours <= 0)
                return 0;

            if (isNightShift)
            {
                if (rawHours <= 4)
                    return rawHours;

                if (rawHours <= 10)
                    return rawHours - 1;

                return rawHours - 2;
            }

            return rawHours < 5 ? rawHours : rawHours - 1;
        }

        public static double CalculateDisplayedHours(double scheduledRawHours, double actualRawHours, int? lateComingHours, int? overtimeHours, bool isNightShift)
        {
            var baseRawHours = scheduledRawHours > 0 ? scheduledRawHours : actualRawHours;
            if (lateComingHours.HasValue)
                baseRawHours -= lateComingHours.Value;

            var workedHours = ApplyBreakRule(Math.Max(0, baseRawHours), isNightShift);
            if (overtimeHours.HasValue)
                workedHours += overtimeHours.Value;

            return Math.Round(Math.Max(0, workedHours), 2, MidpointRounding.AwayFromZero);
        }

        public static string FormatDayStatus(double workedHours)
        {
            return workedHours > 0
                ? workedHours.ToString("0.##", CultureInfo.InvariantCulture)
                : "X";
        }

        public static bool IsOvernightSchedule(TimeSpan shiftStart, TimeSpan shiftEnd)
        {
            return shiftEnd <= shiftStart;
        }

        public static bool IsNightSchedule(TimeSpan shiftStart, TimeSpan shiftEnd, string? scheduleType)
        {
            var type = scheduleType ?? string.Empty;
            return IsOvernightSchedule(shiftStart, shiftEnd) ||
                   type.Contains("night", StringComparison.OrdinalIgnoreCase) ||
                   type.Contains("\u10E6\u10D0\u10DB", StringComparison.OrdinalIgnoreCase);
        }

        public static double CalculateNightHoursContribution(double workedHours, bool isNightShift, bool hasVacationOnDate)
        {
            return isNightShift && !hasVacationOnDate
                ? Math.Round(Math.Max(0, workedHours), 2, MidpointRounding.AwayFromZero)
                : 0;
        }

        public static int CountConfiguredWorkingDays(
            IEnumerable<DayOfWeek> workingDays,
            IEnumerable<DateTime> holidayDates,
            DateTime monthStart,
            DateTime monthEnd,
            DateTime? employmentStart,
            DateTime? employmentEnd)
        {
            var workingDaySet = workingDays.ToHashSet();
            var holidayDateSet = holidayDates.Select(d => d.Date).ToHashSet();
            var start = employmentStart.HasValue && employmentStart.Value.Date > monthStart.Date
                ? employmentStart.Value.Date
                : monthStart.Date;
            var end = employmentEnd.HasValue && employmentEnd.Value.Date < monthEnd.Date
                ? employmentEnd.Value.Date
                : monthEnd.Date;

            if (end < start)
                return 0;

            var count = 0;
            for (var date = start; date <= end; date = date.AddDays(1))
            {
                if (workingDaySet.Contains(date.DayOfWeek) && !holidayDateSet.Contains(date.Date))
                    count++;
            }

            return count;
        }
    }
}
