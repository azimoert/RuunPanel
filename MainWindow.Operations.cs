// Keep recent operations available to the queue and notification views. Completing a job updates the
// session history and any visible status indicators.

using AIControlPanel.Services;

namespace AIControlPanel;

public partial class MainWindow
{
    internal OperationQueue Jobs {get;}=new();
    internal List<Operation> SessionOperations {get;}=[];
    // Track an operation in the session and manage the operation list size.
    internal void Track(Operation op)
    {
        if(op.State=="Выполнение") op.Started??=op.Created;
        SessionOperations.Insert(0,op);
        if(SessionOperations.Count>250 && SessionOperations.LastOrDefault(x=>x.Finished!=null) is {} old)
            SessionOperations.Remove(old);
        ShowOperations();
    }
    // Refresh the operations panel if it is visible and active.
    internal void ShowOperations()
    {
        if(OperationsTab.IsChecked==true && OperationsHost.Content is OperationsPage page) page.Refresh();
    }
    // Update the activity log and refresh the inbox with operation status.
    internal void NotifyOperation(Operation op)
    {
        var text=op.Title+" · "+op.State+(Jobs.Paused?" · очередь на паузе":"");
        AddActivity(text);
        Inbox.Feed.Complete(op,Jobs.Paused && op.Query.Length>0);
        Inbox.Refresh();
        if(OperationsTab.IsChecked!=true)
        {
            OperationsTab.Content="Очередь •";
            OperationsTab.ToolTip=text;
        }
        ShowOperations();
    }
    // Open the gallery panel and select the specified output file.
    internal void OpenOutput(string file)
    {
        GalleryTab.IsChecked=true;
        if(GalleryHost.Content is GalleryPage page) page.SelectOutput(file);
    }
}
