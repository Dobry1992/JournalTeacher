using DocumentFormat.OpenXml;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using Portal.Data;
using Portal.Helpers;
using Portal.Models;
using Portal.Models.Model;
using Portal.Services;
using Portal.ViewModel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Portal
{
    public class JournalsController : Controller
    {
        private readonly AcademyContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<JournalsController> _logger;
        private readonly UserNameService _userNameService;

        public JournalsController(
            AcademyContext context,
            IWebHostEnvironment env,
            ILogger<JournalsController> logger,
            UserNameService userNameService)
        {
            _context = context;
            _env = env;
            _logger = logger;
            _userNameService = userNameService;
        }

        // Списки преподавателей для контекстного меню выставления отметки в журнале:
        // те же роли и списки, что в MarksController.Edit (ICDA-writer / K-8Writer)
        // «Индекс подгруппы» для Lessons.SubgroupID: минимальный SubgroupLinkID этой
        // подгруппы для данной группы+предмета; null = фильтр не нужен (не выбрано),
        // 0 = занятия для всей группы
        private async Task<int?> GetSubgroupLessonFilterAsync(int groupID, int subjectID, string subgroup)
        {
            if (string.IsNullOrEmpty(subgroup))
                return null;

            var id = await _context.SubgroupLinks
                .Where(sl => sl.GroupID == groupID && sl.SubjectID == subjectID && sl.Name == subgroup)
                .OrderBy(sl => sl.SubgroupLinkID)
                .Select(sl => sl.SubgroupLinkID)
                .FirstOrDefaultAsync();

            // неизвестного имени подгруппы нет - фильтр не применяем
            return id > 0 ? id : (int?)null;
        }

        private void FillMarkFormViewBag()
        {
            if (User.IsInRole("ICDA-writer"))
            {
                ViewBag.Teachers = _context.Teachers.OrderBy(t => t.FamilyName).AsNoTracking().ToList();
            }
            else if (User.IsInRole("K-8Writer"))
            {
                ViewBag.UserName = _userNameService.GetDisplayName();
                ViewBag.TeachersNoPC = _context.TeacherNoPCs.OrderBy(t => t.LastName).AsNoTracking().ToList();
            }
        }

        // ============================================================
        // СПИСОК ЖУРНАЛОВ
        // ============================================================

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> Index()
        {
            var journals = await _context.Journals
                .Include(j => j.Group)
                .Include(j => j.Subject)
                .AsNoTracking()
                .ToListAsync();

            return View(journals);
        }

        // ============================================================
        // ИТОГИ ОБУЧЕНИЯ
        // ============================================================

        public async Task<IActionResult> Final(int GroupID, int SubjectID)
        {
            var students = _context.Students
                .Where(s => s.GroupID == GroupID)
                .AsNoTracking();

            TypeOfExercise typeKR = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Курсовая работа");
            TypeOfExercise typeKP = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Курсовой проект");

            int? typeKRId = typeKR?.TypeOfExerciseID;
            int? typeKPId = typeKP?.TypeOfExerciseID;

            List<ResultStudent> resultsStudent = new();
            foreach (var student in students)
            {
                ResultStudent resultStudent = new();
                List<double> marks = new();

                var simpleMarks = _context.Marks
                    .Where(m =>
                        m.FlagF == 0 &&
                        m.GroupID == GroupID &&
                        m.SubjectID == SubjectID &&
                        m.StudentID == student.StudentID &&
                        m.TypeOfExerciseID != typeKRId &&
                        m.TypeOfExerciseID != typeKPId
                    )
                    .AsNoTracking();

                foreach (var mark in simpleMarks)
                {
                    if (double.TryParse(mark.Value, out double m))
                        marks.Add(m);
                }

                resultStudent.Student = student;
                resultStudent.Value = marks.Any()
                    ? Math.Round(marks.Sum() / marks.Count, 3, MidpointRounding.AwayFromZero)
                    : 0;

                resultsStudent.Add(resultStudent);
            }

            ViewBag.GroupID = GroupID;
            ViewBag.SubjectID = SubjectID;
            return View(resultsStudent.OrderBy(s => s.Student.LastName));
        }

        // ============================================================
        // ВЕДОМОСТЬ (диплом/гос.экзамен/практики)
        // ============================================================

        public async Task<IActionResult> Statement(int GroupID)
        {
            var typeDR = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Дипломная работа");
            var typeGE = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Государственный экзамен");
            var typeS = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Стажировка");
            var typePP = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Производственная практика");
            var typeUP = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Учебная практика");
            var typeDP = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Дипломный проект");
            var typeMR = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Магистерская работа");

            if (typeDR == null || typeGE == null || typeS == null || typePP == null
                || typeUP == null || typeDP == null || typeMR == null)
            {
                return NotFound("В справочнике типов занятий отсутствуют необходимые типы " +
                                "(Дипломная работа / Государственный экзамен / Стажировка / " +
                                "Производственная практика / Учебная практика / " +
                                "Дипломный проект / Магистерская работа)");
            }

            var group = await _context.Groups.FindAsync(GroupID);
            if (group == null)
                return NotFound("Группа не найдена");

            var inst = await _context.Institutes.FindAsync(group.InstituteID);

            var statementTypeIds = new HashSet<int>
            {
                typeDR.TypeOfExerciseID,
                typeGE.TypeOfExerciseID,
                typeS.TypeOfExerciseID,
                typePP.TypeOfExerciseID,
                typeUP.TypeOfExerciseID,
                typeDP.TypeOfExerciseID,
                typeMR.TypeOfExerciseID
            };

            var lessons = _context.StatementLessons
                .Include(l => l.TypeOfExercise)
                .Where(l => l.GroupID == GroupID && statementTypeIds.Contains(l.TypeOfExerciseID))
                .OrderBy(l => l.Date)
                .AsNoTracking();

            var students = _context.Students
                .Where(s => s.GroupID == GroupID && s.Status == true)
                .OrderBy(s => s.LastName)
                .AsNoTracking();

            var marks = _context.StatementMarks
                .Where(m => m.GroupID == GroupID && statementTypeIds.Contains(m.TypeOfExerciseID))
                .OrderBy(m => m.Date)
                .AsNoTracking();

            ViewBag.Group = group;
            ViewBag.Marks = marks;
            ViewBag.Students = students;
            ViewBag.GroupID = GroupID;
            ViewBag.typeDR = typeDR.TypeOfExerciseID;
            ViewBag.typeGE = typeGE.TypeOfExerciseID;
            ViewBag.typeS = typeS.TypeOfExerciseID;
            ViewBag.typePP = typePP.TypeOfExerciseID;
            ViewBag.typeUP = typeUP.TypeOfExerciseID;
            ViewBag.typeDP = typeDP.TypeOfExerciseID;
            ViewBag.typeMR = typeMR.TypeOfExerciseID;
            ViewBag.Institute = inst;

            return View(await lessons.ToListAsync());
        }

        // ============================================================
        // ЖУРНАЛ ЭЛЕКТИВА
        // ============================================================

        public async Task<IActionResult> ElectiveJournal(int electiveID)
        {
            var elective = await _context.Electives.FindAsync(electiveID);
            if (elective == null)
                return NotFound();

            var links = await _context.El_Stud_Links
                .Where(l => l.ElectiveID == electiveID)
                .AsNoTracking()
                .ToListAsync();

            var studentIds = links.Select(l => l.StudentID).Distinct().ToList();

            var students = await _context.Students
                .Where(s => studentIds.Contains(s.StudentID))
                .AsNoTracking()
                .ToListAsync();

            var lessons = await _context.ElectiveLessons
                .Where(l => l.Theme.ElectiveID == electiveID)
                .Include(l => l.Theme)
                .Include(l => l.Type)
                .OrderBy(l => l.Date)
                .AsNoTracking()
                .ToListAsync();

            var marks = await _context.ElectiveMarks
                .Where(m => m.ElectiveLesson.Theme.ElectiveID == electiveID)
                .OrderBy(m => m.Date)
                .AsNoTracking()
                .ToListAsync();

            ViewBag.Elective = elective;
            ViewBag.Students = students;
            ViewBag.Marks = marks;
            ViewBag.ElectiveID = electiveID;

            return View(lessons);
        }

        // ============================================================
        // ЖУРНАЛ (с поддержкой подгрупп)
        // ============================================================

        public async Task<IActionResult> Journal(int GroupID, int SubjectID, string subgroup = null)
        {
            // Журналы вне модульно-рейтинговой системы (IsSystem=true) открываются в простом режиме
            if (await IsSimpleJournalAsync(GroupID, SubjectID))
                return RedirectToAction(nameof(SimpleJournal), new { GroupID, SubjectID, subgroup });

            FillMarkFormViewBag();
            return await PrepareJournalViewWithSubgroup(GroupID, SubjectID, "Journal", subgroup);
        }

        [Authorize(Roles = "SuperAdmin,ANB-UMCH")]
        public async Task<IActionResult> AdjustedJournal(int GroupID, int SubjectID, string subgroup = null)
        {
            if (await IsSimpleJournalAsync(GroupID, SubjectID))
                return RedirectToAction(nameof(SimpleJournal), new { GroupID, SubjectID, subgroup });

            var academicYears = await GetAcademicYearsForSubjectAndGroup(GroupID, SubjectID);
            ViewBag.AcademicYears = academicYears;

            return await PrepareJournalViewWithSubgroup(GroupID, SubjectID, "AdjustedJournal", subgroup);
        }

        // ============================================================
        // ПРОСТОЙ ЖУРНАЛ (IsSystem = true)
        // Журнал вне модульно-рейтинговой системы: свободное создание занятий
        // и сквозное выставление отметок без правил и пересчёта итоговых.
        // ============================================================

        private Task<bool> IsSimpleJournalAsync(int groupID, int subjectID) =>
            _context.Journals.AnyAsync(j => j.GroupID == groupID && j.SubjectID == subjectID && j.IsSystem);

        // Переключатель режима МРСО для журнала (группа + предмет):
        // simple=true - не применять модульно-рейтинговую систему (сквозное выставление),
        // simple=false - вернуть журнал в МРСО.
        [Authorize(Roles = "SuperAdmin,ANB-UMCH")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleSimple(int GroupID, int SubjectID, bool simple, string subgroup = null)
        {
            var journals = await _context.Journals
                .Where(j => j.GroupID == GroupID && j.SubjectID == SubjectID)
                .ToListAsync();

            if (!journals.Any())
                return NotFound("Журнал не найден.");

            foreach (var journal in journals)
                journal.IsSystem = simple;

            await _context.SaveChangesAsync();

            return simple
                ? RedirectToAction(nameof(SimpleJournal), new { GroupID, SubjectID, subgroup })
                : RedirectToAction(nameof(AdjustedJournal), new { GroupID, SubjectID, subgroup });
        }

        public async Task<IActionResult> SimpleJournal(int GroupID, int SubjectID, string subgroup = null)
        {
            var group = await _context.Groups.FindAsync(GroupID);
            var subject = await _context.Subjects.FindAsync(SubjectID);
            if (group == null || subject == null)
                return NotFound();

            // Списки преподавателей для контекстного меню (ICDA-writer / K-8Writer)
            FillMarkFormViewBag();

            var journalExists = await _context.Journals
                .AnyAsync(j => j.GroupID == GroupID && j.SubjectID == SubjectID);

            var department = await _context.Departments.FindAsync(subject.DepartmentID);

            bool hasAccess = User.IsInRole("SuperAdmin")
                || User.IsInRole("ANB-UMCH")
                || User.IsInRole("ANB-HEAD")
                || (department != null && !string.IsNullOrEmpty(department.Role) && User.IsInRole(department.Role));

            // Выбор подгруппы - тот же механизм, что у обычных журналов (SelectSubgroup использует ReturnAction)
            var subgroupNames = await _context.SubgroupLinks
                .Where(sl => sl.GroupID == GroupID && sl.SubjectID == SubjectID)
                .Select(sl => sl.Name)
                .Distinct()
                .ToListAsync();

            if (subgroupNames.Any() && string.IsNullOrEmpty(subgroup))
            {
                var counts = await _context.SubgroupLinks
                    .Where(sl => sl.GroupID == GroupID && sl.SubjectID == SubjectID)
                    .GroupBy(sl => sl.Name)
                    .Select(g => new { Name = g.Key, Count = g.Count() })
                    .ToListAsync();

                return View("SelectSubgroup", new SubgroupSelectionViewModel
                {
                    GroupID = GroupID,
                    SubjectID = SubjectID,
                    GroupName = group.Name,
                    SubjectName = subject.Name,
                    ReturnAction = nameof(SimpleJournal),
                    Subgroups = counts
                        .OrderBy(c => c.Name)
                        .Select(c => new SubgroupOption { Name = c.Name, StudentCount = c.Count })
                        .ToList()
                });
            }

            var model = new SimpleJournalViewModel
            {
                Group = group,
                Subject = subject,
                Department = department,
                HasAccess = hasAccess,
                JournalExists = journalExists,
                Subgroup = subgroup,
                HasSubgroups = subgroupNames.Any(),
                SubgroupNames = subgroupNames.OrderBy(n => n).ToList()
            };

            if (!hasAccess)
                return View(model);

            if (!string.IsNullOrEmpty(subgroup) && !subgroupNames.Contains(subgroup))
                subgroup = null;

            var studentsQuery = _context.Students
                .Where(s => s.GroupID == GroupID && s.Status == true);

            if (!string.IsNullOrEmpty(subgroup))
            {
                var subgroupStudentIds = await _context.SubgroupLinks
                    .Where(sl => sl.GroupID == GroupID
                              && sl.SubjectID == SubjectID
                              && sl.Name == subgroup)
                    .Select(sl => sl.StudentID)
                    .ToListAsync();

                studentsQuery = studentsQuery.Where(s => subgroupStudentIds.Contains(s.StudentID));
            }

            var students = await studentsQuery
                .OrderBy(s => s.LastName)
                .AsNoTracking()
                .ToListAsync();

            // В журнале с подгруппой - занятия этой подгруппы + общие занятия группы (SubgroupID = 0);
            // занятия других подгрупп не показываются
            var sgFilter = await GetSubgroupLessonFilterAsync(GroupID, SubjectID, subgroup);

            var lessonsQuery = _context.Lessons
                .Where(l => l.Theme.SubjectID == SubjectID && l.GroupID == GroupID);
            if (sgFilter.HasValue)
                lessonsQuery = lessonsQuery.Where(l => l.SubgroupID == sgFilter.Value || l.SubgroupID == 0);

            var lessons = await lessonsQuery
                .OrderBy(l => l.Date)
                .Include(l => l.TypeOfExercise)
                .Include(l => l.Theme)
                .AsNoTracking()
                .ToListAsync();

            var studentIds = students.Select(s => s.StudentID).ToList();
            var lessonIds = lessons.Select(l => l.LessonID).ToList();

            var marks = await _context.Marks
                .Where(m => m.SubjectID == SubjectID
                         && m.GroupID == GroupID
                         && studentIds.Contains(m.StudentID)
                         && lessonIds.Contains(m.LessonID))
                .ToListAsync();

            // Сквозное выставление: дособиваем отсутствующие строки отметок
            // (студент x занятие), чтобы каждая ячейка журнала была доступна для ввода
            var marksByLesson = new Dictionary<int, Dictionary<int, Mark>>();
            foreach (var m in marks)
            {
                if (!marksByLesson.TryGetValue(m.LessonID, out var perStudent))
                {
                    perStudent = new Dictionary<int, Mark>();
                    marksByLesson[m.LessonID] = perStudent;
                }
                perStudent[m.StudentID] = m;
            }

            var addedAny = false;
            foreach (var lesson in lessons)
            {
                if (!marksByLesson.TryGetValue(lesson.LessonID, out var perStudent))
                {
                    perStudent = new Dictionary<int, Mark>();
                    marksByLesson[lesson.LessonID] = perStudent;
                }

                foreach (var student in students)
                {
                    if (perStudent.ContainsKey(student.StudentID))
                        continue;

                    var newMark = new Mark
                    {
                        Value = "",
                        Date = lesson.Date,
                        SubjectID = SubjectID,
                        GroupID = GroupID,
                        LessonID = lesson.LessonID,
                        TypeOfExerciseID = lesson.TypeOfExerciseID,
                        DepartmentID = subject.DepartmentID,
                        InstituteID = group.InstituteID,
                        SpecialityID = group.SpecialityID,
                        ThemeID = lesson.ThemeID,
                        StudentID = student.StudentID
                    };
                    _context.Marks.Add(newMark);
                    perStudent[student.StudentID] = newMark;
                    addedAny = true;
                }
            }

            if (addedAny)
                await _context.SaveChangesAsync();

            // Колонка "СО": как в обычном журнале (PrepareJournalView) -
            // в расчёт входят только "учебные" занятия (без экзамена, зачёта,
            // дифференцированного зачёта, итоговой отметки и курсовых).
            var excludeTypeNames = new HashSet<string>
            {
                "Экзамен", "Дифференцированный зачёт", "Зачёт",
                "Итоговая отметка", "Курсовой проект", "Курсовая работа"
            };
            var excludedTypeIds = (await _context.Types
                .Where(t => excludeTypeNames.Contains(t.Name))
                .Select(t => t.TypeOfExerciseID)
                .ToListAsync()).ToHashSet();

            var simpleLessons = lessons
                .Where(l => !excludedTypeIds.Contains(l.TypeOfExerciseID))
                .ToList();

            foreach (var student in students)
            {
                var values = new List<double>();
                foreach (var simpleLesson in simpleLessons)
                {
                    if (marksByLesson.TryGetValue(simpleLesson.LessonID, out var perStudent)
                        && perStudent.TryGetValue(student.StudentID, out var mk)
                        && double.TryParse(mk.Value, out double number))
                    {
                        values.Add(number);
                    }
                }

                model.StudentAverages[student.StudentID] = values.Any()
                    ? Math.Round(values.Average(), 3, MidpointRounding.AwayFromZero)
                    : (double?)null;
            }

            // Колонка СО ставится строго после "учебных" занятий и до колонок
            // экзамена/зачёта/дифференцированного зачёта (и прочих невходящих в средний),
            // независимо от дат занятий (виртуальный урок: LessonID = 0).
            if (simpleLessons.Any())
            {
                var statLesson = new Lesson
                {
                    LessonID = 0,
                    GroupID = GroupID,
                    SubjectID = SubjectID,
                    Group = group,
                    Date = simpleLessons[simpleLessons.Count - 1].Date.AddHours(1)
                };

                var otherLessons = lessons
                    .Where(l => excludedTypeIds.Contains(l.TypeOfExerciseID))
                    .ToList();

                var orderedLessons = new List<Lesson>(simpleLessons);
                orderedLessons.Add(statLesson);
                orderedLessons.AddRange(otherLessons);

                lessons = orderedLessons;
            }

            model.Students = students;
            model.Lessons = lessons;
            model.MarksByLesson = marksByLesson;

            return View(model);
        }

        // ============================================================
        // КОНТРОЛЬНЫЕ ЗАНЯТИЯ
        // ============================================================

        public async Task<IActionResult> Controls(int GroupID, int SubjectID, string subgroup = null)
        {
            var group = await _context.Groups.FindAsync(GroupID);
            var subject = await _context.Subjects.FindAsync(SubjectID);
            var controlType = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Контрольное мероприятие");

            if (group == null || subject == null || controlType == null)
                return NotFound();

            var department = await _context.Departments.FindAsync(subject.DepartmentID);

            var lessons = await _context.Lessons
                .Where(l => l.Theme.SubjectID == SubjectID
                         && l.GroupID == GroupID
                         && l.TypeOfExerciseID == controlType.TypeOfExerciseID)
                .Include(l => l.TypeOfExercise)
                .Include(l => l.Theme)
                .OrderBy(l => l.Date)
                .AsNoTracking()
                .ToListAsync();

            // фильтрация студентов по подгруппе
            var studentsQuery = _context.Students
                .Where(s => s.GroupID == GroupID && s.Status == true);

            if (!string.IsNullOrEmpty(subgroup) && subgroup != "__all__")
            {
                var subgroupStudentIds = await _context.SubgroupLinks
                    .Where(sl => sl.GroupID == GroupID
                              && sl.SubjectID == SubjectID
                              && sl.Name == subgroup)
                    .Select(sl => sl.StudentID)
                    .ToListAsync();

                if (subgroupStudentIds.Any())
                    studentsQuery = studentsQuery.Where(s => subgroupStudentIds.Contains(s.StudentID));
            }

            var students = await studentsQuery
                .OrderBy(s => s.LastName)
                .AsNoTracking()
                .ToListAsync();

            var marks = await _context.Marks
                .Where(m => m.SubjectID == SubjectID
                         && m.GroupID == GroupID
                         && m.TypeOfExerciseID == controlType.TypeOfExerciseID)
                .OrderBy(m => m.Date)
                .AsNoTracking()
                .ToListAsync();

            var controlViewModel = new ControlsViewModel
            {
                Marks = marks,
                Lessons = lessons,
                Students = students,
                Department = department,
                Subject = subject,
                Group = group
            };

            return View(controlViewModel);
        }

        // ============================================================
        // ВЫБОР ПОДГРУППЫ / ПОДГОТОВКА ЖУРНАЛА
        // ============================================================

        /// <summary>
        /// Решает: показать страницу выбора подгруппы или сразу журнал.
        /// subgroup == "__all__" — принудительно «все студенты».
        /// </summary>
        private async Task<IActionResult> PrepareJournalViewWithSubgroup(
            int GroupID, int SubjectID, string viewName, string subgroup)
        {
            if (subgroup == "__all__")
                return await PrepareJournalView(GroupID, SubjectID, viewName, null);

            var subgroupNames = await _context.SubgroupLinks
                .Where(sl => sl.GroupID == GroupID && sl.SubjectID == SubjectID)
                .Select(sl => sl.Name)
                .Distinct()
                .ToListAsync();

            if (subgroupNames.Any() && string.IsNullOrEmpty(subgroup))
            {
                var group = await _context.Groups.FindAsync(GroupID);
                var subject = await _context.Subjects.FindAsync(SubjectID);

                if (group == null || subject == null)
                    return NotFound();

                var counts = await _context.SubgroupLinks
                    .Where(sl => sl.GroupID == GroupID && sl.SubjectID == SubjectID)
                    .GroupBy(sl => sl.Name)
                    .Select(g => new { Name = g.Key, Count = g.Count() })
                    .ToListAsync();

                var model = new SubgroupSelectionViewModel
                {
                    GroupID = GroupID,
                    SubjectID = SubjectID,
                    GroupName = group.Name,
                    SubjectName = subject.Name,
                    ReturnAction = viewName,
                    Subgroups = counts
                        .OrderBy(c => c.Name)
                        .Select(c => new SubgroupOption { Name = c.Name, StudentCount = c.Count })
                        .ToList()
                };

                return View("SelectSubgroup", model);
            }

            return await PrepareJournalView(GroupID, SubjectID, viewName, subgroup);
        }

        private List<JournalMarks> BuildJournalMarks(List<Mark> marks, Dictionary<string, int> types)
        {
            var list = new List<JournalMarks>();
            var today = DateTime.Today;
            var currentMonth = new DateTime(today.Year, today.Month, 1);
            var previousMonth = currentMonth.AddMonths(-1);
            var tenthOfCurrentMonth = new DateTime(today.Year, today.Month, 9);

            int semester = GetSemester(today);

            // Вынесено из цикла — раньше запрос выполнялся для каждой отметки
            var controlTypeNames = MarkEditingRules.ControlTypeNames.ToList();
            var allowedTypes = _context.Types
                .Where(t => controlTypeNames.Contains(t.Name))
                .Select(t => t.TypeOfExerciseID)
                .ToList();

            foreach (var mark in marks)
            {
                var jm = new JournalMarks
                {
                    Mark = mark,
                    Controller = "Marks"
                };

                int semesterOfMark = GetSemester(mark.Date);
                if (semester != semesterOfMark)
                {
                    jm.CollapseId = "collapse";
                }
                else
                {
                    if (mark.Date.Year != today.Year)
                    {
                        jm.CollapseId = "collapse";
                    }
                    else
                    {
                        jm.CollapseId = "";
                    }
                }

                var markMonth = new DateTime(mark.Date.Year, mark.Date.Month, 1);
                bool isInAllowedDateRange = markMonth == currentMonth
                    || (markMonth == previousMonth && today <= tenthOfCurrentMonth);

                bool isEditAllowedByRules = true;

                if (mark.FlagF != 0 && !allowedTypes.Contains(mark.TypeOfExerciseID))
                {
                    isEditAllowedByRules = false;
                }
                else if (allowedTypes.Contains(mark.TypeOfExerciseID))
                {
                    // контрольные мероприятия: корректировка в день занятия, не более MarkEditingRules.MaxCorrections раз
                    isEditAllowedByRules = MarkEditingRules.CanEditMark(mark, allowedTypes, today, null, out _);
                }
                else if (mark.ChangeCounter >= 3)
                {
                    isEditAllowedByRules = false;
                }

                jm.IsEdit = isInAllowedDateRange && isEditAllowedByRules;

                if (IsType(mark.TypeOfExerciseID, types, "Экзамен", "Зачёт", "Дифференцированный зачёт"))
                {
                    jm.Property = "tableMarkEKZ";
                    jm.Action = "Edit";
                }
                else if (IsType(mark.TypeOfExerciseID, types, "Итоговая отметка"))
                {
                    jm.Property = "tableMarkIO";
                    jm.Action = "Journal";
                    jm.Controller = "Journals";
                }
                else if (IsType(mark.TypeOfExerciseID, types, "Курсовой проект", "Курсовая работа"))
                {
                    jm.Property = "tableMarkK";
                    jm.Action = "Edit";
                }
                else if (IsType(mark.TypeOfExerciseID, types, "Контрольное мероприятие"))
                {
                    jm.Property = "ControlEventMark";
                    jm.Action = "Edit";
                }
                else
                {
                    jm.Property = mark.FlagF == 0 ? "tableMark" : "tableMarkSet";
                    jm.Action = "Edit";
                }

                list.Add(jm);
            }

            return list;
        }

        private List<JournalLessons> BuildJournalLessons(List<Lesson> lessons, Dictionary<string, int> types)
        {
            var list = new List<JournalLessons>();
            var today = DateTime.Today;
            var currentMonth = new DateTime(today.Year, today.Month, 1);
            var previousMonth = currentMonth.AddMonths(-1);
            var tenthOfCurrentMonth = new DateTime(today.Year, today.Month, 9);

            int semester = GetSemester(today);

            foreach (var lesson in lessons)
            {
                var jl = new JournalLessons
                {
                    Lesson = lesson,
                    Controller = "Lessons"
                };

                int semesterOfLesson = GetSemester(lesson.Date);
                if (semesterOfLesson != semester)
                {
                    jl.CollapseId = "collapse";
                }
                else
                {
                    if (today.Year != lesson.Date.Year)
                    {
                        jl.CollapseId = "collapse";
                    }
                    else
                    {
                        jl.CollapseId = "";
                    }
                }

                var lessonMonth = new DateTime(lesson.Date.Year, lesson.Date.Month, 1);
                jl.IsEdit = lessonMonth == currentMonth
                    || (lessonMonth == previousMonth && today <= tenthOfCurrentMonth);

                if (lesson.FlagF != 0)
                {
                    jl.IsEdit = false;
                }

                if (IsType(lesson.TypeOfExerciseID, types, "Экзамен", "Зачёт", "Дифференцированный зачёт"))
                {
                    jl.Action = "DeleteF";
                }
                else if (IsType(lesson.TypeOfExerciseID, types, "Итоговая отметка"))
                {
                    jl.Action = "Journal";
                    jl.Controller = "Journals";
                }
                else
                {
                    jl.Action = "Delete";
                }

                list.Add(jl);
            }

            return list;
        }

        private bool IsType(int typeId, Dictionary<string, int> dict, params string[] names)
        {
            foreach (var name in names)
            {
                if (dict.TryGetValue(name, out var id) && id == typeId)
                    return true;
            }
            return false;
        }

        private async Task<IActionResult> PrepareJournalView(
            int GroupID, int SubjectID, string viewName, string subgroup = null)
        {
            var group = await _context.Groups.FindAsync(GroupID);
            var subject = await _context.Subjects.FindAsync(SubjectID);

            if (group == null || subject == null)
                return NotFound();

            var department = await _context.Departments.FindAsync(subject.DepartmentID);
            if (department == null)
                return NotFound("Кафедра предмета не найдена");

            bool isActive = true;
            var completedSubject = await _context.CompletedSubjects
                .FirstOrDefaultAsync(cs => cs.GroupID == GroupID && cs.SubjectID == SubjectID);
            if (completedSubject != null) isActive = false;

            var journals = await _context.Journals
                .Where(j => j.GroupID == GroupID && j.SubjectID == SubjectID)
                .AsNoTracking()
                .ToListAsync();

            ViewBag.CountFlag = 1;

            if (!journals.Any())
            {
                ViewBag.GroupID = GroupID;
                ViewBag.SubjectID = SubjectID;
                ViewBag.CountFlag = 0;
                return View(viewName);
            }

            // ============================================================
            // РАННЯЯ ПРОВЕРКА ДОСТУПА
            // (чтобы не грузить отметки/студентов для неавторизованных)
            // ============================================================
            bool hasAccess = User.IsInRole("SuperAdmin")
                || User.IsInRole("ANB-UMCH")
                || User.IsInRole("ANB-HEAD")
                || (!string.IsNullOrEmpty(department.Role) && User.IsInRole(department.Role));

            if (!hasAccess)
            {
                return View(viewName, new JournalViewModel
                {
                    Group = group,
                    Subject = subject,
                    Department = department,
                    Students = new List<Student>(),
                    JournalMarks = new List<JournalMarks>(),
                    JournalLessons = new List<JournalLessons>(),
                    StatementLessons = new List<Lesson>(),
                    IsActive = isActive,
                    HasSubgroups = false,
                    SubgroupNames = new List<string>(),
                    ReturnAction = viewName
                });
            }

            var types = await _context.Types.ToListAsync();
            var typesDict = types.ToDictionary(t => t.Name, t => t.TypeOfExerciseID);

            // В журнале с подгруппой - занятия этой подгруппы + общие занятия группы (SubgroupID = 0)
            var sgFilter = await GetSubgroupLessonFilterAsync(GroupID, SubjectID, subgroup);

            var lessonsQuery = _context.Lessons
                .Where(l => l.Theme.SubjectID == SubjectID && l.GroupID == GroupID);
            if (sgFilter.HasValue)
                lessonsQuery = lessonsQuery.Where(l => l.SubgroupID == sgFilter.Value || l.SubgroupID == 0);

            var lessons = await lessonsQuery
                .OrderBy(l => l.Date)
                .Include(l => l.TypeOfExercise)
                .Include(l => l.Theme)
                .AsNoTracking()
                .ToListAsync();

            // ============================================================
            // ФИЛЬТРАЦИЯ СТУДЕНТОВ ПО ПОДГРУППЕ
            // ============================================================
            var subgroupNames = await _context.SubgroupLinks
                .Where(sl => sl.GroupID == GroupID && sl.SubjectID == SubjectID)
                .Select(sl => sl.Name)
                .Distinct()
                .ToListAsync();

            bool hasSubgroups = subgroupNames.Any();

            if (!string.IsNullOrEmpty(subgroup) && !subgroupNames.Contains(subgroup))
                subgroup = null;

            var studentsQuery = _context.Students
                .Where(s => s.GroupID == GroupID && s.Status == true);

            if (!string.IsNullOrEmpty(subgroup))
            {
                var subgroupStudentIds = await _context.SubgroupLinks
                    .Where(sl => sl.GroupID == GroupID
                              && sl.SubjectID == SubjectID
                              && sl.Name == subgroup)
                    .Select(sl => sl.StudentID)
                    .ToListAsync();

                studentsQuery = studentsQuery.Where(s => subgroupStudentIds.Contains(s.StudentID));
            }

            var students = await studentsQuery
                .OrderBy(s => s.LastName)
                .AsNoTracking()
                .ToListAsync();

            var studentIdsInJournal = students.Select(s => s.StudentID).ToList();

            var marks = await _context.Marks
                .Where(m => m.SubjectID == SubjectID
                         && m.GroupID == GroupID
                         && studentIdsInJournal.Contains(m.StudentID))
                .OrderBy(m => m.Date)
                .AsNoTracking()
                .ToListAsync();

            // В журнале подгруппы отметки создаются на всю группу, но занятия
            // других подгрупп здесь не видны — скрываем и их отметки,
            // иначе ячейки не совпадают с колонками («отметки-сироты»)
            if (sgFilter.HasValue)
            {
                var visibleLessonIds = new HashSet<int>(lessons.Select(l => l.LessonID));
                marks = marks.Where(m => visibleLessonIds.Contains(m.LessonID)).ToList();
            }
            // ============================================================

            var statementLessons = lessons
                .Where(l => IsType(l.TypeOfExerciseID, typesDict, "Экзамен", "Дифференцированный зачёт", "Зачёт"))
                .OrderBy(l => l.Date)
                .ToList();

            var journalMarks = BuildJournalMarks(marks, typesDict);
            var journalLessons = BuildJournalLessons(lessons, typesDict);

            var simpleLessons = lessons
                .Where(l => !IsType(l.TypeOfExerciseID, typesDict,
                    "Экзамен", "Дифференцированный зачёт", "Зачёт",
                    "Итоговая отметка", "Курсовой проект", "Курсовая работа"))
                .ToList();

            List<Mark> simpleMarks = marks
                .Where(m => !IsType(m.TypeOfExerciseID, typesDict,
                    "Экзамен", "Дифференцированный зачёт", "Зачёт",
                    "Итоговая отметка", "Курсовой проект", "Курсовая работа"))
                .ToList();

            Dictionary<int, List<Lesson>> lessonsByFlag = simpleLessons
                .GroupBy(l => l.FlagF)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderBy(l => l.Date).ToList()
                );

            List<JournalLessons> statLessons = new();
            List<JournalMarks> statMarks = new();

            Theme theme = await _context.Themes
                .FirstOrDefaultAsync(t => t.Name == "Контрольное занятие" && t.SubjectID == subject.SubjectID);

            TypeOfExercise type = await _context.Types
                .FirstOrDefaultAsync(t => t.Name == "Контрольное мероприятие");

            // Если нет темы «Контрольное занятие» или типа «Контрольное мероприятие» —
            // не строим блок средних, журнал продолжает работать
            if (theme != null && type != null)
            {
                foreach (var l in lessonsByFlag)
                {
                    List<Lesson> keySimpleLessons = l.Value;

                    Lesson statlesson = new()
                    {
                        FlagF = l.Key,
                        SubjectID = SubjectID,
                        GroupID = GroupID,
                        Group = group,
                        ThemeID = theme.ThemeID,
                        Theme = theme,
                        TypeOfExercise = type,
                        TypeOfExerciseID = type.TypeOfExerciseID,
                        Date = keySimpleLessons[^1].Date.AddHours(1)
                    };

                    JournalLessons journalLesson = new()
                    {
                        Lesson = statlesson,
                        IsEdit = false
                    };

                    var todayLocal = DateTime.Today;
                    int semesterNow = GetSemester(todayLocal);
                    int semesterOfStat = GetSemester(statlesson.Date);

                    if (semesterOfStat != semesterNow)
                    {
                        journalLesson.CollapseId = "collapse";
                    }
                    else
                    {
                        journalLesson.CollapseId = todayLocal.Year != statlesson.Date.Year
                            ? "collapse"
                            : "";
                    }

                    statLessons.Add(journalLesson);

                    foreach (var student in students)
                    {
                        List<Mark> statSimpleMarks = simpleMarks
                            .Where(m => m.StudentID == student.StudentID && m.FlagF == l.Key)
                            .ToList();

                        List<double> doubleMark = new();
                        foreach (var mark in statSimpleMarks)
                        {
                            if (double.TryParse(mark.Value, out double number))
                                doubleMark.Add(number);
                        }

                        if (!doubleMark.Any())
                        {
                            Mark statMark = new()
                            {
                                ChangeCounter = 3,
                                Date = statlesson.Date,
                                FlagF = l.Key,
                                GroupID = GroupID,
                                Student = student,
                                Theme = theme,
                                ThemeID = theme.ThemeID,
                                StudentID = student.StudentID,
                                TypeOfExerciseID = type.TypeOfExerciseID,
                                SubjectID = SubjectID,
                                DepartmentID = department.DepartmentID,
                                InstituteID = group.InstituteID,
                                SpecialityID = group.SpecialityID,
                                Value = ""
                            };

                            statMarks.Add(new JournalMarks { IsEdit = false, Mark = statMark });
                        }
                        else
                        {
                            Mark statMark = new()
                            {
                                ChangeCounter = 3,
                                Date = statlesson.Date,
                                FlagF = l.Key,
                                GroupID = GroupID,
                                Student = student,
                                Theme = theme,
                                ThemeID = theme.ThemeID,
                                StudentID = student.StudentID,
                                TypeOfExerciseID = type.TypeOfExerciseID,
                                SubjectID = SubjectID,
                                DepartmentID = department.DepartmentID,
                                InstituteID = group.InstituteID,
                                SpecialityID = group.SpecialityID,
                                Value = Math.Round(doubleMark.Average(), 3, MidpointRounding.AwayFromZero).ToString()
                            };

                            statMarks.Add(new JournalMarks
                            {
                                IsEdit = false,
                                Mark = statMark,
                                Property = "statMark"
                            });
                        }
                    }
                }
            }

            journalLessons.AddRange(statLessons);
            journalMarks.AddRange(statMarks);

            // Пары «отметка -> колонка» в представлении позиционные: ячейки по
            // курсанту идут в порядке JournalMarks, колонки - в порядке JournalLessons.
            // Сортировка каждого списка «по дате» по отдельности рассинхронизировала
            // их, когда занятия попадают в один день (при равных датах порядок
            // в списках отличался). Теперь оба списка упорядочены по единому рангу: реальные
            // занятия - (Date, LessonID), колонки средних - сразу за последним
            // простым занятием своего флага (перед ЭКЗ)

            var orderedLessons = lessons
                .OrderBy(l => l.Date)
                .ThenBy(l => l.LessonID)
                .ToList();

            var lessonPositions = new Dictionary<int, int>();
            for (int i = 0; i < orderedLessons.Count; i++)
            {
                lessonPositions[orderedLessons[i].LessonID] = i;
            }

            // ранг средней колонки/ячейки: позиция последнего простого занятия флага
            var statRanks = new Dictionary<int, double>();
            foreach (var flagGroup in lessonsByFlag)
            {
                int lastSimpleLessonID = flagGroup.Value[^1].LessonID;
                if (lessonPositions.TryGetValue(lastSimpleLessonID, out int pos))
                {
                    statRanks[flagGroup.Key] = pos + 0.5;
                }
            }

            double LessonRank(JournalLessons jl)
            {
                if (jl.Lesson.LessonID == 0)
                    return statRanks.TryGetValue(jl.Lesson.FlagF, out double r) ? r : orderedLessons.Count + 1;
                return lessonPositions.TryGetValue(jl.Lesson.LessonID, out int p) ? p : orderedLessons.Count + 2;
            }

            double MarkRank(JournalMarks jm)
            {
                if (jm.Mark.MarkID == 0)
                    return statRanks.TryGetValue(jm.Mark.FlagF, out double r) ? r : orderedLessons.Count + 1;
                return lessonPositions.TryGetValue(jm.Mark.LessonID, out int p) ? p : orderedLessons.Count + 2;
            }

            journalLessons = journalLessons.OrderBy(LessonRank).ToList();
            journalMarks = journalMarks.OrderBy(MarkRank).ToList();

            var journalViewModel = new JournalViewModel
            {
                JournalMarks = journalMarks,
                JournalLessons = journalLessons,
                Students = students,
                Department = department,
                Subject = subject,
                Group = group,
                StatementLessons = statementLessons,
                IsActive = isActive,
                Subgroup = subgroup,
                HasSubgroups = hasSubgroups,
                SubgroupNames = subgroupNames.OrderBy(n => n).ToList(),
                ReturnAction = viewName
            };

            return View(viewName, journalViewModel);
        }

        // ============================================================
        // CRUD ЖУРНАЛА
        // ============================================================

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public IActionResult Create(int GroupID, int SubjectID)
        {
            ViewData["GroupID"] = new SelectList(
                _context.Groups.Where(g => g.GroupID == GroupID), "GroupID", "Name");
            ViewData["SubjectID"] = new SelectList(
                _context.Subjects.Where(s => s.SubjectID == SubjectID), "SubjectID", "Name");
            return View();
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(int GroupID, int SubjectID,
            [Bind("JournalID,Comment,GroupID,SubjectID,Date,IsSystem")] Journal journal)
        {
            if (ModelState.IsValid)
            {
                journal.Date = DateTime.Now;
                _context.Add(journal);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }

            ViewData["GroupID"] = new SelectList(
                _context.Groups.Where(g => g.GroupID == GroupID), "GroupID", "Name", journal.GroupID);
            ViewData["SubjectID"] = new SelectList(
                _context.Subjects.Where(s => s.SubjectID == SubjectID), "SubjectID", "Name", journal.SubjectID);
            return View(journal);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public IActionResult CreateJournal()
        {
            ViewData["GroupID"] = new SelectList(_context.Groups, "GroupID", "Name");
            ViewData["SubjectID"] = new SelectList(_context.Subjects, "SubjectID", "Name");
            return View();
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateJournal(
            [Bind("JournalID,Comment,GroupID,SubjectID,Date,IsSystem")] Journal journal)
        {
            if (ModelState.IsValid)
            {
                journal.Date = DateTime.Now;
                _context.Add(journal);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }

            ViewData["GroupID"] = new SelectList(_context.Groups, "GroupID", "Name", journal.GroupID);
            ViewData["SubjectID"] = new SelectList(_context.Subjects, "SubjectID", "Name", journal.SubjectID);
            return View(journal);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null)
                return NotFound();

            var journal = await _context.Journals
                .Include(j => j.Group)
                .Include(j => j.Subject)
                .FirstOrDefaultAsync(m => m.JournalID == id);

            if (journal == null)
                return NotFound();

            return View(journal);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var journal = await _context.Journals.FindAsync(id);
            if (journal == null)
                return NotFound();

            _context.Journals.Remove(journal);
            await _context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        private bool JournalExists(int id)
        {
            return _context.Journals.Any(e => e.JournalID == id);
        }

        private static int GetSemester(DateTime date)
        {
            if (date.Month == 1)
                return 1;

            if (date.Month >= 9 && date.Month <= 12)
                return 1;

            if (date.Month >= 2 && date.Month <= 8)
                return 2;

            return 0;
        }

        // ============================================================
        // ЭКСПОРТ В EXCEL
        // ============================================================

        public async Task<IActionResult> ExportToExcel(
            int GroupID, int SubjectID, DateTime d1, DateTime d2, string subgroup = null)
        {
            var group = await _context.Groups.FindAsync(GroupID);
            var subject = await _context.Subjects.FindAsync(SubjectID);

            if (group == null || subject == null)
                return NotFound();

            // ============================================================
            // ФИЛЬТРАЦИЯ СТУДЕНТОВ ПО ПОДГРУППЕ
            // ============================================================
            var studentsQuery = _context.Students
                .Where(s => s.GroupID == GroupID && s.Status == true);

            if (!string.IsNullOrEmpty(subgroup) && subgroup != "__all__")
            {
                var subgroupStudentIds = await _context.SubgroupLinks
                    .Where(sl => sl.GroupID == GroupID
                              && sl.SubjectID == SubjectID
                              && sl.Name == subgroup)
                    .Select(sl => sl.StudentID)
                    .ToListAsync();

                if (subgroupStudentIds.Any())
                    studentsQuery = studentsQuery.Where(s => subgroupStudentIds.Contains(s.StudentID));
            }

            var students = await studentsQuery
                .OrderBy(s => s.LastName)
                .AsNoTracking()
                .ToListAsync();

            var typeEKZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Экзамен");
            var typeKR = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Курсовая работа");
            var typeKP = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Курсовой проект");
            var typeIO = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Итоговая отметка");
            var typeZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Зачёт");
            var typeDZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Дифференцированный зачёт");

            var excludedTypeIds = new[]
            {
                typeEKZ?.TypeOfExerciseID,
                typeKR?.TypeOfExerciseID,
                typeKP?.TypeOfExerciseID,
                typeIO?.TypeOfExerciseID,
                typeZ?.TypeOfExerciseID,
                typeDZ?.TypeOfExerciseID
            }
            .OfType<int>()
            .ToList();

            var lessons = await _context.Lessons
                .Where(l => l.GroupID == GroupID
                         && l.Theme.SubjectID == SubjectID
                         && l.Date >= d1
                         && l.Date <= d2
                         && !excludedTypeIds.Contains(l.TypeOfExerciseID))
                .Include(l => l.Theme)
                .Include(l => l.TypeOfExercise)
                .OrderBy(l => l.Date)
                .AsNoTracking()
                .ToListAsync();

            var studentIdsForMarks = students.Select(s => s.StudentID).ToList();

            var marks = await _context.Marks
                .Where(m => m.GroupID == GroupID
                         && m.SubjectID == SubjectID
                         && !excludedTypeIds.Contains(m.TypeOfExerciseID)
                         && m.Date >= d1
                         && m.Date <= d2
                         && studentIdsForMarks.Contains(m.StudentID))
                .AsNoTracking()
                .ToListAsync();

            string templatePath = Path.Combine(_env.WebRootPath, "template", "journal_template.xlsx");

            if (!System.IO.File.Exists(templatePath))
                return NotFound("Шаблон журнала не найден");

            using (var package = new ExcelPackage(new FileInfo(templatePath)))
            {
                int maxStudentsPerPage = 25;
                int studentStartRow = 6;
                int studentNameColumn = 2;
                int maxLessonsOddPage = 6;
                int oddPageStartColumn = 7;
                int maxLessonsEvenPage = 12;
                int evenPageStartColumn = 2;

                var oddTemplate = package.Workbook.Worksheets[0];
                oddTemplate.Name = "Страница 1";

                ExcelWorksheet evenTemplate;
                if (package.Workbook.Worksheets.Count > 1)
                {
                    evenTemplate = package.Workbook.Worksheets[1];
                    evenTemplate.Name = "Страница 2";
                }
                else
                {
                    evenTemplate = package.Workbook.Worksheets.Add("Страница 2", oddTemplate);
                }

                // Распределяем занятия по страницам
                List<int> lessonsPerPage = new List<int>();
                int lessonIndex = 0;
                int pageNumber = 1;

                while (lessonIndex < lessons.Count)
                {
                    bool isOddPage = (pageNumber % 2 == 1);
                    int maxLessonsOnPage = isOddPage ? maxLessonsOddPage : maxLessonsEvenPage;
                    int lessonsThisPage = Math.Min(maxLessonsOnPage, lessons.Count - lessonIndex);
                    lessonsPerPage.Add(lessonsThisPage);
                    lessonIndex += lessonsThisPage;
                    pageNumber++;
                }

                int totalPages = lessonsPerPage.Count;

                for (int i = 3; i <= totalPages; i++)
                {
                    string sheetName = $"Страница {i}";
                    bool pageIsOdd = (i % 2 == 1);
                    var template = pageIsOdd ? oddTemplate : evenTemplate;

                    if (package.Workbook.Worksheets.Any(ws => ws.Name == sheetName))
                        package.Workbook.Worksheets.Delete(sheetName);

                    package.Workbook.Worksheets.Add(sheetName, template);
                }

                lessonIndex = 0;

                for (int currentPage = 1; currentPage <= totalPages; currentPage++)
                {
                    var sheet = package.Workbook.Worksheets[currentPage - 1];
                    bool currentPageIsOdd = (currentPage % 2 == 1);
                    int lessonsThisPage = lessonsPerPage[currentPage - 1];
                    int startColumn = currentPageIsOdd ? oddPageStartColumn : evenPageStartColumn;

                    string title = subject.ShortName ?? subject.Name;
                    string titleCellAddr = currentPageIsOdd ? "F2" : "G2";

                    var titleCell = sheet.Cells[titleCellAddr];
                    titleCell.Value = title;
                    titleCell.Style.Font.Name = "Times New Roman";
                    titleCell.Style.Font.Size = 10;
                    titleCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                    for (int i = 0; i < lessonsThisPage; i++)
                    {
                        int lessonIdx = lessonIndex + i;
                        if (lessonIdx >= lessons.Count) break;

                        var lesson = lessons[lessonIdx];
                        int column = startColumn + i;

                        var infoCell = sheet.Cells[5, column];
                        infoCell.Value = FormatLessonInfo(lesson);
                        infoCell.Style.TextRotation = 90;
                        infoCell.Style.WrapText = true;
                        infoCell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                        infoCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                        infoCell.Style.Font.Name = "Times New Roman";
                        infoCell.Style.Font.Size = 8;
                    }

                    for (int studentIdx = 0; studentIdx < Math.Min(students.Count, maxStudentsPerPage); studentIdx++)
                    {
                        var student = students[studentIdx];
                        int row = studentStartRow + studentIdx;

                        var nameCell = sheet.Cells[row, studentNameColumn];
                        nameCell.Value = FormatStudentNameFull(student);
                        nameCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                        nameCell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                        nameCell.Style.Font.Name = "Times New Roman";
                        nameCell.Style.Font.Size = 10;

                        for (int lessonIdx = 0; lessonIdx < lessonsThisPage; lessonIdx++)
                        {
                            int lessonIdxGlobal = lessonIndex + lessonIdx;
                            if (lessonIdxGlobal >= lessons.Count) break;

                            var lesson = lessons[lessonIdxGlobal];
                            int column = startColumn + lessonIdx;

                            var mark = marks.FirstOrDefault(m =>
                                m.StudentID == student.StudentID &&
                                m.LessonID == lesson.LessonID);

                            var markCell = sheet.Cells[row, column];
                            markCell.Value = mark?.Value ?? "";
                            markCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                            markCell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                            markCell.Style.Font.Name = "Times New Roman";
                            markCell.Style.Font.Size = 10;
                        }
                    }

                    lessonIndex += lessonsThisPage;
                }

                if (students.Count > maxStudentsPerPage)
                {
                    int totalStudentPages = (int)Math.Ceiling((double)students.Count / maxStudentsPerPage);

                    for (int studentPage = 2; studentPage <= totalStudentPages; studentPage++)
                    {
                        int studentOffset = (studentPage - 1) * maxStudentsPerPage;
                        int studentsThisPage = Math.Min(maxStudentsPerPage, students.Count - studentOffset);
                        int currentLessonIndex = 0;

                        for (int lessonPage = 0; lessonPage < totalPages; lessonPage++)
                        {
                            int newPageNumber = totalPages * (studentPage - 1) + lessonPage + 1;
                            int lessonsThisPage = lessonsPerPage[lessonPage];
                            bool pageIsOdd = (newPageNumber % 2 == 1);

                            int startColumn = pageIsOdd ? oddPageStartColumn : evenPageStartColumn;
                            var template = pageIsOdd ? oddTemplate : evenTemplate;
                            string newSheetName = $"Страница {newPageNumber}";

                            var newSheet = package.Workbook.Worksheets.Add(newSheetName, template);

                            string title = subject.ShortName ?? subject.Name;
                            string titleCellAddr = pageIsOdd ? "F2" : "G2";

                            var titleCell = newSheet.Cells[titleCellAddr];
                            titleCell.Value = title;
                            titleCell.Style.Font.Name = "Times New Roman";
                            titleCell.Style.Font.Size = 10;
                            titleCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                            for (int i = 0; i < lessonsThisPage; i++)
                            {
                                int lessonIdx = currentLessonIndex + i;
                                if (lessonIdx >= lessons.Count) break;

                                var lesson = lessons[lessonIdx];
                                int column = startColumn + i;

                                var infoCell = newSheet.Cells[5, column];
                                infoCell.Value = FormatLessonInfo(lesson);
                                infoCell.Style.TextRotation = 90;
                                infoCell.Style.WrapText = true;
                                infoCell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                                infoCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                                infoCell.Style.Font.Name = "Times New Roman";
                                infoCell.Style.Font.Size = 8;
                            }

                            for (int i = 0; i < studentsThisPage; i++)
                            {
                                int studentIdx = studentOffset + i;
                                if (studentIdx >= students.Count) break;

                                var student = students[studentIdx];
                                int row = studentStartRow + i;

                                var nameCell = newSheet.Cells[row, studentNameColumn];
                                nameCell.Value = FormatStudentNameFull(student);
                                nameCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                                nameCell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                                nameCell.Style.Font.Name = "Times New Roman";
                                nameCell.Style.Font.Size = 10;

                                for (int j = 0; j < lessonsThisPage; j++)
                                {
                                    int lessonIdx = currentLessonIndex + j;
                                    if (lessonIdx >= lessons.Count) break;

                                    var lesson = lessons[lessonIdx];
                                    int column = startColumn + j;

                                    var mark = marks.FirstOrDefault(m =>
                                        m.StudentID == student.StudentID &&
                                        m.LessonID == lesson.LessonID);

                                    var markCell = newSheet.Cells[row, column];
                                    markCell.Value = mark?.Value ?? "";
                                    markCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                                    markCell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                                    markCell.Style.Font.Name = "Times New Roman";
                                    markCell.Style.Font.Size = 10;
                                }
                            }

                            currentLessonIndex += lessonsThisPage;
                        }
                    }
                }

                using (var memoryStream = new MemoryStream())
                {
                    package.SaveAs(memoryStream);
                    memoryStream.Position = 0;

                    var subgroupSuffix = string.IsNullOrEmpty(subgroup) || subgroup == "__all__"
                        ? ""
                        : $"_{subgroup}";

                    var fileName = $"Журнал_{group.Name}{subgroupSuffix}_{subject.Name}_{DateTime.Now:yyyyMMddHHmmss}.xlsx";

                    return File(memoryStream.ToArray(),
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        fileName);
                }
            }
        }

        // ============================================================
        // ВСПОМОГАТЕЛЬНЫЕ МЕТОДЫ
        // ============================================================

        private string FormatLessonInfo(Lesson lesson)
        {
            string date = lesson.Date.ToString("dd.MM.yyyy");
            string theme = lesson.Theme?.ShortName ?? lesson.Theme?.Name ?? "Тема";
            string type = lesson.TypeOfExercise?.ShortName ?? "Вид";

            if (theme.Length > 15)
                theme = theme.Substring(0, 12) + "..";

            return $"{date}\n{theme}\n{type}";
        }

        private string FormatStudentNameFull(Student student)
        {
            if (string.IsNullOrEmpty(student.Name))
                return student.LastName ?? "";

            if (string.IsNullOrEmpty(student.Surname))
                return $"{student.LastName} {student.Name}";

            return $"{student.LastName} {student.Name} {student.Surname}";
        }

        private async Task<List<AcademicYearInfo>> GetAcademicYearsForSubjectAndGroup(int groupID, int subjectID)
        {
            var lessonDates = await _context.Lessons
                .Where(l => l.GroupID == groupID && l.Theme.SubjectID == subjectID)
                .Select(l => l.Date)
                .Distinct()
                .ToListAsync();

            if (!lessonDates.Any())
                return new List<AcademicYearInfo>();

            var minDate = lessonDates.Min();
            var maxDate = lessonDates.Max();

            return GenerateAcademicYears(minDate, maxDate);
        }

        private List<AcademicYearInfo> GenerateAcademicYears(DateTime fromDate, DateTime toDate)
        {
            var academicYears = new List<AcademicYearInfo>();

            int startYear = fromDate.Month >= 9 ? fromDate.Year : fromDate.Year - 1;
            int endYear = toDate.Month >= 9 ? toDate.Year : toDate.Year - 1;

            for (int year = startYear; year <= endYear; year++)
            {
                academicYears.Add(new AcademicYearInfo
                {
                    StartDate = new DateTime(year, 9, 1),
                    EndDate = new DateTime(year + 1, 7, 31),
                    Name = $"{year}/{year + 1}"
                });
            }

            return academicYears.OrderByDescending(ay => ay.StartDate).ToList();
        }
    }
}