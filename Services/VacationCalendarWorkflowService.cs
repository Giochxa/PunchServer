using System;

namespace PunchServerMVC.Services
{
    public record VacationDayDeletePlan(
        bool DeleteOriginal,
        DateTime? OriginalStartDate,
        DateTime? OriginalEndDate,
        DateTime? TrailingStartDate,
        DateTime? TrailingEndDate);

    public static class VacationCalendarWorkflowService
    {
        public static VacationDayDeletePlan BuildDeleteDayPlan(DateTime vacationStart, DateTime vacationEnd, DateTime selectedDay)
        {
            var start = vacationStart.Date;
            var end = vacationEnd.Date;
            var day = selectedDay.Date;

            if (day < start || day > end)
                throw new ArgumentOutOfRangeException(nameof(selectedDay), "Selected day is outside the vacation range.");

            if (start == end)
                return new VacationDayDeletePlan(true, null, null, null, null);

            if (day == start)
                return new VacationDayDeletePlan(false, start.AddDays(1), end, null, null);

            if (day == end)
                return new VacationDayDeletePlan(false, start, end.AddDays(-1), null, null);

            return new VacationDayDeletePlan(false, start, day.AddDays(-1), day.AddDays(1), end);
        }
    }
}
