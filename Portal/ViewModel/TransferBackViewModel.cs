using System;

namespace Portal.ViewModel
{
    // Данные для страницы подтверждения возврата курсанта в прежнюю группу
    public class TransferBackViewModel
    {
        public int TransferID { get; set; }

        public int StudentID { get; set; }

        public string StudentName { get; set; }

        public int CurrentGroupID { get; set; }

        public string CurrentGroupName { get; set; }

        public string OldGroupName { get; set; }

        public DateTime TransferDate { get; set; }

        public string TransferComment { get; set; }

        // Архивированные занятия и отметки прежней группы (что будет восстановлено)
        public int ArchivedLessonsCount { get; set; }

        // Текущие отметки курсанта в нынешней группе (что будет заархивировано обратно)
        public int CurrentMarksCount { get; set; }
    }
}
