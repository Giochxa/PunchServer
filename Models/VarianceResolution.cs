using System;

namespace PunchServerMVC.Models
{
    public class VarianceResolution
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateTime Date { get; set; }
        public string PunchType { get; set; } = string.Empty;
        public string Status { get; set; } = "Ok";
        public string? Note { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }
}
