using System;

namespace PunchServerMVC.Models.ViewModels
{
    public sealed class MissingPunchSuggestion
    {
        public string Key { get; set; } = string.Empty;
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public int? DepartmentId { get; set; }
        public string MissingType { get; set; } = string.Empty;
        public DateTime SuggestedTimestamp { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string? ScheduleType { get; set; }
        public TimeSpan? ShiftStart { get; set; }
        public TimeSpan? ShiftEnd { get; set; }
    }
}
