using System;
using System.Collections.Generic;
using PunchServerMVC.Utils;

namespace PunchServerMVC.Models
{
    public class Employee
    {
        public int Id { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string PersonalId { get; set; } = string.Empty;
        public string? PersonalIdVerificationStatus { get; set; }
        public string? PersonalIdVerificationApiFullName { get; set; }
        public DateTime? PersonalIdVerifiedAt { get; set; }
        public string? TimesheetNumber { get; set; }
        public string UniqueId { get; set; } = string.Empty;
        public string? PayType { get; set; }
        // Optional fields
        // Allowed values for Gender in UI: "მდედრობითი", "მამრობითი" (or null/empty)
        public string? Gender { get; set; }
        public string? TelephoneNumber { get; set; }
        public string? Email { get; set; }
        public string? Address { get; set; }
        public string? KioskNote { get; set; }
        [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Date)]
        public DateTime? KioskNoteValidFrom { get; set; }
        [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Date)]
        public DateTime? KioskNoteValidTo { get; set; }

        [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Date)]
        public DateTime? BirthDate { get; set; }
        public string? PhotoUrl { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        public DateTime? DeletedAt { get; set; }
        public ICollection<Punch> Punches { get; set; } = new List<Punch>();
        public ICollection<Schedule> Schedules { get; set; } = new List<Schedule>();
        public int? OrganisationId { get; set; }
        public int? DepartmentId { get; set; }
        public int? SubDepartmentId { get; set; }
        public DateTime? EmploymentStartDate { get; set; }
        [DateGreaterThan(nameof(EmploymentStartDate), ErrorMessage = "End date must be after start date.")]
        public DateTime? EmploymentEndDate { get; set; }
        public string? Position { get; set; }
        public bool DoesNotNeedSchedule { get; set; }
        public int? VacationsPerYear { get; set; }
        public int? RemainingVacations { get; set; }
        [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Date)]
        public DateTime? RemainingVacationsFrom { get; set; }
        public string? WorkingDaysOverride { get; set; }
        // Annual paid leave left for the current year as computed by 1C (vacationLeft); null when 1C has no norm.
        public decimal? OneCVacationLeft { get; set; }
    }
}
