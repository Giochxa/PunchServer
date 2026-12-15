using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    public class HolidaysController : Controller
    {
        private readonly IRepository _repo;
        private readonly IStringLocalizer<SharedResource> _localizer;
        private readonly IWebHostEnvironment _env;

        public HolidaysController(IRepository repo, IStringLocalizer<SharedResource> localizer, IWebHostEnvironment env)
        {
            _repo = repo;
            _localizer = localizer;
            _env = env;
        }

        public IActionResult Index(int? year)
        {
            var selectedYear = year ?? DateTime.Today.Year;
            var holidays = _repo.GetHolidays()
                .Where(h => h.Date.Year == selectedYear)
                .OrderBy(h => h.Date)
                .ToList();

            ViewBag.SelectedYear = selectedYear;
            ViewBag.AvailableYears = _repo.GetHolidays()
                .Select(h => h.Date.Year)
                .Append(selectedYear)
                .Distinct()
                .OrderByDescending(y => y)
                .ToList();

            return View(holidays);
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "holidays")]
        public IActionResult Create()
        {
            return View(new Holiday
            {
                Date = DateTime.Today,
                IsActive = true,
                KioskIdleNoteFontFamily = "Default",
                KioskIdleNoteFontSize = 45,
                KioskIdleNoteTextStyle = "Bold,Italic",
                KioskIdleSubTextFontFamily = "Default",
                KioskIdleSubTextFontSize = 25,
                KioskIdleSubTextTextStyle = "None",
                KioskBackgroundColor = "#1c1c1c",
                KioskTextColor = "#ffffff",
                KioskSubTextColor = "#c1c1c1"
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "holidays")]
        public IActionResult Create(Holiday model, IFormFile? kioskIdleNoteImage,
            bool removeKioskImage = false)
        {
            model.Date = model.Date.Date;
            NormalizeHolidayKioskFields(model);
            SetKioskImageFromSource(model, null, removeKioskImage);

            if (_repo.GetHolidays().Any(h => h.Date.Date == model.Date.Date))
                ModelState.AddModelError(nameof(Holiday.Date), _localizer["HolidayAlreadyExistsForThisDate"].Value);

            if (!ModelState.IsValid)
                return View(model);

            if (kioskIdleNoteImage != null && kioskIdleNoteImage.Length > 0)
                model.KioskIdleNoteImageUrl = SaveKioskImage(kioskIdleNoteImage);

            _repo.AddHoliday(model);
            CleanupKioskImages();
            TempData["Success"] = _localizer["HolidayAddedSuccessfully"].Value;
            return RedirectToAction("Index", "Settings", new { activeTab = "holidays", year = model.Date.Year });
        }

        public IActionResult Edit(int id)
        {
            var holiday = _repo.GetHolidayById(id);
            return holiday == null ? NotFound() : View(holiday);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Edit(Holiday model, IFormFile? kioskIdleNoteImage, bool removeKioskImage = false,
            bool recopyKioskDesign = false)
        {
            var holiday = _repo.GetHolidayById(model.Id);
            if (holiday == null)
                return NotFound();

            // While the 1C exchange is on, the dates come from 1C: only the name, description and kiosk design are edited here.
            var oneCExchangeOn = _repo.GetAdministrationSettings().OneCExchangeEnabled;
            if (oneCExchangeOn)
            {
                model.Date = holiday.Date;
                model.IsActive = holiday.IsActive;
                ModelState.Remove(nameof(Holiday.Date));
                ModelState.Remove(nameof(Holiday.IsActive));
            }

            model.Date = model.Date.Date;
            NormalizeHolidayKioskFields(model);
            SetKioskImageFromSource(model, holiday, removeKioskImage, recopyKioskDesign);

            if (_repo.GetHolidays().Any(h => h.Id != model.Id && h.Date.Date == model.Date.Date))
                ModelState.AddModelError(nameof(Holiday.Date), _localizer["HolidayAlreadyExistsForThisDate"].Value);

            if (!ModelState.IsValid)
                return View(model);


            holiday.Date = model.Date;
            holiday.Name = model.Name;
            holiday.Description = model.Description;
            holiday.IsActive = model.IsActive;
            HolidayKioskDesign.Copy(model, holiday);
            holiday.KioskDesignSourceId = model.KioskDesignSourceId;

            if (kioskIdleNoteImage != null && kioskIdleNoteImage.Length > 0)
                holiday.KioskIdleNoteImageUrl = SaveKioskImage(kioskIdleNoteImage);

            holiday.UpdatedAt = DateTime.UtcNow;
            _repo.UpdateHoliday(holiday);
            CleanupKioskImages();
            TempData["Success"] = _localizer["HolidayUpdatedSuccessfully"].Value;
            return RedirectToAction("Index", "Settings", new { activeTab = "holidays", year = holiday.Date.Year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "holidays")]
        public IActionResult Delete(int id)
        {
            var holiday = _repo.GetHolidayById(id);
            _repo.DeleteHoliday(id);
            CleanupKioskImages();
            TempData["Success"] = _localizer["HolidayDeletedSuccessfully"].Value;
            return RedirectToAction("Index", "Settings", new { activeTab = "holidays", year = holiday?.Date.Year ?? DateTime.Today.Year });
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "holidays")]
        public IActionResult Copy(int year)
        {
            var targetYear = year + 1;
            var existingTargetDates = _repo.GetHolidays()
                .Where(h => h.Date.Year == targetYear)
                .Select(h => h.Date.Date)
                .ToHashSet();

            var model = new HolidayCopyViewModel
            {
                SourceYear = year,
                TargetYear = targetYear,
                Holidays = _repo.GetHolidays()
                    .Where(h => h.Date.Year == year)
                    .OrderBy(h => h.Date)
                    .Select(h =>
                    {
                        var targetDate = h.Date.Date.AddYears(1);
                        return new HolidayCopyRowViewModel
                        {
                            Include = !existingTargetDates.Contains(targetDate),
                            SourceDate = h.Date.Date,
                            Date = targetDate,
                            Name = h.Name,
                            Description = h.Description,
                            IsActive = h.IsActive,
                            KioskNoteActive = h.KioskNoteActive,
                            KioskIdleNote = h.KioskIdleNote,
                            KioskIdleSubText = h.KioskIdleSubText,
                            KioskIdleNoteFontFamily = h.KioskIdleNoteFontFamily,
                            KioskIdleNoteFontSize = h.KioskIdleNoteFontSize,
                            KioskIdleNoteTextStyle = h.KioskIdleNoteTextStyle,
                            KioskIdleSubTextFontFamily = h.KioskIdleSubTextFontFamily,
                            KioskIdleSubTextFontSize = h.KioskIdleSubTextFontSize,
                            KioskIdleSubTextTextStyle = h.KioskIdleSubTextTextStyle,
                            KioskBackgroundColor = h.KioskBackgroundColor,
                            KioskTextColor = h.KioskTextColor,
                            KioskSubTextColor = h.KioskSubTextColor,
                            KioskIdleNoteImageUrl = h.KioskIdleNoteImageUrl,
                            AlreadyExists = existingTargetDates.Contains(targetDate)
                        };
                    })
                    .ToList()
            };

            if (!model.Holidays.Any())
            {
                TempData["Error"] = $"No holidays found for {year}.";
                return RedirectToAction("Index", "Settings", new { activeTab = "holidays", year });
            }

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "holidays")]
        public IActionResult CopyConfirm(HolidayCopyViewModel model)
        {
            var includedRows = model.Holidays
                .Where(h => h.Include)
                .ToList();

            if (!includedRows.Any())
            {
                TempData["Error"] = "No holidays selected to copy.";
                return View("Copy", model);
            }

            for (var i = 0; i < model.Holidays.Count; i++)
            {
                if (!model.Holidays[i].Include)
                    continue;

                if (string.IsNullOrWhiteSpace(model.Holidays[i].Name))
                    ModelState.AddModelError($"Holidays[{i}].Name", "Name is required.");
            }

            if (!ModelState.IsValid)
                return View("Copy", model);

            var existingDates = _repo.GetHolidays()
                .Select(h => h.Date.Date)
                .ToHashSet();

            var added = 0;
            var skipped = 0;

            foreach (var row in includedRows.OrderBy(h => h.Date))
            {
                var date = row.Date.Date;
                if (existingDates.Contains(date))
                {
                    skipped++;
                    continue;
                }

                _repo.AddHoliday(new Holiday
                {
                    Date = date,
                    Name = row.Name.Trim(),
                    Description = string.IsNullOrWhiteSpace(row.Description) ? null : row.Description.Trim(),
                    IsActive = row.IsActive,
                    KioskNoteActive = row.KioskNoteActive,
                    KioskIdleNote = row.KioskIdleNote,
                    KioskIdleSubText = row.KioskIdleSubText,
                    KioskIdleNoteFontFamily = NormalizeFontFamily(row.KioskIdleNoteFontFamily),
                    KioskIdleNoteFontSize = NormalizeFontSize(row.KioskIdleNoteFontSize, 45),
                    KioskIdleNoteTextStyle = NormalizeTextStyle(row.KioskIdleNoteTextStyle, "Bold,Italic"),
                    KioskIdleSubTextFontFamily = NormalizeFontFamily(row.KioskIdleSubTextFontFamily),
                    KioskIdleSubTextFontSize = NormalizeFontSize(row.KioskIdleSubTextFontSize, 25),
                    KioskIdleSubTextTextStyle = NormalizeTextStyle(row.KioskIdleSubTextTextStyle, "None"),
                    KioskBackgroundColor = NormalizeColor(row.KioskBackgroundColor, "#1c1c1c"),
                    KioskTextColor = NormalizeColor(row.KioskTextColor, "#ffffff"),
                    KioskSubTextColor = NormalizeColor(row.KioskSubTextColor, "#c1c1c1"),
                    KioskIdleNoteImageUrl = row.KioskIdleNoteImageUrl,
                    CreatedAt = DateTime.UtcNow
                });

                existingDates.Add(date);
                added++;
            }

            TempData["Success"] = skipped > 0
                ? $"Copied {added} holidays. Skipped {skipped} duplicate dates."
                : $"Copied {added} holidays.";

            var redirectYear = includedRows.FirstOrDefault()?.Date.Year ?? model.TargetYear;
            CleanupKioskImages();
            return RedirectToAction("Index", "Settings", new { activeTab = "holidays", year = redirectYear });
        }

        private void SetKioskImageFromSource(Holiday model, Holiday? current, bool removeImage, bool recopy = false)
        {
            ViewBag.RecopyKioskDesign = recopy;
            ViewBag.RemoveKioskImage = removeImage;
            model.KioskIdleNoteImageUrl = current?.KioskIdleNoteImageUrl;
            if (model.KioskDesignSourceId is int sourceId && (recopy || sourceId != current?.KioskDesignSourceId))
            {
                var source = _repo.GetHolidayById(sourceId);
                if (source == null || source.Id == model.Id || source.Date.Year != model.Date.Year - 1 ||
                    !HolidayKioskDesign.HasContent(source))
                {
                    ModelState.AddModelError(string.Empty, _localizer["InvalidHolidayKioskDesignSource"].Value);
                    model.KioskDesignSourceId = current?.KioskDesignSourceId;
                    ViewBag.RecopyKioskDesign = false;
                }
                else
                {
                    model.KioskIdleNoteImageUrl = source.KioskIdleNoteImageUrl;
                }
            }
            if (removeImage)
                model.KioskIdleNoteImageUrl = null;
        }

        private void NormalizeHolidayKioskFields(Holiday holiday)
        {
            holiday.KioskBackgroundColor = NormalizeColor(holiday.KioskBackgroundColor, "#1c1c1c");
            holiday.KioskTextColor = NormalizeColor(holiday.KioskTextColor, "#ffffff");
            holiday.KioskSubTextColor = NormalizeColor(holiday.KioskSubTextColor, "#c1c1c1");
            holiday.KioskIdleNoteFontFamily = NormalizeFontFamily(holiday.KioskIdleNoteFontFamily);
            holiday.KioskIdleNoteFontSize = NormalizeFontSize(holiday.KioskIdleNoteFontSize, 45);
            holiday.KioskIdleNoteTextStyle = NormalizeTextStyle(holiday.KioskIdleNoteTextStyle, "Bold,Italic");
            holiday.KioskIdleSubTextFontFamily = NormalizeFontFamily(holiday.KioskIdleSubTextFontFamily);
            holiday.KioskIdleSubTextFontSize = NormalizeFontSize(holiday.KioskIdleSubTextFontSize, 25);
            holiday.KioskIdleSubTextTextStyle = NormalizeTextStyle(holiday.KioskIdleSubTextTextStyle, "None");
        }

        private static string NormalizeFontFamily(string? value)
        {
            return value is "Default" or "Arial" or "Segoe UI" or "Tahoma" or "Verdana" or "Georgia" or "Times New Roman" or "Courier New"
                ? value
                : "Default";
        }

        private static int NormalizeFontSize(int value, int fallback)
        {
            return value >= 8 && value <= 160 ? value : fallback;
        }

        private static string NormalizeTextStyle(string? value, string fallback = "None")
        {
            return value switch
            {
                "None" or "Bold" or "Italic" or "Bold,Italic" => value,
                "normal" => "None",
                "bold" => "Bold",
                "italic" => "Italic",
                "boldItalic" => "Bold,Italic",
                _ => fallback
            };
        }

        private static string NormalizeColor(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            var color = value.Trim();
            if (color.Length != 7 || color[0] != '#')
                return fallback;

            for (var i = 1; i < color.Length; i++)
            {
                if (!Uri.IsHexDigit(color[i]))
                    return fallback;
            }

            return color.ToLowerInvariant();
        }

        private string SaveKioskImage(IFormFile image)
        {
            var extension = Path.GetExtension(image.FileName);
            var safeExtension = string.IsNullOrWhiteSpace(extension) ? ".jpg" : extension.ToLowerInvariant();
            var fileName = $"kiosk_holiday_{DateTime.Now:yyyyMMdd_HHmmssfff}{safeExtension}";
            var folder = Path.Combine(_env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot"), "kiosk_images");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, fileName);

            using var stream = new FileStream(path, FileMode.Create);
            image.CopyTo(stream);

            return $"/kiosk_images/{fileName}";
        }

        private void CleanupKioskImages()
        {
            var folder = Path.Combine(_env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot"), "kiosk_images");
            if (!Directory.Exists(folder))
                return;

            var activeImageUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddKioskImage(activeImageUrls, _repo.GetAdministrationSettings().KioskIdleNoteImageUrl);

            // Disabled notes still own their images and may be enabled later.
            foreach (var holiday in _repo.GetHolidays())
                AddKioskImage(activeImageUrls, holiday.KioskIdleNoteImageUrl);

            foreach (var file in Directory.GetFiles(folder))
            {
                var url = "/kiosk_images/" + Path.GetFileName(file);
                if (!activeImageUrls.Contains(url))
                    System.IO.File.Delete(file);
            }
        }

        private static void AddKioskImage(HashSet<string> imageUrls, string? imageUrl)
        {
            if (!string.IsNullOrWhiteSpace(imageUrl) && imageUrl.StartsWith("/kiosk_images/", StringComparison.OrdinalIgnoreCase))
                imageUrls.Add(imageUrl);
        }
    }
}
