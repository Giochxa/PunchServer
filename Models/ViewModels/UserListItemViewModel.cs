using System.Collections.Generic;

namespace PunchServerMVC.Models.ViewModels
{
    public class UserListItemViewModel
    {
        public string UserId { get; set; } = string.Empty;
        public int EmployeeId { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string PersonalId { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public bool MustChangePassword { get; set; }
        public IList<string> Roles { get; set; } = new List<string>();
        public List<int> ManagerDepartmentIds { get; set; } = new();
        public List<int> ManagerSubDepartmentIds { get; set; } = new();
        public List<AuditLog> History { get; set; } = new();
    }
}
