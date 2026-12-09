using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System.Collections.Generic;
using System.Linq;

namespace PunchServerMVC.Controllers
{
    public class OrganisationController : Controller
    {
        private readonly IRepository _repo;
        private readonly IStringLocalizer<SharedResource> _localizer;

        public OrganisationController(IRepository repo, IStringLocalizer<SharedResource> localizer)
        {
            _repo = repo;
            _localizer = localizer;
        }

        public IActionResult Index()
        {
            var organisations = _repo.GetOrganisations();
            return View(organisations);
        }

        public IActionResult Create() => View();

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(Organisation model)
        {
            if (!ModelState.IsValid) return View(model);

            _repo.AddOrganisation(model);
            TempData["Success"] = "Organisation added successfully.";
            return RedirectToAction("Index", "Settings", new { activeTab = "organisations" });
        }

        public IActionResult Edit(int id)
        {
            var item = _repo.GetOrganisationById(id);
            return item == null ? NotFound() : View(item);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Edit(Organisation model)
        {
            if (!ModelState.IsValid) return View(model);

            model.OneCCode = _repo.GetOrganisationById(model.Id)?.OneCCode;
            _repo.UpdateOrganisation(model);
            TempData["Success"] = "Organisation updated successfully.";
            return RedirectToAction("Index", "Settings", new { activeTab = "organisations" });
        }

        [HttpPost]
[ValidateAntiForgeryToken]
public IActionResult Delete(int id)
{
    if (_repo.GetEmployees().Any(e => e.OrganisationId == id) ||
        _repo.GetDepartments().Any(d => d.OrganisationId == id))
    {
        TempData["Error"] = _localizer["CannotDeleteOrganisationInUse"].Value;
        return RedirectToAction("Index", "Settings", new { activeTab = "organisations" });
    }

    _repo.DeleteOrganisation(id);
    TempData["Success"] = _localizer["OrganisationDeletedSuccessfully"].Value;
    return RedirectToAction("Index", "Settings", new { activeTab = "organisations" });
}


        [HttpGet("api/organisations")]
        public IActionResult GetOrganisations()
        {
            var list = _repo.GetOrganisations();
            return Ok(list);
        }
    }
}
