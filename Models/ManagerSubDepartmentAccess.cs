namespace PunchServerMVC.Models
{
    public class ManagerSubDepartmentAccess
    {
        public int Id { get; set; }
        public string UserId { get; set; } = string.Empty;
        public int SubDepartmentId { get; set; }
    }
}
