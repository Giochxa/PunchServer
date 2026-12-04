using System;
using System.ComponentModel.DataAnnotations;

namespace PunchServerMVC.Models
{
    public class VacationRequest
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int EmployeeId { get; set; }

        [Required]
        public int VacationTypeId { get; set; }

        [Required]
        public DateTime StartDate { get; set; }

        [Required]
        public DateTime EndDate { get; set; }

        public int? VacationDays { get; set; }

        [MaxLength(300)]
        public string? Notes { get; set; }

        [MaxLength(30)]
        public string Status { get; set; } = VacationRequestStatuses.Pending;

        [MaxLength(300)]
        public string? DecisionNotes { get; set; }

        public int? ApprovedVacationId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        public DateTime? DecidedAt { get; set; }

        public string? DecidedByUserId { get; set; }
    }

    public static class VacationRequestStatuses
    {
        public const string Pending = "Pending";
        public const string Approved = "Approved";
        public const string Rejected = "Rejected";
    }
}
