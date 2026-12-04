using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;
using System.Linq;
using System;
using System.Collections.Generic;

namespace PunchServerMVC.Controllers
{
    public class DepartmentController : Controller
    {
        private readonly IRepository _repo;
        private readonly IStringLocalizer<SharedResource> _localizer;

        public DepartmentController(IRepository repo, IStringLocalizer<SharedResource> localizer)
        {
            _repo = repo;
            _localizer = localizer;
        }

        public IActionResult Index()
        {
            var departments = _repo.GetDepartments();
            return View(departments);
        }

        public IActionResult Create()
        {
            var vm = new DepartmentFormViewModel
            {
                Organisations = _repo.GetOrganisations()
            };
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(DepartmentFormViewModel model, List<DayOfWeek> workingDays)
        {
            model.Department.WorkingDays = VacationDayCalculator.SerializeWorkingDays(
                workingDays.Any() ? workingDays : VacationDayCalculator.DefaultWorkingDays);

            if (!ModelState.IsValid)
            {
                model.Organisations = _repo.GetOrganisations(); // Reload list
                return View(model);
            }

            _repo.AddDepartment(model.Department);
            TempData["Success"] = "Department added successfully.";
            return RedirectToAction("Index", "Settings", new { activeTab = "departments" });
        }
        public IActionResult Edit(int id)
        {
            var department = _repo.GetDepartmentById(id);
            if (department == null) return NotFound();

            var vm = new DepartmentFormViewModel
            {
                Department = department,
                Organisations = _repo.GetOrganisations()
            };

            return View(vm);
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Edit(DepartmentFormViewModel model, List<DayOfWeek> workingDays)
        {
            model.Department.WorkingDays = VacationDayCalculator.SerializeWorkingDays(
                workingDays.Any() ? workingDays : VacationDayCalculator.DefaultWorkingDays);

            if (!ModelState.IsValid)
            {
                model.Organisations = _repo.GetOrganisations(); // reload dropdown
                return View(model);
            }

            _repo.UpdateDepartment(model.Department);
            TempData["Success"] = "Department updated successfully.";
            return RedirectToAction("Index", "Settings", new { activeTab = "departments" });
        }


        [HttpPost]
[ValidateAntiForgeryToken]
public IActionResult Delete(int id)
{
    if (_repo.GetEmployees().Any(e => e.DepartmentId == id))
    {
        TempData["Error"] = _localizer["CannotDeleteDepartmentInUse"].Value;
        return RedirectToAction("Index", "Settings", new { activeTab = "departments" });
    }

    if (_repo.GetSubDepartments().Any(s => s.DepartmentId == id))
    {
        TempData["Error"] = _localizer["CannotDeleteDepartmentWithSubDepartments"].Value;
        return RedirectToAction("Index", "Settings", new { activeTab = "departments" });
    }

    _repo.DeleteDepartment(id);
    TempData["Success"] = _localizer["DepartmentDeletedSuccessfully"].Value;
    return RedirectToAction("Index", "Settings", new { activeTab = "departments" });
}


        [HttpGet("api/departments")]
        public IActionResult GetDepartments()
        {
            var list = _repo.GetDepartments();
            return Ok(list);
        }
        
        [HttpGet("api/departments/by-organisation/{organisationId}")]
public IActionResult GetByOrganisation(int organisationId)
{
    var departments = _repo
        .GetDepartments()
        .Where(d => d.OrganisationId == organisationId)
        .Select(d => new { d.Id, d.Name })
        .ToList();

    return Json(departments);
}

    }
}
