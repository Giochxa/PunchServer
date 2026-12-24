using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services;

public sealed record KioskWorkedHours(decimal DayShift, decimal NightShift)
{
    public decimal Total => DayShift + NightShift;
}

public sealed record KioskAttendanceMonth(string Month, KioskWorkedHours WorkedHours, int UsedVacationDays, int AbsentDays);

public sealed class KioskAttendanceCalculator
{
    private readonly DateTime now, current, first;
    private readonly ILookup<int, Schedule> schedules;
    private readonly ILookup<int, Vacation> vacations;
    private readonly ILookup<int, Punch> punches;
    private readonly ILookup<(int, DateTime), HourAdjustment> adjustments;
    private readonly Dictionary<int, VacationType> types;
    private readonly List<Department> departments;
    private readonly List<Holiday> holidays;

    public KioskAttendanceCalculator(IRepository repo, DateTime now)
    {
        this.now = now;
        current = new DateTime(now.Year, now.Month, 1);
        first = current.AddMonths(-1);
        var from = first.AddDays(-1);
        schedules = repo.GetSchedules().Where(s => s.StartDate.Date <= now.Date && s.EndDate.Date >= from)
            .ToLookup(s => s.EmployeeId);
        vacations = repo.GetVacationsInRange(from, now).ToLookup(v => v.EmployeeId);
        punches = repo.GetPunchesInRange(from, now.AddMilliseconds(1)).ToLookup(p => p.EmployeeId);
        adjustments = repo.GetHourAdjustmentsInRange(from, now).ToLookup(a => (a.EmployeeId, a.Date.Date));
        types = repo.GetVacationTypes().ToDictionary(t => t.Id);
        departments = repo.GetDepartments();
        holidays = repo.GetHolidays().Where(h => h.IsActive).ToList();
    }

    public (KioskAttendanceMonth PreviousMonth, KioskAttendanceMonth CurrentMonth) Calculate(Employee employee)
    {
        var id = employee.Id;
        var used = new HashSet<DateTime>();
        var absent = new HashSet<DateTime>();
        var leave = vacations[id];
        foreach (var v in leave)
        {
            if (!types.TryGetValue(v.VacationTypeId, out var type)) continue;
            var label = $"{type.Name} {type.Abbreviation} {type.IntegrationValue}";
            var absence = type.Abbreviation == "გ" || label.Contains("გაცდენ") ||
                label.Contains("absence", StringComparison.OrdinalIgnoreCase) ||
                type.Abbreviation.Equals("abs", StringComparison.OrdinalIgnoreCase);
            if (!absence && type.DoesNotCountAsUsedVacations) continue;

            // Allocate the entire leave first, then split it across reporting months.
            var count = v.VacationDays ?? VacationDayCalculator.CalculateVacationDays(
                employee, departments, holidays, v.StartDate, v.EndDate);
            var dates = VacationDayCalculator.GetVacationExportDates(
                employee, departments, holidays, v.StartDate, v.EndDate, count);
            (absence ? absent : used).UnionWith(dates.Where(d => d >= first && d <= now.Date));
        }

        var consumed = new HashSet<DateTime>();
        var hours = new decimal[2, 2];
        // Include the preceding overnight shift so its end-date adjustment isn't reused.
        for (var day = first.AddDays(-1); day <= now.Date; day = day.AddDays(1))
        {
            if (day < employee.EmploymentStartDate?.Date || day > employee.EmploymentEndDate?.Date ||
                leave.Any(v => v.StartDate.Date <= day && v.EndDate.Date >= day)) continue;
            foreach (var s in schedules[id])
            {
                if (day < s.StartDate.Date || day > s.EndDate.Date ||
                    (s.Days is { Count: > 0 } && !s.Days.Contains(day.DayOfWeek))) continue;
                var start = day + s.ShiftStart;
                var end = day + s.ShiftEnd;
                if (end <= start) end = end.AddDays(1);
                if (end > now) continue;

                var adjustment = TakeAdjustment(day);
                if (end.Date != day) adjustment += TakeAdjustment(end.Date);
                if (day < first) continue;

                var hasPunch = punches[id].Any(p =>
                    (p.Timestamp >= start && p.Timestamp <= end) ||
                    (p.PunchType == "In" && p.Timestamp >= start.AddHours(-2) && p.Timestamp < start) ||
                    (p.PunchType == "Out" && p.Timestamp > end && p.Timestamp <= end.AddHours(6)));
                if (!hasPunch)
                {
                    if (holidays.Any(h => h.Date.Date == day)) continue;
                    absent.Add(day);
                }
                var night = WorkSheetHourCalculator.IsNightSchedule(s.ShiftStart, s.ShiftEnd, s.ScheduleType);
                hours[day < current ? 0 : 1, night ? 1 : 0] +=
                    Math.Max(0m, (end - start).Ticks / (decimal)TimeSpan.TicksPerHour + adjustment);
            }
        }

        return (Month(first, 0), Month(current, 1));

        int TakeAdjustment(DateTime date) => consumed.Add(date)
            ? adjustments[(id, date)].Sum(a => (a.OvertimeHours ?? 0) - (a.LateComingHours ?? 0))
            : 0;

        KioskAttendanceMonth Month(DateTime start, int index)
        {
            var until = start.AddMonths(1);
            return new(start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                new(Math.Round(hours[index, 0], 2), Math.Round(hours[index, 1], 2)),
                used.Count(d => d >= start && d < until), absent.Count(d => d >= start && d < until));
        }
    }
}
