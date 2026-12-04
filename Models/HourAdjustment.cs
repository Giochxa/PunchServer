using System;

namespace PunchServerMVC.Models
{
    public class HourAdjustment
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateTime Date { get; set; }
        public int? OvertimeHours { get; set; }
        public int? LateComingHours { get; set; }
        public string? Note { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }
}
