using System.Linq;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Data;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
    public class UsersController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IRepository _repo;
        private readonly UserAccessService _userAccessService;
        private readonly AuthDbContext _authDb;
        private readonly ClientNetworkInfoService _clientNetworkInfoService;

        public UsersController(
            UserManager<ApplicationUser> userManager,
            IRepository repo,
            UserAccessService userAccessService,
            AuthDbContext authDb,
            ClientNetworkInfoService clientNetworkInfoService)
        {
            _userManager = userManager;
            _repo = repo;
            _userAccessService = userAccessService;
            _authDb = authDb;
            _clientNetworkInfoService = clientNetworkInfoService;
        }

        public async Task<IActionResult> Index(string? employee, string? role, string? status = "active")
        {
            var users = await _userManager.Users
                .OrderBy(u => u.FullName)
                .ToListAsync();

            var modelTasks = users.Select(async user => new UserListItemViewModel
            {
                UserId = user.Id,
                EmployeeId = user.EmployeeId,
                FullName = user.FullName,
                PersonalId = user.UserName ?? string.Empty,
                IsActive = user.IsActive,
                MustChangePassword = user.MustChangePassword,
                Roles = await _userManager.GetRolesAsync(user),
                ManagerDepartmentIds = await _userAccessService.GetManagerDepartmentIdsAsync(user.Id),
                ManagerSubDepartmentIds = await _userAccessService.GetManagerSubDepartmentIdsAsync(user.Id)
            });

            var allModel = (await Task.WhenAll(modelTasks)).ToList();
            var userIds = allModel.Select(u => u.UserId).ToList();
            var histories = await _authDb.AuditLogs
                .AsNoTracking()
                .Where(a => userIds.Contains(a.TargetUserId)
                    && (a.Action == "ChangeRole"
                        || a.Action == "ChangeManagerDepartments"
                        || a.Action == "ChangeManagerSubDepartments"
                        || a.Action == "ResetPassword"))
                .OrderByDescending(a => a.TimestampUtc)
                .Take(2000)
                .ToListAsync();

            foreach (var user in allModel)
            {
                user.History = histories
                    .Where(h => h.TargetUserId == user.UserId)
                    .OrderByDescending(h => h.TimestampUtc)
                    .ToList();
            }

            var model = allModel.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(employee))
            {
                var employeeFilter = employee.Trim();
                model = model.Where(u =>
                    u.FullName.Contains(employeeFilter, System.StringComparison.OrdinalIgnoreCase) ||
                    u.PersonalId.Contains(employeeFilter, System.StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(role))
            {
                model = model.Where(u => u.Roles.Contains(role));
            }

            if (string.Equals(status, "active", System.StringComparison.OrdinalIgnoreCase))
            {
                model = model.Where(u => u.IsActive);
            }
            else if (string.Equals(status, "inactive", System.StringComparison.OrdinalIgnoreCase))
            {
                model = model.Where(u => !u.IsActive);
            }

            ViewBag.Departments = _repo.GetDepartments().OrderBy(d => d.Name).ToList();
            ViewBag.SubDepartments = _repo.GetSubDepartments().OrderBy(s => s.Name).ToList();
            ViewBag.EmployeeFilter = employee ?? string.Empty;
            ViewBag.RoleFilter = role ?? string.Empty;
            ViewBag.StatusFilter = string.IsNullOrWhiteSpace(status) ? "active" : status;
            return View(model.ToList());
        }

        public async Task<IActionResult> ResetPassword(string id)
        {
            var user = await _userManager.FindByIdAsync(id);
            if (user == null)
                return NotFound();

            return View(new ResetUserPasswordViewModel
            {
                UserId = user.Id,
                FullName = user.FullName,
                PersonalId = user.UserName ?? string.Empty
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeRole(string userId, string role)
        {
            if (!AuthRoles.All.Contains(role))
                return BadRequest();

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return NotFound();

            var currentRoles = await _userManager.GetRolesAsync(user);
            if (!CanManageUserRoles(currentRoles, role))
                return Forbid();

            var removeResult = await _userManager.RemoveFromRolesAsync(user, currentRoles);
            if (!removeResult.Succeeded)
            {
                TempData["Error"] = string.Join(", ", removeResult.Errors.Select(e => e.Description));
                return RedirectToAction(nameof(Index));
            }

            var addResult = await _userManager.AddToRoleAsync(user, role);
            if (!addResult.Succeeded)
            {
                TempData["Error"] = string.Join(", ", addResult.Errors.Select(e => e.Description));
                return RedirectToAction(nameof(Index));
            }

            await _userManager.UpdateSecurityStampAsync(user);
            var auditLogged = await TryWriteAuditLogAsync(user, "ChangeRole", $"Roles: {FormatList(currentRoles)} -> {role}");
            TempData["Success"] = auditLogged
                ? "User role updated. Audit log recorded."
                : "User role updated, but audit log was not recorded.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeDepartments(string userId, List<int> departmentIds)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return NotFound();

            var currentRoles = await _userManager.GetRolesAsync(user);
            if (!CanManageUserRoles(currentRoles, currentRoles.FirstOrDefault() ?? AuthRoles.Employee))
                return Forbid();

            var newDepartmentIds = departmentIds ?? new List<int>();
            var oldDepartmentIds = await _userAccessService.GetManagerDepartmentIdsAsync(userId);
            var departments = _repo.GetDepartments().ToList();
            var oldDepartmentNames = departments
                .Where(d => oldDepartmentIds.Contains(d.Id))
                .Select(d => d.Name)
                .OrderBy(name => name)
                .ToList();
            var newDepartmentNames = departments
                .Where(d => newDepartmentIds.Contains(d.Id))
                .Select(d => d.Name)
                .OrderBy(name => name)
                .ToList();

            await _userAccessService.SetManagerDepartmentIdsAsync(userId, newDepartmentIds);
            await _userManager.UpdateSecurityStampAsync(user);
            var auditLogged = await TryWriteAuditLogAsync(
                user,
                "ChangeManagerDepartments",
                $"Departments: {FormatList(oldDepartmentNames)} -> {FormatList(newDepartmentNames)}");
            TempData["Success"] = auditLogged
                ? "Manager departments updated. Audit log recorded."
                : "Manager departments updated, but audit log was not recorded.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeSubDepartments(string userId, List<int> subDepartmentIds)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return NotFound();

            var currentRoles = await _userManager.GetRolesAsync(user);
            if (!CanManageUserRoles(currentRoles, currentRoles.FirstOrDefault() ?? AuthRoles.Employee))
                return Forbid();

            var newSubDepartmentIds = subDepartmentIds ?? new List<int>();
            var oldSubDepartmentIds = await _userAccessService.GetManagerSubDepartmentIdsAsync(userId);
            var subDepartments = _repo.GetSubDepartments().ToList();
            var oldSubDepartmentNames = subDepartments
                .Where(s => oldSubDepartmentIds.Contains(s.Id))
                .Select(s => s.Name)
                .OrderBy(name => name)
                .ToList();
            var newSubDepartmentNames = subDepartments
                .Where(s => newSubDepartmentIds.Contains(s.Id))
                .Select(s => s.Name)
                .OrderBy(name => name)
                .ToList();

            await _userAccessService.SetManagerSubDepartmentIdsAsync(userId, newSubDepartmentIds);
            await _userManager.UpdateSecurityStampAsync(user);
            var auditLogged = await TryWriteAuditLogAsync(
                user,
                "ChangeManagerSubDepartments",
                $"Sub-departments: {FormatList(oldSubDepartmentNames)} -> {FormatList(newSubDepartmentNames)}");
            TempData["Success"] = auditLogged
                ? "Manager sub-departments updated. Audit log recorded."
                : "Manager sub-departments updated, but audit log was not recorded.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetPassword(ResetUserPasswordViewModel model)
        {
            if (!ModelState.IsValid)
                return View(model);

            var user = await _userManager.FindByIdAsync(model.UserId);
            if (user == null)
                return NotFound();

            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var result = await _userManager.ResetPasswordAsync(user, token, model.NewPassword);
            if (!result.Succeeded)
            {
                foreach (var error in result.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);

                model.FullName = user.FullName;
                model.PersonalId = user.UserName ?? string.Empty;
                return View(model);
            }

            user.MustChangePassword = true;
            await _userManager.UpdateAsync(user);
            await _userManager.UpdateSecurityStampAsync(user);
            var auditLogged = await TryWriteAuditLogAsync(user, "ResetPassword", "Password reset; MustChangePassword=true");

            TempData["Success"] = auditLogged
                ? "Password reset. Audit log recorded. The user must change it at next login."
                : "Password reset, but audit log was not recorded. The user must change it at next login.";
            return RedirectToAction(nameof(Index));
        }

        private async Task<bool> TryWriteAuditLogAsync(ApplicationUser targetUser, string action, string details)
        {
            try
            {
                await WriteAuditLogAsync(targetUser, action, details);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private async Task WriteAuditLogAsync(ApplicationUser targetUser, string action, string details)
        {
            await EnsureAuditTableAsync();

            var actor = await _userManager.GetUserAsync(User);
            var hostName = await _clientNetworkInfoService.ResolveHostNameAsync(HttpContext);
            _authDb.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUserId = actor?.Id ?? string.Empty,
                ActorName = actor?.FullName ?? User.Identity?.Name ?? string.Empty,
                Action = action,
                TargetUserId = targetUser.Id,
                TargetName = targetUser.FullName,
                Details = details,
                IpAddress = _clientNetworkInfoService.FormatIpAddress(HttpContext.Connection.RemoteIpAddress?.ToString()),
                HostName = hostName
            });

            await _authDb.SaveChangesAsync();
        }

        private async Task EnsureAuditTableAsync()
        {
            await _authDb.Database.ExecuteSqlRawAsync("""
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
            await _authDb.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_TimestampUtc"
                ON "AuditLogs" ("TimestampUtc");
                """);
            await _authDb.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_Action"
                ON "AuditLogs" ("Action");
                """);
            await _authDb.Database.ExecuteSqlRawAsync("""
                UPDATE "AuditLogs"
                SET "IpAddress" = substr("IpAddress", 8)
                WHERE "IpAddress" LIKE '::ffff:%';
                """);
            await _authDb.Database.ExecuteSqlRawAsync("""
                UPDATE "AuditLogs"
                SET "IpAddress" = 'localhost'
                WHERE "IpAddress" IN ('::1', '127.0.0.1');
                """);
        }

        private async Task EnsureHostNameColumnAsync()
        {
            try
            {
                await _authDb.Database.ExecuteSqlRawAsync("""ALTER TABLE "AuditLogs" ADD COLUMN "HostName" TEXT NULL;""");
            }
            catch
            {
            }
        }

        private static string FormatList(IEnumerable<string> values)
        {
            var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            return list.Any() ? string.Join(", ", list) : "-";
        }

        private bool CanManageUserRoles(IEnumerable<string> currentRoles, string newRole)
        {
            return AccessPolicy.CanManageUserRoles(AuthRoles.All.Where(User.IsInRole), currentRoles, newRole);
        }
    }
}
