using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class HourAdjustmentWorkflowServiceTests
{
    [Fact]
    public void ApplyLateComing_ClearsOvertimeAndTrimsNote()
    {
        var adjustment = new HourAdjustment
        {
            Id = 42,
            EmployeeId = 10,
            Date = new DateTime(2026, 8, 7),
            OvertimeHours = 3,
            CreatedAt = DateTime.UtcNow
        };
        var now = new DateTime(2026, 8, 7, 10, 30, 0, DateTimeKind.Utc);

        HourAdjustmentWorkflowService.Apply(adjustment, "LateComing", 4, "  approved early out  ", now);

        Assert.Equal(4, adjustment.LateComingHours);
        Assert.Null(adjustment.OvertimeHours);
        Assert.Equal("approved early out", adjustment.Note);
        Assert.Equal(now, adjustment.UpdatedAt);
    }

    [Fact]
    public void ApplyOvertime_ClearsLateComingAndKeepsNewAdjustmentUpdatedAtEmpty()
    {
        var adjustment = new HourAdjustment
        {
            EmployeeId = 10,
            Date = new DateTime(2026, 8, 7),
            LateComingHours = 2,
            CreatedAt = DateTime.UtcNow
        };

        HourAdjustmentWorkflowService.Apply(adjustment, "Overtime", 5, "   ", DateTime.UtcNow);

        Assert.Equal(5, adjustment.OvertimeHours);
        Assert.Null(adjustment.LateComingHours);
        Assert.Null(adjustment.Note);
        Assert.Null(adjustment.UpdatedAt);
    }

    [Theory]
    [InlineData("LateComing", 99, 15)]
    [InlineData("LateComing", 0, 1)]
    [InlineData("Overtime", 99, 9)]
    [InlineData("Overtime", 0, 1)]
    public void Apply_ClampsHoursByAdjustmentType(string adjustmentType, int inputHours, int expectedHours)
    {
        var adjustment = new HourAdjustment
        {
            EmployeeId = 10,
            Date = new DateTime(2026, 8, 7),
            CreatedAt = DateTime.UtcNow
        };

        HourAdjustmentWorkflowService.Apply(adjustment, adjustmentType, inputHours, null, DateTime.UtcNow);

        var storedHours = adjustmentType == "LateComing"
            ? adjustment.LateComingHours
            : adjustment.OvertimeHours;
        Assert.Equal(expectedHours, storedHours);
    }
}
