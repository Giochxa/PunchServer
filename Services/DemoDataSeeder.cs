using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public static class DemoDataSeeder
    {
        private const string Marker = "[DEMO]";

        public static void Seed(IRepository repo, DateTime month)
        {
            var organisation = EnsureOrganisation(repo);
            var department = EnsureDepartment(repo, organisation.Id);
            var vacationType = EnsureVacationType(repo);
            var employees = EnsureEmployees(repo, organisation.Id, department.Id);

            foreach (var employee in employees)
            {
                EnsureSchedule(repo, employee.Id, month);
                EnsurePunches(repo, employee.Id, month);
            }

            EnsureVacation(repo, employees[0].Id, vacationType.Id, month);
            EnsureKiosk(repo);
        }

        private static Organisation EnsureOrganisation(IRepository repo)
        {
            var existing = repo.GetOrganisations().FirstOrDefault(o => o.OrganisationNumber == "DEMO");
            if (existing != null)
                return existing;

            var organisation = new Organisation
            {
                OrganisationNumber = "DEMO",
                Name = $"{Marker} Demo Organisation",
                Description = "Created by --seed-demo-data",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };
            repo.AddOrganisation(organisation);
            return organisation;
        }

        private static Department EnsureDepartment(IRepository repo, int organisationId)
        {
            var existing = repo.GetDepartments().FirstOrDefault(d => d.Name == $"{Marker} Demo Department");
            if (existing != null)
                return existing;

            var department = new Department
            {
                Name = $"{Marker} Demo Department",
                Description = "Created by --seed-demo-data",
                OrganisationId = organisationId,
                WorkingDays = "Monday,Tuesday,Wednesday,Thursday,Friday",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };
            repo.AddDepartment(department);
            return department;
        }

        private static VacationType EnsureVacationType(IRepository repo)
        {
            var existing = repo.GetVacationTypes().FirstOrDefault(v => v.Abbreviation == "DEMO-V");
            if (existing != null)
                return existing;

            var vacationType = new VacationType
            {
                Name = $"{Marker} Demo Vacation",
                Abbreviation = "DEMO-V",
                IntegrationValue = "V",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };
            repo.AddVacationType(vacationType);
            return vacationType;
        }

        private static List<Employee> EnsureEmployees(IRepository repo, int organisationId, int departmentId)
        {
            var employees = new List<Employee>();
            foreach (var suffix in new[] { "DAY", "NIGHT", "HOURLY" })
            {
                var uniqueId = $"DEMO-{suffix}";
                var employee = repo.GetEmployees().FirstOrDefault(e => e.UniqueId == uniqueId);
                if (employee == null)
                {
                    employee = new Employee
                    {
                        FullName = $"{Marker} {suffix} Employee",
                        PersonalId = $"9000000{employees.Count + 1000}",
                        UniqueId = uniqueId,
                        TimesheetNumber = $"T-{suffix}",
                        PayType = suffix == "HOURLY" ? "HourlyPay" : "FixedSalary",
                        OrganisationId = organisationId,
                        DepartmentId = departmentId,
                        EmploymentStartDate = new DateTime(2026, 1, 1),
                        VacationsPerYear = 24,
                        RemainingVacations = 24,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    repo.AddEmployee(employee);
                }

                employees.Add(employee);
            }

            return employees;
        }

        private static void EnsureSchedule(IRepository repo, int employeeId, DateTime month)
        {
            var start = new DateTime(month.Year, month.Month, 1);
            var end = new DateTime(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
            var hasSchedule = repo.GetSchedules().Any(s =>
                s.EmployeeId == employeeId &&
                s.StartDate.Date == start &&
                s.Note == $"{Marker} seed");
            if (hasSchedule)
                return;

            var isNight = employeeId % 2 == 0;
            repo.AddSchedule(new Schedule
            {
                EmployeeId = employeeId,
                ShiftStart = isNight ? TimeSpan.FromHours(18) : TimeSpan.FromHours(9),
                ShiftEnd = isNight ? TimeSpan.FromHours(9) : TimeSpan.FromHours(18),
                BreakMinutes = isNight ? 120 : 60,
                ScheduleType = isNight ? $"{Marker} Night" : $"{Marker} Day",
                Note = $"{Marker} seed",
                StartDate = start,
                EndDate = end,
                Days = new List<DayOfWeek>
                {
                    DayOfWeek.Monday,
                    DayOfWeek.Tuesday,
                    DayOfWeek.Wednesday,
                    DayOfWeek.Thursday,
                    DayOfWeek.Friday
                }
            });
        }

        private static void EnsurePunches(IRepository repo, int employeeId, DateTime month)
        {
            var firstMonday = Enumerable.Range(1, 7)
                .Select(day => new DateTime(month.Year, month.Month, day))
                .First(date => date.DayOfWeek == DayOfWeek.Monday);
            var hasPunches = repo.GetPunches().Any(p =>
                p.EmployeeId == employeeId &&
                p.Timestamp.Date == firstMonday &&
                p.Note == $"{Marker} seed");
            if (hasPunches)
                return;

            repo.AddPunch(new Punch
            {
                EmployeeId = employeeId,
                PunchType = "In",
                Timestamp = firstMonday.AddHours(9).AddMinutes(5),
                IsManualCreated = true,
                Note = $"{Marker} seed"
            });
            repo.AddPunch(new Punch
            {
                EmployeeId = employeeId,
                PunchType = "Out",
                Timestamp = firstMonday.AddHours(18).AddMinutes(-10),
                IsManualCreated = true,
                Note = $"{Marker} seed"
            });
        }

        private static void EnsureVacation(IRepository repo, int employeeId, int vacationTypeId, DateTime month)
        {
            var start = new DateTime(month.Year, month.Month, 10);
            var exists = repo.GetVacationsInRange(start, start).Any(v => v.EmployeeId == employeeId && v.Notes == $"{Marker} seed");
            if (exists)
                return;

            repo.AddVacation(new Vacation
            {
                EmployeeId = employeeId,
                VacationTypeId = vacationTypeId,
                StartDate = start,
                EndDate = start,
                VacationDays = 1,
                Notes = $"{Marker} seed",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        private static void EnsureKiosk(IRepository repo)
        {
            repo.UpsertKioskDevice(new KioskDevice
            {
                DeviceId = "demo-kiosk",
                DeviceName = $"{Marker} Demo Kiosk",
                DisplayNameOverride = "Demo Kiosk",
                IsActive = true,
                LastSeenAtUtc = DateTime.UtcNow,
                LastIpAddress = "127.0.0.1",
                CurrentPage = "Punch",
                AppVersion = "demo"
            });
        }
    }
}
