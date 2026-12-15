using System;
using System.ComponentModel.DataAnnotations;

namespace PunchServerMVC.Models
{
    public class Holiday
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public DateTime Date { get; set; }

        [Required]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(300)]
        public string? Description { get; set; }

        public bool IsActive { get; set; } = true;

        public bool KioskNoteActive { get; set; }

        [MaxLength(1000)]
        public string? KioskIdleNote { get; set; }

        [MaxLength(1000)]
        public string? KioskIdleSubText { get; set; }

        public string KioskIdleNoteFontFamily { get; set; } = "Default";

        public int KioskIdleNoteFontSize { get; set; } = 45;

        public string KioskIdleNoteTextStyle { get; set; } = "Bold,Italic";

        public string KioskIdleSubTextFontFamily { get; set; } = "Default";

        public int KioskIdleSubTextFontSize { get; set; } = 25;

        public string KioskIdleSubTextTextStyle { get; set; } = "None";

        public string KioskBackgroundColor { get; set; } = "#1c1c1c";

        public string KioskTextColor { get; set; } = "#ffffff";

        public string KioskSubTextColor { get; set; } = "#c1c1c1";

        public string? KioskIdleNoteImageUrl { get; set; }
        public int? KioskDesignSourceId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }
    }
}
