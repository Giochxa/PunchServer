using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public static class AccessPolicy
    {
        public static bool CanManageUserRoles(
            IEnumerable<string> actorRoles,
            IEnumerable<string> targetCurrentRoles,
            string newRole)
        {
            var actorRoleSet = actorRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var targetRoleSet = targetCurrentRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (actorRoleSet.Contains(AuthRoles.Admin))
                return true;

            if (!actorRoleSet.Contains(AuthRoles.HR))
                return false;

            return !targetRoleSet.Contains(AuthRoles.Admin) &&
                   !string.Equals(newRole, AuthRoles.Admin, StringComparison.OrdinalIgnoreCase);
        }

        public static List<Employee> GetAccessibleEmployees(
            IEnumerable<Employee> employees,
            IEnumerable<string> actorRoles,
            int? actorEmployeeId,
            IEnumerable<int> managerDepartmentIds,
            IEnumerable<int> managerSubDepartmentIds)
        {
            var employeeList = employees.ToList();
            var actorRoleSet = actorRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (actorRoleSet.Contains(AuthRoles.Admin) || actorRoleSet.Contains(AuthRoles.HR))
                return employeeList;

            if (actorRoleSet.Contains(AuthRoles.Manager))
            {
                var departmentIds = managerDepartmentIds.ToHashSet();
                var subDepartmentIds = managerSubDepartmentIds.ToHashSet();
                return employeeList
                    .Where(e =>
                        (e.DepartmentId.HasValue && departmentIds.Contains(e.DepartmentId.Value)) ||
                        (e.SubDepartmentId.HasValue && subDepartmentIds.Contains(e.SubDepartmentId.Value)))
                    .ToList();
            }

            return actorEmployeeId.HasValue
                ? employeeList.Where(e => e.Id == actorEmployeeId.Value).ToList()
                : new List<Employee>();
        }

        public static bool CanApproveRequest(
            IEnumerable<string> actorRoles,
            int? actorEmployeeId,
            int requestEmployeeId)
        {
            var actorRoleSet = actorRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (actorRoleSet.Contains(AuthRoles.Admin) || actorRoleSet.Contains(AuthRoles.HR))
                return true;

            return actorRoleSet.Contains(AuthRoles.Manager) &&
                   (!actorEmployeeId.HasValue || actorEmployeeId.Value != requestEmployeeId);
        }
    }
}
