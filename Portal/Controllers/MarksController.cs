using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Portal.Data;
using Portal.Helpers;
using Portal.Models;
using Portal.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace Portal.Controllers
{
    public class MarksController : Controller
    {
        private readonly AcademyContext _context;
        private readonly UserNameService _userNameService;

        public MarksController(AcademyContext context, UserNameService userNameService)
        {
            _context = context;
            _userNameService = userNameService;
        }

        [Authorize(Roles = "SuperAdmin, ANB-UMCH")]
        public async Task<IActionResult> Index(DateTime date)
        {
            var marks = _context.Marks
                .Where(l => l.Date.Year == DateTime.Now.Year && l.Date.Month == DateTime.Now.Month && l.Date.Day == DateTime.Now.Day && l.Value != "")
                .Include(l => l.Theme)
                    .ThenInclude(t => t.Subject)
                .Include(l => l.Student)
                    .ThenInclude(s => s.Group);

            if (date.ToShortDateString() != "01.01.0001")
            {
                marks = _context.Marks
                 .Where(l => l.Date.Year == date.Year && l.Date.Month == date.Month && l.Date.Day == date.Day && l.Value != "")
                  .Include(l => l.Theme)
                    .ThenInclude(t => t.Subject)
                .Include(l => l.Student)
                    .ThenInclude(s => s.Group);
            }

            return View(await marks.ToListAsync());
        }

        // Ошибки привязки моделей (Date, ThemeID и т.п.) для полей без span-валидаторов
        // на форме невидимы для пользователя - выводим их в суммарный блок, чтобы
        // причина отказа была видна и в представлении Edit, и в контекстном меню журнала
        internal static void SurfaceModelStateErrors(ModelStateDictionary modelState)
        {
            if (modelState.IsValid)
                return;
            if (modelState.Keys.Any(k => string.IsNullOrEmpty(k)))
                return; // модельные ошибки уже попадут в summary

            foreach (var message in modelState.Values.SelectMany(v => v.Errors)
                         .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? e.Exception?.Message : e.ErrorMessage)
                         .Where(m => !string.IsNullOrWhiteSpace(m))
                         .Distinct())
            {
                modelState.AddModelError(string.Empty, message);
            }
        }

        // ============================================================
        // EDIT (обычный журнал)
        // ============================================================

        public async Task<IActionResult> Edit(int? MarkID, int? GroupID, int? SubjectID, string subgroup = null)
        {
            if (MarkID == null)
                return NotFound();

            var mark = await _context.Marks.FindAsync(MarkID);
            if (mark == null)
                return NotFound();

            string teacher = _userNameService.GetDisplayName();

            ViewBag.UserName = teacher;
            ViewBag.Teachers = _context.Teachers.OrderBy(t => t.FamilyName).AsNoTracking();
            ViewBag.TeachersNoPC = _context.TeacherNoPCs.OrderBy(t => t.LastName).AsNoTracking();
            ViewBag.GroupID = GroupID;
            ViewBag.SubjectID = SubjectID;
            ViewBag.Subgroup = subgroup;

            return View(mark);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int MarkID, int? GroupID, int? SubjectID,
            [Bind("MarkID,Value,Date,Comment,SignatureOfTeacher,HistoryOfMark,SubjectID,GroupID,LessonID,TypeOfExerciseID,DepartmentID,SpecialityID,ThemeID,StudentID,FlagX,FlagF,InstituteID,ChangeCounter")] Mark mark,
            string subgroup = null)
        {
            if (string.IsNullOrEmpty(subgroup))
                subgroup = null;

            if (MarkID != mark.MarkID)
                return NotFound();

            if (!ModelState.IsValid)
            {
                SurfaceModelStateErrors(ModelState);
                RestoreEditViewBag(GroupID, SubjectID, subgroup);
                return View(mark);
            }

            // Правила проверяются по отметке из базы: значения из формы преподаватель может передать любые
            var persistedMark = await _context.Marks.AsNoTracking()
                .FirstOrDefaultAsync(m => m.MarkID == MarkID);

            if (persistedMark == null)
                return NotFound();

            var controlTypeNames = MarkEditingRules.ControlTypeNames.ToList();
            var controlTypeIDs = await _context.Types
                .Where(t => controlTypeNames.Contains(t.Name))
                .Select(t => t.TypeOfExerciseID)
                .ToListAsync();

            string controlTypeName = await _context.Types
                .Where(t => t.TypeOfExerciseID == persistedMark.TypeOfExerciseID)
                .Select(t => t.Name)
                .FirstOrDefaultAsync();

            if (!MarkEditingRules.CanEditMark(persistedMark, controlTypeIDs, DateTime.Now, controlTypeName, out string editError))
            {
                ModelState.AddModelError("", editError);
                RestoreEditViewBag(GroupID, SubjectID, subgroup);
                return View(mark);
            }

            // счётчик корректировок берём из сохранённой отметки, а не из формы
            mark.ChangeCounter = persistedMark.ChangeCounter;

            // история тоже дописывается к значению из базы: устаревшее скрытое
            // поле формы или меню может прийти пустым и стёреть историю
            mark.HistoryOfMark = persistedMark.HistoryOfMark;

            string teacher = _userNameService.GetDisplayName();
            bool isWriter = User.IsInRole("ICDA-writer") || User.IsInRole("K-8Writer");

            if (!isWriter)
                mark.SignatureOfTeacher = teacher;
            else if (string.IsNullOrWhiteSpace(mark.SignatureOfTeacher))
                // преподаватель из списка не выбран - подпись текущим AD-именем
                mark.SignatureOfTeacher = teacher;

            // как в исходной версии: событие пишется на каждое сохранение отметки
            // (первичная выставление и корректировки), фильтра по истории нет
            {
                var subject = await _context.Subjects.FindAsync(mark.SubjectID);
                var theme = await _context.Themes.FindAsync(mark.ThemeID);
                var type = await _context.Types.FindAsync(mark.TypeOfExerciseID);
                var student = await _context.Students.FindAsync(mark.StudentID);
                var group = await _context.Groups.FindAsync(mark.GroupID);

                if (subject != null && theme != null && type != null && student != null && group != null)
                {
                    var e = new Event
                    {
                        Date = DateTime.Now,
                        // в Events фиксируется оператор (доменный пользователь),
                        // а не подпись: у writer-ролей подпись - выбранный преподаватель
                        Teacher = teacher,
                        Log = $"Выставление/изменение отметки от {mark.Date:dd.MM.yyyy}, предмет: {subject.Name}, тема: {theme.Name}, тип занятия: {type.Name}, курсант/слушатель: {student.LastName} {student.Name[0]}.{student.Surname[0]}. группа: {group.Name}"
                    };
                    _context.Events.Add(e);
                    await _context.SaveChangesAsync();
                }
            }

            mark.HistoryOfMark = (mark.HistoryOfMark ?? string.Empty) +
                                 $"{mark.Value} - {DateTime.Now:dd.MM.yyyy} - {mark.SignatureOfTeacher}</br>";
            mark.ChangeCounter++;
            _context.Marks.Update(mark);
            await _context.SaveChangesAsync();

            try
            {
                if (mark.FlagF != 0)
                {
                    var types = await _context.Types.ToListAsync();
                    var typeZachet = types.FirstOrDefault(t => t.Name == "Зачёт");
                    var typeDiffZachet = types.FirstOrDefault(t => t.Name == "Дифференцированный зачёт");
                    var typeExam = types.FirstOrDefault(t => t.Name == "Экзамен");
                    var typeItog = types.FirstOrDefault(t => t.Name == "Итоговая отметка");
                    var typeKontrol = types.FirstOrDefault(t => t.Name == "Контрольное мероприятие");

                    if (typeZachet == null || typeDiffZachet == null || typeExam == null || typeItog == null || typeKontrol == null)
                        throw new InvalidOperationException("Не все типы занятий найдены в справочнике.");

                    var requiredTypeIds = new List<int>
                    {
                        typeZachet.TypeOfExerciseID,
                        typeDiffZachet.TypeOfExerciseID,
                        typeExam.TypeOfExerciseID
                    };

                    var IALessons = await _context.Lessons
                        .Where(l =>
                            l.GroupID == mark.GroupID &&
                            l.FlagF == mark.FlagF &&
                            l.SubjectID == mark.SubjectID &&
                            (l.TypeOfExerciseID == typeExam.TypeOfExerciseID || l.TypeOfExerciseID == typeZachet.TypeOfExerciseID))
                        .ToListAsync();

                    if (IALessons.Count > 1)
                    {
                        var student = await _context.Students.FindAsync(mark.StudentID);
                        var lessonExam = IALessons.FirstOrDefault(l => l.TypeOfExerciseID == typeExam.TypeOfExerciseID);
                        var lessonZ = IALessons.FirstOrDefault(l => l.TypeOfExerciseID == typeZachet.TypeOfExerciseID);
                        var lessonIOExam = await _context.Lessons.FirstOrDefaultAsync(l =>
                            l.FlagF == mark.FlagF &&
                            l.TypeOfExerciseID == typeItog.TypeOfExerciseID &&
                            l.SubjectID == SubjectID &&
                            l.GroupID == GroupID &&
                            l.Date.Year == lessonExam.Date.Year &&
                            l.Date.Month == lessonExam.Date.Month &&
                            l.Date.Day == lessonExam.Date.Day);
                        var lessonIOZ = await _context.Lessons.FirstOrDefaultAsync(l =>
                            l.FlagF == mark.FlagF &&
                            l.TypeOfExerciseID == typeItog.TypeOfExerciseID &&
                            l.SubjectID == SubjectID &&
                            l.GroupID == GroupID &&
                            l.Date.Year == lessonZ.Date.Year &&
                            l.Date.Month == lessonZ.Date.Month &&
                            l.Date.Day == lessonZ.Date.Day);

                        if (lessonExam == null || lessonZ == null || lessonIOExam == null || lessonIOZ == null)
                        {
                            return RedirectToAction("Journal", "Journals", new { GroupID, SubjectID, subgroup });
                        }

                        var markExam = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonExam.LessonID &&
                            m.TypeOfExerciseID == typeExam.TypeOfExerciseID);
                        var markZ = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonZ.LessonID &&
                            m.TypeOfExerciseID == typeZachet.TypeOfExerciseID);
                        var markIOExam = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonIOExam.LessonID &&
                            m.TypeOfExerciseID == typeItog.TypeOfExerciseID);
                        var markIOZ = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonIOZ.LessonID &&
                            m.TypeOfExerciseID == typeItog.TypeOfExerciseID);

                        if (markExam == null || markZ == null || markIOExam == null || markIOZ == null)
                        {
                            return RedirectToAction("Journal", "Journals", new { GroupID, SubjectID, subgroup });
                        }

                        var simpleMarks = await _context.Marks
                            .Where(m => m.FlagF == mark.FlagF &&
                                        m.StudentID == mark.StudentID &&
                                        m.SubjectID == SubjectID &&
                                        m.TypeOfExerciseID != markExam.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markIOExam.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markZ.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markIOZ.TypeOfExerciseID)
                            .ToListAsync();

                        List<double> simpleDoubleMarks = new();

                        foreach (var m in simpleMarks)
                        {
                            if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID && m.Value == "З")
                                continue;

                            if (TryParseMarkValue(m.Value, out double number))
                            {
                                simpleDoubleMarks.Add(number);
                            }
                        }

                        if (mark.MarkID == markExam.MarkID)
                        {
                            if (new[] { "1", "2", "3" }.Contains(mark.Value))
                            {
                                markIOExam.Value = mark.Value;
                                markIOExam.ChangeCounter = 3;
                            }
                            else if (TryParseMarkValue(mark.Value, out double num))
                            {
                                double average = simpleDoubleMarks.Any() ? simpleDoubleMarks.Average() : 0;
                                double finalValue = average * 0.5 + num * 0.5;
                                markIOExam.Value = Math.Round(finalValue, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                markIOExam.ChangeCounter = 3;
                            }
                        }

                        await _context.SaveChangesAsync();
                    }
                    else
                    {
                        var markIA = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.SubjectID == SubjectID &&
                            m.FlagF == mark.FlagF &&
                            requiredTypeIds.Contains(m.TypeOfExerciseID) &&
                            m.StudentID == mark.StudentID);

                        var markIO = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.SubjectID == SubjectID &&
                            m.FlagF == mark.FlagF &&
                            m.TypeOfExerciseID == typeItog.TypeOfExerciseID &&
                            m.StudentID == mark.StudentID);

                        if (markIA == null || markIO == null)
                            return RedirectToAction("Journal", "Journals", new { GroupID, SubjectID, subgroup });

                        var marks = await _context.Marks
                            .Where(m => m.FlagF == mark.FlagF &&
                                        m.SubjectID == SubjectID &&
                                        m.StudentID == mark.StudentID &&
                                        m.TypeOfExerciseID != markIA.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markIO.TypeOfExerciseID)
                            .ToListAsync();

                        List<double> doubleMarks = new();
                        List<double> doubleControlMarks = new();

                        foreach (var m in marks)
                        {
                            if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID && m.Value == "З")
                                continue;

                            if (TryParseMarkValue(m.Value, out double number))
                            {
                                doubleMarks.Add(number);
                                if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID)
                                    doubleControlMarks.Add(number);
                            }
                        }

                        if (mark.TypeOfExerciseID == markIA.TypeOfExerciseID)
                        {
                            bool updatedIO = false;

                            if (markIA.TypeOfExerciseID == typeZachet.TypeOfExerciseID)
                            {
                                if (mark.Value == "З")
                                {
                                    markIO.Value = "Зачтено";
                                    updatedIO = true;
                                }
                                else if (mark.Value == "НЗ")
                                {
                                    markIO.Value = "Не зачтено";
                                    updatedIO = true;
                                }
                            }
                            else
                            {
                                if (new[] { "1", "2", "3" }.Contains(markIA.Value))
                                {
                                    markIO.Value = markIA.Value;
                                    updatedIO = true;
                                }
                                else if (TryParseMarkValue(markIA.Value, out double num) && doubleMarks.Any())
                                {
                                    double average = doubleMarks.Average();
                                    double finalValue = average * 0.5 + num * 0.5;
                                    markIO.Value = Math.Round(finalValue, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                    updatedIO = true;
                                }
                            }

                            if (updatedIO)
                            {
                                markIO.ChangeCounter = 3;
                                _context.Marks.Update(markIO);
                            }
                        }

                        bool hasLowControlMark = doubleControlMarks.Any(x => x <= 3);
                        bool noControlMarks = !doubleControlMarks.Any();
                        bool lowAverage = doubleMarks.Any() && doubleMarks.Average() < 4;

                        var controlMarksWithZ = marks
                            .Where(m => m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID && m.Value == "З")
                            .ToList();

                        bool hasOnlyZInControl = controlMarksWithZ.Any() && !doubleControlMarks.Any();

                        if (lowAverage || hasLowControlMark || noControlMarks)
                        {
                            if (!hasOnlyZInControl)
                            {
                                markIA.Value = "Недопуск";
                                markIO.Value = "Недопуск";
                                markIA.ChangeCounter = 3;
                                markIO.ChangeCounter = 3;
                                _context.Marks.Update(markIA);
                                _context.Marks.Update(markIO);
                            }
                        }
                        else
                        {
                            if (mark.TypeOfExerciseID != typeZachet.TypeOfExerciseID)
                            {
                                if (markIA.Value == "Недопуск")
                                {
                                    markIA.Value = "";
                                    markIO.Value = "";
                                }
                                else if (double.TryParse(markIA.Value, out double number))
                                {
                                    double average = doubleMarks.Any() ? doubleMarks.Average() : 0;
                                    double finalValue = average * 0.5 + number * 0.5;
                                    markIO.Value = Math.Round(finalValue, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                }
                            }
                            _context.Marks.Update(markIO);
                        }

                        await _context.SaveChangesAsync();
                    }
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!MarkExists(mark.MarkID))
                    return NotFound();
                throw;
            }

            await HandleUnsatisfactoryMarkAsync(mark);

            return RedirectToAction("Journal", "Journals", new { GroupID, SubjectID, subgroup });
        }

        // ============================================================
        // ADJUSTMENT EDIT (журнал УМЧ)
        // ============================================================

        public async Task<IActionResult> AdjustmentEdit(int? MarkID, int? GroupID, int? SubjectID, string subgroup = null)
        {
            if (MarkID == null)
                return NotFound();

            var mark = await _context.Marks.FindAsync(MarkID);
            if (mark == null)
                return NotFound();

            string teacher = _userNameService.GetDisplayName();

            ViewBag.UserName = teacher;
            ViewBag.Teachers = _context.Teachers.OrderBy(t => t.FamilyName).AsNoTracking();
            ViewBag.TeachersNoPC = _context.TeacherNoPCs.OrderBy(t => t.LastName).AsNoTracking();
            ViewBag.GroupID = GroupID;
            ViewBag.SubjectID = SubjectID;
            ViewBag.Subgroup = subgroup;

            return View(mark);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AdjustmentEdit(int MarkID, int? GroupID, int? SubjectID,
            [Bind("MarkID,Value,Date,Comment,SignatureOfTeacher,HistoryOfMark,SubjectID,GroupID,LessonID,TypeOfExerciseID,DepartmentID,SpecialityID,ThemeID,StudentID,FlagX,FlagF,InstituteID,ChangeCounter")] Mark mark,
            string subgroup = null)
        {
            if (string.IsNullOrEmpty(subgroup))
                subgroup = null;

            if (MarkID != mark.MarkID)
                return NotFound();

            if (!ModelState.IsValid)
            {
                SurfaceModelStateErrors(ModelState);
                RestoreEditViewBag(GroupID, SubjectID, subgroup);
                return View(mark);
            }

            // история и счётчик - из базы (см. Edit), чтобы дозапись шла поверх
            // сохранённой истории, а не заменяла присланное формой
            var persistedMark = await _context.Marks.AsNoTracking()
                .FirstOrDefaultAsync(m => m.MarkID == MarkID);

            if (persistedMark == null)
                return NotFound();

            mark.HistoryOfMark = persistedMark.HistoryOfMark;
            mark.ChangeCounter = persistedMark.ChangeCounter;

            // имя оператора нужно для журнала событий: SuperAdmin вправе вписать
            // любую подпись, но событие должно содержать именно действовавшее лицо
            string operatorName = _userNameService.GetDisplayName();
            string teacher = "";
            if (User.IsInRole("SuperAdmin"))
            {
                teacher = mark.SignatureOfTeacher;
                if (string.IsNullOrWhiteSpace(teacher))
                    teacher = operatorName;
            }
            else
            {
                teacher = operatorName;
            }

            // событие пишется на каждое сохранение отметки, см. Edit
            {
                var subject = await _context.Subjects.FindAsync(mark.SubjectID);
                var theme = await _context.Themes.FindAsync(mark.ThemeID);
                var type = await _context.Types.FindAsync(mark.TypeOfExerciseID);
                var student = await _context.Students.FindAsync(mark.StudentID);
                var group = await _context.Groups.FindAsync(mark.GroupID);

                if (subject != null && theme != null && type != null && student != null && group != null)
                {
                    var e = new Event
                    {
                        Date = DateTime.Now,
                        Teacher = operatorName,
                        Log = $"Выставление/изменение отметки от {mark.Date:dd.MM.yyyy}, предмет: {subject.Name}, тема: {theme.Name}, тип занятия: {type.Name}, курсант/слушатель: {student.LastName} {student.Name[0]}.{student.Surname[0]}. группа: {group.Name}"
                    };
                    _context.Events.Add(e);
                    await _context.SaveChangesAsync();
                }
            }

            mark.SignatureOfTeacher = teacher;
            mark.HistoryOfMark = (mark.HistoryOfMark ?? string.Empty) +
                                $"{mark.Value} - {DateTime.Now:dd.MM.yyyy} - {mark.SignatureOfTeacher}</br>";
            mark.ChangeCounter++;

            _context.Marks.Update(mark);
            await _context.SaveChangesAsync();

            try
            {
                if (mark.FlagF != 0)
                {
                    var types = await _context.Types.ToListAsync();
                    var typeZachet = types.FirstOrDefault(t => t.Name == "Зачёт");
                    var typeDiffZachet = types.FirstOrDefault(t => t.Name == "Дифференцированный зачёт");
                    var typeExam = types.FirstOrDefault(t => t.Name == "Экзамен");
                    var typeItog = types.FirstOrDefault(t => t.Name == "Итоговая отметка");
                    var typeKontrol = types.FirstOrDefault(t => t.Name == "Контрольное мероприятие");

                    if (typeZachet == null || typeDiffZachet == null || typeExam == null || typeItog == null || typeKontrol == null)
                        throw new InvalidOperationException("Не все типы занятий найдены в справочнике.");

                    var requiredTypeIds = new List<int>
                    {
                        typeZachet.TypeOfExerciseID,
                        typeDiffZachet.TypeOfExerciseID,
                        typeExam.TypeOfExerciseID
                    };

                    var IALessons = await _context.Lessons
                        .Where(l =>
                            l.GroupID == mark.GroupID &&
                            l.FlagF == mark.FlagF &&
                            l.SubjectID == mark.SubjectID &&
                            (l.TypeOfExerciseID == typeExam.TypeOfExerciseID || l.TypeOfExerciseID == typeZachet.TypeOfExerciseID))
                        .ToListAsync();

                    if (IALessons.Count > 1)
                    {
                        var student = await _context.Students.FindAsync(mark.StudentID);
                        var lessonExam = IALessons.FirstOrDefault(l => l.TypeOfExerciseID == typeExam.TypeOfExerciseID);
                        var lessonZ = IALessons.FirstOrDefault(l => l.TypeOfExerciseID == typeZachet.TypeOfExerciseID);
                        var lessonIOExam = await _context.Lessons.FirstOrDefaultAsync(l =>
                            l.FlagF == mark.FlagF &&
                            l.TypeOfExerciseID == typeItog.TypeOfExerciseID &&
                            l.SubjectID == SubjectID &&
                            l.GroupID == GroupID &&
                            l.Date.Year == lessonExam.Date.Year &&
                            l.Date.Month == lessonExam.Date.Month &&
                            l.Date.Day == lessonExam.Date.Day);
                        var lessonIOZ = await _context.Lessons.FirstOrDefaultAsync(l =>
                            l.FlagF == mark.FlagF &&
                            l.TypeOfExerciseID == typeItog.TypeOfExerciseID &&
                            l.SubjectID == SubjectID &&
                            l.GroupID == GroupID &&
                            l.Date.Year == lessonZ.Date.Year &&
                            l.Date.Month == lessonZ.Date.Month &&
                            l.Date.Day == lessonZ.Date.Day);

                        if (lessonExam == null || lessonZ == null || lessonIOExam == null || lessonIOZ == null)
                        {
                            return RedirectToAction("AdjustedJournal", "Journals", new { GroupID, SubjectID, subgroup });
                        }

                        var markExam = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonExam.LessonID &&
                            m.TypeOfExerciseID == typeExam.TypeOfExerciseID);
                        var markZ = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonZ.LessonID &&
                            m.TypeOfExerciseID == typeZachet.TypeOfExerciseID);
                        var markIOExam = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonIOExam.LessonID &&
                            m.TypeOfExerciseID == typeItog.TypeOfExerciseID);
                        var markIOZ = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.StudentID == mark.StudentID &&
                            m.LessonID == lessonIOZ.LessonID &&
                            m.TypeOfExerciseID == typeItog.TypeOfExerciseID);

                        if (markExam == null || markZ == null || markIOExam == null || markIOZ == null)
                        {
                            return RedirectToAction("AdjustedJournal", "Journals", new { GroupID, SubjectID, subgroup });
                        }

                        var simpleMarks = await _context.Marks
                            .Where(m => m.FlagF == mark.FlagF &&
                                        m.StudentID == mark.StudentID &&
                                        m.SubjectID == SubjectID &&
                                        m.TypeOfExerciseID != markExam.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markIOExam.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markZ.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markIOZ.TypeOfExerciseID)
                            .ToListAsync();

                        var control_marks = simpleMarks.Where(m => m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID);

                        List<double> simpleDoubleMarks = new();
                        List<double> control_double_marks = new();

                        foreach (var m in simpleMarks)
                        {
                            if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID && m.Value == "З")
                                continue;

                            if (TryParseMarkValue(m.Value, out double number))
                            {
                                if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID)
                                {
                                    control_double_marks.Add(number);
                                }
                                simpleDoubleMarks.Add(number);
                            }
                        }

                        if (mark.MarkID == markExam.MarkID)
                        {
                            if (new[] { "1", "2", "3" }.Contains(mark.Value))
                            {
                                markIOExam.Value = mark.Value;
                                markIOExam.ChangeCounter = 3;
                            }
                            else if (TryParseMarkValue(mark.Value, out double num))
                            {
                                double average = simpleDoubleMarks.Any() ? simpleDoubleMarks.Average() : 0;
                                double finalValue = average * 0.5 + num * 0.5;
                                markIOExam.Value = Math.Round(finalValue, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                markIOExam.ChangeCounter = 3;
                            }
                        }
                        else if (mark.TypeOfExerciseID != typeZachet.TypeOfExerciseID &&
                            mark.TypeOfExerciseID != typeDiffZachet.TypeOfExerciseID &&
                            mark.TypeOfExerciseID != typeExam.TypeOfExerciseID &&
                            mark.TypeOfExerciseID != typeItog.TypeOfExerciseID && mark.TypeOfExerciseID != typeKontrol.TypeOfExerciseID)
                        {
                            double average = simpleDoubleMarks.Any() ? simpleDoubleMarks.Average() : 0;
                            if (average < 4)
                            {
                                markExam.Value = "Недопуск";
                                markIOExam.Value = "Недопуск";
                                markZ.Value = "Недопуск";
                                markIOZ.Value = "Недопуск";
                            }
                            else if (average >= 4)
                            {
                                List<double> targets = new() { 1, 2, 3 };
                                if (control_marks.Count() != control_double_marks.Count() || targets.Any(m => control_double_marks.Contains(m)))
                                {
                                    markExam.Value = "Недопуск";
                                    markIOExam.Value = "Недопуск";
                                    markZ.Value = "Недопуск";
                                    markIOZ.Value = "Недопуск";
                                }
                                else if (markZ.Value == "Недопуск")
                                {
                                    markZ.Value = "";
                                    markIOZ.Value = "";
                                }
                                else
                                {
                                    if (markZ.Value == "З")
                                    {
                                        if (TryParseMarkValue(markExam.Value, out double exam))
                                        {
                                            if (exam != 1 || exam != 2 || exam != 3)
                                            {
                                                markIOExam.Value = Math.Round(average * 0.5 + exam * 0.5, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        else if (mark.TypeOfExerciseID == typeKontrol.TypeOfExerciseID)
                        {
                            if (TryParseMarkValue(mark.Value, out double controlMark))
                            {
                                if (controlMark == 1 || controlMark == 2 || controlMark == 3)
                                {
                                    markExam.Value = "Недопуск";
                                    markIOExam.Value = "Недопуск";
                                    markZ.Value = "Недопуск";
                                    markIOZ.Value = "Недопуск";
                                }
                                else
                                {
                                    double average = simpleDoubleMarks.Any() ? simpleDoubleMarks.Average() : 0;
                                    if (markZ.Value == "З")
                                    {
                                        if (TryParseMarkValue(markExam.Value, out double exam))
                                        {
                                            if (exam != 1 || exam != 2 || exam != 3)
                                            {
                                                markIOExam.Value = Math.Round(average * 0.5 + exam * 0.5, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                            }
                                        }
                                    }
                                    else if (markZ.Value == "Недопуск")
                                    {
                                        List<double> targets = new() { 1, 2, 3 };
                                        if (average >= 4 && control_marks.Count() == control_double_marks.Count() && !targets.Any(m => control_double_marks.Contains(m)))
                                        {
                                            markZ.Value = "";
                                            markIOZ.Value = "";
                                        }
                                    }
                                }
                            }
                            else
                            {
                                markExam.Value = "Недопуск";
                                markIOExam.Value = "Недопуск";
                                markZ.Value = "Недопуск";
                                markIOZ.Value = "Недопуск";
                            }
                        }
                        else if (mark.TypeOfExerciseID == typeZachet.TypeOfExerciseID)
                        {
                            List<double> targets = new() { 1, 2, 3 };
                            double average = simpleDoubleMarks.Any() ? simpleDoubleMarks.Average() : 0;
                            if (average >= 4 && control_marks.Count() == control_double_marks.Count() && !targets.Any(m => control_double_marks.Contains(m)))
                            {
                                if (mark.Value == "З")
                                {
                                    markExam.Value = "";
                                    markIOExam.Value = "";
                                    markIOZ.Value = "Зачтено";
                                }
                                else
                                {
                                    markExam.Value = "Недопуск";
                                    markIOExam.Value = "Недопуск";
                                    markIOZ.Value = "Не зачтено";
                                }
                            }
                            else
                            {
                                markExam.Value = "Недопуск";
                                markIOExam.Value = "Недопуск";
                                markZ.Value = "Недопуск";
                                markIOZ.Value = "Недопуск";
                            }
                        }

                        await _context.SaveChangesAsync();
                    }
                    else
                    {
                        var markIA = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.FlagF == mark.FlagF &&
                            requiredTypeIds.Contains(m.TypeOfExerciseID) &&
                            m.StudentID == mark.StudentID);

                        var markIO = await _context.Marks.FirstOrDefaultAsync(m =>
                            m.FlagF == mark.FlagF &&
                            m.TypeOfExerciseID == typeItog.TypeOfExerciseID &&
                            m.StudentID == mark.StudentID);

                        if (markIA == null || markIO == null)
                            return RedirectToAction("AdjustedJournal", "Journals", new { GroupID, SubjectID, subgroup });

                        var marks = await _context.Marks
                            .Where(m => m.FlagF == mark.FlagF &&
                                        m.StudentID == mark.StudentID &&
                                        m.TypeOfExerciseID != markIA.TypeOfExerciseID &&
                                        m.TypeOfExerciseID != markIO.TypeOfExerciseID)
                            .ToListAsync();

                        List<double> doubleMarks = new();
                        List<double> doubleControlMarks = new();
                        List<Mark> controlMarks = new();

                        foreach (var m in marks)
                        {
                            if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID && m.Value == "З")
                                continue;

                            if (TryParseMarkValue(m.Value, out double number))
                            {
                                doubleMarks.Add(number);
                                if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID)
                                    doubleControlMarks.Add(number);
                            }

                            if (m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID)
                            {
                                controlMarks.Add(m);
                            }
                        }

                        if (mark.TypeOfExerciseID == markIA.TypeOfExerciseID)
                        {
                            bool updatedIO = false;

                            if (markIA.TypeOfExerciseID == typeZachet.TypeOfExerciseID)
                            {
                                if (mark.Value == "З")
                                {
                                    markIO.Value = "Зачтено";
                                    updatedIO = true;
                                }
                                else if (mark.Value == "НЗ")
                                {
                                    markIO.Value = "Не зачтено";
                                    updatedIO = true;
                                }
                            }
                            else
                            {
                                if (new[] { "1", "2", "3" }.Contains(markIA.Value))
                                {
                                    markIO.Value = markIA.Value;
                                    updatedIO = true;
                                }
                                else if (TryParseMarkValue(markIA.Value, out double num) && doubleMarks.Any())
                                {
                                    double average = doubleMarks.Average();
                                    double finalValue = average * 0.5 + num * 0.5;
                                    markIO.Value = Math.Round(finalValue, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                    updatedIO = true;
                                }
                            }

                            if (updatedIO)
                            {
                                markIO.ChangeCounter = 3;
                                _context.Marks.Update(markIO);
                            }
                        }

                        bool hasLowControlMark = doubleControlMarks.Any(x => x <= 3);
                        bool noControlMarks = !doubleControlMarks.Any();
                        bool lowAverage = doubleMarks.Any() && doubleMarks.Average() < 4;

                        string markValue = mark.Value;

                        var controlMarksWithZ = marks
                            .Where(m => m.TypeOfExerciseID == typeKontrol.TypeOfExerciseID && m.Value == "З")
                            .ToList();

                        bool hasOnlyZInControl = controlMarksWithZ.Any() && !doubleControlMarks.Any();

                        if (lowAverage || hasLowControlMark || noControlMarks || controlMarks.Count != doubleControlMarks.Count)
                        {
                            if (!hasOnlyZInControl)
                            {
                                markIA.Value = "Недопуск";
                                markIO.Value = "Недопуск";
                                markIA.ChangeCounter = 3;
                                markIO.ChangeCounter = 3;
                                _context.Marks.Update(markIA);
                                _context.Marks.Update(markIO);
                            }
                        }
                        else
                        {
                            if (mark.TypeOfExerciseID != typeZachet.TypeOfExerciseID && mark.TypeOfExerciseID != typeItog.TypeOfExerciseID && !requiredTypeIds.Contains(mark.TypeOfExerciseID))
                            {
                                if (markIA.Value == "Недопуск")
                                {
                                    markIA.Value = "";
                                    markIO.Value = "";
                                    markIA.ChangeCounter = 0;
                                }
                                else if (double.TryParse(markIA.Value, out double number))
                                {
                                    double average = doubleMarks.Any() ? doubleMarks.Average() : 0;
                                    double finalValue = average * 0.5 + number * 0.5;
                                    markIO.Value = Math.Round(finalValue, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                                }
                            }

                            _context.Marks.Update(markIO);
                        }

                        if (mark.TypeOfExerciseID == typeItog.TypeOfExerciseID)
                        {
                            markIO.Value = markValue;
                        }

                        _context.Marks.Update(markIO);

                        await _context.SaveChangesAsync();
                    }
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!MarkExists(mark.MarkID))
                    return NotFound();
                throw;
            }

            await HandleUnsatisfactoryMarkAsync(mark);

            return RedirectToAction("AdjustedJournal", "Journals", new { GroupID, SubjectID, subgroup });
        }

        // ============================================================
        // ВСПОМОГАТЕЛЬНОЕ
        // ============================================================

        private void RestoreEditViewBag(int? groupId, int? subjectId, string subgroup)
        {
            ViewBag.UserName = _userNameService.GetDisplayName();
            ViewBag.Teachers = _context.Teachers.OrderBy(t => t.FamilyName).AsNoTracking();
            ViewBag.TeachersNoPC = _context.TeacherNoPCs.OrderBy(t => t.LastName).AsNoTracking();
            ViewBag.GroupID = groupId;
            ViewBag.SubjectID = subjectId;
            ViewBag.Subgroup = subgroup;
        }

        private bool TryParseMarkValue(string value, out double number)
        {
            number = 0;

            if (string.IsNullOrWhiteSpace(value))
                return false;

            var nonNumericValues = new[] { "З", "НЗ", "Зачтено", "Не зачтено", "Недопуск" };
            if (nonNumericValues.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase))
                return false;

            return double.TryParse(value, NumberStyles.Any, new CultureInfo("ru-RU"), out number);
        }

        private static readonly HashSet<string> UnsatisfactoryValues =
            new() { "1", "2", "3", "НЗ" };

        private async Task HandleUnsatisfactoryMarkAsync(Mark mark)
        {
            var unsatisfactoryMark = await GetActiveUnsatisfactoryMarkAsync(mark.MarkID);

            if (unsatisfactoryMark != null)
            {
                ProcessExistingUnsatisfactoryMark(unsatisfactoryMark, mark);
            }
            else if (IsUnsatisfactoryValue(mark.Value))
            {
                CreateNewUnsatisfactoryMark(mark);
            }

            await _context.SaveChangesAsync();
        }

        private Task<UnsatisfactoryMark> GetActiveUnsatisfactoryMarkAsync(int markId)
        {
            return _context.UnsatisfactoryMarks
                .FirstOrDefaultAsync(m => m.MarkID == markId && !m.Status);
        }

        private void ProcessExistingUnsatisfactoryMark(UnsatisfactoryMark unsatisfactoryMark, Mark mark)
        {
            if (IsUnsatisfactoryValue(mark.Value))
            {
                unsatisfactoryMark.UnsatisfactoryValue = mark.Value;
                unsatisfactoryMark.UnsatisfactoryDate = DateTime.UtcNow;
            }
            else
            {
                unsatisfactoryMark.CorrectedValue = mark.Value;
                unsatisfactoryMark.CorrectedDate = DateTime.UtcNow;
                unsatisfactoryMark.Status = true;
            }

            _context.UnsatisfactoryMarks.Update(unsatisfactoryMark);
        }

        private void CreateNewUnsatisfactoryMark(Mark mark)
        {
            var newUnsatisfactoryMark = new UnsatisfactoryMark
            {
                MarkID = mark.MarkID,
                GroupID = mark.GroupID,
                StudentID = mark.StudentID,
                SubjectID = mark.SubjectID,
                UnsatisfactoryValue = mark.Value,
                UnsatisfactoryDate = DateTime.UtcNow,
                Status = false
            };

            _context.UnsatisfactoryMarks.Add(newUnsatisfactoryMark);
        }

        private bool IsUnsatisfactoryValue(string value)
        {
            return UnsatisfactoryValues.Contains(value);
        }

        private bool MarkExists(int id)
        {
            return _context.Marks.Any(e => e.MarkID == id);
        }

        #region ПРОСТАЯ ОТМЕТКА (журнал без МРСО, Journals.IsSystem == true)
        // GET: Marks/SimpleEdit/5?GroupID=1&SubjectID=2&subgroup=...
        // Форма выставления отметки для журнала, не подчиняющегося МРСО.
        public async Task<IActionResult> SimpleEdit(int? MarkID, int? GroupID, int? SubjectID, string subgroup = null)
        {
            if (MarkID == null)
            {
                return NotFound();
            }

            var mark = await _context.Marks
                .FirstOrDefaultAsync(m => m.MarkID == MarkID);
            if (mark == null)
            {
                return NotFound();
            }

            ViewBag.GroupID = GroupID;
            ViewBag.SubjectID = SubjectID;
            ViewBag.Subgroup = subgroup;

            return View(mark);
        }

        // POST: Marks/SimpleEdit
        // Сквозное выставление: правила редактирования МРСО не действуют.
        // Обновляются только значение, комментарий и подпись преподавателя;
        // дата, история и счётчик изменений сохраняются как были.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SimpleEdit(int MarkID, int? GroupID, int? SubjectID,
            [Bind("MarkID,Value,Comment")] Mark mark, string subgroup = null, string SignatureOfTeacher = null)
        {
            if (MarkID != mark.MarkID)
            {
                return NotFound();
            }

            var persistedMark = await _context.Marks.FindAsync(MarkID);
            if (persistedMark == null)
            {
                return NotFound();
            }

            // Как в Marks/Edit: писатели (ICDA-writer - Teachers, K-8Writer - TeachersNoPC)
            // выбирают преподавателя из таблиц БД, остальные подписываются полным именем из AD.
            bool isWriter = User.IsInRole("ICDA-writer") || User.IsInRole("K-8Writer");

            persistedMark.Value = mark.Value;
            persistedMark.Comment = mark.Comment;
            persistedMark.SignatureOfTeacher = isWriter && !string.IsNullOrWhiteSpace(SignatureOfTeacher)
                ? SignatureOfTeacher.Trim()
                : _userNameService.GetDisplayName();

            // Как в обычном Edit: изменение не перезаписывает ячейку, а дозаписывается
            // в историю (tooltip «История»)
            persistedMark.HistoryOfMark = (persistedMark.HistoryOfMark ?? string.Empty) +
                $"{persistedMark.Value} - {DateTime.Now:dd.MM.yyyy} - {persistedMark.SignatureOfTeacher}</br>";

            // событие пишется на каждое сохранение (первичная выставление и
            // корректировки), см. Edit
            {
                var subject = await _context.Subjects.FindAsync(persistedMark.SubjectID);
                var theme = await _context.Themes.FindAsync(persistedMark.ThemeID);
                var type = await _context.Types.FindAsync(persistedMark.TypeOfExerciseID);
                var student = await _context.Students.FindAsync(persistedMark.StudentID);
                var group = await _context.Groups.FindAsync(persistedMark.GroupID);

                if (subject != null && theme != null && type != null && student != null && group != null)
                {
                    _context.Events.Add(new Event
                    {
                        Date = DateTime.Now,
                        Teacher = _userNameService.GetDisplayName(),
                        Log = $"Выставление/изменение отметки от {persistedMark.Date:dd.MM.yyyy}, предмет: {subject.Name}, тема: {theme.Name}, тип занятия: {type.Name}, курсант/слушатель: {student.LastName} {student.Name[0]}.{student.Surname[0]}. группа: {group.Name}"
                    });
                }
            }

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!MarkExists(mark.MarkID))
                {
                    return NotFound();
                }
                throw;
            }

            return RedirectToAction("SimpleJournal", "Journals", new { GroupID, SubjectID, subgroup });
        }
        #endregion
    }
}