namespace PunchServerMVC.Models
{
    public static class AuthRoles
    {
        public const string Admin = "Admin";
        public const string HR = "HR";
        public const string Manager = "Manager";
        public const string Employee = "Employee";

        public static readonly string[] All = { Admin, HR, Manager, Employee };
    }
}
