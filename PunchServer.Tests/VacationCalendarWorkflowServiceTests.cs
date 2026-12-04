using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class VacationCalendarWorkflowServiceTests
{
    [Fact]
    public void BuildDeleteDayPlan_DeletesOriginal_WhenVacationIsOneDay()
    {
        var plan = VacationCalendarWorkflowService.BuildDeleteDayPlan(
            new DateTime(2026, 8, 7),
            new DateTime(2026, 8, 7),
            new DateTime(2026, 8, 7));

        Assert.True(plan.DeleteOriginal);
        Assert.Null(plan.OriginalStartDate);
        Assert.Null(plan.TrailingStartDate);
    }

    [Fact]
    public void BuildDeleteDayPlan_TrimsStart_WhenSelectedDayIsFirstDay()
    {
        var plan = VacationCalendarWorkflowService.BuildDeleteDayPlan(
            new DateTime(2026, 8, 7),
            new DateTime(2026, 8, 10),
            new DateTime(2026, 8, 7));

        Assert.False(plan.DeleteOriginal);
        Assert.Equal(new DateTime(2026, 8, 8), plan.OriginalStartDate);
        Assert.Equal(new DateTime(2026, 8, 10), plan.OriginalEndDate);
        Assert.Null(plan.TrailingStartDate);
    }

    [Fact]
    public void BuildDeleteDayPlan_TrimsEnd_WhenSelectedDayIsLastDay()
    {
        var plan = VacationCalendarWorkflowService.BuildDeleteDayPlan(
            new DateTime(2026, 8, 7),
            new DateTime(2026, 8, 10),
            new DateTime(2026, 8, 10));

        Assert.False(plan.DeleteOriginal);
        Assert.Equal(new DateTime(2026, 8, 7), plan.OriginalStartDate);
        Assert.Equal(new DateTime(2026, 8, 9), plan.OriginalEndDate);
        Assert.Null(plan.TrailingStartDate);
    }

    [Fact]
    public void BuildDeleteDayPlan_SplitsVacation_WhenSelectedDayIsInsideRange()
    {
        var plan = VacationCalendarWorkflowService.BuildDeleteDayPlan(
            new DateTime(2026, 8, 7),
            new DateTime(2026, 8, 12),
            new DateTime(2026, 8, 10));

        Assert.False(plan.DeleteOriginal);
        Assert.Equal(new DateTime(2026, 8, 7), plan.OriginalStartDate);
        Assert.Equal(new DateTime(2026, 8, 9), plan.OriginalEndDate);
        Assert.Equal(new DateTime(2026, 8, 11), plan.TrailingStartDate);
        Assert.Equal(new DateTime(2026, 8, 12), plan.TrailingEndDate);
    }

    [Fact]
    public void BuildDeleteDayPlan_Throws_WhenSelectedDayIsOutsideRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VacationCalendarWorkflowService.BuildDeleteDayPlan(
                new DateTime(2026, 8, 7),
                new DateTime(2026, 8, 10),
                new DateTime(2026, 8, 11)));
    }
}
