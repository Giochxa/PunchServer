using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public class SystemAlertWorker : BackgroundService
    {
        private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);
        private readonly IServiceProvider _services;

        public SystemAlertWorker(IServiceProvider services)
        {
            _services = services;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var repo = scope.ServiceProvider.GetRequiredService<IRepository>();
                    await CheckAsync(repo);
                }
                catch
                {
                    // Keep system alert monitoring alive.
                }

                await Task.Delay(CheckInterval, stoppingToken);
            }
        }

        private static async Task CheckAsync(IRepository repo)
        {
            var settings = repo.GetAdministrationSettings();
            var changed = false;

            if (settings.BackupOverdueNotificationEnabled && BackupIsOverdue(settings) && CanRepeat(settings.LastBackupOverdueAlertAt, settings))
            {
                var message = "Clockit alert: backup is overdue.\n\n" +
                              $"Configured backup time: {settings.DailyBackupTimeCheck?.ToString(@"hh\:mm") ?? "-"}\n" +
                              $"Last backup: {settings.LastDatabaseBackupRunAt?.ToString("dd.MM.yyyy HH:mm:ss") ?? "Never"}\n" +
                              $"Detected at: {DateTime.Now:dd.MM.yyyy HH:mm:ss}";
                await SendSystemAlertAsync(repo, settings, "BackupOverdue", "Clockit backup overdue", message);
                settings.LastBackupOverdueAlertAt = DateTime.Now;
                changed = true;
            }

            if (settings.DiskLowNotificationEnabled && DiskIsLow(settings, out var diskMessage) && CanRepeat(settings.LastDiskLowAlertAt, settings))
            {
                var message = "Clockit alert: disk space is low.\n\n" +
                              diskMessage + "\n" +
                              $"Detected at: {DateTime.Now:dd.MM.yyyy HH:mm:ss}";
                await SendSystemAlertAsync(repo, settings, "DiskLow", "Clockit disk space low", message);
                settings.LastDiskLowAlertAt = DateTime.Now;
                changed = true;
            }

            if (changed)
                repo.SaveAdministrationSettings(settings);
        }

        public static bool BackupIsOverdue(AdministrationSettings settings)
        {
            return NotificationDecisionService.BackupIsOverdue(settings, DateTime.Now);
        }

        public static bool DiskIsLow(AdministrationSettings settings, out string message)
        {
            message = string.Empty;
            var root = Path.GetPathRoot(AppContext.BaseDirectory);
            if (string.IsNullOrWhiteSpace(root))
                return false;

            var drive = new DriveInfo(root);
            var thresholdGb = Math.Max(1, settings.DiskLowThresholdGb);
            var freeGb = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
            message = $"Drive: {drive.Name}\nFree: {freeGb:0.##} GB\nThreshold: {thresholdGb} GB";
            return freeGb <= thresholdGb;
        }

        private static bool CanRepeat(DateTime? lastAlertAt, AdministrationSettings settings)
        {
            return NotificationDecisionService.CanSendRepeatedAlert(lastAlertAt, settings, DateTime.Now);
        }

        private static async Task SendSystemAlertAsync(IRepository repo, AdministrationSettings settings, string eventType, string subject, string message)
        {
            if (settings.SystemAlertEmailNotificationEnabled && KioskMailSender.MailSettingsAreUsable(settings))
            {
                var recipients = KioskMailSender.GetRecipientEmails(repo, settings);
                if (recipients.Length > 0)
                {
                    try
                    {
                        KioskMailSender.SendCustomEmail(settings, recipients, subject, message);
                        AddLog(repo, eventType + "Email", recipients, true, string.Empty);
                    }
                    catch (Exception ex)
                    {
                        AddLog(repo, eventType + "Email", recipients, false, ex.Message);
                    }
                }
            }

            if (settings.SystemAlertTelegramNotificationEnabled && KioskTelegramSender.TelegramSettingsAreUsable(settings))
            {
                var chatIds = KioskTelegramSender.GetChatIds(settings);
                try
                {
                    await KioskTelegramSender.SendCustomMessageAsync(settings, message);
                    AddLog(repo, eventType + "Telegram", chatIds, true, string.Empty);
                }
                catch (Exception ex)
                {
                    AddLog(repo, eventType + "Telegram", chatIds, false, ex.Message);
                }
            }
        }

        private static void AddLog(IRepository repo, string eventType, string[] recipients, bool success, string error)
        {
            repo.AddKioskNotificationLog(new KioskNotificationLog
            {
                TimestampUtc = DateTime.UtcNow,
                DeviceName = "System alerts",
                EventType = eventType,
                Recipients = string.Join(", ", recipients),
                Success = success,
                Error = error ?? string.Empty
            });
        }
    }
}
