using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace PunchServerMVC.Models.ViewModels
{
    public class HolidayCopyViewModel
    {
        public int SourceYear { get; set; }
        public int TargetYear { get; set; }
        public List<HolidayCopyRowViewModel> Holidays { get; set; } = new();
    }

    public class HolidayCopyRowViewModel
    {
        public bool Include { get; set; } = true;
        public DateTime SourceDate { get; set; }

        [Required]
        public DateTime Date { get; set; }

        [Required]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(300)]
        public string? Description { get; set; }

        public bool IsActive { get; set; } = true;
        public bool KioskNoteActive { get; set; }
        public string? KioskIdleNote { get; set; }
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
        public bool AlreadyExists { get; set; }
    }
}
