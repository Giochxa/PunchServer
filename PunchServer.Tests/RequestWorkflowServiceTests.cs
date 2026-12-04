using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class RequestWorkflowServiceTests
{
    [Fact]
    public void ValidateVacationRequest_ReturnsCalculatedDays_WhenRequestIsValid()
    {
        var employee = Employee();
        var result = Validate(
            employee,
            startDate: new DateTime(2026, 8, 3),
            endDate: new DateTime(2026, 8, 7),
            vacationDays: null);

        Assert.True(result.Success);
        Assert.Equal(5, result.VacationDays);
    }

    [Fact]
    public void ValidateVacationRequest_OneDayVacationAlwaysAllowsOneVacationDay()
    {
        var employee = Employee(workingDaysOverride: "Monday,Tuesday,Wednesday,Thursday,Friday");

        var result = Validate(
            employee,
            startDate: new DateTime(2026, 8, 8),
            endDate: new DateTime(2026, 8, 8),
            vacationDays: null);

        Assert.True(result.Success);
        Assert.Equal(1, result.VacationDays);
    }

    [Fact]
    public void ValidateVacationRequest_RejectsEndDateBeforeStartDate()
    {
        var result = Validate(
            Employee(),
            startDate: new DateTime(2026, 8, 7),
            endDate: new DateTime(2026, 8, 3),
            vacationDays: null);

        Assert.False(result.Success);
        Assert.Equal("Vacation end date must be on or after start date.", result.Message);
    }

    [Fact]
    public void ValidateVacationRequest_RejectsUnknownVacationType()
    {
        var result = RequestWorkflowService.ValidateVacationRequest(
            Employee(),
            vacationTypeId: 99,
            startDate: new DateTime(2026, 8, 3),
            endDate: new DateTime(2026, 8, 3),
            vacationDays: null,
            currentRequestId: null,
            departments: Array.Empty<Department>(),
            holidays: Array.Empty<Holiday>(),
            vacationTypes: new[] { new VacationType { Id = 1, Name = "Vacation" } },
            vacations: Array.Empty<Vacation>(),
            vacationRequests: Array.Empty<VacationRequest>());

        Assert.False(result.Success);
        Assert.Equal("Vacation type not found.", result.Message);
    }

    [Fact]
    public void ValidateVacationRequest_RejectsZeroVacationDays()
    {
        var result = Validate(
            Employee(),
            startDate: new DateTime(2026, 8, 3),
            endDate: new DateTime(2026, 8, 5),
            vacationDays: 0);

        Assert.False(result.Success);
        Assert.Equal("Vacation days must be between 1 and 3.", result.Message);
    }

    [Fact]
    public void ValidateVacationRequest_RejectsVacationDaysGreaterThanSelectedCalendarDays()
    {
        var result = Validate(
            Employee(),
            startDate: new DateTime(2026, 8, 3),
            endDate: new DateTime(2026, 8, 5),
            vacationDays: 4);

        Assert.False(result.Success);
        Assert.Equal("Vacation days must be between 1 and 3.", result.Message);
    }

    [Fact]
    public void ValidateVacationRequest_RejectsOverlapWithExistingVacationAndShowsRange()
    {
        var result = Validate(
            Employee(),
            startDate: new DateTime(2026, 8, 5),
            endDate: new DateTime(2026, 8, 6),
            vacationDays: null,
            vacations: new[]
            {
                new Vacation
                {
                    EmployeeId = 1,
                    VacationTypeId = 1,
                    StartDate = new DateTime(2026, 8, 4),
                    EndDate = new DateTime(2026, 8, 8),
                    IsActive = true
                }
            });

        Assert.False(result.Success);
        Assert.Equal("Vacation overlaps with an existing vacation: 04.08.2026 - 08.08.2026.", result.Message);
    }

    [Fact]
    public void ValidateVacationRequest_RejectsOverlapWithPendingVacationRequestAndShowsRange()
    {
        var result = Validate(
            Employee(),
            startDate: new DateTime(2026, 8, 5),
            endDate: new DateTime(2026, 8, 6),
            vacationDays: null,
            vacationRequests: new[]
            {
                new VacationRequest
                {
                    Id = 10,
                    EmployeeId = 1,
                    VacationTypeId = 1,
                    StartDate = new DateTime(2026, 8, 5),
                    EndDate = new DateTime(2026, 8, 5),
                    Status = VacationRequestStatuses.Pending
                }
            });

        Assert.False(result.Success);
        Assert.Equal("Vacation request overlaps with another pending request: 05.08.2026.", result.Message);
    }

    [Fact]
    public void ValidateVacationRequest_IgnoresCurrentRequestWhenEditing()
    {
        var result = RequestWorkflowService.ValidateVacationRequest(
            Employee(),
            vacationTypeId: 1,
            startDate: new DateTime(2026, 8, 5),
            endDate: new DateTime(2026, 8, 6),
            vacationDays: null,
            currentRequestId: 10,
            departments: Array.Empty<Department>(),
            holidays: Array.Empty<Holiday>(),
            vacationTypes: new[] { new VacationType { Id = 1, Name = "Vacation" } },
            vacations: Array.Empty<Vacation>(),
            vacationRequests: new[]
            {
                new VacationRequest
                {
                    Id = 10,
                    EmployeeId = 1,
                    VacationTypeId = 1,
                    StartDate = new DateTime(2026, 8, 5),
                    EndDate = new DateTime(2026, 8, 6),
                    Status = VacationRequestStatuses.Pending
                }
            });

        Assert.True(result.Success);
    }

    [Theory]
    [InlineData(1, 1, VacationRequestStatuses.Pending, true)]
    [InlineData(1, 2, VacationRequestStatuses.Pending, false)]
    [InlineData(1, 1, VacationRequestStatuses.Approved, false)]
    [InlineData(1, 1, VacationRequestStatuses.Rejected, false)]
    public void CanModifyOwnPendingRequest_OnlyAllowsRequesterPendingRequests(
        int currentEmployeeId,
        int requestEmployeeId,
        string status,
        bool expected)
    {
        var actual = RequestWorkflowService.CanModifyOwnPendingRequest(currentEmployeeId, requestEmployeeId, status);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void HasExistingOrPendingMissingPunchRequest_ReturnsTrueForPunchWithinFiveMinutes()
    {
        var timestamp = new DateTime(2026, 8, 5, 9, 0, 0);
        var punches = new[]
        {
            new Punch
            {
                EmployeeId = 1,
                PunchType = " In ",
                Timestamp = timestamp.AddMinutes(5)
            }
        };

        var actual = RequestWorkflowService.HasExistingOrPendingMissingPunchRequest(
            punches,
            Array.Empty<MissingPunchRequest>(),
            1,
            "In",
            timestamp);

        Assert.True(actual);
    }

    [Fact]
    public void HasExistingOrPendingMissingPunchRequest_ReturnsTrueForPendingRequestWithinFiveMinutes()
    {
        var timestamp = new DateTime(2026, 8, 5, 9, 0, 0);
        var requests = new[]
        {
            new MissingPunchRequest
            {
                EmployeeId = 1,
                PunchType = "Out",
                RequestedTimestamp = timestamp.AddMinutes(-4),
                Status = RequestStatuses.Pending
            }
        };

        var actual = RequestWorkflowService.HasExistingOrPendingMissingPunchRequest(
            Array.Empty<Punch>(),
            requests,
            1,
            "Out",
            timestamp);

        Assert.True(actual);
    }

    [Fact]
    public void HasExistingOrPendingMissingPunchRequest_IgnoresRejectedRequestsAndOutsideTolerance()
    {
        var timestamp = new DateTime(2026, 8, 5, 9, 0, 0);
        var requests = new[]
        {
            new MissingPunchRequest
            {
                EmployeeId = 1,
                PunchType = "In",
                RequestedTimestamp = timestamp,
                Status = RequestStatuses.Rejected
            },
            new MissingPunchRequest
            {
                EmployeeId = 1,
                PunchType = "In",
                RequestedTimestamp = timestamp.AddMinutes(6),
                Status = RequestStatuses.Pending
            }
        };

        var actual = RequestWorkflowService.HasExistingOrPendingMissingPunchRequest(
            Array.Empty<Punch>(),
            requests,
            1,
            "In",
            timestamp);

        Assert.False(actual);
    }

    [Fact]
    public void FindPendingMissingPunchRequestId_ReturnsPendingRequestWithinFiveMinutes()
    {
        var timestamp = new DateTime(2026, 8, 5, 9, 0, 0);
        var requests = new[]
        {
            new MissingPunchRequest { Id = 7, EmployeeId = 1, PunchType = "In", RequestedTimestamp = timestamp.AddMinutes(3), Status = RequestStatuses.Pending },
            new MissingPunchRequest { Id = 8, EmployeeId = 1, PunchType = "In", RequestedTimestamp = timestamp.AddMinutes(6), Status = RequestStatuses.Pending }
        };

        var actual = RequestWorkflowService.FindPendingMissingPunchRequestId(requests, 1, "In", timestamp);

        Assert.Equal(7, actual);
    }

    [Fact]
    public void TryParseMissingSuggestionKey_ParsesValidKey()
    {
        var timestamp = new DateTime(2026, 8, 5, 9, 0, 0);
        var key = $"12|Out|{timestamp.Ticks}";

        var parsed = RequestWorkflowService.TryParseMissingSuggestionKey(key, out var employeeId, out var type, out var parsedTimestamp);

        Assert.True(parsed);
        Assert.Equal(12, employeeId);
        Assert.Equal("Out", type);
        Assert.Equal(timestamp, parsedTimestamp);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12|In")]
    [InlineData("abc|In|123")]
    [InlineData("12||123")]
    [InlineData("12|In|abc")]
    public void TryParseMissingSuggestionKey_RejectsInvalidKeys(string key)
    {
        var parsed = RequestWorkflowService.TryParseMissingSuggestionKey(key, out var employeeId, out var type, out var timestamp);

        Assert.False(parsed);
        Assert.Equal(0, employeeId);
        Assert.Equal(string.Empty, type);
        Assert.Equal(DateTime.MinValue, timestamp);
    }

    private static RequestValidationResult Validate(
        Employee employee,
        DateTime startDate,
        DateTime endDate,
        int? vacationDays,
        IEnumerable<Vacation>? vacations = null,
        IEnumerable<VacationRequest>? vacationRequests = null)
    {
        return RequestWorkflowService.ValidateVacationRequest(
            employee,
            vacationTypeId: 1,
            startDate,
            endDate,
            vacationDays,
            currentRequestId: null,
            departments: Array.Empty<Department>(),
            holidays: Array.Empty<Holiday>(),
            vacationTypes: new[] { new VacationType { Id = 1, Name = "Vacation" } },
            vacations: vacations ?? Array.Empty<Vacation>(),
            vacationRequests: vacationRequests ?? Array.Empty<VacationRequest>());
    }

    private static Employee Employee(string? workingDaysOverride = null)
    {
        return new Employee
        {
            Id = 1,
            FullName = "Test Employee",
            WorkingDaysOverride = workingDaysOverride
        };
    }
}
