using Microsoft.EntityFrameworkCore;
using Portal.Data;
using Portal.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Portal.Services
{
    // Синхронизация отметок курсанта с журналом группы: размещающие поля
    // (институт, специальность, кафедра) и пустые отметки-заполнители.
    // Используется при переводе, возврате перевода и восстановлении из архива,
    // чтобы журнал курсанта выглядел так же, как у остальных курсантов группы
    public static class StudentPlacementService
    {
        // Кафедра предмета так, как её видит группа: берётся из реальной отметки группы
        // по этому предмету (сама отметка при выставлении получает кафедру предмета).
        // Фолбэк на Subjects.DepartmentID делают вызывающие коды, если отметок нет
        public static async Task<Dictionary<int, int>> LoadSubjectDepartmentByGroupAsync(AcademyContext context, int groupID, List<int> subjectIDs)
        {
            var result = new Dictionary<int, int>();

            if (!subjectIDs.Any())
            {
                return result;
            }

            var latestPerSubject = await context.Marks
                .AsNoTracking()
                .Where(m => m.GroupID == groupID && subjectIDs.Contains(m.SubjectID))
                .GroupBy(m => m.SubjectID)
                .Select(g => new { SubjectID = g.Key, MarkID = g.Max(x => x.MarkID) })
                .ToListAsync();

            if (!latestPerSubject.Any())
            {
                return result;
            }

            var markIDs = latestPerSubject.Select(x => x.MarkID).ToList();

            return (await context.Marks
                .AsNoTracking()
                .Where(m => markIDs.Contains(m.MarkID))
                .ToListAsync())
                .ToDictionary(m => m.SubjectID, m => m.DepartmentID);
        }

        // Создаёт отметки "-" для каждого занятия группы, у которого есть отметки
        // других курсантов, но нет отметки данного курсанта. Возвращает число созданных отметок
        public static async Task<int> CreatePlaceholderMarksAsync(AcademyContext context, int studentID, int groupID)
        {
            // Все размещающие поля (институт, специальность, кафедра) берутся из группы,
            // для которой создаются отметки, а НЕ из строк-шаблонов. Строка-шаблон —
            // отметка другого курсанта, который мог учиться в другом институте
            // (например, перевестись сюда), и его устаревшие InstituteID/SpecialityID/
            // DepartmentID переехали бы новым пустым отметкам — а по InstituteID
            // потом ищут аналитика и карточка института
            var group = await context.Groups.AsNoTracking()
                .FirstOrDefaultAsync(g => g.GroupID == groupID);

            if (group == null)
            {
                return 0;
            }

            var groupMarks = await context.Marks
                .AsNoTracking()
                .Where(m => m.GroupID == groupID)
                .ToListAsync();

            if (!groupMarks.Any())
            {
                return 0;
            }

            var studentKeys = await context.Marks
                .Where(m => m.StudentID == studentID)
                .Select(m => new { m.LessonID, m.SubjectID, m.TypeOfExerciseID, m.Date })
                .ToListAsync();

            // Занятие новой группы уникально занятием, предметом, типом занятия и датой
            var templates = groupMarks
                .GroupBy(m => new { m.LessonID, m.SubjectID, m.TypeOfExerciseID, m.Date })
                .Select(g => g.First())
                .ToList();

            var templateSubjectIDs = templates.Select(t => t.SubjectID).Distinct().ToList();
            var subjectDepartments = await LoadSubjectDepartmentByGroupAsync(context, groupID, templateSubjectIDs);

            List<Mark> placeholders = new();

            foreach (var template in templates)
            {
                bool exists = studentKeys.Any(k =>
                    k.LessonID == template.LessonID &&
                    k.SubjectID == template.SubjectID &&
                    k.TypeOfExerciseID == template.TypeOfExerciseID &&
                    k.Date == template.Date);

                if (exists)
                {
                    continue;
                }

                placeholders.Add(new Mark
                {
                    Value = "-",
                    Date = template.Date,
                    // Флаг занятия-источника: у отметки он обязан совпадать с флагом занятия
                    FlagF = template.FlagF,
                    InstituteID = group.InstituteID,
                    SubjectID = template.SubjectID,
                    GroupID = template.GroupID,
                    LessonID = template.LessonID,
                    TypeOfExerciseID = template.TypeOfExerciseID,
                    DepartmentID = subjectDepartments.TryGetValue(template.SubjectID, out int departmentID)
                        ? departmentID
                        : template.DepartmentID,
                    SpecialityID = group.SpecialityID,
                    ThemeID = template.ThemeID,
                    StudentID = studentID
                });
            }

            context.Marks.AddRange(placeholders);
            await context.SaveChangesAsync();

            return placeholders.Count;
        }
    }
}
