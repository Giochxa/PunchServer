using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace PunchServerMVC.Controllers
{
    [AllowAnonymous]
    [ApiController]
    [Route("api/kiosk")]
    public class KioskController : ControllerBase
    {
        private readonly IRepository _repo;
        private readonly IWebHostEnvironment _env;

        public KioskController(IRepository repo, IWebHostEnvironment env)
        {
            _repo = repo;
            _env = env;
        }

        [HttpPost("heartbeat")]
        public IActionResult Heartbeat([FromBody] KioskHeartbeatRequest request)
        {
            var deviceId = (request.DeviceId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(deviceId))
                return BadRequest(new { message = "deviceId is required" });

            var existing = _repo.GetKioskDeviceByDeviceId(deviceId);
            var device = existing ?? new KioskDevice
            {
                DeviceId = deviceId,
                CreatedAtUtc = DateTime.UtcNow
            };

            var requestedDeviceName = request.DeviceName
                ?? request.Name
                ?? request.DeviceNameSnakeCase
                ?? request.DeviceModel;
            device.DeviceName = NormalizeText(requestedDeviceName, device.DeviceName, deviceId);
            device.LastSeenAtUtc = DateTime.UtcNow;
            device.LastIpAddress = NormalizeIpAddress(HttpContext.Connection.RemoteIpAddress?.ToString());
            device.UserAgent = Request.Headers.UserAgent.ToString();
            device.AppVersion = NormalizeText(request.AppVersion, device.AppVersion);
            device.CurrentPage = NormalizeText(request.CurrentPage, device.CurrentPage);
            device.LastError = NormalizeText(request.LastError, string.Empty);

            _repo.UpsertKioskDevice(device);

            return Ok(new
            {
                status = "ok",
                serverTime = DateTime.UtcNow,
                deviceId = device.DeviceId,
                receivedDeviceName = requestedDeviceName,
                savedDeviceName = device.DeviceName
            });
        }

        [HttpGet("settings")]
        public IActionResult GetSettings()
        {
            var settings = _repo.GetAdministrationSettings();
            var today = DateTime.Today;
            var holiday = _repo.GetHolidaysInRange(today, today)
                .Where(h => h.KioskNoteActive)
                .OrderBy(h => h.Date)
                .FirstOrDefault();

            if (holiday != null)
            {
                return Ok(new
                {
                    idleNote = holiday.KioskIdleNote,
                    idleSubText = holiday.KioskIdleSubText,
                    backgroundColor = NormalizeColor(holiday.KioskBackgroundColor, "#1c1c1c"),
                    textColor = NormalizeColor(holiday.KioskTextColor, "#ffffff"),
                    subTextColor = NormalizeColor(holiday.KioskSubTextColor, "#c1c1c1"),
                    idleNoteFontFamily = NormalizeFontFamily(holiday.KioskIdleNoteFontFamily),
                    idleNoteFontSize = NormalizeFontSize(holiday.KioskIdleNoteFontSize, 45),
                    idleNoteTextStyle = NormalizeTextStyle(holiday.KioskIdleNoteTextStyle, "Bold,Italic"),
                    idleNoteFontAttributes = NormalizeTextStyle(holiday.KioskIdleNoteTextStyle, "Bold,Italic"),
                    idleSubTextFontFamily = NormalizeFontFamily(holiday.KioskIdleSubTextFontFamily),
                    idleSubTextFontSize = NormalizeFontSize(holiday.KioskIdleSubTextFontSize, 25),
                    idleSubTextTextStyle = NormalizeTextStyle(holiday.KioskIdleSubTextTextStyle),
                    idleSubTextFontAttributes = NormalizeTextStyle(holiday.KioskIdleSubTextTextStyle),
                    idleNoteImageUrl = GetImageDataUrl(holiday.KioskIdleNoteImageUrl)
                });
            }

            return Ok(new
            {
                idleNote = settings.KioskIdleNote,
                idleSubText = settings.KioskIdleSubText,
                backgroundColor = NormalizeColor(settings.KioskBackgroundColor, "#1c1c1c"),
                textColor = NormalizeColor(settings.KioskTextColor, "#ffffff"),
                subTextColor = NormalizeColor(settings.KioskSubTextColor, "#c1c1c1"),
                idleNoteFontFamily = NormalizeFontFamily(settings.KioskIdleNoteFontFamily),
                idleNoteFontSize = NormalizeFontSize(settings.KioskIdleNoteFontSize, 34),
                idleNoteTextStyle = NormalizeTextStyle(settings.KioskIdleNoteTextStyle),
                idleNoteFontAttributes = NormalizeTextStyle(settings.KioskIdleNoteTextStyle),
                idleSubTextFontFamily = NormalizeFontFamily(settings.KioskIdleSubTextFontFamily),
                idleSubTextFontSize = NormalizeFontSize(settings.KioskIdleSubTextFontSize, 14),
                idleSubTextTextStyle = NormalizeTextStyle(settings.KioskIdleSubTextTextStyle),
                idleSubTextFontAttributes = NormalizeTextStyle(settings.KioskIdleSubTextTextStyle),
                idleNoteImageUrl = GetImageDataUrl(settings.KioskIdleNoteImageUrl)
            });
        }

        private static string NormalizeColor(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            var color = value.Trim();
            if (color.Length != 7 || color[0] != '#')
                return fallback;

            for (var i = 1; i < color.Length; i++)
            {
                if (!Uri.IsHexDigit(color[i]))
                    return fallback;
            }

            return color.ToLowerInvariant();
        }

        private static string NormalizeText(string? value, string? fallback, string defaultValue = "")
        {
            var text = string.IsNullOrWhiteSpace(value) ? fallback ?? defaultValue : value.Trim();
            return text.Length > 300 ? text.Substring(0, 300) : text;
        }

        private static string NormalizeIpAddress(string? ipAddress)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                return string.Empty;

            var normalized = ipAddress.Trim();
            var scopeIndex = normalized.IndexOf('%');
            if (scopeIndex >= 0)
                normalized = normalized.Substring(0, scopeIndex);

            return normalized.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)
                ? normalized.Substring("::ffff:".Length)
                : normalized;
        }

        private static string NormalizeFontFamily(string? value)
        {
            return value is "Default" or "Arial" or "Segoe UI" or "Tahoma" or "Verdana" or "Georgia" or "Times New Roman" or "Courier New"
                ? value
                : "Default";
        }

        private static int NormalizeFontSize(int value, int fallback)
        {
            return value >= 8 && value <= 160 ? value : fallback;
        }

        private static string NormalizeTextStyle(string? value, string fallback = "None")
        {
            return value switch
            {
                "None" or "Bold" or "Italic" or "Bold,Italic" => value,
                "normal" => "None",
                "bold" => "Bold",
                "italic" => "Italic",
                "boldItalic" => "Bold,Italic",
                _ => fallback
            };
        }

        private string? GetImageDataUrl(string? imageUrl)
        {
            if (string.IsNullOrWhiteSpace(imageUrl))
                return null;

            var relativePath = imageUrl.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
            var webRoot = Path.GetFullPath(_env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot"));
            var imagePath = Path.GetFullPath(Path.Combine(webRoot, relativePath));

            if (!imagePath.StartsWith(webRoot, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(imagePath))
                return null;

            var bytes = System.IO.File.ReadAllBytes(imagePath);
            return $"data:{GetImageContentType(imagePath)};base64,{Convert.ToBase64String(bytes)}";
        }

        private static string GetImageContentType(string path)
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".svg" => "image/svg+xml",
                _ => "image/png"
            };
        }
    }

    public class KioskHeartbeatRequest
    {
        public string? DeviceId { get; set; }
        public string? DeviceName { get; set; }
        public string? Name { get; set; }
        public string? DeviceModel { get; set; }
        [JsonPropertyName("device_name")]
        public string? DeviceNameSnakeCase { get; set; }
        public string? AppVersion { get; set; }
        public string? CurrentPage { get; set; }
        public string? LastError { get; set; }
    }
}
