using System;
using System.Globalization;

namespace PunchServerMVC.Services
{
    // Dates and times exchanged with 1C: local Tbilisi time, no offset, "yyyy-MM-dd" and "yyyy-MM-ddTHH:mm:ss".
    public static class OneCTime
    {
        public const string DateFormat = "yyyy-MM-dd";
        public const string DateTimeFormat = "yyyy-MM-dd'T'HH:mm:ss";

        public static readonly TimeZoneInfo Tbilisi = FindTbilisiTimeZone();

        private static TimeZoneInfo FindTbilisiTimeZone()
        {
            foreach (var id in new[] { "Asia/Tbilisi", "Georgian Standard Time" })
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(id);
                }
                catch (TimeZoneNotFoundException)
                {
                }
                catch (InvalidTimeZoneException)
                {
                }
            }

            // Georgia has kept UTC+4 without daylight saving since 2005.
            return TimeZoneInfo.CreateCustomTimeZone("Asia/Tbilisi", TimeSpan.FromHours(4), "Tbilisi", "Tbilisi");
        }

        // LiteDB stores DateTime as a UTC instant and reads it back as server-local time (Kind=Local).
        // Unspecified values are treated the same way LiteDB treats them on write: as server-local.
        public static DateTime ToTbilisi(DateTime value)
        {
            var source = value.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(value, DateTimeKind.Local)
                : value;

            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(source, Tbilisi), DateTimeKind.Unspecified);
        }

        public static string FormatDateTime(DateTime value)
        {
            return ToTbilisi(value).ToString(DateTimeFormat, CultureInfo.InvariantCulture);
        }

        public static string FormatDate(DateTime value)
        {
            return value.ToString(DateFormat, CultureInfo.InvariantCulture);
        }

        public static DateTime? ParseDate(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var text = value.Trim();
            if (DateTime.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return date;

            return ParseDateTime(text)?.Date;
        }

        public static DateTime? ParseDateTime(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            return DateTime.TryParseExact(value.Trim(), DateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime)
                ? dateTime
                : null;
        }
    }
}
