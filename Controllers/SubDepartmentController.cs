using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;

namespace PunchServerMVC.Controllers
{
    [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
    public class SubDepartmentController : Controller
    {
        private readonly IRepository _repo;
        private readonly IStringLocalizer<SharedResource> _localizer;

        public SubDepartmentController(IRepository repo, IStringLocalizer<SharedResource> localizer)
        {
            _repo = repo;
            _localizer = localizer;
        }

        public IActionResult Create()
        {
            return View(new SubDepartmentFormViewModel
            {
                Departments = _repo.GetDepartments().OrderBy(d => d.Name).ToList()
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(SubDepartmentFormViewModel model)
        {
            if (!ModelState.IsValid)
            {
                model.Departments = _repo.GetDepartments().OrderBy(d => d.Name).ToList();
                return View(model);
            }

            _repo.AddSubDepartment(model.SubDepartment);
            TempData["Success"] = _localizer["SubDepartmentSavedSuccessfully"].Value;
            return RedirectToAction("Index", "Settings", new { activeTab = "subdepartments" });
        }

        public IActionResult Edit(int id)
        {
            var subDepartment = _repo.GetSubDepartmentById(id);
            if (subDepartment == null)
                return NotFound();

            return View(new SubDepartmentFormViewModel
            {
                SubDepartment = subDepartment,
                Departments = _repo.GetDepartments().OrderBy(d => d.Name).ToList()
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Edit(SubDepartmentFormViewModel model)
        {
            if (!ModelState.IsValid)
            {
                model.Departments = _repo.GetDepartments().OrderBy(d => d.Name).ToList();
                return View(model);
            }

            _repo.UpdateSubDepartment(model.SubDepartment);
            TempData["Success"] = _localizer["SubDepartmentSavedSuccessfully"].Value;
            return RedirectToAction("Index", "Settings", new { activeTab = "subdepartments" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Delete(int id)
        {
            if (_repo.GetEmployees().Any(e => e.SubDepartmentId == id))
            {
                TempData["Error"] = _localizer["CannotDeleteSubDepartmentInUse"].Value;
                return RedirectToAction("Index", "Settings", new { activeTab = "subdepartments" });
            }

            _repo.DeleteSubDepartment(id);
            TempData["Success"] = _localizer["SubDepartmentDeletedSuccessfully"].Value;
            return RedirectToAction("Index", "Settings", new { activeTab = "subdepartments" });
        }

        [HttpGet("api/subdepartments/by-department/{departmentId}")]
        public IActionResult GetByDepartment(int departmentId)
        {
            var subDepartments = _repo.GetSubDepartments()
                .Where(s => s.DepartmentId == departmentId && s.IsActive)
                .OrderBy(s => s.Name)
                .Select(s => new { s.Id, s.Name })
                .ToList();

            return Json(subDepartments);
        }
    }
}
