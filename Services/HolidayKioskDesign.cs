using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public static class HolidayKioskDesign
    {
        public static bool HasContent(Holiday holiday) =>
            !string.IsNullOrWhiteSpace(holiday.KioskIdleNote) ||
            !string.IsNullOrWhiteSpace(holiday.KioskIdleSubText) ||
            !string.IsNullOrWhiteSpace(holiday.KioskIdleNoteImageUrl);

        public static IEnumerable<Holiday> PreviousDateMatches(IEnumerable<Holiday> holidays, DateTime date) =>
            holidays.Where(h => h.Date.Year < date.Year && h.Date.Month == date.Month &&
                                h.Date.Day == date.Day)
                .OrderByDescending(h => h.Date);

        public static void Copy(Holiday source, Holiday target)
        {
            target.KioskNoteActive = source.KioskNoteActive;
            target.KioskIdleNote = source.KioskIdleNote;
            target.KioskIdleSubText = source.KioskIdleSubText;
            target.KioskIdleNoteFontFamily = source.KioskIdleNoteFontFamily;
            target.KioskIdleNoteFontSize = source.KioskIdleNoteFontSize;
            target.KioskIdleNoteTextStyle = source.KioskIdleNoteTextStyle;
            target.KioskIdleSubTextFontFamily = source.KioskIdleSubTextFontFamily;
            target.KioskIdleSubTextFontSize = source.KioskIdleSubTextFontSize;
            target.KioskIdleSubTextTextStyle = source.KioskIdleSubTextTextStyle;
            target.KioskBackgroundColor = source.KioskBackgroundColor;
            target.KioskTextColor = source.KioskTextColor;
            target.KioskSubTextColor = source.KioskSubTextColor;
            target.KioskIdleNoteImageUrl = source.KioskIdleNoteImageUrl;
        }
    }
}
