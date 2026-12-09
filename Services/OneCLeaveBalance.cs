using System;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    // While the 1C exchange is on, the leave balance shown is 1C's vacationLeft instead of Punch's own calculation.
    public static class OneCLeaveBalance
    {
        // vacationLeft is the balance for the current year, so it replaces Punch's figure only for that year,
        // and only when 1C has a norm for the employee. Fractions of a day are dropped.
        public static int? RemainingDays(Employee employee, int year, bool exchangeEnabled)
        {
            if (!exchangeEnabled || year != DateTime.Today.Year || !employee.OneCVacationLeft.HasValue)
                return null;

            return (int)Math.Floor(Math.Max(0m, employee.OneCVacationLeft.Value));
        }
    }
}
