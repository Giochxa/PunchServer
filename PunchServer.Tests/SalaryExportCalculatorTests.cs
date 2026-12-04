using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class SalaryExportCalculatorTests
{
    [Fact]
    public void SplitNightShiftLateHours_KeepsNineHoursOnFirstRowAndReturnsRemainder()
    {
        var row = new SalaryExportRow { LateHours = 11 };

        var remainder = SalaryExportCalculator.SplitNightShiftLateHours(row);

        Assert.Equal(9, row.LateHours);
        Assert.Equal(2, remainder);
    }

    [Fact]
    public void SplitNightShiftLateHours_DoesNotSplit_WhenLateHoursAreNineOrLess()
    {
        var row = new SalaryExportRow { LateHours = 9 };

        var remainder = SalaryExportCalculator.SplitNightShiftLateHours(row);

        Assert.Equal(9, row.LateHours);
        Assert.Null(remainder);
    }

    [Theory]
    [InlineData(1, 8, 1)]
    [InlineData(4, 8, 1)]
    [InlineData(5, 9, 0)]
    [InlineData(9, 9, 0)]
    public void ApplyLateHoursRule_ForDayShiftUsesConfiguredTable(double lateHours, double expectedWorkHours, double expectedBreakHours)
    {
        var row = NewSalaryRow(new DateTime(2026, 6, 1, 9, 0, 0), calendarHours: 9, scheduledHours: 8, breakHours: 1, lateHours);

        SalaryExportCalculator.ApplyLateHoursRule(row);

        Assert.Equal(expectedWorkHours, row.WorkHours);
        Assert.Equal(expectedBreakHours, row.BreakHours);
    }

    [Theory]
    [InlineData(1, 13, 2)]
    [InlineData(4, 13, 2)]
    [InlineData(5, 14, 1)]
    [InlineData(10, 14, 1)]
    [InlineData(11, 15, 0)]
    [InlineData(15, 15, 0)]
    public void ApplyLateHoursRule_ForNightShiftUsesConfiguredTable(double lateHours, double expectedWorkHours, double expectedBreakHours)
    {
        var row = NewSalaryRow(new DateTime(2026, 6, 1, 18, 0, 0), calendarHours: 15, scheduledHours: 13, breakHours: 2, lateHours);

        SalaryExportCalculator.ApplyLateHoursRule(row);

        Assert.Equal(expectedWorkHours, row.WorkHours);
        Assert.Equal(expectedBreakHours, row.BreakHours);
    }

    [Fact]
    public void ApplyLateHoursRule_ForNonStandardShiftSubtractsLateFromBreakFirst()
    {
        var row = NewSalaryRow(new DateTime(2026, 6, 1, 10, 0, 0), calendarHours: 8, scheduledHours: 7, breakHours: 1, lateHours: 0.5);

        SalaryExportCalculator.ApplyLateHoursRule(row);

        Assert.Equal(8, row.ScheduledHours);
        Assert.Equal(0.5, row.BreakHours);
        Assert.Equal(7.5, row.WorkHours);
    }

    [Fact]
    public void FindActualPunchesForShift_ReturnsActualDayShiftPunchInAndOut()
    {
        var shiftStart = new DateTime(2026, 8, 3, 9, 0, 0);
        var shiftEnd = new DateTime(2026, 8, 3, 18, 0, 0);
        var actualIn = new DateTime(2026, 8, 3, 8, 55, 0);
        var actualOut = new DateTime(2026, 8, 3, 18, 3, 0);

        var result = SalaryExportCalculator.FindActualPunchesForShift(
            new[]
            {
                Punch(actualIn, "In"),
                Punch(actualOut, "Out")
            },
            shiftStart,
            shiftEnd);

        Assert.Equal(actualIn, result.In);
        Assert.Equal(actualOut, result.Out);
    }

    [Fact]
    public void FindActualPunchesForShift_ReturnsActualNightShiftPunchesAcrossDates()
    {
        var shiftStart = new DateTime(2026, 8, 3, 18, 0, 0);
        var shiftEnd = new DateTime(2026, 8, 4, 9, 0, 0);
        var actualIn = new DateTime(2026, 8, 3, 17, 55, 0);
        var actualOut = new DateTime(2026, 8, 4, 9, 5, 0);

        var result = SalaryExportCalculator.FindActualPunchesForShift(
            new[]
            {
                Punch(actualIn, "In"),
                Punch(actualOut, "Out")
            },
            shiftStart,
            shiftEnd);

        Assert.Equal(actualIn, result.In);
        Assert.Equal(actualOut, result.Out);
    }

    [Fact]
    public void FindActualPunchesForShift_ReturnsEmptyValues_WhenVacationOnlyRowHasNoPunches()
    {
        var result = SalaryExportCalculator.FindActualPunchesForShift(
            Array.Empty<Punch>(),
            new DateTime(2026, 8, 3, 9, 0, 0),
            new DateTime(2026, 8, 3, 18, 0, 0));

        Assert.Null(result.In);
        Assert.Null(result.Out);
    }

    [Fact]
    public void FindActualPunchesForShift_ReturnsOnlyPunchIn_WhenPunchOutIsMissing()
    {
        var shiftStart = new DateTime(2026, 8, 3, 9, 0, 0);
        var shiftEnd = new DateTime(2026, 8, 3, 18, 0, 0);
        var actualIn = new DateTime(2026, 8, 3, 9, 1, 0);

        var result = SalaryExportCalculator.FindActualPunchesForShift(
            new[] { Punch(actualIn, "In") },
            shiftStart,
            shiftEnd);

        Assert.Equal(actualIn, result.In);
        Assert.Null(result.Out);
    }

    [Fact]
    public void FindActualPunchesForShift_UsesFirstPunchInAndLastPunchOutInsideShiftWindow()
    {
        var shiftStart = new DateTime(2026, 8, 3, 9, 0, 0);
        var shiftEnd = new DateTime(2026, 8, 3, 18, 0, 0);
        var firstIn = new DateTime(2026, 8, 3, 8, 58, 0);
        var lastOut = new DateTime(2026, 8, 3, 18, 4, 0);

        var result = SalaryExportCalculator.FindActualPunchesForShift(
            new[]
            {
                Punch(new DateTime(2026, 8, 3, 6, 30, 0), "In"),
                Punch(firstIn, " In "),
                Punch(new DateTime(2026, 8, 3, 9, 2, 0), "In"),
                Punch(new DateTime(2026, 8, 3, 17, 55, 0), "Out"),
                Punch(lastOut, " Out "),
                Punch(new DateTime(2026, 8, 3, 21, 0, 0), "Out")
            },
            shiftStart,
            shiftEnd);

        Assert.Equal(firstIn, result.In);
        Assert.Equal(lastOut, result.Out);
    }

    private static SalaryExportRow NewSalaryRow(DateTime calendarStart, double calendarHours, double scheduledHours, double breakHours, double lateHours)
    {
        return new SalaryExportRow
        {
            CalendarStart = calendarStart,
            CalendarHours = calendarHours,
            ScheduledHours = scheduledHours,
            WorkHours = scheduledHours,
            BreakHours = breakHours,
            LateHours = lateHours
        };
    }

    private static Punch Punch(DateTime timestamp, string punchType)
    {
        return new Punch
        {
            EmployeeId = 1,
            Timestamp = timestamp,
            PunchType = punchType
        };
    }
}
