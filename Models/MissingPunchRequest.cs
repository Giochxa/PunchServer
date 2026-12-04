using System;
using System.ComponentModel.DataAnnotations;

namespace PunchServerMVC.Models
{
    public class MissingPunchRequest
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int EmployeeId { get; set; }

        [Required]
        [MaxLength(10)]
        public string PunchType { get; set; } = "In";

        [Required]
        public DateTime RequestedTimestamp { get; set; }

        [MaxLength(300)]
        public string? Reason { get; set; }

        [MaxLength(300)]
        public string? Notes { get; set; }

        [MaxLength(30)]
        public string Status { get; set; } = RequestStatuses.Pending;

        [MaxLength(300)]
        public string? DecisionNotes { get; set; }

        public int? ApprovedPunchId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        public DateTime? DecidedAt { get; set; }

        public string? DecidedByUserId { get; set; }
    }

    public static class RequestStatuses
    {
        public const string Pending = "Pending";
        public const string Approved = "Approved";
        public const string Rejected = "Rejected";
    }
}
