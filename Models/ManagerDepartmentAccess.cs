namespace PunchServerMVC.Models
{
    public class ManagerDepartmentAccess
    {
        public int Id { get; set; }
        public string UserId { get; set; } = string.Empty;
        public int DepartmentId { get; set; }
    }
}
