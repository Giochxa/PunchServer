using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using System.Linq;
using System.Net;
using System.Net.Mail;

namespace PunchServerMVC.Services
{
    public static class KioskMailSender
    {
        public static bool MailSettingsAreUsable(AdministrationSettings settings)
        {
            return !string.IsNullOrWhiteSpace(settings.SmtpHost) &&
                   settings.SmtpPort > 0 &&
                   !string.IsNullOrWhiteSpace(settings.SmtpFromEmail);
        }

        public static string[] GetRecipientEmails(IRepository repo, AdministrationSettings settings)
        {
            var selectedIds = (settings.KioskOfflineNotificationRecipientEmployeeIds ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => int.TryParse(value, out var id) ? id : (int?)null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToHashSet();

            if (selectedIds.Count == 0)
                return Array.Empty<string>();

            return repo.GetEmployees()
                .Where(e => selectedIds.Contains(e.Id))
                .Select(e => e.Email)
                .Where(email => !string.IsNullOrWhiteSpace(email))
                .Select(email => email!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public static void SendOfflineEmail(AdministrationSettings settings, string[] recipients, KioskDevice device, DateTime nowUtc)
        {
            var displayName = GetDisplayName(device);
            SendMail(
                settings,
                recipients,
                $"Kiosk offline: {displayName}",
                "Kiosk appears to be offline.\n\n" +
                $"Name: {displayName}\n" +
                $"Reported name: {device.DeviceName}\n" +
                $"Device ID: {device.DeviceId}\n" +
                $"Last seen: {GetLastSeenUtc(device.LastSeenAtUtc).ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                $"Detected at: {nowUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                $"IP address: {device.LastIpAddress}\n" +
                $"Page: {device.CurrentPage}\n" +
                $"App version: {device.AppVersion}\n" +
                $"Last error: {device.LastError}");
        }

        public static void SendBackOnlineEmail(AdministrationSettings settings, string[] recipients, KioskDevice device, DateTime nowUtc)
        {
            var displayName = GetDisplayName(device);
            SendMail(
                settings,
                recipients,
                $"Kiosk back online: {displayName}",
                "Kiosk is back online.\n\n" +
                $"Name: {displayName}\n" +
                $"Reported name: {device.DeviceName}\n" +
                $"Device ID: {device.DeviceId}\n" +
                $"Last seen: {GetLastSeenUtc(device.LastSeenAtUtc).ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                $"Detected at: {nowUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                $"IP address: {device.LastIpAddress}\n" +
                $"Page: {device.CurrentPage}\n" +
                $"App version: {device.AppVersion}");
        }

        public static void SendTestEmail(AdministrationSettings settings, string[] recipients)
        {
            SendCustomEmail(settings, recipients, "PunchServer kiosk notification test", "This is a test email from PunchServer kiosk offline notification settings.");
        }

        public static void SendCustomEmail(AdministrationSettings settings, string[] recipients, string subject, string body)
        {
            SendMail(settings, recipients, subject, body);
        }

        public static string GetDisplayName(KioskDevice device)
        {
            return string.IsNullOrWhiteSpace(device.DisplayNameOverride)
                ? device.DeviceName
                : device.DisplayNameOverride.Trim();
        }

        public static DateTime GetLastSeenUtc(DateTime lastSeen)
        {
            return lastSeen.Kind switch
            {
                DateTimeKind.Utc => lastSeen,
                DateTimeKind.Local => lastSeen.ToUniversalTime(),
                _ => DateTime.SpecifyKind(lastSeen, DateTimeKind.Local).ToUniversalTime()
            };
        }

        private static void SendMail(AdministrationSettings settings, string[] recipients, string subject, string body)
        {
            using var message = new MailMessage
            {
                From = new MailAddress(settings.SmtpFromEmail!, string.IsNullOrWhiteSpace(settings.SmtpFromName) ? "PunchServer" : settings.SmtpFromName),
                Subject = subject,
                Body = body
            };

            foreach (var recipient in recipients)
                message.To.Add(recipient);

            using var client = new SmtpClient(settings.SmtpHost!, settings.SmtpPort)
            {
                EnableSsl = settings.SmtpEnableSsl
            };

            if (!string.IsNullOrWhiteSpace(settings.SmtpUsername))
                client.Credentials = new NetworkCredential(settings.SmtpUsername, settings.SmtpPassword ?? string.Empty);

            client.Send(message);
        }
    }
}
