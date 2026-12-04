using System.Collections.Generic;
using PunchServerMVC.Models;

namespace PunchServerMVC.Models.ViewModels
{
    public class SubDepartmentFormViewModel
    {
        public SubDepartment SubDepartment { get; set; } = new();
        public List<Department> Departments { get; set; } = new();
    }
}
