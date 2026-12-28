using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using LiteDB;
using Microsoft.Data.Sqlite;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;

namespace PunchServerMVC.Data
{
    public class PunchRepository : IRepository, IDisposable
    {
        private const string DatabaseFileName = "Punchdata.db";
        private const string AuthDatabaseFileName = "Auth.db";
        private static readonly string DatabaseFolderPath = Path.Combine(AppContext.BaseDirectory, "Punchdata");
        private static readonly string DatabasePath = ResolveDatabasePath();
        private static readonly string AuthDatabasePath = Path.Combine(DatabaseFolderPath, AuthDatabaseFileName);
        private static readonly string AuthDatabaseWalPath = AuthDatabasePath + "-wal";
        private static readonly string AuthDatabaseShmPath = AuthDatabasePath + "-shm";
        private static readonly string DatabaseLogPath = Path.Combine(DatabaseFolderPath, "Punchdata-log.db");
        private static readonly string BackupFolderPath = Path.Combine(DatabaseFolderPath, "Backup");
        private readonly LiteDatabase _db;

        public PunchRepository()
            : this(DatabasePath)
        {
        }

        // Opens a specific LiteDB file; used by tests that need an isolated database.
        public PunchRepository(string databasePath)
            : this(new LiteDatabase(databasePath))
        {
        }

        internal PunchRepository(Stream stream)
            : this(new LiteDatabase(stream))
        {
        }

        private PunchRepository(LiteDatabase database)
        {
            _db = database;
            _db.GetCollection<Punch>().EnsureIndex(p => p.Timestamp);

            // âœ… Ensure unique indexes for Employee identifiers
            var employees = _db.GetCollection<Employee>();
            employees.EnsureIndex(e => e.PersonalId, unique: true);
            EnsureNonUniqueKioskCodeIndex(employees);
            EnsureDefaultPayType(employees);

            var holidays = _db.GetCollection<Holiday>("holidays");
            holidays.EnsureIndex(h => h.Date, unique: true);

            var vacationTypes = _db.GetCollection<VacationType>("vacationTypes");
            vacationTypes.EnsureIndex(v => v.Name, unique: true);
            // Remove the legacy unique index so vacation types can share abbreviations.
            vacationTypes.DropIndex(nameof(VacationType.Abbreviation));

            var vacations = _db.GetCollection<Vacation>("vacations");
            vacations.EnsureIndex(v => v.EmployeeId);
            vacations.EnsureIndex(v => v.StartDate);
            vacations.EnsureIndex(v => v.EndDate);

            var administrationSettings = _db.GetCollection<AdministrationSettings>("administrationSettings");
            if (administrationSettings.FindById(1) == null)
            {
                administrationSettings.Insert(new AdministrationSettings());
            }

            var autoPunchOutRunLogs = _db.GetCollection<AutoPunchOutRunLog>("autoPunchOutRunLogs");
            autoPunchOutRunLogs.EnsureIndex(r => r.StartedAt);

            var kioskDevices = _db.GetCollection<KioskDevice>("kioskDevices");
            kioskDevices.EnsureIndex(k => k.DeviceId, unique: true);
            kioskDevices.EnsureIndex(k => k.LastSeenAtUtc);

            var kioskNotificationLogs = _db.GetCollection<KioskNotificationLog>("kioskNotificationLogs");
            kioskNotificationLogs.EnsureIndex(l => l.TimestampUtc);
            kioskNotificationLogs.EnsureIndex(l => l.DeviceId);

            var telegramChatRequests = _db.GetCollection<TelegramChatRequest>("telegramChatRequests");
            telegramChatRequests.EnsureIndex(r => r.ChatId, unique: true);
            telegramChatRequests.EnsureIndex(r => r.LastSeenAtUtc);

            var appStartupLogs = _db.GetCollection<AppStartupLog>("appStartupLogs");
            appStartupLogs.EnsureIndex(l => l.StartedAt);

            var hourAdjustments = _db.GetCollection<HourAdjustment>("hourAdjustments");
            hourAdjustments.EnsureIndex(a => a.EmployeeId);
            hourAdjustments.EnsureIndex(a => a.Date);

            var varianceResolutions = _db.GetCollection<VarianceResolution>("varianceResolutions");
            varianceResolutions.EnsureIndex(r => r.EmployeeId);
            varianceResolutions.EnsureIndex(r => r.Date);

            var subDepartments = _db.GetCollection<SubDepartment>("subDepartments");
            subDepartments.EnsureIndex(s => s.DepartmentId);

            var oneCAdjustmentSync = _db.GetCollection<OneCAdjustmentSyncState>("oneCAdjustmentSync");
            oneCAdjustmentSync.EnsureIndex(s => s.EmployeeId);
        }

        // Employees that come from 1C have no kiosk code until HR sets one. LiteDB stores an empty
        // code as null, and a unique index allows only one null, so the index on UniqueId is kept
        // non-unique; AddEmployee/UpdateEmployee still reject a non-empty code used twice.
        private void EnsureNonUniqueKioskCodeIndex(ILiteCollection<Employee> employees)
        {
            var existingIndex = _db.GetCollection("$indexes")
                .Find(Query.EQ("collection", employees.Name))
                .FirstOrDefault(index => index["name"].AsString == nameof(Employee.UniqueId));

            if (existingIndex != null && existingIndex["unique"].AsBoolean)
                employees.DropIndex(nameof(Employee.UniqueId));

            employees.EnsureIndex(e => e.UniqueId, unique: false);
        }

        public void Dispose()
        {
            _db.Dispose();
        }

        private static void EnsureDefaultPayType(ILiteCollection<Employee> employees)
        {
            foreach (var employee in employees.FindAll())
            {
                if (string.Equals(employee.PayType, "HourlyPay", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(employee.PayType, "FixedWithOvertime", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                employee.PayType = "FixedSalary";
                employees.Update(employee);
            }
        }

        private static string ResolveDatabasePath()
        {
            Directory.CreateDirectory(DatabaseFolderPath);

            var databasePath = Path.Combine(DatabaseFolderPath, DatabaseFileName);
            var oldSystem32FolderDatabasePath = Path.Combine(Environment.SystemDirectory, "Punchdata", DatabaseFileName);
            var oldSystem32DatabasePath = Path.Combine(Environment.SystemDirectory, DatabaseFileName);
            var oldWorkingDirectoryDatabasePath = Path.GetFullPath(DatabaseFileName);

            CopyDatabaseIfMissing(databasePath, oldSystem32FolderDatabasePath);
            CopyDatabaseIfMissing(databasePath, oldSystem32DatabasePath);
            CopyDatabaseIfMissing(databasePath, oldWorkingDirectoryDatabasePath);

            return databasePath;
        }

        private static void CopyDatabaseIfMissing(string targetPath, string sourcePath)
        {
            if (File.Exists(targetPath) || !File.Exists(sourcePath))
                return;

            File.Copy(sourcePath, targetPath);
        }

        public SmartSettings GetSmartSettings() => _db.GetCollection<SmartSettings>("smartSettings").FindById(1) ?? new();
        public void SaveSmartSettings(SmartSettings settings) => _db.GetCollection<SmartSettings>("smartSettings").Upsert(settings);
        public SmartState GetSmartState(string id) => _db.GetCollection<SmartState>("smartState").FindById(id) ?? new() { Id = id };
        public void SaveSmartState(SmartState state) => _db.GetCollection<SmartState>("smartState").Upsert(state);

        public void InTransaction(Action work)
        {
            if (!_db.BeginTrans()) throw new InvalidOperationException("A transaction is already active.");
            try
            {
                work();
                _db.Commit();
            }
            catch
            {
                _db.Rollback();
                throw;
            }
        }

        public string CreateDatabaseBackupZip(DateTime backupAt)
        {
            string path;
            try { path = WriteBackup(backupAt); }
            catch
            {
                SaveSmartState(new SmartState { Id = "BackupResult", Event = "Failed" });
                throw;
            }
            SaveSmartState(new SmartState { Id = "BackupResult", Event = "Success" });
            return path;
        }

        private string WriteBackup(DateTime backupAt)
        {
            Directory.CreateDirectory(BackupFolderPath);

            _db.Checkpoint();
            CheckpointAuthDatabase();

            var backupPath = Path.Combine(
                BackupFolderPath,
                $"PunchdataBackup_{backupAt:yyyyMMdd_HHmmss}.zip");

            using var zipStream = new FileStream(backupPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create);

            AddFileToArchive(archive, DatabasePath, DatabaseFileName);
            AddFileToArchive(archive, DatabaseLogPath, Path.GetFileName(DatabaseLogPath));
            AddFileToArchive(archive, AuthDatabasePath, AuthDatabaseFileName);
            AddFileToArchive(archive, AuthDatabaseWalPath, Path.GetFileName(AuthDatabaseWalPath));
            AddFileToArchive(archive, AuthDatabaseShmPath, Path.GetFileName(AuthDatabaseShmPath));

            return backupPath;
        }

        private static void CheckpointAuthDatabase()
        {
            if (!File.Exists(AuthDatabasePath))
                return;

            var connectionStringBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = AuthDatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared
            };

            using var connection = new SqliteConnection(connectionStringBuilder.ToString());
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            command.ExecuteNonQuery();
        }

        private static void AddFileToArchive(ZipArchive archive, string sourcePath, string entryName)
        {
            if (!File.Exists(sourcePath))
                return;

            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var sourceStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var entryStream = entry.Open();
            sourceStream.CopyTo(entryStream);
        }

        #region Employee Methods

        public IEnumerable<Employee> GetEmployees()
        {
            return _db.GetCollection<Employee>().FindAll();
        }

        public Employee? GetEmployeeByCode(string code)
        {
            return _db.GetCollection<Employee>().FindOne(e => e.UniqueId == code);
        }

        public void AddEmployee(Employee emp)
        {
            var employees = _db.GetCollection<Employee>();

            // Pre-check to show friendly errors before insert
            if (employees.Exists(e => e.PersonalId == emp.PersonalId))
                throw new InvalidOperationException("Duplicate PersonalId detected.");

            if (!string.IsNullOrWhiteSpace(emp.UniqueId) && employees.Exists(e => e.UniqueId == emp.UniqueId))
                throw new InvalidOperationException("Duplicate UniqueId detected.");

            try
            {
                employees.Insert(emp);
            }
            catch (LiteException ex) when (ex.Message.Contains("duplicate"))
            {
                throw new InvalidOperationException("A record with the same PersonalId or UniqueId already exists.", ex);
            }
        }

        public void UpdateEmployee(Employee employee)
        {
            var col = _db.GetCollection<Employee>();

            // âœ… Check for duplicates when updating
            if (col.Exists(e => e.Id != employee.Id && e.PersonalId == employee.PersonalId))
                throw new InvalidOperationException("Another employee already has this PersonalId.");

            if (!string.IsNullOrWhiteSpace(employee.UniqueId) &&
                col.Exists(e => e.Id != employee.Id && e.UniqueId == employee.UniqueId))
                throw new InvalidOperationException("Another employee already has this UniqueId.");

            col.Update(employee);
        }

        public void DeleteEmployee(int id)
        {
            var col = _db.GetCollection<Employee>();
            col.Delete(id);
        }

        #endregion

        #region Punch Methods

        public void AddPunch(Punch punch)
        {
            var punches = _db.GetCollection<Punch>();
            punches.Insert(punch);
        }

        public List<Punch> GetAllPunches()
        {
            var punches = _db.GetCollection<Punch>().FindAll().ToList();
            var employees = _db.GetCollection<Employee>().FindAll().ToDictionary(e => e.Id);

            foreach (var punch in punches)
            {
                if (employees.TryGetValue(punch.EmployeeId, out var employee))
                {
                    punch.Employee = employee;
                }
            }

            return punches;
        }

        public IEnumerable<Punch> GetPunchesInRange(DateTime fromInclusive, DateTime toExclusive) =>
            _db.GetCollection<Punch>().Find(p => p.Timestamp >= fromInclusive && p.Timestamp < toExclusive);

        public IEnumerable<Punch> GetPunches()
        {
            var punches = _db.GetCollection<Punch>().FindAll().ToList();
            var employees = _db.GetCollection<Employee>().FindAll().ToDictionary(e => e.Id);

            foreach (var punch in punches)
            {
                if (employees.TryGetValue(punch.EmployeeId, out var employee))
                {
                    punch.Employee = employee;
                }
            }

            return punches;
        }

        public Punch? GetPunchById(int id)
        {
            return _db.GetCollection<Punch>().FindById(id);
        }

        public void UpdatePunch(Punch punch)
        {
            var col = _db.GetCollection<Punch>();
            col.Update(punch);
        }

        public void DeletePunch(int id)
        {
            var col = _db.GetCollection<Punch>();
            col.Delete(id);
        }

        public Dictionary<int, string> GetFirstPunchImagesForEmployees(IEnumerable<int> employeeIds)
        {
            var employeeIdSet = employeeIds?
                .Distinct()
                .ToHashSet() ?? new HashSet<int>();

            if (!employeeIdSet.Any())
                return new Dictionary<int, string>();

            return _db.GetCollection<Punch>()
                .Find(p => !string.IsNullOrWhiteSpace(p.ImageUrl))
                .Where(p => employeeIdSet.Contains(p.EmployeeId))
                .OrderBy(p => p.Timestamp)
                .GroupBy(p => p.EmployeeId)
                .ToDictionary(g => g.Key, g => g.First().ImageUrl);
        }

        #endregion

        #region Schedule Methods

        public IEnumerable<Schedule> GetSchedules()
        {
            return _db.GetCollection<Schedule>().FindAll();
        }

        public void AddSchedule(Schedule schedule)
        {
            _db.GetCollection<Schedule>().Insert(schedule);
        }

        public void UpdateSchedule(Schedule schedule)
        {
            _db.GetCollection<Schedule>().Update(schedule);
        }

        public void DeleteSchedule(int id)
        {
            _db.GetCollection<Schedule>().Delete(id);
        }

        #endregion

        #region Schedule Template Methods

        public IEnumerable<ScheduleTemplate> GetTemplates() => _db.GetCollection<ScheduleTemplate>().FindAll();

        public void AddTemplate(ScheduleTemplate template) => _db.GetCollection<ScheduleTemplate>().Insert(template);

        public void DeleteTemplate(int id) => _db.GetCollection<ScheduleTemplate>().Delete(id);

        public void UpdateTemplate(ScheduleTemplate template)
        {
            _db.GetCollection<ScheduleTemplate>().Update(template);
        }

        #endregion

        #region Department Methods

        public List<Department> GetDepartments()
        {
            return _db.GetCollection<Department>("departments").FindAll().ToList();
        }

        public Department? GetDepartmentById(int id)
        {
            return _db.GetCollection<Department>("departments").FindById(id);
        }

        public void AddDepartment(Department department)
        {
            _db.GetCollection<Department>("departments").Insert(department);
        }

        public void UpdateDepartment(Department department)
        {
            _db.GetCollection<Department>("departments").Update(department);
        }

        public void DeleteDepartment(int id)
        {
            _db.GetCollection<Department>("departments").Delete(id);
        }

        #endregion

        #region SubDepartment Methods

        public List<SubDepartment> GetSubDepartments()
        {
            return _db.GetCollection<SubDepartment>("subDepartments").FindAll().ToList();
        }

        public SubDepartment? GetSubDepartmentById(int id)
        {
            return _db.GetCollection<SubDepartment>("subDepartments").FindById(id);
        }

        public void AddSubDepartment(SubDepartment subDepartment)
        {
            _db.GetCollection<SubDepartment>("subDepartments").Insert(subDepartment);
        }

        public void UpdateSubDepartment(SubDepartment subDepartment)
        {
            subDepartment.UpdatedAt = DateTime.UtcNow;
            _db.GetCollection<SubDepartment>("subDepartments").Update(subDepartment);
        }

        public void DeleteSubDepartment(int id)
        {
            _db.GetCollection<SubDepartment>("subDepartments").Delete(id);
        }

        #endregion

        #region Organisation Methods

        public List<Organisation> GetOrganisations()
        {
            return _db.GetCollection<Organisation>("organisations").FindAll().ToList();
        }

        public Organisation? GetOrganisationById(int id)
        {
            return _db.GetCollection<Organisation>("organisations").FindById(id);
        }

        public void AddOrganisation(Organisation organisation)
        {
            _db.GetCollection<Organisation>("organisations").Insert(organisation);
        }

        public void UpdateOrganisation(Organisation organisation)
        {
            _db.GetCollection<Organisation>("organisations").Update(organisation);
        }

        public void DeleteOrganisation(int id)
        {
            _db.GetCollection<Organisation>("organisations").Delete(id);
        }

        #endregion

        #region Holiday Methods

        public IEnumerable<Holiday> GetHolidays()
        {
            return _db.GetCollection<Holiday>("holidays").FindAll().Select(NormalizeHoliday);
        }

        public IEnumerable<Holiday> GetHolidaysInRange(DateTime from, DateTime to)
        {
            var fromDate = from.Date;
            var toDate = to.Date;

            return _db.GetCollection<Holiday>("holidays")
                .Find(h => h.IsActive && h.Date >= fromDate && h.Date <= toDate)
                .Select(NormalizeHoliday);
        }

        public Holiday? GetHolidayById(int id)
        {
            var holiday = _db.GetCollection<Holiday>("holidays").FindById(id);
            return holiday == null ? null : NormalizeHoliday(holiday);
        }

        public void AddHoliday(Holiday holiday)
        {
            holiday.Date = holiday.Date.Date;
            _db.GetCollection<Holiday>("holidays").Insert(holiday);
        }

        public void UpdateHoliday(Holiday holiday)
        {
            holiday.Date = holiday.Date.Date;
            _db.GetCollection<Holiday>("holidays").Update(holiday);
        }

        public void DeleteHoliday(int id)
        {
            _db.GetCollection<Holiday>("holidays").Delete(id);
        }

        private static Holiday NormalizeHoliday(Holiday holiday)
        {
            if (string.IsNullOrWhiteSpace(holiday.KioskBackgroundColor))
                holiday.KioskBackgroundColor = "#1c1c1c";

            if (string.IsNullOrWhiteSpace(holiday.KioskTextColor))
                holiday.KioskTextColor = "#ffffff";

            if (string.IsNullOrWhiteSpace(holiday.KioskSubTextColor))
                holiday.KioskSubTextColor = "#c1c1c1";

            if (string.IsNullOrWhiteSpace(holiday.KioskIdleNoteFontFamily))
                holiday.KioskIdleNoteFontFamily = "Default";

            if (holiday.KioskIdleNoteFontSize <= 0)
                holiday.KioskIdleNoteFontSize = 45;

            if (string.IsNullOrWhiteSpace(holiday.KioskIdleNoteTextStyle))
                holiday.KioskIdleNoteTextStyle = "Bold,Italic";

            if (string.Equals(holiday.KioskIdleNoteTextStyle, "boldItalic", StringComparison.Ordinal))
                holiday.KioskIdleNoteTextStyle = "Bold,Italic";

            if (string.IsNullOrWhiteSpace(holiday.KioskIdleSubTextFontFamily))
                holiday.KioskIdleSubTextFontFamily = "Default";

            if (holiday.KioskIdleSubTextFontSize <= 0)
                holiday.KioskIdleSubTextFontSize = 25;

            if (string.IsNullOrWhiteSpace(holiday.KioskIdleSubTextTextStyle))
                holiday.KioskIdleSubTextTextStyle = "None";

            if (string.Equals(holiday.KioskIdleSubTextTextStyle, "normal", StringComparison.Ordinal))
                holiday.KioskIdleSubTextTextStyle = "None";

            return holiday;
        }

        #endregion

        #region Vacation Type Methods

        public IEnumerable<VacationType> GetVacationTypes()
        {
            return _db.GetCollection<VacationType>("vacationTypes").FindAll();
        }

        public VacationType? GetVacationTypeById(int id)
        {
            return _db.GetCollection<VacationType>("vacationTypes").FindById(id);
        }

        public void AddVacationType(VacationType vacationType)
        {
            _db.GetCollection<VacationType>("vacationTypes").Insert(vacationType);
        }

        public void UpdateVacationType(VacationType vacationType)
        {
            _db.GetCollection<VacationType>("vacationTypes").Update(vacationType);
        }

        public void DeleteVacationType(int id)
        {
            _db.GetCollection<VacationType>("vacationTypes").Delete(id);
        }

        #endregion

        #region Vacation Methods

        public IEnumerable<Vacation> GetVacations()
        {
            return _db.GetCollection<Vacation>("vacations").FindAll();
        }

        public IEnumerable<Vacation> GetVacationsInRange(DateTime from, DateTime to)
        {
            var fromDate = from.Date;
            var toDate = to.Date;

            return _db.GetCollection<Vacation>("vacations")
                .Find(v => v.IsActive && v.StartDate <= toDate && v.EndDate >= fromDate);
        }

        public Vacation? GetVacationById(int id)
        {
            return _db.GetCollection<Vacation>("vacations").FindById(id);
        }

        public void AddVacation(Vacation vacation)
        {
            vacation.StartDate = vacation.StartDate.Date;
            vacation.EndDate = vacation.EndDate.Date;
            _db.GetCollection<Vacation>("vacations").Insert(vacation);
        }

        public void UpdateVacation(Vacation vacation)
        {
            vacation.StartDate = vacation.StartDate.Date;
            vacation.EndDate = vacation.EndDate.Date;
            _db.GetCollection<Vacation>("vacations").Update(vacation);
        }

        public void DeleteVacation(int id)
        {
            _db.GetCollection<Vacation>("vacations").Delete(id);
        }

        #endregion

        #region Vacation Request Methods

        public IEnumerable<VacationRequest> GetVacationRequests()
        {
            return _db.GetCollection<VacationRequest>("vacationRequests").FindAll();
        }

        public IEnumerable<VacationRequest> GetVacationRequestsInRange(DateTime from, DateTime to)
        {
            var fromDate = from.Date;
            var toDate = to.Date;

            return _db.GetCollection<VacationRequest>("vacationRequests")
                .Find(r => r.StartDate <= toDate && r.EndDate >= fromDate);
        }

        public VacationRequest? GetVacationRequestById(int id)
        {
            return _db.GetCollection<VacationRequest>("vacationRequests").FindById(id);
        }

        public void AddVacationRequest(VacationRequest request)
        {
            request.StartDate = request.StartDate.Date;
            request.EndDate = request.EndDate.Date;
            _db.GetCollection<VacationRequest>("vacationRequests").Insert(request);
        }

        public void UpdateVacationRequest(VacationRequest request)
        {
            request.StartDate = request.StartDate.Date;
            request.EndDate = request.EndDate.Date;
            request.UpdatedAt = DateTime.UtcNow;
            _db.GetCollection<VacationRequest>("vacationRequests").Update(request);
        }

        public void DeleteVacationRequest(int id)
        {
            _db.GetCollection<VacationRequest>("vacationRequests").Delete(id);
        }

        #endregion

        #region Missing Punch Request Methods

        public IEnumerable<MissingPunchRequest> GetMissingPunchRequests()
        {
            return _db.GetCollection<MissingPunchRequest>("missingPunchRequests").FindAll();
        }

        public IEnumerable<MissingPunchRequest> GetMissingPunchRequestsInRange(DateTime from, DateTime to)
        {
            var fromDate = from.Date;
            var toExclusive = to.Date.AddDays(1);

            return _db.GetCollection<MissingPunchRequest>("missingPunchRequests")
                .Find(r => r.RequestedTimestamp >= fromDate && r.RequestedTimestamp < toExclusive);
        }

        public MissingPunchRequest? GetMissingPunchRequestById(int id)
        {
            return _db.GetCollection<MissingPunchRequest>("missingPunchRequests").FindById(id);
        }

        public void AddMissingPunchRequest(MissingPunchRequest request)
        {
            _db.GetCollection<MissingPunchRequest>("missingPunchRequests").Insert(request);
        }

        public void UpdateMissingPunchRequest(MissingPunchRequest request)
        {
            request.UpdatedAt = DateTime.UtcNow;
            _db.GetCollection<MissingPunchRequest>("missingPunchRequests").Update(request);
        }

        public void DeleteMissingPunchRequest(int id)
        {
            _db.GetCollection<MissingPunchRequest>("missingPunchRequests").Delete(id);
        }

        #endregion

        #region Hour Adjustment Methods

        public IEnumerable<HourAdjustment> GetHourAdjustments()
        {
            return _db.GetCollection<HourAdjustment>("hourAdjustments").FindAll();
        }

        public IEnumerable<HourAdjustment> GetHourAdjustmentsInRange(DateTime from, DateTime to)
        {
            var fromDate = from.Date;
            var toDate = to.Date;

            return _db.GetCollection<HourAdjustment>("hourAdjustments")
                .Find(a => a.Date >= fromDate && a.Date <= toDate);
        }

        public HourAdjustment? GetHourAdjustmentById(int id)
        {
            return _db.GetCollection<HourAdjustment>("hourAdjustments").FindById(id);
        }

        public HourAdjustment? GetHourAdjustment(int employeeId, DateTime date)
        {
            var adjustmentDate = date.Date;
            return _db.GetCollection<HourAdjustment>("hourAdjustments")
                .FindOne(a => a.EmployeeId == employeeId && a.Date == adjustmentDate);
        }

        public void AddHourAdjustment(HourAdjustment adjustment)
        {
            adjustment.Date = adjustment.Date.Date;
            _db.GetCollection<HourAdjustment>("hourAdjustments").Insert(adjustment);
        }

        public void UpdateHourAdjustment(HourAdjustment adjustment)
        {
            adjustment.Date = adjustment.Date.Date;
            _db.GetCollection<HourAdjustment>("hourAdjustments").Update(adjustment);
        }

        public void DeleteHourAdjustment(int id)
        {
            _db.GetCollection<HourAdjustment>("hourAdjustments").Delete(id);
        }

        #endregion

        #region Variance Resolution Methods

        public IEnumerable<VarianceResolution> GetVarianceResolutionsInRange(DateTime from, DateTime to)
        {
            var fromDate = from.Date;
            var toDate = to.Date;
            return _db.GetCollection<VarianceResolution>("varianceResolutions")
                .Find(r => r.Date >= fromDate && r.Date <= toDate);
        }

        public VarianceResolution? GetVarianceResolution(int employeeId, DateTime date, string punchType)
        {
            var resolutionDate = date.Date;
            var normalizedPunchType = punchType ?? string.Empty;
            return _db.GetCollection<VarianceResolution>("varianceResolutions")
                .FindOne(r => r.EmployeeId == employeeId && r.Date == resolutionDate && r.PunchType == normalizedPunchType);
        }

        public void AddVarianceResolution(VarianceResolution resolution)
        {
            resolution.Date = resolution.Date.Date;
            _db.GetCollection<VarianceResolution>("varianceResolutions").Insert(resolution);
        }

        public void UpdateVarianceResolution(VarianceResolution resolution)
        {
            resolution.Date = resolution.Date.Date;
            _db.GetCollection<VarianceResolution>("varianceResolutions").Update(resolution);
        }

        public void DeleteVarianceResolution(int id)
        {
            _db.GetCollection<VarianceResolution>("varianceResolutions").Delete(id);
        }

        #endregion

        #region Administration Methods

        public AdministrationSettings GetAdministrationSettings()
        {
            var collection = _db.GetCollection<AdministrationSettings>("administrationSettings");
            var settings = collection.FindById(1);
            if (settings != null)
            {
                if (settings.CalendarPunchGraceMinutes <= 0)
                    settings.CalendarPunchGraceMinutes = 15;

                if (settings.MissingInLookbackMinutes <= 0)
                    settings.MissingInLookbackMinutes = 120;

                if (string.IsNullOrWhiteSpace(settings.KioskBackgroundColor))
                    settings.KioskBackgroundColor = "#1c1c1c";

                if (string.IsNullOrWhiteSpace(settings.KioskTextColor))
                    settings.KioskTextColor = "#ffffff";

                if (string.IsNullOrWhiteSpace(settings.KioskSubTextColor))
                    settings.KioskSubTextColor = "#c1c1c1";

                if (string.IsNullOrWhiteSpace(settings.KioskIdleNoteFontFamily))
                    settings.KioskIdleNoteFontFamily = "Default";

                if (settings.KioskIdleNoteFontSize <= 0)
                    settings.KioskIdleNoteFontSize = 34;

                if (string.IsNullOrWhiteSpace(settings.KioskIdleNoteTextStyle))
                    settings.KioskIdleNoteTextStyle = "Bold";

                if (string.IsNullOrWhiteSpace(settings.KioskIdleSubTextFontFamily))
                    settings.KioskIdleSubTextFontFamily = "Default";

                if (settings.KioskIdleSubTextFontSize <= 0)
                    settings.KioskIdleSubTextFontSize = 14;

                if (string.IsNullOrWhiteSpace(settings.KioskIdleSubTextTextStyle))
                    settings.KioskIdleSubTextTextStyle = "None";

                if (settings.SmtpPort <= 0)
                    settings.SmtpPort = 587;

                if (settings.KioskOfflineThresholdMinutes <= 0)
                    settings.KioskOfflineThresholdMinutes = 5;

                if (settings.OneCSyncIntervalMinutes <= 0)
                    settings.OneCSyncIntervalMinutes = 15;

                return settings;
            }

            settings = new AdministrationSettings();
            collection.Upsert(settings);
            return settings;
        }

        public void SaveAdministrationSettings(AdministrationSettings settings)
        {
            settings.Id = 1;
            _db.GetCollection<AdministrationSettings>("administrationSettings").Upsert(settings);
        }

        public IEnumerable<AutoPunchOutRunLog> GetAutoPunchOutRunLogs(int take = 50)
        {
            return _db.GetCollection<AutoPunchOutRunLog>("autoPunchOutRunLogs")
                .FindAll()
                .OrderByDescending(r => r.StartedAt)
                .Take(take);
        }

        public AutoPunchOutRunLog? GetAutoPunchOutRunLogById(int id)
        {
            return _db.GetCollection<AutoPunchOutRunLog>("autoPunchOutRunLogs").FindById(id);
        }

        public void AddAutoPunchOutRunLog(AutoPunchOutRunLog runLog)
        {
            _db.GetCollection<AutoPunchOutRunLog>("autoPunchOutRunLogs").Insert(runLog);
        }

        public IEnumerable<KioskNotificationLog> GetKioskNotificationLogs(int take = 50)
        {
            return _db.GetCollection<KioskNotificationLog>("kioskNotificationLogs")
                .FindAll()
                .OrderByDescending(l => l.TimestampUtc)
                .Take(take);
        }

        public void AddKioskNotificationLog(KioskNotificationLog log)
        {
            log.TimestampUtc = log.TimestampUtc == default ? DateTime.UtcNow : log.TimestampUtc;
            _db.GetCollection<KioskNotificationLog>("kioskNotificationLogs").Insert(log);
        }

        public IEnumerable<AppStartupLog> GetAppStartupLogs(int take = 20)
        {
            return _db.GetCollection<AppStartupLog>("appStartupLogs")
                .FindAll()
                .OrderByDescending(l => l.StartedAt)
                .Take(take);
        }

        public int GetAppStartupLogCount()
        {
            return _db.GetCollection<AppStartupLog>("appStartupLogs").Count();
        }

        public void AddAppStartupLog(AppStartupLog log)
        {
            log.StartedAt = log.StartedAt == default ? DateTime.Now : log.StartedAt;
            _db.GetCollection<AppStartupLog>("appStartupLogs").Insert(log);
        }

        public IEnumerable<KioskDevice> GetKioskDevices()
        {
            return _db.GetCollection<KioskDevice>("kioskDevices")
                .FindAll()
                .OrderBy(d => string.IsNullOrWhiteSpace(d.DisplayNameOverride) ? d.DeviceName : d.DisplayNameOverride)
                .ThenBy(d => d.DeviceId);
        }

        public KioskDevice? GetKioskDeviceByDeviceId(string deviceId)
        {
            var normalizedDeviceId = (deviceId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(normalizedDeviceId))
                return null;

            return _db.GetCollection<KioskDevice>("kioskDevices")
                .FindOne(d => d.DeviceId == normalizedDeviceId);
        }

        public void UpsertKioskDevice(KioskDevice kioskDevice)
        {
            kioskDevice.DeviceId = (kioskDevice.DeviceId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(kioskDevice.DeviceId))
                return;

            var collection = _db.GetCollection<KioskDevice>("kioskDevices");
            var existing = collection.FindOne(d => d.DeviceId == kioskDevice.DeviceId);
            if (existing == null)
            {
                kioskDevice.CreatedAtUtc = kioskDevice.CreatedAtUtc == default ? DateTime.UtcNow : kioskDevice.CreatedAtUtc;
                collection.Insert(kioskDevice);
                return;
            }

            kioskDevice.Id = existing.Id;
            kioskDevice.CreatedAtUtc = existing.CreatedAtUtc;
            kioskDevice.UpdatedAtUtc = DateTime.UtcNow;
            collection.Update(kioskDevice);
        }

        public IEnumerable<TelegramChatRequest> GetTelegramChatRequests()
        {
            return _db.GetCollection<TelegramChatRequest>("telegramChatRequests")
                .FindAll()
                .OrderBy(r => r.IsApproved)
                .ThenByDescending(r => r.LastSeenAtUtc);
        }

        public TelegramChatRequest? GetTelegramChatRequestByChatId(string chatId)
        {
            var normalizedChatId = (chatId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(normalizedChatId))
                return null;

            return _db.GetCollection<TelegramChatRequest>("telegramChatRequests")
                .FindOne(r => r.ChatId == normalizedChatId);
        }

        public void UpsertTelegramChatRequest(TelegramChatRequest request)
        {
            request.ChatId = (request.ChatId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(request.ChatId))
                return;

            var collection = _db.GetCollection<TelegramChatRequest>("telegramChatRequests");
            var existing = collection.FindOne(r => r.ChatId == request.ChatId);
            if (existing == null)
            {
                request.FirstSeenAtUtc = request.FirstSeenAtUtc == default ? DateTime.UtcNow : request.FirstSeenAtUtc;
                request.LastSeenAtUtc = request.LastSeenAtUtc == default ? DateTime.UtcNow : request.LastSeenAtUtc;
                collection.Insert(request);
                return;
            }

            request.Id = existing.Id;
            request.FirstSeenAtUtc = existing.FirstSeenAtUtc;
            request.ApprovedAtUtc = request.IsApproved
                ? existing.ApprovedAtUtc ?? request.ApprovedAtUtc ?? DateTime.UtcNow
                : null;
            request.LastSeenAtUtc = request.LastSeenAtUtc == default ? DateTime.UtcNow : request.LastSeenAtUtc;
            collection.Update(request);
        }

        #endregion

        #region 1C Exchange Methods

        public OneCSyncStatus GetOneCSyncStatus()
        {
            return _db.GetCollection<OneCSyncStatus>("oneCSyncStatus").FindById(1) ?? new OneCSyncStatus();
        }

        public void SaveOneCSyncStatus(OneCSyncStatus status)
        {
            status.Id = 1;
            _db.GetCollection<OneCSyncStatus>("oneCSyncStatus").Upsert(status);
        }

        public IEnumerable<OneCPunchSyncState> GetOneCPunchSyncStates()
        {
            return _db.GetCollection<OneCPunchSyncState>("oneCPunchSync").FindAll();
        }

        public void UpsertOneCPunchSyncState(OneCPunchSyncState state)
        {
            _db.GetCollection<OneCPunchSyncState>("oneCPunchSync").Upsert(state);
        }

        public void DeleteOneCPunchSyncState(int punchId)
        {
            _db.GetCollection<OneCPunchSyncState>("oneCPunchSync").Delete(punchId);
        }

        public IEnumerable<OneCAdjustmentSyncState> GetOneCAdjustmentSyncStates()
        {
            return _db.GetCollection<OneCAdjustmentSyncState>("oneCAdjustmentSync").FindAll();
        }

        public void UpsertOneCAdjustmentSyncState(OneCAdjustmentSyncState state)
        {
            _db.GetCollection<OneCAdjustmentSyncState>("oneCAdjustmentSync").Upsert(state);
        }

        public void DeleteOneCAdjustmentSyncState(string key)
        {
            _db.GetCollection<OneCAdjustmentSyncState>("oneCAdjustmentSync").Delete(key);
        }

        #endregion

        #region Calendar Methods

        public Dictionary<DateTime, List<CalendarEntry>> GetCalendarEntriesForMonth(
            int year, int month, int? employeeId, int? organisationId, int? departmentId)
        {
            // âœ… Prevent ArgumentOutOfRangeException (invalid year/month coming from controller/querystring)
            var now = DateTime.Now;

            int safeYear = year;
            if (safeYear < 1 || safeYear > 9999)
                safeYear = now.Year;

            int safeMonth = month;
            if (safeMonth < 1 || safeMonth > 12)
                safeMonth = now.Month;

            var firstDay = new DateTime(safeYear, safeMonth, 1);
            var nextMonthFirstDay = firstDay.AddMonths(1);

            var filteredEmployees = _db.GetCollection<Employee>()
                .Find(e =>
                    (!organisationId.HasValue || e.OrganisationId == organisationId.Value) &&
                    (!departmentId.HasValue || e.DepartmentId == departmentId.Value) &&
                    (!employeeId.HasValue || e.Id == employeeId.Value))
                .ToList();
            var employeeIds = filteredEmployees.Select(e => e.Id).ToHashSet();
            var employeeLookup = filteredEmployees.ToDictionary(e => e.Id);

            // Build calendar entries
            var result = new Dictionary<DateTime, List<CalendarEntry>>();

            // If no employees match filters, return empty calendar data
            if (!employeeIds.Any())
                return result;

            // Get punches for the month
            var punches = _db.GetCollection<Punch>()
                .Find(p => p.Timestamp >= firstDay &&
                           p.Timestamp < nextMonthFirstDay)
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .ToList();

            // EndDate is the last shift start date, not necessarily the final punch-out date.
            var firstScheduleDay = firstDay.AddDays(-1);
            var schedules = _db.GetCollection<Schedule>()
                .Find(s => s.StartDate < nextMonthFirstDay &&
                           s.EndDate >= firstScheduleDay)
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .ToList();

            var vacationTypes = _db.GetCollection<VacationType>("vacationTypes")
                .FindAll()
                .ToDictionary(v => v.Id);

            var vacations = _db.GetCollection<Vacation>("vacations")
                .Find(v => v.IsActive &&
                           v.StartDate < nextMonthFirstDay &&
                           v.EndDate >= firstDay)
                .Where(v => employeeIds.Contains(v.EmployeeId))
                .ToList();

            var hourAdjustments = _db.GetCollection<HourAdjustment>("hourAdjustments")
                .Find(a => a.Date >= firstDay && a.Date < nextMonthFirstDay)
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .ToList();

            // Add punch entries (UPDATED to include PunchId and PunchType)
            foreach (var punch in punches)
            {
                employeeLookup.TryGetValue(punch.EmployeeId, out var employee);
                var date = punch.Timestamp.Date;

                if (!result.ContainsKey(date))
                    result[date] = new List<CalendarEntry>();

                result[date].Add(new CalendarEntry
                {
                    Date = date,
                    IsPunch = true,
                    PunchId = punch.Id,
                    PunchTime = punch.Timestamp,
                    PunchType = punch.PunchType,
                    Note = punch.Note,
                    IsManualCreated = punch.IsManualCreated,
                    IsManualEdited = punch.IsManualEdited,
                    IsAutoPunchOut = punch.IsAutoPunchOut,
                    IsWebPunch = punch.IsWebPunch,
                    PunchImageUrl = string.IsNullOrWhiteSpace(punch.ImageUrl) ? null : punch.ImageUrl,
                    PunchCreatedAt = punch.CreatedAt,
                    EmployeeName = employee?.FullName ?? "Unknown",
                    EmployeeId = punch.EmployeeId
                });
            }

            // Add schedule entries
            foreach (var schedule in schedules)
            {
                employeeLookup.TryGetValue(schedule.EmployeeId, out var employee);
                var isOvernightShift = schedule.ShiftEnd < schedule.ShiftStart;
                var isNightShift = IsNightSchedule(schedule);

                // Include one day before the month so overnight shifts that start in the
                // previous month can still render their continuation on the first day here.
                for (var date = firstScheduleDay; date < nextMonthFirstDay; date = date.AddDays(1))
                {
                    var isScheduledDay =
                        (schedule.Days == null || schedule.Days.Count == 0 || schedule.Days.Contains(date.DayOfWeek)) &&
                        date.Date >= schedule.StartDate.Date &&
                        date.Date <= schedule.EndDate.Date;

                    if (isScheduledDay)
                    {
                        if (date >= firstDay)
                        {
                            if (!result.ContainsKey(date))
                                result[date] = new List<CalendarEntry>();

                            result[date].Add(new CalendarEntry
                            {
                                Date = date,
                                IsPunch = false,
                                ScheduleId = schedule.Id,
                                ScheduleStart = schedule.ShiftStart,
                                ScheduleEnd = isOvernightShift ? new TimeSpan(23, 59, 0) : schedule.ShiftEnd,
                                ScheduleType = schedule.ScheduleType,
                                ScheduleNote = schedule.Note,
                                IsNightShift = isNightShift,
                                IsOvernightShift = isOvernightShift,
                                IsScheduleContinuation = false,
                                EmployeeName = employee?.FullName ?? "Unknown",
                                EmployeeId = schedule.EmployeeId
                            });
                        }

                        if (isOvernightShift)
                        {
                            var nextDate = date.AddDays(1);
                            if (nextDate >= firstDay && nextDate < nextMonthFirstDay)
                            {
                                if (!result.ContainsKey(nextDate))
                                    result[nextDate] = new List<CalendarEntry>();

                                result[nextDate].Add(new CalendarEntry
                                {
                                    Date = nextDate,
                                    IsPunch = false,
                                    ScheduleId = schedule.Id,
                                    ScheduleStart = TimeSpan.Zero,
                                    ScheduleEnd = schedule.ShiftEnd,
                                    ScheduleType = schedule.ScheduleType,
                                    ScheduleNote = schedule.Note,
                                    IsNightShift = isNightShift,
                                    IsOvernightShift = isOvernightShift,
                                    IsScheduleContinuation = true,
                                    EmployeeName = employee?.FullName ?? "Unknown",
                                    EmployeeId = schedule.EmployeeId
                                });
                            }
                        }
                    }
                }
            }

            foreach (var vacation in vacations)
            {
                employeeLookup.TryGetValue(vacation.EmployeeId, out var employee);
                vacationTypes.TryGetValue(vacation.VacationTypeId, out var vacationType);

                var from = vacation.StartDate.Date < firstDay ? firstDay : vacation.StartDate.Date;
                var to = vacation.EndDate.Date >= nextMonthFirstDay ? nextMonthFirstDay.AddDays(-1) : vacation.EndDate.Date;

                for (var date = from; date <= to; date = date.AddDays(1))
                {
                    if (!result.ContainsKey(date))
                        result[date] = new List<CalendarEntry>();

                    result[date].Add(new CalendarEntry
                    {
                        Date = date,
                        IsVacation = true,
                        VacationId = vacation.Id,
                        VacationTypeId = vacation.VacationTypeId,
                        VacationTypeName = vacationType?.Name ?? "Vacation",
                        VacationTypeAbbreviation = vacationType?.Abbreviation ?? "VAC",
                        VacationStartDate = vacation.StartDate.Date,
                        VacationEndDate = vacation.EndDate.Date,
                        VacationNotes = vacation.Notes,
                        EmployeeName = employee?.FullName ?? "Unknown",
                        EmployeeId = vacation.EmployeeId
                    });
                }
            }

            foreach (var adjustment in hourAdjustments)
            {
                employeeLookup.TryGetValue(adjustment.EmployeeId, out var employee);
                var date = adjustment.Date.Date;

                if (!result.ContainsKey(date))
                    result[date] = new List<CalendarEntry>();

                result[date].Add(new CalendarEntry
                {
                    Date = date,
                    IsHourAdjustment = true,
                    HourAdjustmentId = adjustment.Id,
                    OvertimeHours = adjustment.OvertimeHours,
                    LateComingHours = adjustment.LateComingHours,
                    HourAdjustmentNote = adjustment.Note,
                    EmployeeName = employee?.FullName ?? "Unknown",
                    EmployeeId = adjustment.EmployeeId
                });
            }

            return result;
        }

        private static bool IsNightSchedule(Schedule schedule)
        {
            var scheduleType = schedule.ScheduleType ?? string.Empty;
            return schedule.ShiftEnd < schedule.ShiftStart ||
                   scheduleType.Contains("night", StringComparison.OrdinalIgnoreCase) ||
                   scheduleType.Contains("\u10E6\u10D0\u10DB", StringComparison.OrdinalIgnoreCase);
        }

        #endregion
    }
}


