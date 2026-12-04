using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public class UserAccessService
    {
        private readonly IRepository _repo;
        private readonly AuthDbContext _authDbContext;
        private readonly UserManager<ApplicationUser> _userManager;

        public UserAccessService(
            IRepository repo,
            AuthDbContext authDbContext,
            UserManager<ApplicationUser> userManager)
        {
            _repo = repo;
            _authDbContext = authDbContext;
            _userManager = userManager;
        }

        public async Task<List<Employee>> GetAccessibleEmployeesAsync(ClaimsPrincipal principal)
        {
            var employees = _repo.GetEmployees().ToList();

            if (principal.IsInRole(AuthRoles.Admin) || principal.IsInRole(AuthRoles.HR))
                return employees;

            var user = await _userManager.GetUserAsync(principal);
            if (user == null)
                return new List<Employee>();

            var roles = AuthRoles.All.Where(principal.IsInRole);
            return AccessPolicy.GetAccessibleEmployees(
                employees,
                roles,
                user.EmployeeId,
                await GetManagerDepartmentIdsAsync(user.Id),
                await GetManagerSubDepartmentIdsAsync(user.Id));
        }

        public async Task<HashSet<int>> GetAccessibleEmployeeIdsAsync(ClaimsPrincipal principal)
        {
            return (await GetAccessibleEmployeesAsync(principal))
                .Select(e => e.Id)
                .ToHashSet();
        }

        public async Task<bool> CanAccessEmployeeAsync(ClaimsPrincipal principal, int employeeId)
        {
            var employeeIds = await GetAccessibleEmployeeIdsAsync(principal);
            return employeeIds.Contains(employeeId);
        }

        public async Task<List<int>> GetManagerDepartmentIdsAsync(string userId)
        {
            return await _authDbContext.ManagerDepartmentAccesses
                .Where(a => a.UserId == userId)
                .Select(a => a.DepartmentId)
                .ToListAsync();
        }

        public async Task<List<int>> GetManagerSubDepartmentIdsAsync(string userId)
        {
            return await _authDbContext.ManagerSubDepartmentAccesses
                .Where(a => a.UserId == userId)
                .Select(a => a.SubDepartmentId)
                .ToListAsync();
        }

        public async Task<List<Department>> GetAccessibleDepartmentsAsync(ClaimsPrincipal principal)
        {
            if (principal.IsInRole(AuthRoles.Admin) || principal.IsInRole(AuthRoles.HR))
                return _repo.GetDepartments();

            var departmentIds = (await GetAccessibleEmployeesAsync(principal))
                .Where(e => e.DepartmentId.HasValue)
                .Select(e => e.DepartmentId!.Value)
                .ToHashSet();

            return _repo.GetDepartments()
                .Where(d => departmentIds.Contains(d.Id))
                .ToList();
        }

        public async Task SetManagerDepartmentIdsAsync(string userId, IEnumerable<int> departmentIds)
        {
            var normalizedDepartmentIds = departmentIds.Distinct().ToHashSet();
            var existing = await _authDbContext.ManagerDepartmentAccesses
                .Where(a => a.UserId == userId)
                .ToListAsync();

            var toRemove = existing
                .Where(a => !normalizedDepartmentIds.Contains(a.DepartmentId))
                .ToList();
            var existingIds = existing.Select(a => a.DepartmentId).ToHashSet();
            var toAdd = normalizedDepartmentIds
                .Where(id => !existingIds.Contains(id))
                .Select(id => new ManagerDepartmentAccess { UserId = userId, DepartmentId = id });

            _authDbContext.ManagerDepartmentAccesses.RemoveRange(toRemove);
            await _authDbContext.ManagerDepartmentAccesses.AddRangeAsync(toAdd);
            await _authDbContext.SaveChangesAsync();
        }

        public async Task SetManagerSubDepartmentIdsAsync(string userId, IEnumerable<int> subDepartmentIds)
        {
            var normalizedSubDepartmentIds = subDepartmentIds.Distinct().ToHashSet();
            var existing = await _authDbContext.ManagerSubDepartmentAccesses
                .Where(a => a.UserId == userId)
                .ToListAsync();

            var toRemove = existing
                .Where(a => !normalizedSubDepartmentIds.Contains(a.SubDepartmentId))
                .ToList();
            var existingIds = existing.Select(a => a.SubDepartmentId).ToHashSet();
            var toAdd = normalizedSubDepartmentIds
                .Where(id => !existingIds.Contains(id))
                .Select(id => new ManagerSubDepartmentAccess { UserId = userId, SubDepartmentId = id });

            _authDbContext.ManagerSubDepartmentAccesses.RemoveRange(toRemove);
            await _authDbContext.ManagerSubDepartmentAccesses.AddRangeAsync(toAdd);
            await _authDbContext.SaveChangesAsync();
        }
    }
}
