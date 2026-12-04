using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    [Authorize(Roles = AuthRoles.Admin)]
    public class AuditLogsController : Controller
    {
        private readonly AuthDbContext _db;

        public AuditLogsController(AuthDbContext db)
        {
            _db = db;
        }

        public async Task<IActionResult> Index(string? auditAction, string? search, DateTime? from, DateTime? to)
        {
            await EnsureAuditTableAsync();

            from ??= DateTime.Today;
            to ??= DateTime.Today;

            ViewBag.ActionFilter = auditAction ?? string.Empty;
            ViewBag.SearchFilter = search ?? string.Empty;
            ViewBag.FromFilter = from;
            ViewBag.ToFilter = to;
            var knownActions = new[]
            {
                "AddPunch",
                "EditPunch",
                "DeletePunch",
                "ChangeRole",
                "ChangeManagerDepartments",
                "ResetPassword"
            };
            var storedActions = await _db.AuditLogs
                .AsNoTracking()
                .Select(a => a.Action)
                .Distinct()
                .OrderBy(a => a)
                .ToListAsync();
            ViewBag.Actions = knownActions
                .Concat(storedActions)
                .Distinct()
                .OrderBy(a => a)
                .ToList();

            var logs = await AuditLogQueryService.GetFilteredLogsAsync(
                _db.AuditLogs.AsNoTracking(),
                auditAction,
                search,
                from,
                to);

            return View(logs);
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
            try
            {
                await _db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AuditLogs" ADD COLUMN "HostName" TEXT NULL;""");
            }
            catch
            {
            }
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
    }
}
