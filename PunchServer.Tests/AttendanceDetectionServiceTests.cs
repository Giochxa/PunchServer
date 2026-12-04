using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class AttendanceDetectionServiceTests
{
    [Fact]
    public void MissingPunches_AreNotSuggested_ForHolidayScheduleWithoutPunches()
    {
        var date = new DateTime(2026, 8, 28);
        var employee = new Employee { Id = 1, FullName = "Employee", DepartmentId = 2, IsActive = true };
        var schedule = DaySchedule(employee.Id, date);

        var suggestions = AttendanceDetectionService.BuildMissingPunchSuggestions(
            new[] { employee },
            new[] { schedule },
            Array.Empty<Punch>(),
            Array.Empty<Vacation>(),
            new[] { new Holiday { Date = date, IsActive = true } },
            date,
            date,
            includeMissingIn: true,
            includeMissingOut: true,
            now: date.AddDays(1));

        Assert.Empty(suggestions);
    }

    [Fact]
    public void MissingOut_IsSuggested_ForHolidayDayShiftWithOnlyPunchIn()
    {
        var date = new DateTime(2026, 8, 28);
        var employee = new Employee { Id = 1, FullName = "Employee", DepartmentId = 2, IsActive = true };
        var schedule = DaySchedule(employee.Id, date);

        var suggestions = AttendanceDetectionService.BuildMissingPunchSuggestions(
            new[] { employee },
            new[] { schedule },
            new[] { ModelPunch(1, employee.Id, date.AddHours(9), "In") },
            Array.Empty<Vacation>(),
            new[] { new Holiday { Date = date, IsActive = true } },
            date,
            date,
            includeMissingIn: true,
            includeMissingOut: true,
            now: date.AddDays(1));

        var suggestion = Assert.Single(suggestions);
        Assert.Equal("Out", suggestion.MissingType);
        Assert.Equal(date.AddHours(18), suggestion.SuggestedTimestamp);
    }

    [Fact]
    public void MissingIn_IsSuggested_ForHolidayNightShiftStartWithOnlyPunchOutNextDay()
    {
        var date = new DateTime(2026, 8, 28);
        var employee = new Employee { Id = 1, FullName = "Employee", DepartmentId = 2, IsActive = true };
        var schedule = NightSchedule(employee.Id, date);

        var suggestions = AttendanceDetectionService.BuildMissingPunchSuggestions(
            new[] { employee },
            new[] { schedule },
            new[] { ModelPunch(1, employee.Id, date.AddDays(1).AddHours(9), "Out") },
            Array.Empty<Vacation>(),
            new[] { new Holiday { Date = date, IsActive = true } },
            date,
            date.AddDays(1),
            includeMissingIn: true,
            includeMissingOut: true,
            now: date.AddDays(2));

        var suggestion = Assert.Single(suggestions);
        Assert.Equal("In", suggestion.MissingType);
        Assert.Equal(date.AddHours(18), suggestion.SuggestedTimestamp);
    }

    [Fact]
    public void MissingOut_IsSuggested_WhenNightShiftOutFallsOnHolidayAndOnlyPunchInExists()
    {
        var startDate = new DateTime(2026, 8, 27);
        var outHoliday = startDate.AddDays(1);
        var employee = new Employee { Id = 1, FullName = "Employee", DepartmentId = 2, IsActive = true };
        var schedule = NightSchedule(employee.Id, startDate);

        var suggestions = AttendanceDetectionService.BuildMissingPunchSuggestions(
            new[] { employee },
            new[] { schedule },
            new[] { ModelPunch(1, employee.Id, startDate.AddHours(18), "In") },
            Array.Empty<Vacation>(),
            new[] { new Holiday { Date = outHoliday, IsActive = true } },
            outHoliday,
            outHoliday,
            includeMissingIn: true,
            includeMissingOut: true,
            now: outHoliday.AddDays(1));

        var suggestion = Assert.Single(suggestions);
        Assert.Equal("Out", suggestion.MissingType);
        Assert.Equal(outHoliday.AddHours(9), suggestion.SuggestedTimestamp);
    }

    [Fact]
    public void MissingOut_IsNotSuggested_WhenNightShiftOutDateHasVacation()
    {
        var employee = new Employee { Id = 52, FullName = "Employee", DepartmentId = 2, IsActive = true };
        var schedule = new Schedule
        {
            Id = 1,
            EmployeeId = employee.Id,
            StartDate = new DateTime(2026, 7, 31),
            EndDate = new DateTime(2026, 7, 31),
            ShiftStart = new TimeSpan(18, 0, 0),
            ShiftEnd = new TimeSpan(9, 0, 0),
            ScheduleType = "Night",
            Days = new List<DayOfWeek> { DayOfWeek.Friday }
        };
        var vacation = new Vacation
        {
            Id = 1,
            EmployeeId = employee.Id,
            VacationTypeId = 3,
            StartDate = new DateTime(2026, 8, 1),
            EndDate = new DateTime(2026, 8, 1),
            IsActive = true
        };

        var suggestions = AttendanceDetectionService.BuildMissingPunchSuggestions(
            new[] { employee },
            new[] { schedule },
            Array.Empty<Punch>(),
            new[] { vacation },
            Array.Empty<Holiday>(),
            new DateTime(2026, 8, 1),
            new DateTime(2026, 8, 31),
            includeMissingIn: false,
            includeMissingOut: true,
            now: new DateTime(2026, 8, 5, 12, 0, 0));

        Assert.Empty(suggestions);
    }

    [Fact]
    public void ExtraPunches_DoesNotFlag_TwoPunchesOnSameDayNightLabeledSchedule()
    {
        var date = new DateTime(2026, 6, 11);
        var entries = new Dictionary<DateTime, List<CalendarEntry>>
        {
            [date] = new()
            {
                new CalendarEntry
                {
                    Date = date,
                    EmployeeId = 80,
                    EmployeeName = "Employee",
                    ScheduleId = 1042,
                    ScheduleStart = new TimeSpan(8, 55, 0),
                    ScheduleEnd = new TimeSpan(23, 55, 0),
                    ScheduleType = "ღამის",
                    IsNightShift = true,
                    IsOvernightShift = false
                },
                Punch(10596, 80, new DateTime(2026, 6, 11, 8, 51, 25), "In"),
                Punch(10688, 80, new DateTime(2026, 6, 11, 23, 11, 0), "Out")
            }
        };

        var filtered = AttendanceDetectionService.FilterToExtraPunches(entries);

        Assert.Empty(filtered);
    }

    [Fact]
    public void ExtraPunches_DoesNotFlag_SameDayNightShiftPunches_WhenLateAdjustmentMovesEndIntoSameDay()
    {
        var date = new DateTime(2026, 7, 14);
        var nextDate = date.AddDays(1);
        var entries = new Dictionary<DateTime, List<CalendarEntry>>
        {
            [date] = new()
            {
                new CalendarEntry
                {
                    Date = date,
                    EmployeeId = 90,
                    EmployeeName = "Employee",
                    ScheduleId = 2001,
                    ScheduleStart = new TimeSpan(18, 0, 0),
                    ScheduleEnd = new TimeSpan(9, 0, 0),
                    ScheduleType = "Night",
                    IsNightShift = true,
                    IsOvernightShift = true
                },
                new CalendarEntry
                {
                    Date = date,
                    EmployeeId = 90,
                    EmployeeName = "Employee",
                    IsHourAdjustment = true,
                    LateComingHours = 11
                },
                Punch(20001, 90, new DateTime(2026, 7, 14, 17, 44, 0), "In"),
                Punch(20002, 90, new DateTime(2026, 7, 14, 21, 59, 0), "Out")
            },
            [nextDate] = new()
            {
                new CalendarEntry
                {
                    Date = nextDate,
                    EmployeeId = 90,
                    EmployeeName = "Employee",
                    ScheduleId = 2001,
                    ScheduleStart = new TimeSpan(18, 0, 0),
                    ScheduleEnd = new TimeSpan(9, 0, 0),
                    ScheduleType = "Night",
                    IsNightShift = true,
                    IsOvernightShift = true,
                    IsScheduleContinuation = true
                }
            }
        };

        var filtered = AttendanceDetectionService.FilterToExtraPunches(entries);

        Assert.Empty(filtered);
    }

    [Fact]
    public void ExtraPunches_FlagsPunches_WhenEmployeeHasPunchesOnVacationDay()
    {
        var date = new DateTime(2026, 6, 11);
        var entries = new Dictionary<DateTime, List<CalendarEntry>>
        {
            [date] = new()
            {
                new CalendarEntry
                {
                    Date = date,
                    EmployeeId = 10,
                    EmployeeName = "Employee",
                    IsVacation = true,
                    VacationId = 1
                },
                Punch(1, 10, new DateTime(2026, 6, 11, 9, 0, 0), "In")
            }
        };

        var filtered = AttendanceDetectionService.FilterToExtraPunches(entries);

        Assert.True(filtered.ContainsKey(date));
        Assert.Contains(filtered[date], entry => entry.PunchId == 1);
    }

    private static CalendarEntry Punch(int id, int employeeId, DateTime timestamp, string type)
    {
        return new CalendarEntry
        {
            Date = timestamp.Date,
            EmployeeId = employeeId,
            EmployeeName = "Employee",
            IsPunch = true,
            PunchId = id,
            PunchTime = timestamp,
            PunchType = type
        };
    }

    private static Punch ModelPunch(int id, int employeeId, DateTime timestamp, string type)
    {
        return new Punch
        {
            Id = id,
            EmployeeId = employeeId,
            Timestamp = timestamp,
            PunchType = type
        };
    }

    private static Schedule DaySchedule(int employeeId, DateTime date)
    {
        return new Schedule
        {
            Id = 1,
            EmployeeId = employeeId,
            StartDate = date,
            EndDate = date,
            ShiftStart = new TimeSpan(9, 0, 0),
            ShiftEnd = new TimeSpan(18, 0, 0),
            ScheduleType = "Day",
            Days = new List<DayOfWeek> { date.DayOfWeek }
        };
    }

    private static Schedule NightSchedule(int employeeId, DateTime date)
    {
        return new Schedule
        {
            Id = 2,
            EmployeeId = employeeId,
            StartDate = date,
            EndDate = date,
            ShiftStart = new TimeSpan(18, 0, 0),
            ShiftEnd = new TimeSpan(9, 0, 0),
            ScheduleType = "Night",
            Days = new List<DayOfWeek> { date.DayOfWeek }
        };
    }
}
