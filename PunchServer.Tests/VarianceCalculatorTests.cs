using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class VarianceCalculatorTests
{
    [Theory]
    [InlineData("In", 61, "LateComing")]
    [InlineData("In", -61, "Overtime")]
    [InlineData("Out", 61, "Overtime")]
    [InlineData("Out", -61, "LateComing")]
    public void BuildSuggestedAdjustmentType_ReturnsExpectedType(string punchType, int differenceMinutes, string expected)
    {
        var actual = VarianceCalculator.BuildSuggestedAdjustmentType(punchType, differenceMinutes);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(59, "Overtime", 1)]
    [InlineData(60, "Overtime", 1)]
    [InlineData(119, "Overtime", 1)]
    [InlineData(120, "Overtime", 2)]
    [InlineData(999, "Overtime", 9)]
    [InlineData(999, "LateComing", 15)]
    public void BuildSuggestedAdjustmentHours_RoundsDownAndClamps(int differenceMinutes, string adjustmentType, int expected)
    {
        var actual = VarianceCalculator.BuildSuggestedAdjustmentHours(differenceMinutes, adjustmentType);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildDay_LateComingForEarlyPunchOut_AppliesOnlyToPunchOut()
    {
        var day = new DateTime(2026, 6, 1);
        var schedule = Schedule(day, new TimeSpan(9, 0, 0), new TimeSpan(18, 0, 0));
        var punches = Punches(
            Punch(day.AddHours(9), "In"),
            Punch(day.AddHours(16), "Out"));
        var adjustments = AdjustmentMap(new HourAdjustment
        {
            EmployeeId = 1,
            Date = day,
            LateComingHours = 2,
            Note = "early out"
        });

        var result = VarianceCalculator.BuildDay(
            1,
            day,
            new List<Schedule> { schedule },
            punches,
            adjustments,
            new(),
            thresholdMinutes: 60);

        Assert.Null(result.PunchIn.AppliedAdjustmentHours);
        Assert.Equal(2, result.PunchOut.AppliedAdjustmentHours);
        Assert.Equal("LateComing", result.PunchOut.AppliedAdjustmentType);
        Assert.Equal(0, result.PunchOut.DifferenceMinutes);
    }

    [Fact]
    public void BuildDay_OvertimeForLatePunchOut_AppliesOnlyToPunchOut()
    {
        var day = new DateTime(2026, 6, 1);
        var schedule = Schedule(day, new TimeSpan(9, 0, 0), new TimeSpan(18, 0, 0));
        var punches = Punches(
            Punch(day.AddHours(9), "In"),
            Punch(day.AddHours(20), "Out"));
        var adjustments = AdjustmentMap(new HourAdjustment
        {
            EmployeeId = 1,
            Date = day,
            OvertimeHours = 2,
            Note = "late out"
        });

        var result = VarianceCalculator.BuildDay(
            1,
            day,
            new List<Schedule> { schedule },
            punches,
            adjustments,
            new(),
            thresholdMinutes: 60);

        Assert.Null(result.PunchIn.AppliedAdjustmentHours);
        Assert.Equal(2, result.PunchOut.AppliedAdjustmentHours);
        Assert.Equal("Overtime", result.PunchOut.AppliedAdjustmentType);
        Assert.Equal(0, result.PunchOut.DifferenceMinutes);
    }

    [Fact]
    public void BuildDay_NightShiftAdjustmentOnOutDate_AppearsOnPunchOutCellOfWorkDate()
    {
        var day = new DateTime(2026, 6, 1);
        var nextDay = day.AddDays(1);
        var schedule = Schedule(day, new TimeSpan(18, 0, 0), new TimeSpan(9, 0, 0));
        var punches = Punches(
            Punch(day.AddHours(18), "In"),
            Punch(nextDay.AddHours(7), "Out"));
        var adjustments = AdjustmentMap(new HourAdjustment
        {
            EmployeeId = 1,
            Date = nextDay,
            LateComingHours = 2,
            Note = "night early out"
        });

        var result = VarianceCalculator.BuildDay(
            1,
            day,
            new List<Schedule> { schedule },
            punches,
            adjustments,
            new(),
            thresholdMinutes: 60);

        Assert.Null(result.PunchIn.AppliedAdjustmentHours);
        Assert.Equal(2, result.PunchOut.AppliedAdjustmentHours);
        Assert.Equal(nextDay, result.PunchOut.AppliedAdjustmentDate);
        Assert.Equal(0, result.PunchOut.DifferenceMinutes);
    }

    [Fact]
    public void BuildDay_HourAdjustmentResolutionForcesAdjustmentToItsCell()
    {
        var day = new DateTime(2026, 6, 1);
        var schedule = Schedule(day, new TimeSpan(9, 0, 0), new TimeSpan(18, 0, 0));
        var punches = Punches(
            Punch(day.AddHours(8), "In"),
            Punch(day.AddHours(18), "Out"));
        var adjustments = AdjustmentMap(new HourAdjustment
        {
            EmployeeId = 1,
            Date = day,
            OvertimeHours = 1
        });
        var resolutions = new Dictionary<(int EmployeeId, DateTime Date, string PunchType), VarianceResolution>
        {
            [(1, day, "In")] = new VarianceResolution
            {
                EmployeeId = 1,
                Date = day,
                PunchType = "In",
                Status = "HourAdjustment"
            }
        };

        var result = VarianceCalculator.BuildDay(
            1,
            day,
            new List<Schedule> { schedule },
            punches,
            adjustments,
            resolutions,
            thresholdMinutes: 60);

        Assert.Equal(1, result.PunchIn.AppliedAdjustmentHours);
        Assert.Null(result.PunchOut.AppliedAdjustmentHours);
        Assert.Equal("HourAdjustment", result.PunchIn.ResolutionStatus);
    }

    [Fact]
    public void ShouldIncludeCell_UnresolvedFilterIncludesThresholdCellWithoutResolution()
    {
        var cell = new VarianceReportCell
        {
            PunchTime = new DateTime(2026, 6, 1, 10, 30, 0),
            ExceedsThreshold = true
        };

        Assert.True(VarianceCalculator.ShouldIncludeCell(cell, "unresolved"));
    }

    [Fact]
    public void ShouldIncludeCell_UnresolvedFilterExcludesMarkedOkCell()
    {
        var cell = new VarianceReportCell
        {
            PunchTime = new DateTime(2026, 6, 1, 10, 30, 0),
            ExceedsThreshold = true,
            ResolutionStatus = "Ok"
        };

        Assert.False(VarianceCalculator.ShouldIncludeCell(cell, "unresolved"));
        Assert.True(VarianceCalculator.ShouldIncludeCell(cell, "ok"));
    }

    [Fact]
    public void MarkOkAndHourAdjustmentAreMutuallyExclusive()
    {
        var adjustment = new HourAdjustment { EmployeeId = 1, Date = new DateTime(2026, 6, 1), LateComingHours = 1 };
        var adjustmentResolution = new VarianceResolution { Status = "HourAdjustment" };
        var okResolution = new VarianceResolution { Status = "Ok" };

        Assert.False(VarianceCalculator.CanMarkOk(adjustment, null));
        Assert.False(VarianceCalculator.CanMarkOk(null, adjustmentResolution));
        Assert.False(VarianceCalculator.CanSaveHourAdjustment(okResolution));
        Assert.True(VarianceCalculator.CanMarkOk(null, null));
        Assert.True(VarianceCalculator.CanSaveHourAdjustment(null));
    }

    private static Schedule Schedule(DateTime day, TimeSpan start, TimeSpan end)
    {
        return new Schedule
        {
            Id = 1,
            EmployeeId = 1,
            StartDate = day,
            EndDate = day,
            ShiftStart = start,
            ShiftEnd = end,
            Days = new List<DayOfWeek> { day.DayOfWeek }
        };
    }

    private static Punch Punch(DateTime timestamp, string type)
    {
        return new Punch
        {
            EmployeeId = 1,
            Timestamp = timestamp,
            PunchType = type
        };
    }

    private static Dictionary<int, List<Punch>> Punches(params Punch[] punches)
    {
        return new Dictionary<int, List<Punch>> { [1] = punches.ToList() };
    }

    private static Dictionary<(int EmployeeId, DateTime Date), HourAdjustment> AdjustmentMap(params HourAdjustment[] adjustments)
    {
        return adjustments.ToDictionary(a => (a.EmployeeId, a.Date.Date));
    }
}
