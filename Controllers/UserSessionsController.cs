using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    [Authorize(Roles = AuthRoles.Admin)]
    public class UserSessionsController : Controller
    {
        private readonly AuthDbContext _db;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly UserSessionService _userSessionService;
        private readonly IStringLocalizer<SharedResource> _localizer;

        public UserSessionsController(
            AuthDbContext db,
            UserManager<ApplicationUser> userManager,
            UserSessionService userSessionService,
            IStringLocalizer<SharedResource> localizer)
        {
            _db = db;
            _userManager = userManager;
            _userSessionService = userSessionService;
            _localizer = localizer;
        }

        public async Task<IActionResult> Index(string? employee, string? status = "online", DateTime? date = null)
        {
            await _userSessionService.EnsureUserSessionsTableAsync();

            var now = DateTime.UtcNow;
            var selectedDate = date?.Date ?? DateTime.Today;
            var fromUtc = selectedDate.ToUniversalTime();
            var toUtc = selectedDate.AddDays(1).ToUniversalTime();
            var normalizedStatus = string.IsNullOrWhiteSpace(status) ? "online" : status.Trim().ToLowerInvariant();
            var currentSessionId = Request.Cookies[UserSessionService.SessionCookieName];
            var query = _db.UserSessions
                .AsNoTracking()
                .Where(s => !s.IsRevoked
                    && s.LogoutTimeUtc == null
                    && s.LastSeenUtc >= fromUtc
                    && s.LastSeenUtc < toUtc);

            if (!string.IsNullOrWhiteSpace(employee))
            {
                var employeeFilter = employee.Trim();
                query = query.Where(s =>
                    s.FullName.Contains(employeeFilter) ||
                    s.UserName.Contains(employeeFilter));
            }

            if (normalizedStatus == "online")
            {
                query = query.Where(s => s.LastSeenUtc >= now.AddMinutes(-5));
            }
            else if (normalizedStatus == "idle")
            {
                query = query.Where(s => s.LastSeenUtc < now.AddMinutes(-5) && s.LastSeenUtc >= now.AddMinutes(-30));
            }
            else if (normalizedStatus != "all")
            {
                normalizedStatus = "online";
                query = query.Where(s => s.LastSeenUtc >= now.AddMinutes(-5));
            }

            var sessions = await query
                .OrderByDescending(s => s.LastSeenUtc)
                .ToListAsync();

            var model = sessions.Select(s => new ActiveSessionViewModel
            {
                SessionId = s.Id,
                UserId = s.UserId,
                UserName = s.UserName,
                FullName = s.FullName,
                LoginTime = s.LoginTimeUtc.ToLocalTime(),
                LastSeen = s.LastSeenUtc.ToLocalTime(),
                Status = s.LastSeenUtc >= now.AddMinutes(-5) ? _localizer["Online"].Value : _localizer["Idle"].Value,
                IpAddress = s.IpAddress,
                UserAgent = s.UserAgent,
                DeviceDisplay = FormatDevice(s.UserAgent),
                IsCurrentSession = s.Id == currentSessionId
            }).ToList();

            ViewBag.EmployeeFilter = employee ?? string.Empty;
            ViewBag.StatusFilter = normalizedStatus;
            ViewBag.DateFilter = selectedDate;
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Revoke(string sessionId)
        {
            var actor = await _userManager.GetUserAsync(User);
            var currentSessionId = Request.Cookies[UserSessionService.SessionCookieName];
            if (string.Equals(sessionId, currentSessionId, StringComparison.Ordinal))
            {
                TempData["Error"] = _localizer["CannotLogoutCurrentSession"].Value;
                return RedirectToAction(nameof(Index));
            }

            await _userSessionService.RevokeSessionAsync(sessionId, actor?.Id ?? string.Empty);
            TempData["Success"] = _localizer["UserSessionLoggedOut"].Value;
            return RedirectToAction(nameof(Index));
        }

        private static string FormatDevice(string? userAgent)
        {
            if (string.IsNullOrWhiteSpace(userAgent))
                return "-";

            var browser = "Browser";
            var browserVersion = string.Empty;
            var browserMarkers = new[]
            {
                ("Edg/", "Edge"),
                ("OPR/", "Opera"),
                ("Chrome/", "Chrome"),
                ("Firefox/", "Firefox"),
                ("Version/", "Safari")
            };

            foreach (var (marker, name) in browserMarkers)
            {
                var version = ReadVersion(userAgent, marker);
                if (!string.IsNullOrWhiteSpace(version))
                {
                    browser = name;
                    browserVersion = version;
                    break;
                }
            }

            var os = userAgent.Contains("Windows NT 10.0", StringComparison.OrdinalIgnoreCase)
                ? "Windows 10/11"
                : userAgent.Contains("Windows", StringComparison.OrdinalIgnoreCase)
                    ? "Windows"
                    : userAgent.Contains("Mac OS X", StringComparison.OrdinalIgnoreCase)
                        ? "macOS"
                        : userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase)
                            ? "Android"
                            : userAgent.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || userAgent.Contains("iPad", StringComparison.OrdinalIgnoreCase)
                                ? "iOS"
                                : userAgent.Contains("Linux", StringComparison.OrdinalIgnoreCase)
                                    ? "Linux"
                                    : "Unknown OS";

            return string.IsNullOrWhiteSpace(browserVersion)
                ? $"{browser} on {os}"
                : $"{browser} {browserVersion} on {os}";
        }

        private static string ReadVersion(string text, string marker)
        {
            var index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return string.Empty;

            var start = index + marker.Length;
            var end = start;
            while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '.'))
                end++;

            var fullVersion = text[start..end];
            var majorVersionEnd = fullVersion.IndexOf('.');
            return majorVersionEnd > 0 ? fullVersion[..majorVersionEnd] : fullVersion;
        }
    }
}
