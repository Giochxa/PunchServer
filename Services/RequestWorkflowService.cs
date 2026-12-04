using PunchServerMVC.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PunchServerMVC.Services
{
    public readonly record struct RequestValidationResult(bool Success, string Message, int VacationDays);

    public static class RequestWorkflowService
    {
        private static readonly TimeSpan MissingPunchDuplicateTolerance = TimeSpan.FromMinutes(5);

        public static RequestValidationResult ValidateVacationRequest(
            Employee employee,
            int vacationTypeId,
            DateTime startDate,
            DateTime endDate,
            int? vacationDays,
            int? currentRequestId,
            IEnumerable<Department> departments,
            IEnumerable<Holiday> holidays,
            IEnumerable<VacationType> vacationTypes,
            IEnumerable<Vacation> vacations,
            IEnumerable<VacationRequest> vacationRequests)
        {
            startDate = startDate.Date;
            endDate = endDate.Date;

            if (endDate < startDate)
                return new RequestValidationResult(false, "Vacation end date must be on or after start date.", 0);

            if (!vacationTypes.Any(t => t.Id == vacationTypeId))
                return new RequestValidationResult(false, "Vacation type not found.", 0);

            var calendarDays = VacationDayCalculator.CountCalendarDays(startDate, endDate);
            var calculatedDays = vacationDays ?? VacationDayCalculator.CalculateVacationDays(
                employee,
                departments,
                holidays,
                startDate,
                endDate);

            if (calculatedDays < 1 || calculatedDays > calendarDays)
                return new RequestValidationResult(false, $"Vacation days must be between 1 and {calendarDays}.", 0);

            var overlappingVacation = vacations
                .Where(v => v.IsActive &&
                    v.EmployeeId == employee.Id &&
                    v.StartDate.Date <= endDate &&
                    v.EndDate.Date >= startDate)
                .OrderBy(v => v.StartDate)
                .FirstOrDefault();
            if (overlappingVacation != null)
                return new RequestValidationResult(false, $"Vacation overlaps with an existing vacation: {FormatDateRange(overlappingVacation.StartDate, overlappingVacation.EndDate)}.", 0);

            var overlappingRequest = vacationRequests
                .Where(r => r.Id != currentRequestId &&
                    r.EmployeeId == employee.Id &&
                    string.Equals(r.Status, VacationRequestStatuses.Pending, StringComparison.OrdinalIgnoreCase) &&
                    r.StartDate.Date <= endDate &&
                    r.EndDate.Date >= startDate)
                .OrderBy(r => r.StartDate)
                .FirstOrDefault();
            if (overlappingRequest != null)
                return new RequestValidationResult(false, $"Vacation request overlaps with another pending request: {FormatDateRange(overlappingRequest.StartDate, overlappingRequest.EndDate)}.", 0);

            return new RequestValidationResult(true, string.Empty, calculatedDays);
        }

        public static bool CanModifyOwnPendingRequest(int currentEmployeeId, int requestEmployeeId, string? requestStatus)
        {
            return currentEmployeeId == requestEmployeeId &&
                   string.Equals(requestStatus, VacationRequestStatuses.Pending, StringComparison.OrdinalIgnoreCase);
        }

        public static bool MarkRejectedIfApprovedVacationWasDeleted(
            VacationRequest request,
            Func<int, bool> vacationExists,
            DateTime nowUtc)
        {
            if (!string.Equals(request.Status, VacationRequestStatuses.Approved, StringComparison.OrdinalIgnoreCase) ||
                !request.ApprovedVacationId.HasValue ||
                vacationExists(request.ApprovedVacationId.Value))
            {
                return false;
            }

            request.Status = VacationRequestStatuses.Rejected;
            request.DecisionNotes = string.IsNullOrWhiteSpace(request.DecisionNotes) ||
                string.Equals(request.DecisionNotes, "Approved vacation was deleted.", StringComparison.OrdinalIgnoreCase)
                ? "ApprovedVacationWasDeleted"
                : request.DecisionNotes;
            request.DecidedAt ??= nowUtc;

            return true;
        }

        public static bool HasExistingOrPendingMissingPunchRequest(
            IEnumerable<Punch> punches,
            IEnumerable<MissingPunchRequest> requests,
            int employeeId,
            string punchType,
            DateTime timestamp)
        {
            if (punches.Any(p =>
                    p.EmployeeId == employeeId &&
                    NormalizePunchType(p.PunchType).Equals(punchType, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs((p.Timestamp - timestamp).TotalMinutes) <= MissingPunchDuplicateTolerance.TotalMinutes))
            {
                return true;
            }

            return requests.Any(r =>
                r.EmployeeId == employeeId &&
                string.Equals(r.PunchType, punchType, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Status, RequestStatuses.Pending, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs((r.RequestedTimestamp - timestamp).TotalMinutes) <= MissingPunchDuplicateTolerance.TotalMinutes);
        }

        public static int? FindPendingMissingPunchRequestId(
            IEnumerable<MissingPunchRequest> requests,
            int employeeId,
            string punchType,
            DateTime timestamp)
        {
            return requests
                .Where(r => r.EmployeeId == employeeId)
                .Where(r => string.Equals(r.PunchType, punchType, StringComparison.OrdinalIgnoreCase))
                .Where(r => string.Equals(r.Status, RequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
                .Where(r => Math.Abs((r.RequestedTimestamp - timestamp).TotalMinutes) <= MissingPunchDuplicateTolerance.TotalMinutes)
                .Select(r => (int?)r.Id)
                .FirstOrDefault();
        }

        public static bool TryParseMissingSuggestionKey(string key, out int employeeId, out string type, out DateTime timestamp)
        {
            employeeId = 0;
            type = string.Empty;
            timestamp = DateTime.MinValue;

            var parts = (key ?? string.Empty).Split('|');
            if (parts.Length < 3)
                return false;

            if (!int.TryParse(parts[0], out employeeId))
                return false;

            type = parts[1];
            if (string.IsNullOrWhiteSpace(type))
            {
                employeeId = 0;
                return false;
            }

            if (!long.TryParse(parts[2], out var ticks))
            {
                employeeId = 0;
                type = string.Empty;
                return false;
            }

            try
            {
                timestamp = new DateTime(ticks);
                return true;
            }
            catch
            {
                employeeId = 0;
                type = string.Empty;
                timestamp = DateTime.MinValue;
                return false;
            }
        }

        private static string NormalizePunchType(string? punchType) => (punchType ?? string.Empty).Trim();

        private static string FormatDateRange(DateTime startDate, DateTime endDate)
        {
            return startDate.Date == endDate.Date
                ? startDate.ToString("dd.MM.yyyy")
                : $"{startDate:dd.MM.yyyy} - {endDate:dd.MM.yyyy}";
        }
    }
}
