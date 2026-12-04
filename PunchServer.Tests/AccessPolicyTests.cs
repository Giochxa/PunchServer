using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class AccessPolicyTests
{
    [Fact]
    public void Manager_CanSeeEmployeesInAssignedDepartmentsOrSubDepartmentsOnly()
    {
        var employees = new[]
        {
            Employee(1, departmentId: 10, subDepartmentId: 100),
            Employee(2, departmentId: 20, subDepartmentId: 200),
            Employee(3, departmentId: 30, subDepartmentId: 300),
            Employee(4, departmentId: null, subDepartmentId: 400)
        };

        var accessible = AccessPolicy.GetAccessibleEmployees(
            employees,
            new[] { AuthRoles.Manager },
            actorEmployeeId: 99,
            managerDepartmentIds: new[] { 10 },
            managerSubDepartmentIds: new[] { 200, 400 });

        Assert.Equal(new[] { 1, 2, 4 }, accessible.Select(e => e.Id).OrderBy(id => id));
    }

    [Fact]
    public void Employee_CanSeeOnlyOwnEmployeeRecord()
    {
        var employees = new[] { Employee(1, 10, 100), Employee(2, 20, 200) };

        var accessible = AccessPolicy.GetAccessibleEmployees(
            employees,
            new[] { AuthRoles.Employee },
            actorEmployeeId: 2,
            managerDepartmentIds: Array.Empty<int>(),
            managerSubDepartmentIds: Array.Empty<int>());

        var employee = Assert.Single(accessible);
        Assert.Equal(2, employee.Id);
    }

    [Theory]
    [InlineData(AuthRoles.Admin)]
    [InlineData(AuthRoles.HR)]
    public void AdminAndHr_CanSeeAllEmployees(string role)
    {
        var employees = new[] { Employee(1, 10, 100), Employee(2, 20, 200) };

        var accessible = AccessPolicy.GetAccessibleEmployees(
            employees,
            new[] { role },
            actorEmployeeId: null,
            managerDepartmentIds: Array.Empty<int>(),
            managerSubDepartmentIds: Array.Empty<int>());

        Assert.Equal(2, accessible.Count);
    }

    [Fact]
    public void Hr_CanAssignNonAdminRoleToNonAdminUser()
    {
        var allowed = AccessPolicy.CanManageUserRoles(
            new[] { AuthRoles.HR },
            new[] { AuthRoles.Employee },
            AuthRoles.Manager);

        Assert.True(allowed);
    }

    [Fact]
    public void Hr_CannotAssignAdminRole()
    {
        var allowed = AccessPolicy.CanManageUserRoles(
            new[] { AuthRoles.HR },
            new[] { AuthRoles.Employee },
            AuthRoles.Admin);

        Assert.False(allowed);
    }

    [Fact]
    public void Hr_CannotChangeExistingAdminUser()
    {
        var allowed = AccessPolicy.CanManageUserRoles(
            new[] { AuthRoles.HR },
            new[] { AuthRoles.Admin },
            AuthRoles.Employee);

        Assert.False(allowed);
    }

    [Fact]
    public void Admin_CanAssignAdminRoleAndChangeAdminUsers()
    {
        var allowed = AccessPolicy.CanManageUserRoles(
            new[] { AuthRoles.Admin },
            new[] { AuthRoles.Admin },
            AuthRoles.Admin);

        Assert.True(allowed);
    }

    [Fact]
    public void Manager_CannotApproveOwnRequest()
    {
        var allowed = AccessPolicy.CanApproveRequest(
            new[] { AuthRoles.Manager },
            actorEmployeeId: 10,
            requestEmployeeId: 10);

        Assert.False(allowed);
    }

    [Theory]
    [InlineData(AuthRoles.HR)]
    [InlineData(AuthRoles.Admin)]
    public void HrAndAdmin_CanApproveOwnRequestWhenTheyHaveAccess(string role)
    {
        var allowed = AccessPolicy.CanApproveRequest(
            new[] { role },
            actorEmployeeId: 10,
            requestEmployeeId: 10);

        Assert.True(allowed);
    }

    [Theory]
    [InlineData(AuthRoles.Manager)]
    [InlineData(AuthRoles.HR)]
    [InlineData(AuthRoles.Admin)]
    public void ApproverRoles_CanApproveOtherEmployeesRequest(string role)
    {
        var allowed = AccessPolicy.CanApproveRequest(
            new[] { role },
            actorEmployeeId: 10,
            requestEmployeeId: 20);

        Assert.True(allowed);
    }

    [Fact]
    public void EmployeeRole_CannotApproveRequests()
    {
        var allowed = AccessPolicy.CanApproveRequest(
            new[] { AuthRoles.Employee },
            actorEmployeeId: 10,
            requestEmployeeId: 20);

        Assert.False(allowed);
    }

    private static Employee Employee(int id, int? departmentId, int? subDepartmentId)
    {
        return new Employee
        {
            Id = id,
            FullName = $"Employee {id}",
            DepartmentId = departmentId,
            SubDepartmentId = subDepartmentId,
            IsActive = true
        };
    }
}
