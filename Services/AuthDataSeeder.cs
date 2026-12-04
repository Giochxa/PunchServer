using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public static class AuthDataSeeder
    {
        public static async Task SeedAsync(IServiceProvider services)
        {
            using var scope = services.CreateScope();
            var scopedServices = scope.ServiceProvider;
            var db = scopedServices.GetRequiredService<AuthDbContext>();
            var sync = scopedServices.GetRequiredService<EmployeeUserSyncService>();
            var userManager = scopedServices.GetRequiredService<UserManager<ApplicationUser>>();
            var configuration = scopedServices.GetRequiredService<IConfiguration>();
            var logger = scopedServices.GetRequiredService<ILoggerFactory>().CreateLogger("AuthDataSeeder");

            await db.Database.EnsureCreatedAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "ManagerDepartmentAccesses" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_ManagerDepartmentAccesses" PRIMARY KEY AUTOINCREMENT,
                    "UserId" TEXT NOT NULL,
                    "DepartmentId" INTEGER NOT NULL
                );
                """);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_ManagerDepartmentAccesses_UserId_DepartmentId"
                ON "ManagerDepartmentAccesses" ("UserId", "DepartmentId");
                """);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "ManagerSubDepartmentAccesses" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_ManagerSubDepartmentAccesses" PRIMARY KEY AUTOINCREMENT,
                    "UserId" TEXT NOT NULL,
                    "SubDepartmentId" INTEGER NOT NULL
                );
                """);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_ManagerSubDepartmentAccesses_UserId_SubDepartmentId"
                ON "ManagerSubDepartmentAccesses" ("UserId", "SubDepartmentId");
                """);
            await db.Database.ExecuteSqlRawAsync("""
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
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AuditLogs" ADD COLUMN "HostName" TEXT NULL;""");
            }
            catch
            {
            }
            await db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_TimestampUtc"
                ON "AuditLogs" ("TimestampUtc");
                """);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_Action"
                ON "AuditLogs" ("Action");
                """);
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE "AuditLogs"
                SET "IpAddress" = substr("IpAddress", 8)
                WHERE "IpAddress" LIKE '::ffff:%';
                """);
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE "AuditLogs"
                SET "IpAddress" = 'localhost'
                WHERE "IpAddress" IN ('::1', '127.0.0.1');
                """);
            await db.Database.ExecuteSqlRawAsync("""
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
            await db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_UserSessions_UserId"
                ON "UserSessions" ("UserId");
                """);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_UserSessions_LastSeenUtc"
                ON "UserSessions" ("LastSeenUtc");
                """);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "NotificationViewStates" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_NotificationViewStates" PRIMARY KEY AUTOINCREMENT,
                    "UserId" TEXT NOT NULL,
                    "Scope" TEXT NOT NULL,
                    "Signature" TEXT NOT NULL,
                    "ViewedAtUtc" TEXT NOT NULL
                );
                """);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_NotificationViewStates_UserId_Scope"
                ON "NotificationViewStates" ("UserId", "Scope");
                """);
            await sync.EnsureRolesAsync();
            await sync.SyncAllEmployeesAsync();

            var adminPersonalId = configuration["SeedAdmin:PersonalId"];
            var adminPassword = configuration["SeedAdmin:Password"];

            if (string.IsNullOrWhiteSpace(adminPersonalId) || string.IsNullOrWhiteSpace(adminPassword))
            {
                logger.LogWarning("SeedAdmin configuration is missing. Configure SeedAdmin:PersonalId and SeedAdmin:Password for the first admin user.");
                return;
            }

            var admin = await userManager.FindByNameAsync(adminPersonalId.Trim());
            if (admin == null)
            {
                admin = userManager.Users.FirstOrDefault(u => u.EmployeeId == 0);
                if (admin == null)
                {
                    admin = new ApplicationUser
                    {
                        UserName = adminPersonalId.Trim(),
                        EmployeeId = 0,
                        FullName = "System Administrator",
                        IsActive = true,
                        MustChangePassword = false
                    };

                    var createResult = await userManager.CreateAsync(admin, adminPassword);
                    if (!createResult.Succeeded)
                    {
                        throw new InvalidOperationException(
                            $"Failed to create seeded admin: {string.Join(", ", createResult.Errors.Select(e => e.Description))}");
                    }
                }
            }

            if (!await userManager.IsInRoleAsync(admin, AuthRoles.Admin))
            {
                var result = await userManager.AddToRoleAsync(admin, AuthRoles.Admin);
                if (!result.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Failed to assign Admin role to seeded admin: {string.Join(", ", result.Errors.Select(e => e.Description))}");
                }
            }

            if (!admin.IsActive)
            {
                admin.IsActive = true;
                await userManager.UpdateAsync(admin);
            }
        }
    }
}
