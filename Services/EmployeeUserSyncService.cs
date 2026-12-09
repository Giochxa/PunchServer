using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public class EmployeeUserSyncService
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly RoleManager<ApplicationRole> _roleManager;
        private readonly IRepository _repo;
        private readonly ILogger<EmployeeUserSyncService> _logger;

        public EmployeeUserSyncService(
            UserManager<ApplicationUser> userManager,
            RoleManager<ApplicationRole> roleManager,
            IRepository repo,
            ILogger<EmployeeUserSyncService> logger)
        {
            _userManager = userManager;
            _roleManager = roleManager;
            _repo = repo;
            _logger = logger;
        }

        public async Task EnsureRolesAsync()
        {
            foreach (var role in AuthRoles.All)
            {
                if (!await _roleManager.RoleExistsAsync(role))
                {
                    var result = await _roleManager.CreateAsync(new ApplicationRole { Name = role });
                    if (!result.Succeeded)
                    {
                        throw new InvalidOperationException(
                            $"Failed to create role {role}: {string.Join(", ", result.Errors.Select(e => e.Description))}");
                    }
                }
            }
        }

        public async Task SyncAllEmployeesAsync()
        {
            await EnsureRolesAsync();

            foreach (var employee in _repo.GetEmployees())
            {
                await SyncEmployeeAsync(employee);
            }
        }

        public async Task<ApplicationUser?> SyncEmployeeAsync(Employee employee)
        {
            await EnsureRolesAsync();

            var normalizedPersonalId = NormalizeLogin(employee.PersonalId);
            var user = await _userManager.FindByNameAsync(normalizedPersonalId)
                ?? _userManager.Users.FirstOrDefault(u => u.EmployeeId == employee.Id);

            if (user == null)
            {
                // Employees that come from 1C have no kiosk code until HR sets one. The initial password
                // would then fall back to the personal ID, which is also the login name, so no login is
                // created until a kiosk code exists.
                if (string.IsNullOrWhiteSpace(employee.UniqueId))
                {
                    _logger.LogInformation(
                        "No login created for employee {EmployeeId}: the employee has no kiosk code yet.",
                        employee.Id);
                    return null;
                }

                user = new ApplicationUser
                {
                    UserName = normalizedPersonalId,
                    EmployeeId = employee.Id,
                    FullName = employee.FullName,
                    IsActive = employee.IsActive,
                    MustChangePassword = false
                };

                var createResult = await _userManager.CreateAsync(user, employee.UniqueId);
                if (!createResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Failed to create user for employee {employee.Id}: {string.Join(", ", createResult.Errors.Select(e => e.Description))}");
                }

                var roleResult = await _userManager.AddToRoleAsync(user, AuthRoles.Employee);
                if (!roleResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Failed to assign employee role to user {user.UserName}: {string.Join(", ", roleResult.Errors.Select(e => e.Description))}");
                }

                return user;
            }

            var wasActive = user.IsActive;
            var changed = false;
            if (!string.Equals(user.UserName, normalizedPersonalId, StringComparison.Ordinal))
            {
                var setUserNameResult = await _userManager.SetUserNameAsync(user, normalizedPersonalId);
                if (!setUserNameResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Failed to update username for employee {employee.Id}: {string.Join(", ", setUserNameResult.Errors.Select(e => e.Description))}");
                }

                changed = true;
            }

            if (user.EmployeeId != employee.Id)
            {
                user.EmployeeId = employee.Id;
                changed = true;
            }

            if (user.FullName != employee.FullName)
            {
                user.FullName = employee.FullName;
                changed = true;
            }

            if (user.IsActive != employee.IsActive)
            {
                user.IsActive = employee.IsActive;
                changed = true;
            }

            if (changed)
            {
                var updateResult = await _userManager.UpdateAsync(user);
                if (!updateResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Failed to sync user for employee {employee.Id}: {string.Join(", ", updateResult.Errors.Select(e => e.Description))}");
                }
            }

            if (wasActive && !user.IsActive)
            {
                await _userManager.UpdateSecurityStampAsync(user);
            }

            if (!await _userManager.IsInRoleAsync(user, AuthRoles.Employee))
            {
                var roles = await _userManager.GetRolesAsync(user);
                if (!roles.Any())
                    await _userManager.AddToRoleAsync(user, AuthRoles.Employee);
            }

            return user;
        }

        public async Task DeleteUserForEmployeeAsync(int employeeId)
        {
            var user = _userManager.Users.FirstOrDefault(u => u.EmployeeId == employeeId);
            if (user == null)
                return;

            var result = await _userManager.DeleteAsync(user);
            if (!result.Succeeded)
            {
                _logger.LogWarning(
                    "Failed to delete user for employee {EmployeeId}: {Errors}",
                    employeeId,
                    string.Join(", ", result.Errors.Select(e => e.Description)));
            }
        }

        private static string NormalizeLogin(string personalId)
        {
            return personalId.Trim();
        }
    }
}
