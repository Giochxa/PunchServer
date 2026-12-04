using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public class TelegramCommandWorker : BackgroundService
    {
        private static readonly HttpClient HttpClient = new();
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
        private readonly IServiceProvider _services;

        public TelegramCommandWorker(IServiceProvider services)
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
                    await PollAsync(repo, stoppingToken);
                }
                catch
                {
                    // Keep polling alive; command failures should not stop the app.
                }

                await Task.Delay(PollInterval, stoppingToken);
            }
        }

        private static async Task PollAsync(IRepository repo, CancellationToken stoppingToken)
        {
            var settings = repo.GetAdministrationSettings();
            if (!settings.TelegramBotCommandsEnabled || string.IsNullOrWhiteSpace(settings.TelegramBotToken))
                return;

            var token = settings.TelegramBotToken!.Trim();
            var allowedChatIds = KioskTelegramSender.GetChatIds(settings).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var offset = settings.TelegramLastUpdateId > 0 ? settings.TelegramLastUpdateId + 1 : 0;
            var url = $"https://api.telegram.org/bot{token}/getUpdates?timeout=0&offset={offset}";
            using var response = await HttpClient.GetAsync(url, stoppingToken);
            if (!response.IsSuccessStatusCode)
                return;

            await using var stream = await response.Content.ReadAsStreamAsync(stoppingToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: stoppingToken);
            if (!document.RootElement.TryGetProperty("ok", out var okElement) || !okElement.GetBoolean())
                return;

            if (!document.RootElement.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Array)
                return;

            foreach (var update in results.EnumerateArray())
            {
                var updateId = update.TryGetProperty("update_id", out var updateIdElement)
                    ? updateIdElement.GetInt64()
                    : 0;
                if (updateId > settings.TelegramLastUpdateId)
                    settings.TelegramLastUpdateId = updateId;

                if (!TryReadMessage(update, out var chatRequest, out var text))
                    continue;

                var chatId = chatRequest.ChatId;
                chatRequest.IsApproved = allowedChatIds.Contains(chatId);
                chatRequest.LastMessage = text;
                chatRequest.LastSeenAtUtc = DateTime.UtcNow;
                repo.UpsertTelegramChatRequest(chatRequest);

                if (!allowedChatIds.Contains(chatId))
                {
                    if (IsStartOrHelp(text))
                    {
                        await KioskTelegramSender.SendMessageToChatAsync(
                            settings,
                            chatId,
                            "Request received. Waiting for administrator approval in Clockit.");
                    }
                    continue;
                }

                var reply = BuildReply(repo, settings, text);
                if (!string.IsNullOrWhiteSpace(reply))
                    await KioskTelegramSender.SendMessageToChatAsync(settings, chatId, reply);
            }

            repo.SaveAdministrationSettings(settings);
        }

        private static bool TryReadMessage(JsonElement update, out TelegramChatRequest chatRequest, out string text)
        {
            chatRequest = new TelegramChatRequest();
            text = string.Empty;

            if (!update.TryGetProperty("message", out var message))
                return false;

            if (!message.TryGetProperty("text", out var textElement))
                return false;

            if (!message.TryGetProperty("chat", out var chat) || !chat.TryGetProperty("id", out var chatIdElement))
                return false;

            text = textElement.GetString()?.Trim() ?? string.Empty;
            var chatId = chatIdElement.ValueKind == JsonValueKind.String
                ? chatIdElement.GetString() ?? string.Empty
                : chatIdElement.GetInt64().ToString();

            chatRequest = new TelegramChatRequest
            {
                ChatId = chatId,
                ChatType = TryGetString(chat, "type"),
                Username = TryGetString(chat, "username"),
                FirstName = TryGetString(chat, "first_name"),
                LastName = TryGetString(chat, "last_name"),
                Title = TryGetString(chat, "title")
            };

            return !string.IsNullOrWhiteSpace(chatRequest.ChatId) && !string.IsNullOrWhiteSpace(text);
        }

        private static string TryGetString(JsonElement element, string propertyName)
        {
            return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
                ? property.GetString()?.Trim() ?? string.Empty
                : string.Empty;
        }

        private static bool IsStartOrHelp(string text)
        {
            var command = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Split('@').FirstOrDefault()?.ToLowerInvariant();
            return command is "/start" or "/help";
        }

        private static string BuildReply(IRepository repo, AdministrationSettings settings, string text)
        {
            var command = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Split('@').FirstOrDefault()?.ToLowerInvariant();
            return command switch
            {
                "/start" => BuildHelp(),
                "/help" => BuildHelp(),
                "/status" => BuildStatus(repo, settings),
                "/alerts" => BuildAlerts(settings),
                "/kiosks" => BuildKiosks(repo, settings),
                "/backup" => BuildBackup(settings),
                _ => string.Empty
            };
        }

        private static string BuildHelp()
        {
            return "Clockit bot commands:\n" +
                   "/status - App, kiosks, backup, disk\n" +
                   "/alerts - Current alerts\n" +
                   "/kiosks - Kiosk status\n" +
                   "/backup - Last backup\n" +
                   "/help - Commands";
        }

        private static string BuildStatus(IRepository repo, AdministrationSettings settings)
        {
            var kioskSummary = GetKioskSummary(repo, settings);
            var backup = BuildBackup(settings);
            var disk = GetDiskSummary();

            return "Clockit status:\n" +
                   "App: online\n" +
                   $"Kiosks: {kioskSummary.Online}/{kioskSummary.Total} online, {kioskSummary.Delayed} delayed, {kioskSummary.Offline} offline, {kioskSummary.Inactive} inactive\n" +
                   $"{backup}\n" +
                   $"Disk: {disk}";
        }

        private static string BuildKiosks(IRepository repo, AdministrationSettings settings)
        {
            var nowLocal = DateTime.Now;
            var offlineThresholdMinutes = Math.Max(1, settings.KioskOfflineThresholdMinutes);
            var delayedThresholdMinutes = Math.Min(2, offlineThresholdMinutes);
            var devices = repo.GetKioskDevices()
                .OrderBy(d => string.IsNullOrWhiteSpace(d.DisplayNameOverride) ? d.DeviceName : d.DisplayNameOverride)
                .ThenBy(d => d.DeviceId)
                .ToList();

            if (devices.Count == 0)
                return "No kiosks registered.";

            var lines = devices.Select(device =>
            {
                var name = KioskMailSender.GetDisplayName(device);
                if (!device.IsActive)
                    return $"{name}: inactive";

                var lastSeenLocal = device.LastSeenAtUtc.Kind == DateTimeKind.Utc
                    ? device.LastSeenAtUtc.ToLocalTime()
                    : device.LastSeenAtUtc;
                var age = nowLocal - lastSeenLocal;
                var status = age.TotalMinutes <= delayedThresholdMinutes
                    ? "online"
                    : age.TotalMinutes <= offlineThresholdMinutes
                        ? "delayed"
                        : "offline";
                return $"{name}: {status}, last seen {lastSeenLocal:dd.MM.yyyy HH:mm:ss}";
            });

            return "Kiosks:\n" + string.Join("\n", lines);
        }

        private static string BuildBackup(AdministrationSettings settings)
        {
            return "Last backup: " + (settings.LastDatabaseBackupRunAt?.ToString("dd.MM.yyyy HH:mm:ss") ?? "Never");
        }

        private static string BuildAlerts(AdministrationSettings settings)
        {
            var alerts = new List<string>();
            if (SystemAlertWorker.BackupIsOverdue(settings))
                alerts.Add("Backup overdue");

            if (SystemAlertWorker.DiskIsLow(settings, out var diskMessage))
                alerts.Add("Disk low: " + diskMessage.Replace("\n", ", "));

            if (alerts.Count == 0)
                return "Current alerts: none";

            return "Current alerts:\n" + string.Join("\n", alerts.Select(a => "- " + a));
        }

        private static (int Online, int Delayed, int Offline, int Inactive, int Total) GetKioskSummary(IRepository repo, AdministrationSettings settings)
        {
            var nowLocal = DateTime.Now;
            var offlineThresholdMinutes = Math.Max(1, settings.KioskOfflineThresholdMinutes);
            var delayedThresholdMinutes = Math.Min(2, offlineThresholdMinutes);
            var online = 0;
            var delayed = 0;
            var offline = 0;
            var inactive = 0;

            foreach (var device in repo.GetKioskDevices())
            {
                if (!device.IsActive)
                {
                    inactive++;
                    continue;
                }

                var lastSeenLocal = device.LastSeenAtUtc.Kind == DateTimeKind.Utc
                    ? device.LastSeenAtUtc.ToLocalTime()
                    : device.LastSeenAtUtc;
                var age = nowLocal - lastSeenLocal;
                if (age.TotalMinutes <= delayedThresholdMinutes)
                    online++;
                else if (age.TotalMinutes <= offlineThresholdMinutes)
                    delayed++;
                else
                    offline++;
            }

            return (online, delayed, offline, inactive, online + delayed + offline);
        }

        private static string GetDiskSummary()
        {
            var root = Path.GetPathRoot(AppContext.BaseDirectory);
            if (string.IsNullOrWhiteSpace(root))
                return "-";

            var drive = new DriveInfo(root);
            return $"{FormatBytes(drive.AvailableFreeSpace)} free / {FormatBytes(drive.TotalSize)}";
        }

        private static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            var size = (double)Math.Max(0, bytes);
            var unit = 0;
            while (size >= 1024 && unit < units.Length - 1)
            {
                size /= 1024;
                unit++;
            }

            return $"{size:0.##} {units[unit]}";
        }
    }
}
