using System;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public class UserSessionService
    {
        public const string SessionCookieName = "PunchServer.SessionId";

        private readonly AuthDbContext _db;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly UserManager<ApplicationUser> _userManager;

        public UserSessionService(
            AuthDbContext db,
            IHttpContextAccessor httpContextAccessor,
            UserManager<ApplicationUser> userManager)
        {
            _db = db;
            _httpContextAccessor = httpContextAccessor;
            _userManager = userManager;
        }

        public async Task StartSessionAsync(ApplicationUser user)
        {
            await EnsureUserSessionsTableAsync();

            var context = _httpContextAccessor.HttpContext;
            if (context == null)
                return;

            var now = DateTime.UtcNow;
            var session = new UserSession
            {
                Id = Guid.NewGuid().ToString("N"),
                UserId = user.Id,
                UserName = user.UserName ?? string.Empty,
                FullName = user.FullName,
                LoginTimeUtc = now,
                LastSeenUtc = now,
                IpAddress = FormatIpAddress(context.Connection.RemoteIpAddress?.ToString()),
                UserAgent = Truncate(context.Request.Headers.UserAgent.ToString(), 500)
            };

            _db.UserSessions.Add(session);
            await _db.SaveChangesAsync();
            SetSessionCookie(context, session.Id);
        }

        public async Task MarkCurrentSessionLoggedOutAsync()
        {
            await EnsureUserSessionsTableAsync();

            var context = _httpContextAccessor.HttpContext;
            var sessionId = context?.Request.Cookies[SessionCookieName];
            if (string.IsNullOrWhiteSpace(sessionId))
                return;

            var session = await _db.UserSessions.FindAsync(sessionId);
            if (session != null && session.LogoutTimeUtc == null)
            {
                session.LogoutTimeUtc = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }

            context?.Response.Cookies.Delete(SessionCookieName);
        }

        public async Task<bool> ValidateAndTouchCurrentSessionAsync(ClaimsPrincipal principal)
        {
            await EnsureUserSessionsTableAsync();

            var context = _httpContextAccessor.HttpContext;
            var userId = _userManager.GetUserId(principal);
            if (context == null || string.IsNullOrWhiteSpace(userId))
                return true;

            var sessionId = context.Request.Cookies[SessionCookieName];
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                var user = await _userManager.GetUserAsync(principal);
                if (user != null)
                    await StartSessionAsync(user);

                return true;
            }

            var session = await _db.UserSessions.FindAsync(sessionId);
            if (session == null || session.UserId != userId || session.IsRevoked || session.LogoutTimeUtc != null)
                return false;

            var now = DateTime.UtcNow;
            session.LastSeenUtc = now;
            session.IpAddress = FormatIpAddress(context.Connection.RemoteIpAddress?.ToString());
            session.UserAgent = Truncate(context.Request.Headers.UserAgent.ToString(), 500);
            await _db.SaveChangesAsync();
            return true;
        }

        public async Task RevokeSessionAsync(string sessionId, string revokedByUserId)
        {
            await EnsureUserSessionsTableAsync();

            var session = await _db.UserSessions.FindAsync(sessionId);
            if (session == null)
                return;

            var now = DateTime.UtcNow;
            session.IsRevoked = true;
            session.RevokedAtUtc = now;
            session.RevokedByUserId = revokedByUserId;
            session.LogoutTimeUtc ??= now;
            await _db.SaveChangesAsync();
        }

        public async Task EnsureUserSessionsTableAsync()
        {
            await _db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "UserSessions" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_UserSessions" PRIMARY KEY,
                    "UserId" TEXT NOT NULL,
                    "UserName" TEXT NOT NULL,
                    "FullName" TEXT NOT NULL,
                    "LoginTimeUtc" TEXT NOT NULL,
                    "LastSeenUtc" TEXT NOT NULL,
                    "LogoutTimeUtc" TEXT NULL,
                    "IsRevoked" INTEGER NOT NULL DEFAULT 0,
                    "RevokedAtUtc" TEXT NULL,
                    "RevokedByUserId" TEXT NULL,
                    "IpAddress" TEXT NULL,
                    "UserAgent" TEXT NULL
                );
                """);
            await _db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_UserSessions_UserId"
                ON "UserSessions" ("UserId");
                """);
            await _db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_UserSessions_LastSeenUtc"
                ON "UserSessions" ("LastSeenUtc");
                """);
        }

        private static void SetSessionCookie(HttpContext context, string sessionId)
        {
            context.Response.Cookies.Append(
                SessionCookieName,
                sessionId,
                new CookieOptions
                {
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = context.Request.IsHttps
                });
        }

        private static string? FormatIpAddress(string? ipAddress)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                return ipAddress;

            if (!IPAddress.TryParse(ipAddress, out var parsedIpAddress))
                return ipAddress;

            if (parsedIpAddress.IsIPv4MappedToIPv6)
                parsedIpAddress = parsedIpAddress.MapToIPv4();

            var normalizedIpAddress = parsedIpAddress.ToString();
            return normalizedIpAddress == "::1" || normalizedIpAddress == "127.0.0.1"
                ? "localhost"
                : normalizedIpAddress;
        }

        private static string? Truncate(string? value, int maxLength)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            return value.Length <= maxLength ? value : value[..maxLength];
        }
    }
}
