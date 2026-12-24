using System;
using System.Collections.Generic;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;

namespace PunchServerMVC.Data
{
    public interface IRepository
    {
        // Punch methods
        void AddPunch(Punch punch);
        List<Punch> GetAllPunches();
        IEnumerable<Punch> GetPunches();
        IEnumerable<Punch> GetPunchesInRange(DateTime fromInclusive, DateTime toExclusive);
        Punch? GetPunchById(int id);
        void UpdatePunch(Punch punch);
        void DeletePunch(int id);
        Dictionary<int, string> GetFirstPunchImagesForEmployees(IEnumerable<int> employeeIds);

        // Employee methods
        IEnumerable<Employee> GetEmployees();
        Employee? GetEmployeeByCode(string code);
        void AddEmployee(Employee emp);
        void UpdateEmployee(Employee employee);
        void DeleteEmployee(int id);

        // Schedule methods
        IEnumerable<Schedule> GetSchedules();
        void AddSchedule(Schedule schedule);
        void UpdateSchedule(Schedule schedule);
        void DeleteSchedule(int id);

        // Schedule Template methods
        IEnumerable<ScheduleTemplate> GetTemplates();
        void AddTemplate(ScheduleTemplate template);
        void DeleteTemplate(int id);
        void UpdateTemplate(ScheduleTemplate template);

        // Department methods
        List<Department> GetDepartments();
        Department? GetDepartmentById(int id);
        void AddDepartment(Department department);
        void UpdateDepartment(Department department);
        void DeleteDepartment(int id);

        // Sub-department methods
        List<SubDepartment> GetSubDepartments();
        SubDepartment? GetSubDepartmentById(int id);
        void AddSubDepartment(SubDepartment subDepartment);
        void UpdateSubDepartment(SubDepartment subDepartment);
        void DeleteSubDepartment(int id);

        // Organisation methods
        List<Organisation> GetOrganisations();
        Organisation? GetOrganisationById(int id);
        void AddOrganisation(Organisation organisation);
        void UpdateOrganisation(Organisation organisation);
        void DeleteOrganisation(int id);

        // Holiday methods
        IEnumerable<Holiday> GetHolidays();
        IEnumerable<Holiday> GetHolidaysInRange(DateTime from, DateTime to);
        Holiday? GetHolidayById(int id);
        void AddHoliday(Holiday holiday);
        void UpdateHoliday(Holiday holiday);
        void DeleteHoliday(int id);

        // Vacation type methods
        IEnumerable<VacationType> GetVacationTypes();
        VacationType? GetVacationTypeById(int id);
        void AddVacationType(VacationType vacationType);
        void UpdateVacationType(VacationType vacationType);
        void DeleteVacationType(int id);

        // Vacation methods
        IEnumerable<Vacation> GetVacations();
        IEnumerable<Vacation> GetVacationsInRange(DateTime from, DateTime to);
        Vacation? GetVacationById(int id);
        void AddVacation(Vacation vacation);
        void UpdateVacation(Vacation vacation);
        void DeleteVacation(int id);

        // Vacation request methods
        IEnumerable<VacationRequest> GetVacationRequests();
        IEnumerable<VacationRequest> GetVacationRequestsInRange(DateTime from, DateTime to);
        VacationRequest? GetVacationRequestById(int id);
        void AddVacationRequest(VacationRequest request);
        void UpdateVacationRequest(VacationRequest request);
        void DeleteVacationRequest(int id);

        // Missing punch request methods
        IEnumerable<MissingPunchRequest> GetMissingPunchRequests();
        IEnumerable<MissingPunchRequest> GetMissingPunchRequestsInRange(DateTime from, DateTime to);
        MissingPunchRequest? GetMissingPunchRequestById(int id);
        void AddMissingPunchRequest(MissingPunchRequest request);
        void UpdateMissingPunchRequest(MissingPunchRequest request);
        void DeleteMissingPunchRequest(int id);

        // Hour adjustment methods
        IEnumerable<HourAdjustment> GetHourAdjustments();
        IEnumerable<HourAdjustment> GetHourAdjustmentsInRange(DateTime from, DateTime to);
        HourAdjustment? GetHourAdjustmentById(int id);
        HourAdjustment? GetHourAdjustment(int employeeId, DateTime date);
        void AddHourAdjustment(HourAdjustment adjustment);
        void UpdateHourAdjustment(HourAdjustment adjustment);
        void DeleteHourAdjustment(int id);

        // Variance resolution methods
        IEnumerable<VarianceResolution> GetVarianceResolutionsInRange(DateTime from, DateTime to);
        VarianceResolution? GetVarianceResolution(int employeeId, DateTime date, string punchType);
        void AddVarianceResolution(VarianceResolution resolution);
        void UpdateVarianceResolution(VarianceResolution resolution);
        void DeleteVarianceResolution(int id);

        // Administration settings / worker logs
        AdministrationSettings GetAdministrationSettings();
        SmartSettings GetSmartSettings();
        void SaveSmartSettings(SmartSettings settings);
        SmartState GetSmartState(string id);
        void SaveSmartState(SmartState state);
        void InTransaction(System.Action work);
        void SaveAdministrationSettings(AdministrationSettings settings);
        string CreateDatabaseBackupZip(DateTime backupAt);
        IEnumerable<AutoPunchOutRunLog> GetAutoPunchOutRunLogs(int take = 50);
        AutoPunchOutRunLog? GetAutoPunchOutRunLogById(int id);
        void AddAutoPunchOutRunLog(AutoPunchOutRunLog runLog);
        IEnumerable<KioskNotificationLog> GetKioskNotificationLogs(int take = 50);
        void AddKioskNotificationLog(KioskNotificationLog log);
        IEnumerable<AppStartupLog> GetAppStartupLogs(int take = 20);
        int GetAppStartupLogCount();
        void AddAppStartupLog(AppStartupLog log);

        // Kiosk device methods
        IEnumerable<KioskDevice> GetKioskDevices();
        KioskDevice? GetKioskDeviceByDeviceId(string deviceId);
        void UpsertKioskDevice(KioskDevice kioskDevice);

        // Telegram chat request methods
        IEnumerable<TelegramChatRequest> GetTelegramChatRequests();
        TelegramChatRequest? GetTelegramChatRequestByChatId(string chatId);
        void UpsertTelegramChatRequest(TelegramChatRequest request);

        // 1C exchange methods
        OneCSyncStatus GetOneCSyncStatus();
        void SaveOneCSyncStatus(OneCSyncStatus status);
        IEnumerable<OneCPunchSyncState> GetOneCPunchSyncStates();
        void UpsertOneCPunchSyncState(OneCPunchSyncState state);
        void DeleteOneCPunchSyncState(int punchId);
        IEnumerable<OneCAdjustmentSyncState> GetOneCAdjustmentSyncStates();
        void UpsertOneCAdjustmentSyncState(OneCAdjustmentSyncState state);
        void DeleteOneCAdjustmentSyncState(string key);

        // Calendar methods
        Dictionary<DateTime, List<CalendarEntry>> GetCalendarEntriesForMonth(
            int year, int month, int? employeeId, int? organisationId, int? departmentId);
    }
}
