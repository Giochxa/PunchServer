using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public class AuditLogService
    {
        private readonly AuthDbContext _db;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ClientNetworkInfoService _clientNetworkInfoService;

        public AuditLogService(
            AuthDbContext db,
            UserManager<ApplicationUser> userManager,
            IHttpContextAccessor httpContextAccessor,
            ClientNetworkInfoService clientNetworkInfoService)
        {
            _db = db;
            _userManager = userManager;
            _httpContextAccessor = httpContextAccessor;
            _clientNetworkInfoService = clientNetworkInfoService;
        }

        public async Task LogAsync(ClaimsPrincipal actorPrincipal, string action, ApplicationUser targetUser, string details)
        {
            await LogAsync(actorPrincipal, action, targetUser.Id, targetUser.FullName, details);
        }

        public async Task LogAsync(ClaimsPrincipal actorPrincipal, string action, string targetUserId, string targetName, string details)
        {
            await EnsureAuditTableAsync();

            var actor = await _userManager.GetUserAsync(actorPrincipal);
            var httpContext = _httpContextAccessor.HttpContext;
            var hostName = await _clientNetworkInfoService.ResolveHostNameAsync(httpContext);

            _db.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUserId = actor?.Id ?? string.Empty,
                ActorName = actor?.FullName ?? actorPrincipal.Identity?.Name ?? string.Empty,
                Action = action,
                TargetUserId = targetUserId,
                TargetName = targetName,
                Details = details,
                IpAddress = _clientNetworkInfoService.FormatIpAddress(httpContext?.Connection.RemoteIpAddress?.ToString()),
                HostName = hostName
            });

            await _db.SaveChangesAsync();
        }

        private async Task EnsureAuditTableAsync()
        {
            await _db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "AuditLogs" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLogs" PRIMARY KEY AUTOINCREMENT,
                    "TimestampUtc" TEXT NOT NULL,
                    "ActorUserId" TEXT NOT NULL,
                    "ActorName" TEXT NOT NULL,
                    "Action" TEXT NOT NULL,
                    "TargetUserId" TEXT NOT NULL,
                    "TargetName" TEXT NOT NULL,
                    "Details" TEXT NOT NULL,
                    "IpAddress" TEXT NULL,
                    "HostName" TEXT NULL
                );
                """);
            await EnsureHostNameColumnAsync();
            await _db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_TimestampUtc"
                ON "AuditLogs" ("TimestampUtc");
                """);
            await _db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_Action"
                ON "AuditLogs" ("Action");
                """);
            await _db.Database.ExecuteSqlRawAsync("""
                UPDATE "AuditLogs"
                SET "IpAddress" = substr("IpAddress", 8)
                WHERE "IpAddress" LIKE '::ffff:%';
                """);
            await _db.Database.ExecuteSqlRawAsync("""
                UPDATE "AuditLogs"
                SET "IpAddress" = 'localhost'
                WHERE "IpAddress" IN ('::1', '127.0.0.1');
                """);
        }

        private async Task EnsureHostNameColumnAsync()
        {
            try
            {
                await _db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AuditLogs" ADD COLUMN "HostName" TEXT NULL;""");
            }
            catch
            {
            }
        }
    }
}
