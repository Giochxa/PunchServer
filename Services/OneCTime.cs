using System;
using System.Globalization;

namespace PunchServerMVC.Services
{
    // Dates and times exchanged with 1C: local Tbilisi time, no offset, "yyyy-MM-dd" and "yyyy-MM-ddTHH:mm:ss".
    //
    // LiteDB stores every DateTime as a UTC instant (Local and Unspecified values are taken as server-local on
    // write) and reads it back as server-local time. Wall-clock values Punch builds itself (manual punches,
    // auto punch-out at the shift end, schedule times) are therefore server-local as well, so Punch's business
    // time is the server's local time. Times are sent as that wall clock, which is Tbilisi time when the server
    // runs in the Tbilisi time zone; the Settings page warns when it does not.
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

        public static bool ServerUsesTbilisiTime
        {
            get
            {
                var now = DateTime.UtcNow;
                return TimeZoneInfo.Local.GetUtcOffset(now) == Tbilisi.GetUtcOffset(now) &&
                       TimeZoneInfo.Local.GetUtcOffset(now.AddMonths(6)) == Tbilisi.GetUtcOffset(now.AddMonths(6));
            }
        }

        // The wall-clock time Punch shows for a stored value: UTC values become server-local, others stay as they are.
        public static DateTime ToLocalWallClock(DateTime value)
        {
            var local = value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
            return DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        }

        public static string FormatDateTime(DateTime value)
        {
            return ToLocalWallClock(value).ToString(DateTimeFormat, CultureInfo.InvariantCulture);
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
