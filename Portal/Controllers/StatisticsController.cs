using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Portal.Data;
using Portal.ViewModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Portal.Controllers
{
    public class StatisticsController : Controller
    {
        private readonly AcademyContext _context;

        public StatisticsController(AcademyContext context)
        {
            _context = context;
        }

        [Authorize(Roles = "User, SuperAdmin")]
        public async Task<IActionResult> IndexInst()
        {
            return View(await _context.Institutes
                .OrderBy(i => i.Arch)
                    .ThenBy(i => i.Name)
                .ToListAsync());
        }

        [Authorize(Roles = "User, SuperAdmin")]
        public async Task<IActionResult> IndexGroups(string searchString)
        {
            var groups = from g in _context.Groups
                         select g;

            var intitutes = from i in _context.Institutes
                            orderby i.Name
                            select i;

            if (!String.IsNullOrEmpty(searchString))
            {
                groups = groups.Where(g => g.Name == searchString || g.DateExit.Year.ToString() == searchString || g.DateEnter.Year.ToString() == searchString);
            }

            ViewBag.Institutes = intitutes;

            return View(await groups
                .Include(g => g.Speciality)
                    .ThenInclude(s => s.Institute)
                .AsNoTracking()
                .OrderBy(g => g.DateEnter)
                .OrderBy(i => i.InstituteID)
                .ToListAsync());
        }

        [Authorize(Roles = "User, SuperAdmin")]
        public async Task<IActionResult> IndexStudents(string searchString)
        {
            var students = from s in _context.Students
                           select s;

            students = students.Where(s => s.LastName == searchString);

            return View(await students.AsNoTracking()
                .Include(s => s.Group)
                    .ThenInclude(g => g.Speciality)
                        .ThenInclude(s => s.Institute)
                .OrderBy(s => s.LastName)
                .ToListAsync());
        }

        [Authorize(Roles = "User, SuperAdmin")]
        public async Task<IActionResult> IndexSpeciality()
        {
            var rawData = await _context.Groups
                .Select(g => new
                {
                    g.Speciality.SpecialityID,
                    g.Speciality.Name,
                    Year = g.DateEnter.Year
                })
                .ToListAsync();

            var specialityYears = rawData
                .GroupBy(x => new { x.SpecialityID, x.Name })
                .Select(g => new SpecialityYears
                {
                    SpecialityID = g.Key.SpecialityID,
                    SpecialityName = g.Key.Name,
                    Years = g.Select(x => x.Year)
                             .Distinct()
                             .OrderBy(y => y)
                             .ToList()
                })
                .ToList();

            return View(specialityYears);
        }

    }
}