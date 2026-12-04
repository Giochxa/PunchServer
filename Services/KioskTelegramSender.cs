using PunchServerMVC.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public static class KioskTelegramSender
    {
        private static readonly HttpClient HttpClient = new();

        public static bool TelegramSettingsAreUsable(AdministrationSettings settings)
        {
            return !string.IsNullOrWhiteSpace(settings.TelegramBotToken) &&
                   GetChatIds(settings).Length > 0;
        }

        public static string[] GetChatIds(AdministrationSettings settings)
        {
            return (settings.TelegramChatIds ?? string.Empty)
                .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public static Task SendOfflineMessageAsync(AdministrationSettings settings, KioskDevice device, DateTime nowUtc)
        {
            var displayName = KioskMailSender.GetDisplayName(device);
            var message = "Kiosk appears to be offline.\n\n" +
                          $"Name: {displayName}\n" +
                          $"Device ID: {device.DeviceId}\n" +
                          $"Last seen: {KioskMailSender.GetLastSeenUtc(device.LastSeenAtUtc).ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                          $"Detected at: {nowUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                          $"IP address: {device.LastIpAddress}\n" +
                          $"Page: {device.CurrentPage}\n" +
                          $"App version: {device.AppVersion}\n" +
                          $"Last error: {device.LastError}";

            return SendMessageAsync(settings, message);
        }

        public static Task SendBackOnlineMessageAsync(AdministrationSettings settings, KioskDevice device, DateTime nowUtc)
        {
            var displayName = KioskMailSender.GetDisplayName(device);
            var message = "Kiosk is back online.\n\n" +
                          $"Name: {displayName}\n" +
                          $"Device ID: {device.DeviceId}\n" +
                          $"Last seen: {KioskMailSender.GetLastSeenUtc(device.LastSeenAtUtc).ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                          $"Detected at: {nowUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                          $"IP address: {device.LastIpAddress}\n" +
                          $"Page: {device.CurrentPage}\n" +
                          $"App version: {device.AppVersion}";

            return SendMessageAsync(settings, message);
        }

        public static Task SendTestMessageAsync(AdministrationSettings settings)
        {
            return SendMessageAsync(settings, "This is a test Telegram notification from PunchServer.");
        }

        public static Task SendCustomMessageAsync(AdministrationSettings settings, string text)
        {
            return SendMessageAsync(settings, text);
        }

        public static async Task SendMessageToChatAsync(AdministrationSettings settings, string chatId, string text)
        {
            var token = settings.TelegramBotToken?.Trim();
            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("Telegram bot token is required.");

            using var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("chat_id", chatId),
                new KeyValuePair<string, string>("text", text)
            });

            var response = await HttpClient.PostAsync($"https://api.telegram.org/bot{token}/sendMessage", content);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Telegram send failed for chat {chatId}: {(int)response.StatusCode} {body}");
            }
        }

        private static async Task SendMessageAsync(AdministrationSettings settings, string text)
        {
            var token = settings.TelegramBotToken?.Trim();
            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("Telegram bot token is required.");

            foreach (var chatId in GetChatIds(settings))
            {
                await SendMessageToChatAsync(settings, chatId, text);
            }
        }
    }
}
