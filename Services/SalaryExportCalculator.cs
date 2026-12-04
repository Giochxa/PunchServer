using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;

namespace PunchServerMVC.Services
{
    public static class SalaryExportCalculator
    {
        public static double? SplitNightShiftLateHours(SalaryExportRow row)
        {
            var lateHours = row.LateHours.GetValueOrDefault();
            if (lateHours <= 9)
                return null;

            row.LateHours = 9;
            return RoundHours(lateHours - 9);
        }

        public static void ApplyLateHoursRule(SalaryExportRow row)
        {
            var lateHours = row.LateHours.GetValueOrDefault();
            if (lateHours <= 0 ||
                !row.BreakHours.HasValue ||
                !row.ScheduledHours.HasValue ||
                !row.CalendarHours.HasValue)
            {
                return;
            }

            if (row.CalendarStart.HasValue)
            {
                var shiftStart = row.CalendarStart.Value.TimeOfDay;
                double? recalculatedBreakHours = null;

                if (shiftStart == TimeSpan.FromHours(18))
                {
                    recalculatedBreakHours = lateHours <= 4
                        ? 2
                        : lateHours <= 10
                            ? 1
                            : 0;
                }
                else if (shiftStart == TimeSpan.FromHours(9))
                {
                    recalculatedBreakHours = lateHours <= 4 ? 1 : 0;
                }

                if (recalculatedBreakHours.HasValue)
                {
                    row.BreakHours = recalculatedBreakHours.Value;
                    row.WorkHours = RoundHours(Math.Max(row.CalendarHours.Value - recalculatedBreakHours.Value, 0));
                    return;
                }
            }

            if (lateHours >= row.BreakHours.Value)
            {
                row.WorkHours = row.ScheduledHours.Value;
                row.BreakHours = 0;
            }
            else
            {
                row.ScheduledHours = row.CalendarHours.Value;
                row.BreakHours = RoundHours(Math.Max(row.BreakHours.Value - lateHours, 0));
                row.WorkHours = RoundHours(Math.Max(row.ScheduledHours.Value - lateHours, 0));
            }
        }

        public static (DateTime? In, DateTime? Out) FindActualPunchesForShift(
            IEnumerable<Punch> punches,
            DateTime shiftStart,
            DateTime shiftEnd)
        {
            var shiftWindowStart = shiftStart.AddHours(-2);
            var shiftWindowEnd = shiftEnd.AddHours(2);
            var shiftPunches = punches
                .Where(p => p.Timestamp >= shiftWindowStart && p.Timestamp <= shiftWindowEnd)
                .OrderBy(p => p.Timestamp)
                .ToList();

            var actualIn = shiftPunches
                .Where(p => NormalizePunchType(p.PunchType).Equals("In", StringComparison.OrdinalIgnoreCase))
                .Select(p => (DateTime?)p.Timestamp)
                .FirstOrDefault();
            var actualOut = shiftPunches
                .Where(p => NormalizePunchType(p.PunchType).Equals("Out", StringComparison.OrdinalIgnoreCase))
                .Select(p => (DateTime?)p.Timestamp)
                .LastOrDefault();

            return (actualIn, actualOut);
        }

        private static double RoundHours(double value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        private static string NormalizePunchType(string? punchType) => (punchType ?? string.Empty).Trim();
    }
}
