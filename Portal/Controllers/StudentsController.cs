using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Portal.Data;
using Portal.Models;
using Portal.Services;
using Portal.ViewModel;
using Portal.ViewModel.Statement;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Portal.Controllers
{
    public class StudentsController : Controller
    {
        private readonly AcademyContext _context;
        private readonly StudentAverageMarkService _studentAverageMarkService;

        public StudentsController(AcademyContext context, StudentAverageMarkService studentAverageMarkService)
        {
            _context = context;
            _studentAverageMarkService = studentAverageMarkService;
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> Index()
        {
            var academyContext = _context.Students
                .OrderByDescending(s => s.Status)
                    .ThenBy(s => s.LastName)
                .Include(s => s.Group);
            return View(await academyContext.ToListAsync());
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH, User")]
        public async Task<IActionResult> Details(int? id, string searchString)
        {
            if (id == null)
            {
                return NotFound();
            }

            var student = await _context.Students
                .AsSplitQuery()
                .Include(s => s.Group.Speciality.Institute)
                .Include(s => s.Group.Journals)
                    .ThenInclude(j => j.Subject)
                .Include(s => s.Marks)
                    .ThenInclude(m => m.Theme)
                        .ThenInclude(t => t.Subject)
                .FirstOrDefaultAsync(s => s.StudentID == id);

            if (student == null)
            {
                return NotFound();
            }

            // Получаем типы занятий
            var typeSZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Семинарское занятие");
            var typePZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Практическое занятие");
            var typeLZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Лабораторное занятие");
            var typeL = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Лекция");
            var typeKM = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Контрольное мероприятие");
            var typeGPZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Городское практическое занятие");

            var typeEKZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Экзамен");
            var typeDZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Дифференцированный зачёт");
            var typeZ = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Зачёт");
            var typeF = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Итоговая отметка");
            var typeKP = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Курсовой проект");
            var typeKR = await _context.Types.FirstOrDefaultAsync(t => t.Name == "Курсовая работа");

            // Типы для учебных отметок
            var studyTypeIds = new HashSet<int>
    {
        typeKM?.TypeOfExerciseID ?? 0,
        typeGPZ?.TypeOfExerciseID ?? 0,
        typeSZ?.TypeOfExerciseID ?? 0,
        typePZ?.TypeOfExerciseID ?? 0,
        typeLZ?.TypeOfExerciseID ?? 0,
        typeL?.TypeOfExerciseID ?? 0
    };

            List<Mark> marks = new();
            var date = DateTime.Now.AddYears(-1);

            // Получаем ВСЕ отметки студента
            var allMarks = student.Marks.ToList();

            // ========================================
            // ОПРЕДЕЛЯЕМ УЧЕБНЫЙ ГОД
            // ========================================
            int startYear, endYear;
            if (DateTime.Now.Month >= 9)
            {
                startYear = DateTime.Now.Year;
                endYear = DateTime.Now.Year + 1;
            }
            else
            {
                startYear = DateTime.Now.Year - 1;
                endYear = DateTime.Now.Year;
            }

            // ========================================
            // ФИЛЬТРУЕМ ОТМЕТКИ В ЗАВИСИМОСТИ ОТ СЕМЕСТРА
            // ========================================

            if (DateTime.Now.Month >= 9 && DateTime.Now.Month <= 12)
            {
                var semesterMarks = allMarks
                    .Where(m =>
                        (studyTypeIds.Contains(m.TypeOfExerciseID) ||
                         (typeF != null && m.TypeOfExerciseID == typeF.TypeOfExerciseID)) &&
                        m.Date.Year == DateTime.Now.Year &&
                        m.Date.Month >= 9 && m.Date.Month <= 12
                    )
                    .ToList();

                var incompleteMarks = allMarks.Where(m => m.FlagF == 0).ToList();

                var allIds = new HashSet<int>();
                marks = semesterMarks
                    .Concat(incompleteMarks)
                    .Where(m => allIds.Add(m.MarkID))
                    .ToList();
            }
            else if (DateTime.Now.Month == 1)
            {
                var semesterMarks = allMarks
                    .Where(m =>
                        (studyTypeIds.Contains(m.TypeOfExerciseID) ||
                         (typeF != null && m.TypeOfExerciseID == typeF.TypeOfExerciseID)) &&
                        ((m.Date.Year == DateTime.Now.Year && m.Date.Month == 1) ||
                         (m.Date.Year == date.Year && m.Date.Month >= 9 && m.Date.Month <= 12))
                    )
                    .ToList();

                var incompleteMarks = allMarks.Where(m => m.FlagF == 0).ToList();

                var allIds = new HashSet<int>();
                marks = semesterMarks
                    .Concat(incompleteMarks)
                    .Where(m => allIds.Add(m.MarkID))
                    .ToList();
            }
            else
            {
                var semesterMarks = allMarks
                    .Where(m =>
                        (studyTypeIds.Contains(m.TypeOfExerciseID) ||
                         (typeF != null && m.TypeOfExerciseID == typeF.TypeOfExerciseID)) &&
                        m.Date.Year == DateTime.Now.Year &&
                        m.Date.Month >= 2 && m.Date.Month <= 8
                    )
                    .ToList();

                var incompleteMarks = allMarks.Where(m => m.FlagF == 0).ToList();

                var allIds = new HashSet<int>();
                marks = semesterMarks
                    .Concat(incompleteMarks)
                    .Where(m => allIds.Add(m.MarkID))
                    .ToList();
            }

            // ========================================
            // ИЗВЛЕКАЕМ ЧИСЛОВЫЕ ОТМЕТКИ ДЛЯ РАСЧЕТОВ
            // (итоговые отметки не учитываем - они производные)
            // ========================================
            var numericMarks = marks
                .Where(m => typeF == null || m.TypeOfExerciseID != typeF.TypeOfExerciseID)
                .Select(m => double.TryParse(m.Value, out var value) ? value : (double?)null)
                .Where(v => v.HasValue)
                .Select(v => v.Value)
                .ToList();

            // ========================================
            // ТЕКУЩИЙ СРЕДНИЙ БАЛЛ СТУДЕНТА
            // Единый расчёт со всей аналитикой (группа, специальность, институт):
            // среднее арифметическое оценок по предметам с правилом сессии;
            // без хотя бы одной числовой "живой" отметки балл равен 0.
            // ========================================
            // Курсовые работа/проект в средний балл не входят
            var courseTypeIds = new HashSet<int>
            {
                typeKR?.TypeOfExerciseID ?? 0,
                typeKP?.TypeOfExerciseID ?? 0
            };
            var marksForRating = marks
                .Where(m => !courseTypeIds.Contains(m.TypeOfExerciseID))
                .ToList();

            double raiting = _studentAverageMarkService.GetStudentRating(student, marksForRating, typeF?.TypeOfExerciseID) ?? 0;

            // ========================================
            // УЧЕБНЫЙ ГОД
            // ========================================
            string yearsStudy = $"{startYear}/{endYear}";

            // ========================================
            // ОЦЕНОЧНЫЕ ПОКАЗАТЕЛИ СЛУШАТЕЛЯ/КУРСАНТА
            // ========================================
            Dictionary<int, int> marksNumber = new();
            Dictionary<int, decimal> marksPercent = new();

            for (int i = 1; i <= 10; i++)
            {
                int count = numericMarks.Count(x => (int)x == i);
                marksNumber.Add(i, count);

                marksPercent.Add(i, numericMarks.Any()
                    ? Math.Round((decimal)count / numericMarks.Count * 100, 3, MidpointRounding.AwayFromZero)
                    : 0);
            }

            // ========================================
            // ОЦЕНКА ПОСЕЩАЕМОСТИ
            // ========================================
            int b = 0, nr = 0, o = 0, km = 0, r = 0, nb = 0, num = 0;
            double mNumber = student.Marks.Count;

            foreach (var mark in student.Marks)
            {
                if (mark.Value == "Б") b++;
                else if (mark.Value == "НР") nr++;
                else if (mark.Value == "О") o++;
                else if (mark.Value == "КМ") km++;
                else if (mark.Value == "Р") r++;
                else if (mark.Value == "НБ") nb++;
                else num++;
            }

            Dictionary<string, int> attendanceNumber = new()
    {
        {"Болезнь", b},
        {"Наряд", nr},
        {"Отпуск", o},
        {"Коммандировка", km},
        {"Отсутствие по мотивированный рапорт", r},
        {"Отсутствие без уважительной причины", nb},
        {"Присутствие", num}
    };

            Dictionary<string, double> attendancePercent = new()
    {
        {"Болезнь", mNumber > 0 ? Math.Round((double)b / mNumber * 100, 3, MidpointRounding.AwayFromZero) : 0},
        {"Наряд", mNumber > 0 ? Math.Round((double)nr / mNumber * 100, 3, MidpointRounding.AwayFromZero) : 0},
        {"Отпуск", mNumber > 0 ? Math.Round((double)o / mNumber * 100, 3, MidpointRounding.AwayFromZero) : 0},
        {"Коммандировка", mNumber > 0 ? Math.Round((double)km / mNumber * 100, 3, MidpointRounding.AwayFromZero) : 0},
        {"Отсутствие по мотивированный рапорт", mNumber > 0 ? Math.Round((double)r / mNumber * 100, 3, MidpointRounding.AwayFromZero) : 0},
        {"Отсутствие без уважительной причины", mNumber > 0 ? Math.Round((double)nb / mNumber * 100, 3, MidpointRounding.AwayFromZero) : 0},
        {"Присутствие", mNumber > 0 ? Math.Round((double)num / mNumber * 100, 3, MidpointRounding.AwayFromZero) : 0}
    };

            // ========================================
            // ТЕКУЩИЙ ОБЩИЙ СРЕДНИЙ БАЛЛ И СРЕДНИЙ БАЛ ЗА ПРЕДМЕТ ПО МЕСЯЦАМ
            // ========================================
            int subjectID = 0;

            if (!string.IsNullOrEmpty(searchString))
            {
                if (int.TryParse(searchString, out var subID))
                {
                    subjectID = subID;
                }
            }
            else if (student.Group.Journals.Count != 0)
            {
                subjectID = student.Group.Journals.FirstOrDefault().SubjectID;
            }

            var subject = await _context.Subjects.FindAsync(subjectID);
            var subjectMarks = marks.Where(m => m.SubjectID == subjectID).ToList();

            Dictionary<string, string> raitingTimeSubject = new();
            string[] months = { "Январь", "Февраль", "Март", "Апрель", "Май", "Июнь",
                        "Июль", "Август", "Сентябрь", "Октябрь", "Ноябрь", "Декабрь" };

            foreach (string month in months)
            {
                int monthNumber = Array.IndexOf(months, month) + 1;

                // Успеваемость по предмету по месяцам
                var monthMarks = subjectMarks
                    .Where(m => m.Date.Month == monthNumber)
                    .ToList();

                var monthNumericMarks = monthMarks
                    .Select(m => double.TryParse(m.Value, out var value) ? value : (double?)null)
                    .Where(v => v.HasValue)
                    .Select(v => v.Value)
                    .ToList();

                double subjectAvg = monthNumericMarks.Any()
                    ? Math.Round(monthNumericMarks.Average(), 3, MidpointRounding.AwayFromZero)
                    : 0;
                raitingTimeSubject.Add(month, subjectAvg.ToString("0.000").Replace(",", "."));
            }

            // ========================================
            // ОБЩАЯ СРЕДНЕМЕСЯЧНАЯ УСПЕВАЕМОСТЬ (ЗА ВЕСЬ УЧЕБНЫЙ ГОД)
            // ========================================
            Dictionary<string, string> raitingTime = new();

            // Получаем отметки за учебный год
            var yearMarks = allMarks
                .Where(m => studyTypeIds.Contains(m.TypeOfExerciseID))
                .ToList();

            // Массив месяцев для представления (сентябрь-август)
            string[] monthNames = { "Сентябрь", "Октябрь", "Ноябрь", "Декабрь",
                            "Январь", "Февраль", "Март", "Апрель",
                            "Май", "Июнь", "Июль", "Август" };

            // Сентябрь-Декабрь (startYear)
            for (int month = 9; month <= 12; month++)
            {
                string monthName = GetMonthName(month);
                var monthMarks = yearMarks
                    .Where(m => m.Date.Month == month && m.Date.Year == startYear)
                    .ToList();

                double avg = CalculateAverageMark(monthMarks);
                raitingTime.Add(monthName, avg.ToString("0.000").Replace(",", "."));
            }

            // Январь-Август (endYear)
            for (int month = 1; month <= 8; month++)
            {
                string monthName = GetMonthName(month);
                var monthMarks = yearMarks
                    .Where(m => m.Date.Month == month && m.Date.Year == endYear)
                    .ToList();

                double avg = CalculateAverageMark(monthMarks);
                raitingTime.Add(monthName, avg.ToString("0.000").Replace(",", "."));
            }

            // ========================================
            // ДИАГРАММА ПРЕДМЕТОВ (РОЗА ВЕТРОВ)
            // ========================================
            var journals = student.Group.Journals.ToList();
            List<object> radar = new();

            foreach (var journal in journals)
            {
                var studentSubjectMarks = marks
                    .Where(m =>
                        m.SubjectID == journal.SubjectID &&
                        studyTypeIds.Contains(m.TypeOfExerciseID)
                    );

                var subjectNumericMarks = studentSubjectMarks
                    .Select(m => double.TryParse(m.Value, out var value) ? value : (double?)null)
                    .Where(v => v.HasValue)
                    .Select(v => v.Value)
                    .ToList();

                if (subjectNumericMarks.Any())
                {
                    double valRaiting = Math.Round(subjectNumericMarks.Average(), 3, MidpointRounding.AwayFromZero);
                    radar.Add(new
                    {
                        Subject = journal.Subject.ShortName?.ToString() ?? journal.Subject.Name,
                        Value = valRaiting.ToString("0.000").Replace(",", ".")
                    });
                }
            }

            // ========================================
            // ОТРИЦАТЕЛЬНЫЕ РЕЗУЛЬТАТЫ
            // ========================================
            var negativeMarks = marks
                .Where(m => m.Value == "1" || m.Value == "2" || m.Value == "3")
                .ToList();

            // ========================================
            // ИТОГОВЫЕ РЕЗУЛЬТАТЫ ОБУЧЕНИЯ
            // ========================================
            var statementMarks = await _context.StatementMarks
                .Where(m => m.StudentID == id)
                .ToListAsync();

            List<FinalMark> finalMarks = new();
            foreach (var mark in statementMarks)
            {
                TypeOfExercise t = await _context.Types.FindAsync(mark.TypeOfExerciseID);
                finalMarks.Add(new FinalMark { Mark = mark, Type = t });
            }

            // ========================================
            // РЕЗУЛЬТАТЫ ОБУЧЕНИЯ ПО ПРЕДМЕТАМ
            // ========================================
            List<MarkSubjectFinal> markSubjectFinals = new();

            foreach (var journal in journals)
            {
                var mrks = marks
                    .Where(m =>
                        m.SubjectID == journal.SubjectID &&
                        studyTypeIds.Contains(m.TypeOfExerciseID)
                    );

                var simplemrks = mrks
                    .Select(m => double.TryParse(m.Value, out var vm) ? vm : (double?)null)
                    .Where(v => v.HasValue)
                    .Select(v => v.Value)
                    .ToList();

                var controlMarks = allMarks
                    .Where(m =>
                        m.SubjectID == journal.SubjectID &&
                        (m.TypeOfExerciseID == typeEKZ?.TypeOfExerciseID ||
                         m.TypeOfExerciseID == typeDZ?.TypeOfExerciseID ||
                         m.TypeOfExerciseID == typeZ?.TypeOfExerciseID)
                    )
                    .ToList();

                var fMarks = allMarks
                    .Where(m =>
                        m.SubjectID == journal.SubjectID &&
                        m.TypeOfExerciseID == typeF?.TypeOfExerciseID
                    )
                    .ToList();

                var kMarks = allMarks
                    .Where(m =>
                        m.SubjectID == journal.SubjectID &&
                        (m.TypeOfExerciseID == typeKP?.TypeOfExerciseID ||
                         m.TypeOfExerciseID == typeKR?.TypeOfExerciseID)
                    )
                    .ToList();

                MarkSubjectFinal msf = new()
                {
                    Subject = journal.Subject,
                    Value = simplemrks.Any() ? Math.Round(simplemrks.Average(), 3, MidpointRounding.AwayFromZero) : 0,
                    ControlMarks = controlMarks,
                    FinalMarks = fMarks,
                    ValueK = kMarks
                };
                markSubjectFinals.Add(msf);
            }

            // ========================================
            // ПЕРЕВОДЫ МЕЖДУ ГРУППАМИ
            // ========================================
            List<StudentTransferView> studentTransfers = await BuildTransferHistoryAsync(student.StudentID);

            // ========================================
            // КОММЕНТАРИИ (только для руководства)
            // ========================================
            if (User.IsInRole("SuperAdmin") || User.IsInRole("ANB-UMCH"))
            {
                ViewBag.StudentComments = await _context.Comments
                    .AsNoTracking()
                    .Where(c => c.StudentID == student.StudentID)
                    .OrderByDescending(c => c.Date)
                    .ToListAsync();
            }

            // ========================================
            // ФОРМИРОВАНИЕ VIEWMODEL
            // ========================================
            StudentDetailsView studentDetailsView = new()
            {
                Student = student,
                AttendancePercent = attendancePercent,
                AttendanceNumber = attendanceNumber,
                MarkSubjectFinals = markSubjectFinals,
                FinalMarks = finalMarks.OrderBy(m => m.Mark.Date).ToList(),
                NegativeMarks = negativeMarks,
                Radar = radar,
                Raiting = raiting,
                MarksNumber = marksNumber,
                MarksPercent = marksPercent,
                YearsStudy = yearsStudy,
                RaitingTimeSubject = raitingTimeSubject,
                Subject = subject,
                RaitingTime = raitingTime,
                Transfers = studentTransfers
            };

            return View(studentDetailsView);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH, User")]
        public async Task<IActionResult> TransferHistory(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var student = await _context.Students
                .Include(s => s.Group)
                .FirstOrDefaultAsync(s => s.StudentID == id);

            if (student == null)
            {
                return NotFound();
            }

            StudentTransfersViewModel model = new()
            {
                Student = student,
                Transfers = await BuildTransferHistoryAsync(student.StudentID)
            };

            return View(model);
        }

        // Вспомогательные методы
        private async Task<List<StudentTransferView>> BuildTransferHistoryAsync(int studentID)
        {
            var transfers = await _context.Transfers
                .AsSplitQuery()
                .Where(t => t.StudentID == studentID)
                .Include(t => t.HistoryLessons)
                    .ThenInclude(hl => hl.HistoryMark)
                .OrderBy(t => t.Date)
                .ToListAsync();

            List<StudentTransferView> studentTransfers = new();

            if (!transfers.Any())
            {
                return studentTransfers;
            }

            var archivedLessons = transfers.SelectMany(t => t.HistoryLessons).ToList();

            // У HistoryLesson нет навигаций на тему и тип занятия,
            // поэтому названия подтягиваются отдельными запросами
            var themeIDs = archivedLessons.Select(hl => hl.ThemeID).Distinct().ToList();
            var themes = (await _context.Themes
                .AsNoTracking()
                .Where(t => themeIDs.Contains(t.ThemeID))
                .Include(t => t.Subject)
                .ToListAsync())
                .ToDictionary(t => t.ThemeID);

            var typeIDs = archivedLessons.Select(hl => hl.TypeOfExerciseID).Distinct().ToList();
            var types = (await _context.Types
                .AsNoTracking()
                .Where(t => typeIDs.Contains(t.TypeOfExerciseID))
                .ToListAsync())
                .ToDictionary(t => t.TypeOfExerciseID);

            var groupIDs = transfers
                .SelectMany(t => new[] { t.OldGroupID, t.NewGroupID })
                .Distinct()
                .ToList();
            var groupNames = await _context.Groups
                .AsNoTracking()
                .Where(g => groupIDs.Contains(g.GroupID))
                .ToDictionaryAsync(g => g.GroupID, g => g.Name);

            foreach (var transfer in transfers)
            {
                studentTransfers.Add(new StudentTransferView
                {
                    TransferID = transfer.TransferID,
                    Date = transfer.Date,
                    OldGroupID = transfer.OldGroupID,
                    NewGroupID = transfer.NewGroupID,
                    Comment = transfer.Comment,
                    OldGroupName = groupNames.TryGetValue(transfer.OldGroupID, out var oldGroupName)
                        ? oldGroupName
                        : "группа не найдена",
                    NewGroupName = groupNames.TryGetValue(transfer.NewGroupID, out var newGroupName)
                        ? newGroupName
                        : "группа не найдена",
                    Lessons = transfer.HistoryLessons
                        .Select(hl =>
                        {
                            themes.TryGetValue(hl.ThemeID, out Theme theme);
                            types.TryGetValue(hl.TypeOfExerciseID, out TypeOfExercise type);

                            return new StudentTransferLessonView
                            {
                                Date = hl.Date,
                                SubjectName = theme?.Subject?.ShortName ?? theme?.Subject?.Name ?? "—",
                                ThemeName = theme?.Name ?? "—",
                                TypeOfExerciseName = type?.Name ?? "—",
                                Value = hl.HistoryMark?.Value ?? "-",
                                Signature = hl.Signature
                            };
                        })
                        .OrderBy(l => l.SubjectName)
                        .ThenBy(l => l.Date)
                        .ToList()
                });
            }

            return studentTransfers;
        }

        private string GetMonthName(int month)
        {
            string[] months = { "Январь", "Февраль", "Март", "Апрель", "Май", "Июнь",
                        "Июль", "Август", "Сентябрь", "Октябрь", "Ноябрь", "Декабрь" };
            return months[month - 1];
        }

        private double CalculateAverageMark(List<Mark> marks)
        {
            var numericMarks = marks
                .Select(m => double.TryParse(m.Value, out var value) ? value : (double?)null)
                .Where(v => v.HasValue)
                .Select(v => v.Value)
                .ToList();

            return numericMarks.Any()
                ? Math.Round(numericMarks.Average(), 3, MidpointRounding.AwayFromZero)
                : 0;
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public IActionResult Create(int? id)
        {
            if (id != null)
            {
                var groupsQuery = from g in _context.Groups
                                  where g.GroupID == id
                                  select g;
                ViewBag.GroupID = new SelectList(groupsQuery, "GroupID", "Name");
            }
            else
            {
                var groupsQuery = from g in _context.Groups
                                  orderby g.Name
                                  select g;
                ViewBag.GroupID = new SelectList(groupsQuery, "GroupID", "Name");
            }
            return View();
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind("StudentID,GroupID,Name,Surname,LastName,PlaceOfBirth,DateOfBirth,InstituteID")] Student student)
        {
            try
            {
                if (ModelState.IsValid)
                {
                    var groups = _context.Groups.Include(g => g.Students);
                    var group = await groups.FirstOrDefaultAsync(g => g.GroupID == student.GroupID);
                    student.InstituteID = group.InstituteID;
                    student.Status = true;
                    _context.Students.Add(student);
                    await _context.SaveChangesAsync();
                    var marks = _context.Marks.Where(m => m.StudentID == group.Students.FirstOrDefault().StudentID);
                    if (marks.Any())
                    {
                        foreach (var mark in marks)
                        {
                            Mark newMark = new();
                            newMark.Value = "-";
                            newMark.Date = mark.Date;
                            newMark.FlagF = mark.FlagF;
                            // Размещающие поля — из группы, а не из отметки-шаблона:
                            // шаблон мог принадлежать переведённому курсанту из другого института
                            newMark.InstituteID = group.InstituteID;
                            newMark.SubjectID = mark.SubjectID;
                            newMark.GroupID = mark.GroupID;
                            newMark.LessonID = mark.LessonID;
                            newMark.TypeOfExerciseID = mark.TypeOfExerciseID;
                            newMark.DepartmentID = mark.DepartmentID;
                            newMark.SpecialityID = group.SpecialityID;
                            newMark.ThemeID = mark.ThemeID;
                            newMark.StudentID = student.StudentID;
                            _context.Marks.Add(newMark);
                        }
                    }
                    await _context.SaveChangesAsync();
                    var statementMarks = _context.StatementMarks.Where(m => m.StudentID == group.Students.FirstOrDefault().StudentID);
                    if (statementMarks.Any())
                    {
                        foreach (var mark in statementMarks)
                        {
                            StatementMark newStatementMark = new();
                            newStatementMark.Value = "";
                            newStatementMark.Date = mark.Date;
                            newStatementMark.InstituteID = group.InstituteID;
                            newStatementMark.SpecialityID = group.SpecialityID;
                            // Была опечатка: GroupID заполнялся идентификатором специальности
                            newStatementMark.GroupID = group.GroupID;
                            newStatementMark.TypeOfExerciseID = mark.TypeOfExerciseID;
                            newStatementMark.StatementLessonID = mark.StatementLessonID;
                            newStatementMark.StudentID = student.StudentID;
                            _context.StatementMarks.Add(newStatementMark);
                        }
                    }

                    await _context.SaveChangesAsync();
                    return RedirectToAction("Index");
                }
            }
            catch (RetryLimitExceededException)
            {
                ModelState.AddModelError("", "Возникла ошибка обратитесь к администратору.");
            }

            var groupsQuery = from g in _context.Groups
                              orderby g.Name
                              select g;
            ViewBag.GroupID = new SelectList(groupsQuery, "GroupID", "Name", student.GroupID);
            return View(student);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var student = await _context.Students.FindAsync(id);
            if (student == null)
            {
                return NotFound();
            }
            // Группа на этой странице только отображается: меняется переводом
            var editGroup = await _context.Groups.FindAsync(student.GroupID);
            ViewBag.GroupName = editGroup?.Name;
            return View(student);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, [Bind("StudentID,GroupID,Name,Surname,LastName,PlaceOfBirth,DateOfBirth,Status,InstituteID")] Student student)
        {
            if (id != student.StudentID)
            {
                return NotFound();
            }

            // Учебная группа здесь не редактируется (только переводом):
            // берём её из БД, чтобы скрытым полем её нельзя было изменить
            var stored = await _context.Students.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StudentID == id);
            if (stored == null)
            {
                return NotFound();
            }

            student.GroupID = stored.GroupID;
            student.InstituteID = stored.InstituteID;

            if (ModelState.IsValid)
            {
                try
                {
                    _context.Update(student);
                    await _context.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!StudentExists(student.StudentID))
                    {
                        return NotFound();
                    }
                    else
                    {
                        throw;
                    }
                }
                return RedirectToAction(nameof(Index));
            }
            var currentGroup = await _context.Groups.FindAsync(student.GroupID);
            ViewBag.GroupName = currentGroup?.Name;
            return View(student);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> SetStatus(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var student = await _context.Students
                .FirstOrDefaultAsync(d => d.StudentID == id);

            if (student == null)
            {
                return NotFound();
            }

            return View(student);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetStatus(int id, [Bind("StudentID,GroupID,Name,Surname,LastName,PlaceOfBirth,DateOfBirth,Status,InstituteID")] Student student)
        {
            if (id != student.StudentID)
            {
                return NotFound();
            }

            if (ModelState.IsValid)
            {
                try
                {
                    if (student.Status == true)
                    {
                        student.Status = false;
                    }
                    else
                    {
                        student.Status = true;

                        // Повторное зачисление по приказу: институт берём из группы,
                        // а не из формы. Пока курсант был отчислен, его могли перевести
                        // в группу другого института, и InstituteID в форме остался устаревшим
                        var statusGroup = await _context.Groups.AsNoTracking()
                            .FirstOrDefaultAsync(g => g.GroupID == student.GroupID);

                        if (statusGroup != null)
                        {
                            student.InstituteID = statusGroup.InstituteID;
                        }
                    }
                    _context.Update(student);
                    await _context.SaveChangesAsync();
                }
                catch
                {
                    if (!StudentExists(student.StudentID))
                    {
                        return NotFound();
                    }
                    else
                    {
                        throw;
                    }
                }
                return RedirectToAction(nameof(Index));
            }
            return View(student);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var student = await _context.Students
                .Include(s => s.Group)
                .FirstOrDefaultAsync(m => m.StudentID == id);
            if (student == null)
            {
                return NotFound();
            }

            return View(student);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var student = await _context.Students.FindAsync(id);
            if (student == null)
                return NotFound();

            // Комментарии, переводы и подгруппы удаляем вместе с курсантом:
            // SQL Server после перезапуска может выдать освободившийся ID
            // новому курсанту, и к нему «прилипли» бы чужие данные
            var comments = await _context.Comments.Where(c => c.StudentID == id).ToListAsync();
            _context.Comments.RemoveRange(comments);

            // История занятий и отметок перевода сносится каскадом по FK
            var transfers = await _context.Transfers.Where(t => t.StudentID == id).ToListAsync();
            _context.Transfers.RemoveRange(transfers);

            var links = await _context.SubgroupLinks.Where(sl => sl.StudentID == id).ToListAsync();
            _context.SubgroupLinks.RemoveRange(links);

            _context.Students.Remove(student);
            await _context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> Transfer(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var student = await _context.Students
                .Include(s => s.Group)
                .FirstOrDefaultAsync(s => s.StudentID == id);

            if (student == null)
            {
                return NotFound();
            }

            return View(await BuildTransferViewModelAsync(student, 0));
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Transfer(int id, TransferStudentViewModel model)
        {
            if (id != model.StudentID)
            {
                return NotFound();
            }

            var student = await _context.Students
                .Include(s => s.Group)
                .FirstOrDefaultAsync(s => s.StudentID == id);

            if (student == null)
            {
                return NotFound();
            }

            int oldGroupID = student.GroupID;
            var newGroup = await _context.Groups.FirstOrDefaultAsync(g => g.GroupID == model.NewGroupID);

            if (newGroup == null)
            {
                ModelState.AddModelError(nameof(model.NewGroupID), "Группа перевода не найдена");
            }
            else if (newGroup.GroupID == oldGroupID)
            {
                ModelState.AddModelError(nameof(model.NewGroupID), "Курсант уже обучается в выбранной группе");
            }

            if (ModelState.IsValid)
            {
                try
                {
                    // Перевод выполняется несколькими SaveChanges, поэтому весь перевод
                    // оборачивается в транзакцию — иначе при ошибке остаётся сирота в Transfers.
                    // При включённом EnableRetryOnFailure транзакцию нужно открывать через стратегию выполнения
                    var strategy = _context.Database.CreateExecutionStrategy();
                    await strategy.ExecuteAsync(async () =>
                    {
                        using var transaction = await _context.Database.BeginTransactionAsync();
                        await TransferStudentAsync(student, newGroup, oldGroupID, model.Comment);
                        await transaction.CommitAsync();
                    });
                }
                catch (RetryLimitExceededException)
                {
                    ModelState.AddModelError("", "Возникла ошибка обратитесь к администратору.");
                }
                catch (DbUpdateException)
                {
                    ModelState.AddModelError("", "Не удалось выполнить перевод. Изменения не сохранены, обратитесь к администратору.");
                }
            }

            if (!ModelState.IsValid)
            {
                return View(await BuildTransferViewModelAsync(student, model.NewGroupID));
            }

            TempData["SuccessMessage"] = $"Курсант {student.LastName} {student.Name} {student.Surname} переведён в группу \"{newGroup.Name}\"";

            return RedirectToAction(nameof(Details), new { id = student.StudentID });
        }

        // ============================================================
        // ВОЗВРАТ В ПРЕЖНЮЮ ГРУППУ (ОТМЕНА ПЕРЕВОДА)
        // ============================================================

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> TransferBack(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var transfer = await _context.Transfers.FirstOrDefaultAsync(t => t.TransferID == id);

            if (transfer == null)
            {
                return NotFound();
            }

            var student = await _context.Students
                .Include(s => s.Group)
                .FirstOrDefaultAsync(s => s.StudentID == transfer.StudentID);

            if (student == null)
            {
                return NotFound();
            }

            string error = await ValidateTransferBackAsync(transfer, student);

            if (error != null)
            {
                TempData["ErrorMessage"] = error;
                return RedirectToAction(nameof(TransferHistory), new { id = student.StudentID });
            }

            TransferBackViewModel model = new()
            {
                TransferID = transfer.TransferID,
                StudentID = student.StudentID,
                StudentName = $"{student.LastName} {student.Name} {student.Surname}",
                CurrentGroupID = student.GroupID,
                CurrentGroupName = student.Group?.Name,
                OldGroupName = await _context.Groups
                    .Where(g => g.GroupID == transfer.OldGroupID)
                    .Select(g => g.Name)
                    .FirstAsync(),
                TransferDate = transfer.Date,
                TransferComment = transfer.Comment,
                ArchivedLessonsCount = await _context.HistoryLessons.CountAsync(hl => hl.TransferID == transfer.TransferID),
                CurrentMarksCount = await _context.Marks.CountAsync(m => m.StudentID == student.StudentID)
            };

            return View(model);
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        [HttpPost, ActionName("TransferBack")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TransferBackConfirmed(int id)
        {
            var transfer = await _context.Transfers.FirstOrDefaultAsync(t => t.TransferID == id);

            if (transfer == null)
            {
                return NotFound();
            }

            var student = await _context.Students
                .Include(s => s.Group)
                .FirstOrDefaultAsync(s => s.StudentID == transfer.StudentID);

            if (student == null)
            {
                return NotFound();
            }

            string error = await ValidateTransferBackAsync(transfer, student);

            if (error != null)
            {
                TempData["ErrorMessage"] = error;
                return RedirectToAction(nameof(TransferHistory), new { id = student.StudentID });
            }

            var oldGroup = await _context.Groups.FirstOrDefaultAsync(g => g.GroupID == transfer.OldGroupID);

            TransferBackResult result = null;

            try
            {
                // Как и при прямом переводе — несколько SaveChanges в одной транзакции
                var strategy = _context.Database.CreateExecutionStrategy();
                await strategy.ExecuteAsync(async () =>
                {
                    using var transaction = await _context.Database.BeginTransactionAsync();
                    result = await TransferBackAsync(transfer, student, oldGroup);
                    await transaction.CommitAsync();
                });
            }
            catch (RetryLimitExceededException)
            {
                TempData["ErrorMessage"] = "Возникла ошибка обратитесь к администратору.";
                return RedirectToAction(nameof(Details), new { id = student.StudentID });
            }
            catch (DbUpdateException)
            {
                TempData["ErrorMessage"] = "Не удалось выполнить возврат. Изменения не сохранены, обратитесь к администратору.";
                return RedirectToAction(nameof(Details), new { id = student.StudentID });
            }

            string message = $"Курсант {student.LastName} {student.Name} {student.Surname} возвращён в группу \"{oldGroup.Name}\". " +
                             $"Восстановлено отметок: {result.MarksRestored}, создано пустых: {result.PlaceholdersCreated}.";

            if (result.MarksSkipped > 0)
            {
                message += $" Занятие не найдено для {result.MarksSkipped} отметок — они не восстановлены.";
            }

            TempData["SuccessMessage"] = message;
            return RedirectToAction(nameof(Details), new { id = student.StudentID });
        }

        // Вернуть можно только последний перевод: курсант должен находиться в группе,
        // в которую его перевели. Иначе цепочка переводов разрвётся и история
        // предыдущего перевода уже не будет актуальна
        private async Task<string> ValidateTransferBackAsync(Transfer transfer, Student student)
        {
            if (student.GroupID != transfer.NewGroupID)
            {
                return "Вернуть можно только последний перевод: после него курсант уже переводился в другую группу.";
            }

            bool oldGroupExists = await _context.Groups.AnyAsync(g => g.GroupID == transfer.OldGroupID);

            if (!oldGroupExists)
            {
                return "Группа, из которой выполнялся перевод, выведена из рабочих — сначала восстановите её из архива.";
            }

            return null;
        }

        // Возврат зеркалит прямой перевод в обратную сторону: текущие отметки
        // архивируются в новую строку Transfers, отметки из истории отменённого
        // перевода привязываются к существующим занятиям прежней группы.
        // Размещающие поля и FlagF берутся из текущей группы (полная синхронизация),
        // а для занятий без отметок создаются прочерки, как у остальных курсантов
        private async Task<TransferBackResult> TransferBackAsync(Transfer transfer, Student student, Group oldGroup)
        {
            int currentGroupID = student.GroupID;

            // --- 1. Архивируем отметки текущей группы (как при прямом переводе) ---
            var currentMarks = await _context.Marks
                .Where(m => m.StudentID == student.StudentID)
                .ToListAsync();

            var currentLessonIDs = currentMarks.Select(m => m.LessonID).Distinct().ToList();
            var currentLessons = await _context.Lessons
                .Where(l => currentLessonIDs.Contains(l.LessonID))
                .ToDictionaryAsync(l => l.LessonID);

            Transfer back = new()
            {
                StudentID = student.StudentID,
                OldGroupID = currentGroupID,
                NewGroupID = oldGroup.GroupID,
                Date = DateTime.Now,
                Comment = "Возврат курсанта в прежнюю группу"
            };

            _context.Transfers.Add(back);
            await _context.SaveChangesAsync();

            List<(Mark Mark, HistoryLesson HistoryLesson)> archived = new();

            foreach (var mark in currentMarks)
            {
                currentLessons.TryGetValue(mark.LessonID, out Lesson lesson);

                HistoryLesson historyLesson = new()
                {
                    Date = lesson?.Date ?? mark.Date,
                    Comment = lesson?.Comment ?? mark.Comment,
                    Signature = lesson?.Signature ?? mark.SignatureOfTeacher ?? string.Empty,
                    FlagF = lesson?.FlagF ?? mark.FlagF,
                    ThemeID = mark.ThemeID,
                    TypeOfExerciseID = mark.TypeOfExerciseID,
                    TransferID = back.TransferID
                };

                _context.HistoryLessons.Add(historyLesson);
                archived.Add((mark, historyLesson));
            }

            await _context.SaveChangesAsync();

            foreach ((Mark mark, HistoryLesson historyLesson) in archived)
            {
                _context.HistoryMarks.Add(new HistoryMark
                {
                    Value = mark.Value ?? "-",
                    Date = mark.Date,
                    Comment = mark.Comment,
                    SignatureOfTeacher = mark.SignatureOfTeacher ?? historyLesson.Signature,
                    HistoryOfMark = mark.HistoryOfMark ?? string.Empty,
                    FlagF = mark.FlagF,
                    HistoryLessonID = historyLesson.HistoryLessonID,
                    HistoryLesson = historyLesson
                });
            }

            await _context.SaveChangesAsync();

            _context.Marks.RemoveRange(currentMarks);

            var subgroupLinks = await _context.SubgroupLinks
                .Where(sl => sl.StudentID == student.StudentID && sl.GroupID == currentGroupID)
                .ToListAsync();
            _context.SubgroupLinks.RemoveRange(subgroupLinks);

            // --- 2. Курсант возвращается в прежнюю группу ---
            student.Group = oldGroup;
            student.GroupID = oldGroup.GroupID;
            student.InstituteID = oldGroup.InstituteID;
            _context.Update(student);
            await _context.SaveChangesAsync();

            // --- 3. Забираем архивные занятия ДО удаления отменённого перевода:
            //    после удаления история сносится каскадом по FK ---
            var archivedLessons = await _context.HistoryLessons
                .Include(hl => hl.HistoryMark)
                .Where(hl => hl.TransferID == transfer.TransferID)
                .OrderBy(hl => hl.HistoryLessonID)
                .ToListAsync();

            // --- 4. Сопоставление с занятиями прежней группы: (тема, тип занятия, дата),
            //    дубликаты занятий подгрупп сопоставляются по позиции ---
            var groupLessons = await _context.Lessons
                .Where(l => l.GroupID == oldGroup.GroupID)
                .OrderBy(l => l.LessonID)
                .ToListAsync();

            var archivedRanks = new Dictionary<int, (int ThemeID, int TypeOfExerciseID, DateTime Date, int Rank)>();

            foreach (var groupByKey in archivedLessons.GroupBy(hl => (hl.ThemeID, hl.TypeOfExerciseID, hl.Date)))
            {
                int rank = 0;

                foreach (var archivedLesson in groupByKey.OrderBy(hl => hl.HistoryLessonID))
                {
                    archivedRanks[archivedLesson.HistoryLessonID] =
                        (groupByKey.Key.ThemeID, groupByKey.Key.TypeOfExerciseID, groupByKey.Key.Date, rank++);
                }
            }

            var lessonsByKey = groupLessons
                .GroupBy(l => (l.ThemeID, l.TypeOfExerciseID, l.Date))
                .ToDictionary(g => g.Key, g => g.ToList());

            // Кафедра — как её видят отметки группы, если отметок нет — кафедра предмета занятия
            var groupSubjectIDs = groupLessons.Select(l => l.SubjectID).Distinct().ToList();
            var subjectDepartments = await StudentPlacementService.LoadSubjectDepartmentByGroupAsync(_context, oldGroup.GroupID, groupSubjectIDs);
            var subjectOwnDepartments = await _context.Subjects
                .AsNoTracking()
                .Where(s => groupSubjectIDs.Contains(s.SubjectID))
                .ToDictionaryAsync(s => s.SubjectID, s => s.DepartmentID);

            int restored = 0, skipped = 0;

            foreach (var archivedLesson in archivedLessons)
            {
                if (!archivedRanks.TryGetValue(archivedLesson.HistoryLessonID, out var position) ||
                    !lessonsByKey.TryGetValue((position.ThemeID, position.TypeOfExerciseID, position.Date), out var candidates) ||
                    position.Rank >= candidates.Count)
                {
                    skipped++;
                    continue;
                }

                Lesson target = candidates[position.Rank];
                HistoryMark historyMark = archivedLesson.HistoryMark;

                if (!subjectDepartments.TryGetValue(target.SubjectID, out int departmentID))
                {
                    subjectOwnDepartments.TryGetValue(target.SubjectID, out departmentID);
                }

                _context.Marks.Add(new Mark
                {
                    Value = historyMark?.Value ?? "-",
                    Date = historyMark?.Date ?? archivedLesson.Date,
                    Comment = historyMark?.Comment,
                    SignatureOfTeacher = historyMark?.SignatureOfTeacher ?? archivedLesson.Signature,
                    HistoryOfMark = historyMark?.HistoryOfMark ?? string.Empty,
                    // Флаг отметки обязан совпадать с флагом занятия текущей группы
                    FlagF = target.FlagF,
                    InstituteID = oldGroup.InstituteID,
                    SubjectID = target.SubjectID,
                    GroupID = oldGroup.GroupID,
                    LessonID = target.LessonID,
                    TypeOfExerciseID = target.TypeOfExerciseID,
                    DepartmentID = departmentID,
                    SpecialityID = oldGroup.SpecialityID,
                    ThemeID = target.ThemeID,
                    StudentID = student.StudentID
                });

                restored++;
            }

            await _context.SaveChangesAsync();

            // --- 5. Отменённый перевод удаляется: его история сносится каскадом ---
            _context.Transfers.Remove(transfer);
            await _context.SaveChangesAsync();

            // --- 6. Для занятий без отметок создаём прочерки, чтобы журнал
            //    курсанта не отличался от журналов остальных курсантов группы ---
            int placeholders = await StudentPlacementService.CreatePlaceholderMarksAsync(_context, student.StudentID, oldGroup.GroupID);

            return new TransferBackResult
            {
                MarksRestored = restored,
                MarksSkipped = skipped,
                PlaceholdersCreated = placeholders
            };
        }

        private class TransferBackResult
        {
            public int MarksRestored { get; set; }
            public int MarksSkipped { get; set; }
            public int PlaceholdersCreated { get; set; }
        }

        private async Task TransferStudentAsync(Student student, Group newGroup, int oldGroupID, string comment)
        {
            // Отметки курсанта в старой группе. Каждая отметка привязана к занятию,
            // поэтому пройденные занятия восстанавливаются через них.
            var oldMarks = await _context.Marks
                .Where(m => m.StudentID == student.StudentID)
                .ToListAsync();

            var lessonIDs = oldMarks.Select(m => m.LessonID).Distinct().ToList();
            var lessons = await _context.Lessons
                .Where(l => lessonIDs.Contains(l.LessonID))
                .ToDictionaryAsync(l => l.LessonID);

            Transfer transfer = new()
            {
                StudentID = student.StudentID,
                OldGroupID = oldGroupID,
                NewGroupID = newGroup.GroupID,
                Date = DateTime.Now,
                Comment = comment
            };

            _context.Transfers.Add(transfer);
            await _context.SaveChangesAsync();

            // Пройденные занятия сохраняются первыми: отметка привязана к занятию один к одному,
            // поэтому её идентификатор должен быть известен до вставки истории отметки
            List<(Mark Mark, HistoryLesson HistoryLesson)> archived = new();

            foreach (var mark in oldMarks)
            {
                lessons.TryGetValue(mark.LessonID, out Lesson lesson);

                HistoryLesson historyLesson = new()
                {
                    Date = lesson?.Date ?? mark.Date,
                    Comment = lesson?.Comment ?? mark.Comment,
                    Signature = lesson?.Signature ?? mark.SignatureOfTeacher ?? string.Empty,
                    FlagF = lesson?.FlagF ?? mark.FlagF,
                    ThemeID = mark.ThemeID,
                    TypeOfExerciseID = mark.TypeOfExerciseID,
                    TransferID = transfer.TransferID
                };

                _context.HistoryLessons.Add(historyLesson);
                archived.Add((mark, historyLesson));
            }

            await _context.SaveChangesAsync();

            // Отметки добавляются уже с известным идентификатором занятия, иначе
            // EF Core дозаполняет связь один к одному отдельным UPDATE
            foreach ((Mark mark, HistoryLesson historyLesson) in archived)
            {
                _context.HistoryMarks.Add(new HistoryMark
                {
                    Value = mark.Value ?? "-",
                    Date = mark.Date,
                    Comment = mark.Comment,
                    SignatureOfTeacher = mark.SignatureOfTeacher ?? historyLesson.Signature,
                    HistoryOfMark = mark.HistoryOfMark ?? string.Empty,
                    FlagF = mark.FlagF,
                    HistoryLessonID = historyLesson.HistoryLessonID,
                    HistoryLesson = historyLesson
                });
            }

            await _context.SaveChangesAsync();

            // Отметки курсанта удаляются. Занятия старой группы остаются общими,
            // так как формируют журнал остальных курсантов группы
            _context.Marks.RemoveRange(oldMarks);

            var subgroupLinks = await _context.SubgroupLinks
                .Where(sl => sl.StudentID == student.StudentID && sl.GroupID == oldGroupID)
                .ToListAsync();
            _context.SubgroupLinks.RemoveRange(subgroupLinks);

            // Курсант выбывает из старой группы и зачисляется в новую.
            // Навигация меняется вместе с внешним ключом, иначе DetectChanges
            // перезапишет ключ значением навигационного свойства
            student.Group = newGroup;
            student.GroupID = newGroup.GroupID;
            student.InstituteID = newGroup.InstituteID;
            _context.Update(student);
            await _context.SaveChangesAsync();

            await CreatePlaceholderMarksAsync(student, newGroup.GroupID);
        }

        private async Task CreatePlaceholderMarksAsync(Student student, int groupID)
        {
            // Общая логика — в StudentPlacementService: её же использует восстановление
            // из архива, чтобы журнал восстановленного/переведённого курсанта
            // выглядел так же, как у остальных курсантов группы
            await StudentPlacementService.CreatePlaceholderMarksAsync(_context, student.StudentID, groupID);
        }

        private async Task<TransferStudentViewModel> BuildTransferViewModelAsync(Student student, int selectedGroupID)
        {
            string oldGroupName = student.Group?.Name ?? await _context.Groups
                .Where(g => g.GroupID == student.GroupID)
                .Select(g => g.Name)
                .FirstOrDefaultAsync();

            var groups = await _context.Groups
                .AsNoTracking()
                .Where(g => g.GroupID != student.GroupID)
                .OrderBy(g => g.Name)
                .ToListAsync();

            return new TransferStudentViewModel
            {
                StudentID = student.StudentID,
                LastName = student.LastName,
                Name = student.Name,
                Surname = student.Surname,
                OldGroupID = student.GroupID,
                OldGroupName = oldGroupName,
                NewGroupID = selectedGroupID,
                Comment = null,
                Groups = groups
                    .Select(g => new SelectListItem(g.Name, g.GroupID.ToString(), g.GroupID == selectedGroupID))
                    .ToList()
            };
        }

        private bool StudentExists(int id)
        {
            return _context.Students.Any(e => e.StudentID == id);
        }
    }
}
