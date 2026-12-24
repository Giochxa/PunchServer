using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class VarianceCalculatorTests
{
    [Theory]
    [InlineData("In", -61, null)]
    [InlineData("Out", 61, null)]
    [InlineData("In", 29.9, null)]
    [InlineData("Out", -29, null)]
    [InlineData("In", 30, 1)]
    [InlineData("In", 31, 1)]
    [InlineData("Out", -31, 1)]
    [InlineData("In", 60, 1)]
    [InlineData("In", 61, 1)]
    [InlineData("In", 89, 1)]
    [InlineData("In", 90, 2)]
    [InlineData("In", 93, 2)]
    [InlineData("In", 144, 2)]
    [InlineData("In", 150, 3)]
    [InlineData("Out", -119, 2)]
    [InlineData("Out", -999, 15)]
    public void SuggestLateComingHours_RoundsAtHalfHourBoundaries(string punchType, double differenceMinutes, int? expected)
    {
        Assert.Equal(expected, VarianceCalculator.SuggestLateComingHours(punchType, differenceMinutes));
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

    [Theory]
    [InlineData("In", 31, "latecoming")]
    [InlineData("Out", -31, "latecoming")]
    [InlineData("In", -31, "overtime")]
    [InlineData("Out", 31, "overtime")]
    public void DirectionalThreshold_FiltersByPunchDirectionAndStatus(string type, int minutes, string mode)
    {
        var cell = new VarianceReportCell
        {
            PunchTime = new DateTime(2026, 6, 1, 9, 0, 0),
            PunchType = type,
            DifferenceMinutes = minutes,
            RawDifferenceMinutes = minutes,
            ExceedsThreshold = true
        };
        var other = mode == "latecoming" ? "overtime" : "latecoming";
        Assert.True(VarianceCalculator.ShouldIncludeCell(cell, "unresolved", mode));
        Assert.False(VarianceCalculator.ShouldIncludeCell(cell, "all", other));
        Assert.False(VarianceCalculator.ShouldIncludeCell(cell, "adjusted", mode));

        cell.ExceedsThreshold = false;
        Assert.False(VarianceCalculator.ShouldIncludeCell(cell, "all", mode));
        Assert.True(VarianceCalculator.ShouldIncludeCell(cell, "all", "all"));
        cell.AppliedAdjustmentHours = 1;
        cell.DifferenceMinutes = 0;
        Assert.True(VarianceCalculator.ShouldIncludeCell(cell, "adjusted", mode));
        Assert.False(VarianceCalculator.ShouldIncludeCell(cell, "adjusted", other));
    }

    [Fact]
    public void SelectAll_RespectsDirectionAndStatusAndSkipsManualAdjustments()
    {
        var cell = new VarianceReportCell { PunchTime = DateTime.Today.AddHours(10),
            PunchType = "In", DifferenceMinutes = 60, ExceedsThreshold = true };
        Assert.True(VarianceCalculator.CanSelectAll(cell, "all", "latecoming", false));
        Assert.False(VarianceCalculator.CanSelectAll(cell, "all", "overtime", false));
        Assert.False(VarianceCalculator.CanSelectAll(cell, "unresolved", "threshold", true));
        cell.ResolutionStatus = "Ok";
        Assert.True(VarianceCalculator.CanSelectAll(cell, "all", "threshold", false));
        Assert.False(VarianceCalculator.CanSelectAll(cell, "unresolved", "threshold", false));
        Assert.True(VarianceCalculator.CanSelectAll(cell, "ok", "threshold", false));
        cell.ResolutionStatus = "";
        cell.AppliedAdjustmentHours = 1;
        cell.AppliedAdjustmentDate = DateTime.Today;
        Assert.False(VarianceCalculator.CanSelectAll(cell, "all", "all", false));
        Assert.False(VarianceCalculator.CanSelectAll(cell, "adjusted", "threshold", true));
        cell.ResolutionStatus = "HourAdjustment";
        Assert.True(VarianceCalculator.CanSelectAll(cell, "all", "threshold", true));
        Assert.False(VarianceCalculator.CanSelectAll(cell, "ok", "threshold", true));
        Assert.True(VarianceCalculator.CanSelectAll(cell, "adjusted", "threshold", true));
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
