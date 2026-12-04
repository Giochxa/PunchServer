using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public class KioskOfflineNotificationWorker : BackgroundService
    {
        private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);
        private readonly IServiceProvider _services;

        public KioskOfflineNotificationWorker(IServiceProvider services)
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
                    await CheckKiosksAsync(repo);
                }
                catch
                {
                    // Keep the worker alive; notification errors should not stop the app.
                }

                await Task.Delay(CheckInterval, stoppingToken);
            }
        }

        private static async Task CheckKiosksAsync(IRepository repo)
        {
            var settings = repo.GetAdministrationSettings();
            var emailEnabled = settings.KioskOfflineMailNotificationEnabled && KioskMailSender.MailSettingsAreUsable(settings);
            var telegramEnabled = settings.KioskOfflineTelegramNotificationEnabled && KioskTelegramSender.TelegramSettingsAreUsable(settings);
            if (!emailEnabled && !telegramEnabled)
                return;

            var recipients = emailEnabled ? KioskMailSender.GetRecipientEmails(repo, settings) : Array.Empty<string>();
            if (emailEnabled && recipients.Length == 0)
                emailEnabled = false;

            if (!emailEnabled && !telegramEnabled)
                return;

            var nowUtc = DateTime.UtcNow;
            foreach (var device in repo.GetKioskDevices().Where(d => d.IsActive))
            {
                if (NotificationDecisionService.ShouldSendKioskOfflineNotification(device, settings, nowUtc))
                {
                    var notificationSent = false;
                    if (emailEnabled)
                    {
                        notificationSent |= SendOfflineEmail(repo, settings, recipients, device, nowUtc);
                    }

                    if (telegramEnabled)
                    {
                        notificationSent |= await SendOfflineTelegramAsync(repo, settings, device, nowUtc);
                    }

                    if (notificationSent)
                    {
                        device.OfflineNotificationActive = true;
                        device.LastOfflineNotificationSentAtUtc = nowUtc;
                        repo.UpsertKioskDevice(device);
                    }

                    continue;
                }

                if (!NotificationDecisionService.ShouldSendKioskBackOnlineNotification(device, settings, nowUtc))
                    continue;

                var backOnlineSent = false;
                if (emailEnabled)
                {
                    backOnlineSent |= SendBackOnlineEmail(repo, settings, recipients, device, nowUtc);
                }

                if (telegramEnabled)
                {
                    backOnlineSent |= await SendBackOnlineTelegramAsync(repo, settings, device, nowUtc);
                }

                if (backOnlineSent)
                {
                    device.OfflineNotificationActive = false;
                    repo.UpsertKioskDevice(device);
                }
            }
        }

        private static bool SendOfflineEmail(IRepository repo, AdministrationSettings settings, string[] recipients, KioskDevice device, DateTime nowUtc)
        {
            try
            {
                KioskMailSender.SendOfflineEmail(settings, recipients, device, nowUtc);
                AddNotificationLog(repo, device, "OfflineEmail", recipients, true, string.Empty, nowUtc);
                return true;
            }
            catch (Exception ex)
            {
                AddNotificationLog(repo, device, "OfflineEmail", recipients, false, ex.Message, nowUtc);
                return false;
            }
        }

        private static bool SendBackOnlineEmail(IRepository repo, AdministrationSettings settings, string[] recipients, KioskDevice device, DateTime nowUtc)
        {
            try
            {
                KioskMailSender.SendBackOnlineEmail(settings, recipients, device, nowUtc);
                AddNotificationLog(repo, device, "BackOnlineEmail", recipients, true, string.Empty, nowUtc);
                return true;
            }
            catch (Exception ex)
            {
                AddNotificationLog(repo, device, "BackOnlineEmail", recipients, false, ex.Message, nowUtc);
                return false;
            }
        }

        private static async Task<bool> SendOfflineTelegramAsync(IRepository repo, AdministrationSettings settings, KioskDevice device, DateTime nowUtc)
        {
            var chatIds = KioskTelegramSender.GetChatIds(settings);
            try
            {
                await KioskTelegramSender.SendOfflineMessageAsync(settings, device, nowUtc);
                AddNotificationLog(repo, device, "OfflineTelegram", chatIds, true, string.Empty, nowUtc);
                return true;
            }
            catch (Exception ex)
            {
                AddNotificationLog(repo, device, "OfflineTelegram", chatIds, false, ex.Message, nowUtc);
                return false;
            }
        }

        private static async Task<bool> SendBackOnlineTelegramAsync(IRepository repo, AdministrationSettings settings, KioskDevice device, DateTime nowUtc)
        {
            var chatIds = KioskTelegramSender.GetChatIds(settings);
            try
            {
                await KioskTelegramSender.SendBackOnlineMessageAsync(settings, device, nowUtc);
                AddNotificationLog(repo, device, "BackOnlineTelegram", chatIds, true, string.Empty, nowUtc);
                return true;
            }
            catch (Exception ex)
            {
                AddNotificationLog(repo, device, "BackOnlineTelegram", chatIds, false, ex.Message, nowUtc);
                return false;
            }
        }

        private static void AddNotificationLog(
            IRepository repo,
            KioskDevice device,
            string eventType,
            string[] recipients,
            bool success,
            string error,
            DateTime nowUtc)
        {
            repo.AddKioskNotificationLog(new KioskNotificationLog
            {
                TimestampUtc = nowUtc,
                DeviceId = device.DeviceId,
                DeviceName = KioskMailSender.GetDisplayName(device),
                EventType = eventType,
                Recipients = string.Join(", ", recipients),
                Success = success,
                Error = error ?? string.Empty
            });
        }
    }
}
