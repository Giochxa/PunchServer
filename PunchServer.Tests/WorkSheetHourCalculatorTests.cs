using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class WorkSheetHourCalculatorTests
{
    [Theory]
    [InlineData(0, false, 0)]
    [InlineData(-1, false, 0)]
    [InlineData(4, false, 4)]
    [InlineData(4.99, false, 4.99)]
    [InlineData(5, false, 4)]
    [InlineData(9, false, 8)]
    [InlineData(0, true, 0)]
    [InlineData(-1, true, 0)]
    [InlineData(4, true, 4)]
    [InlineData(5, true, 4)]
    [InlineData(10, true, 9)]
    [InlineData(11, true, 9)]
    [InlineData(15, true, 13)]
    public void ApplyBreakRule_ReturnsExpectedHours(double rawHours, bool isNightShift, double expected)
    {
        var actual = WorkSheetHourCalculator.ApplyBreakRule(rawHours, isNightShift);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CalculateDisplayedHours_UsesScheduleMinusLateComingBeforeBreakRule()
    {
        var actual = WorkSheetHourCalculator.CalculateDisplayedHours(
            scheduledRawHours: 9,
            actualRawHours: 2,
            lateComingHours: 7,
            overtimeHours: null,
            isNightShift: false);

        Assert.Equal(2, actual);
    }

    [Fact]
    public void CalculateDisplayedHours_AppliesNightShiftLateComingAndBreakRule()
    {
        var actual = WorkSheetHourCalculator.CalculateDisplayedHours(
            scheduledRawHours: 15,
            actualRawHours: 0,
            lateComingHours: 2,
            overtimeHours: null,
            isNightShift: true);

        Assert.Equal(11, actual);
    }

    [Fact]
    public void CalculateDisplayedHours_AppliesNightShiftLateComingFromShiftOutDateBackToShiftStartDay()
    {
        var actual = WorkSheetHourCalculator.CalculateDisplayedHours(
            scheduledRawHours: 15,
            actualRawHours: 0,
            lateComingHours: 11,
            overtimeHours: null,
            isNightShift: true);

        Assert.Equal(4, actual);
    }

    [Fact]
    public void CalculateDisplayedHours_AddsOvertimeAfterBreakRule()
    {
        var actual = WorkSheetHourCalculator.CalculateDisplayedHours(
            scheduledRawHours: 9,
            actualRawHours: 0,
            lateComingHours: null,
            overtimeHours: 2,
            isNightShift: false);

        Assert.Equal(10, actual);
    }

    [Theory]
    [InlineData(0, "X")]
    [InlineData(-1, "X")]
    [InlineData(8, "8")]
    [InlineData(7.5, "7.5")]
    [InlineData(7.25, "7.25")]
    public void FormatDayStatus_ReturnsXInsteadOfZero(double workedHours, string expected)
    {
        var actual = WorkSheetHourCalculator.FormatDayStatus(workedHours);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(9, 18, "", false)]
    [InlineData(18, 9, "", true)]
    [InlineData(8, 23, "Night", true)]
    [InlineData(8, 23, "ღამე", true)]
    public void IsNightSchedule_UsesScheduleTimesAndScheduleType(
        int startHour,
        int endHour,
        string scheduleType,
        bool expected)
    {
        var actual = WorkSheetHourCalculator.IsNightSchedule(
            TimeSpan.FromHours(startHour),
            TimeSpan.FromHours(endHour),
            scheduleType);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CalculateNightHoursContribution_DoesNotCountNightHours_WhenVacationExistsOnThatDay()
    {
        var actual = WorkSheetHourCalculator.CalculateNightHoursContribution(
            workedHours: 13,
            isNightShift: true,
            hasVacationOnDate: true);

        Assert.Equal(0, actual);
    }

    [Fact]
    public void CalculateNightHoursContribution_CountsNightHours_WhenScheduleIsNightAndNoVacation()
    {
        var actual = WorkSheetHourCalculator.CalculateNightHoursContribution(
            workedHours: 13,
            isNightShift: true,
            hasVacationOnDate: false);

        Assert.Equal(13, actual);
    }

    [Fact]
    public void CalculateNightHoursContribution_DoesNotCountDayShiftHoursAsNight()
    {
        var actual = WorkSheetHourCalculator.CalculateNightHoursContribution(
            workedHours: 8,
            isNightShift: false,
            hasVacationOnDate: false);

        Assert.Equal(0, actual);
    }

    [Fact]
    public void CountConfiguredWorkingDays_ExcludesHolidayOnWorkingDay()
    {
        var actual = WorkSheetHourCalculator.CountConfiguredWorkingDays(
            new[]
            {
                DayOfWeek.Monday,
                DayOfWeek.Tuesday,
                DayOfWeek.Wednesday,
                DayOfWeek.Thursday,
                DayOfWeek.Friday
            },
            new[] { new DateTime(2026, 8, 28) },
            new DateTime(2026, 8, 1),
            new DateTime(2026, 8, 31),
            employmentStart: null,
            employmentEnd: null);

        Assert.Equal(20, actual);
    }

    [Fact]
    public void CountConfiguredWorkingDays_DoesNotSubtractHolidayOutsideWorkingDays()
    {
        var actual = WorkSheetHourCalculator.CountConfiguredWorkingDays(
            new[]
            {
                DayOfWeek.Sunday,
                DayOfWeek.Monday,
                DayOfWeek.Tuesday,
                DayOfWeek.Wednesday,
                DayOfWeek.Thursday
            },
            new[] { new DateTime(2026, 8, 28) },
            new DateTime(2026, 8, 1),
            new DateTime(2026, 8, 31),
            employmentStart: null,
            employmentEnd: null);

        Assert.Equal(22, actual);
    }
}
