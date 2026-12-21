// Restore opted-in requests without submitting them automatically.
// Track editor changes separately from profile edits and gallery repeats.
using System.Windows;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class GenerationPage
{
    private (string Prompt,string Reference)? savedInput;
    private (string Prompt,string Reference)? submittedInput;
    private (string Prompt,string Reference) Input=>(Prompt.Text,Reference.Text);
    internal bool PendingInput=>HasInput && Input!=savedInput && Input!=submittedInput;
    private bool InQueue=>owner.Jobs.Waiting.Any(op=>op.EditorInput==Input);
    private bool UnsavedQueue=>owner.Jobs.Waiting.Any(op=>op.Checkpoint==null);

    private bool? copyExists;
    // Update draft status UI based on file existence, enabling/disabling buttons and showing relevant
    // messages.
    private void DraftStatus(bool force=true)
    {
        try
        {
            var exists=System.IO.File.Exists(GenerationDraft.Location);
            if(!force && copyExists==exists) return;
            copyExists=exists;
            RestoreDraftButton.IsEnabled=DeleteDraftButton.IsEnabled=exists;
            DraftNotice.Text=exists?"Есть локальная копия · восстановление без отправки":"Черновик и очередь сохраняются только вручную";
        }
        catch(Exception ex) { DraftNotice.Text=ex.Message; }
    }

    // Save generation draft and queue if conditions are met, showing success or error messages.
    private bool SaveWork()
    {
        try
        {
            var path=GenerationDraft.Location;
            var include=HasInput && Input!=submittedInput && !InQueue;
            if(!include && !owner.Jobs.Waiting.Any()) { DraftNotice.Text="Нет черновика или ожидающих заданий."; return false; }
            if(include && (HasChanges || current==null))
                throw new InvalidOperationException("Сначала сохраните профиль или отмените его правки.");
            var replace=System.IO.File.Exists(path)?"Предыдущая копия будет заменена. ":"";
            if(UiDialog.Show(owner,replace+"Сохранить черновик и ожидающие задания открытым текстом на этом ПК? Текущее задание и файлы изображений не копируются.\n"+path,
                "Локальная копия",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return false;
            // Re-read the live queue after the modal dialog, which can pump dispatcher events.
            var items=owner.Jobs.Waiting.ToArray();
            if(!include && items.Length==0) { DraftStatus(); return !PendingInput; }
            if(!include && PendingInput && !InQueue) return false;
            var draft=new GenerationDraft(1,include?current!.Id:"",include?Prompt.Text:"",include?Reference.Text:"",
                items.Select(op=>new SavedJob(op.LocalId,op.Request!)).ToArray());
            draft.Save(path,items.Where(op=>op.Checkpoint!=null).Select(op=>op.LocalId).ToArray());
            foreach(var op in items) op.Checkpoint=path;
            savedInput=include?Input:null;
            DraftStatus();
            DraftNotice.Text="Сохранено · в очереди "+items.Length+(include?" · черновик":"");
            return true;
        }
        catch(Exception ex) { UiDialog.Show(owner,ex.Message,"Копия не сохранена",MessageBoxButton.OK,MessageBoxImage.Warning); return false; }
    }
    private void SaveDraft(object sender,RoutedEventArgs e)=>SaveWork();

    // Restore a saved draft if no active operations or changes exist, updating the job queue and UI.
    private void RestoreDraft(object sender,RoutedEventArgs e)
    {
        try
        {
            if(Tracking || HasChanges || PendingInput) throw new InvalidOperationException("Завершите очередь и сохраните или очистите текущие правки.");
            var path=GenerationDraft.Location;
            var draft=GenerationDraft.Read(path);
            var profile=catalog.Profiles.FirstOrDefault(p=>p.Id==draft.ProfileId);
            if(UiDialog.Show(owner,$"Восстановить на просмотр? Заданий на паузе · {draft.Waiting.Length}. Текст из копии заменит поля запроса. Автоотправки нет.",
                "Восстановление",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            if(draft.Prompt!="" || draft.Reference!="")
            {
                if(profile!=null) { filling=true; Profiles.SelectedItem=profile; filling=false; Fill(profile); }
                Prompt.Text=draft.Prompt;
                Reference.Text=draft.Reference;
                if(draft.Reference!="") ImageFields.Visibility=Visibility.Visible;
                savedInput=Input;
                submittedInput=null;
                ShowDraftProfile(profile);
            }
            foreach(var op in owner.Jobs.Restore(draft,path)) owner.Track(op);
            UpdateRun();
            DraftNotice.Text=Tracking?"На паузе · проверьте задания в разделе «Очередь»":"Черновик восстановлен";
        }
        catch(Exception ex) { DraftNotice.Text=Banner.Error(ex.Message); }
    }

    // Display a message about the selected profile's status, indicating if it is active or needs saving.
    private void ShowDraftProfile(GenerationProfile? profile)
    {
        ProfileNotice.Text=profile==null?"Профиль отсутствует. Проверьте выбранный workflow перед запуском.":
            profile.Id!=catalog.ActiveId?"Для запуска нажмите «Сохранить и выбрать».":"";
    }

    // Delete the local draft file and clear associated checkpoints, updating the draft status UI.
    private void DeleteDraft(object sender,RoutedEventArgs e)
    {
        if(UiDialog.Show(owner,"Удалить локальную копию? Текст и очередь в окне останутся.","Черновик",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try
        {
            GenerationDraft.Delete(GenerationDraft.Location,owner.Jobs.Waiting.Where(op=>op.Checkpoint!=null).Select(op=>op.LocalId).ToArray());
            foreach(var op in owner.Jobs.Waiting) op.Checkpoint=null;
            savedInput=null;
            DraftStatus();
        }
        catch(Exception ex) { DraftNotice.Text=Banner.Error(ex.Message); }
    }

    // Prompt user to save or discard changes before closing, handling job queue and profile state.
    internal bool ConfirmWorkClose()
    {
        if(PendingInput && !InQueue || UnsavedQueue)
        {
            var choice=UiDialog.Show(owner,"Сохранить черновик и ожидающие задания перед выходом?\nДа — выбрать сохранение на диске. Нет — выйти без новой копии. Отмена — вернуться.",
                "Генерация",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel);
            if(choice==MessageBoxResult.Cancel || choice==MessageBoxResult.Yes && !SaveWork()) return false;
        }
        return owner.Jobs.Current==null || UiDialog.Show(owner,"Текущее задание не входит в копию и может продолжиться в ComfyUI. Закрыть окно?",
            "Очередь",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
}
