using static PunchServerMVC.Services.PunchTypeReview;
using PunchServerMVC.Models;

namespace PunchServer.Tests;

public class DashboardPunchTypeSuggestionTests
{
    [Theory]
    [InlineData(13, 34)]
    [InlineData(17, 59)]
    public void DayShift_LateArrivalRemainsIn(int hour, int minute)
    {
        var schedule = new Schedule { EmployeeId = 82, ShiftStart = TimeSpan.FromHours(9), ShiftEnd = TimeSpan.FromHours(18) };
        var punches = new List<Punch>
        {
            Punch(1, new DateTime(2026, 11, 12, hour, minute, 0), "In"),
            Punch(2, new DateTime(2026, 11, 12, 18, 0, 0), "Out")
        };

        var proposed = BuildProposedTypeMap(schedule, punches);

        Assert.Equal("In", proposed[1].proposedType);
        Assert.Equal("Out", proposed[2].proposedType);
    }

    [Theory]
    [InlineData(5, "Out")]
    [InlineData(0, "In")]
    public void DayShift_PairedEarlyExitUsesAdjustedMidpoint(int deduction, string expected)
    {
        var day = new DateTime(2026, 11, 12);
        var schedule = new Schedule { EmployeeId = 82, ShiftStart = TimeSpan.FromHours(9), ShiftEnd = TimeSpan.FromHours(18) };
        var punches = new List<Punch>
        {
            Punch(1, day.AddHours(8).AddMinutes(47), "In"),
            Punch(2, day.AddHours(13).AddMinutes(23), "Out")
        };
        var adjustments = new Dictionary<(int, DateTime), HourAdjustment>
        {
            [(82, day)] = new HourAdjustment { EmployeeId = 82, Date = day, LateComingHours = deduction }
        };
        var proposed = BuildProposedTypeMap(schedule, punches, adjustments);
        Assert.Equal("In", proposed[1].proposedType);
        Assert.Equal(expected, proposed[2].proposedType);
    }

    [Fact]
    public void DayShift_OutAtStartStillSuggestsCorrection()
    {
        var schedule = new Schedule { EmployeeId = 82, ShiftStart = TimeSpan.FromHours(9), ShiftEnd = TimeSpan.FromHours(18) };
        var proposed = BuildProposedTypeMap(schedule,
            new List<Punch> { Punch(1, new DateTime(2026, 11, 12, 9, 0, 0), "Out") });
        Assert.Equal("In", proposed[1].proposedType);
    }

    [Fact]
    public void DayShift_SecondInAfterMidpointStillSuggestsOut()
    {
        var schedule = new Schedule { EmployeeId = 82, ShiftStart = TimeSpan.FromHours(9), ShiftEnd = TimeSpan.FromHours(18) };
        var proposed = BuildProposedTypeMap(schedule, new List<Punch>
        {
            Punch(1, new DateTime(2026, 11, 12, 9, 0, 0), "In"),
            Punch(2, new DateTime(2026, 11, 12, 17, 30, 0), "In")
        });
        Assert.Equal("Out", proposed[2].proposedType);
    }

    [Fact]
    public void NightShiftWithoutLateAdjustment_UsesNormalCutoff()
    {
        var schedule = NightSchedule();
        var punches = new List<Punch>
        {
            Punch(1, new DateTime(2026, 8, 31, 17, 57, 52), "In"),
            Punch(2, new DateTime(2026, 8, 31, 23, 33, 18), "Out")
        };

        var proposed = BuildProposedTypeMap(schedule, punches);

        Assert.Equal("In", proposed[1].proposedType);
        Assert.Equal("In", proposed[2].proposedType);
    }

    [Fact]
    public void NightShiftWithLateAdjustment_UsesAdjustedShiftWindow()
    {
        var schedule = NightSchedule();
        var punches = new List<Punch>
        {
            Punch(1, new DateTime(2026, 8, 31, 17, 57, 52), "In"),
            Punch(2, new DateTime(2026, 8, 31, 23, 33, 18), "Out")
        };
        var adjustments = new Dictionary<(int EmployeeId, DateTime Date), HourAdjustment>
        {
            [(schedule.EmployeeId, new DateTime(2026, 8, 31))] = new()
            {
                EmployeeId = schedule.EmployeeId,
                Date = new DateTime(2026, 8, 31),
                LateComingHours = 9
            }
        };

        var proposed = BuildProposedTypeMap(schedule, punches, adjustments);

        Assert.Equal("In", proposed[1].proposedType);
        Assert.Equal("Out", proposed[2].proposedType);
    }

    private static Schedule NightSchedule()
    {
        return new Schedule
        {
            EmployeeId = 82,
            StartDate = new DateTime(2026, 8, 31),
            EndDate = new DateTime(2026, 9, 6),
            ShiftStart = new TimeSpan(18, 0, 0),
            ShiftEnd = new TimeSpan(9, 0, 0),
            ScheduleType = "Night",
            Days = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday }
        };
    }

    private static Punch Punch(int id, DateTime timestamp, string punchType)
    {
        return new Punch
        {
            Id = id,
            EmployeeId = 82,
            Timestamp = timestamp,
            PunchType = punchType
        };
    }

}
