// Route session events inside the existing window. Opening a notice never retries an action.
using System.Windows;
using System.Windows.Input;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class MainWindow
{
    private IInputElement? _noticeFocus;
    private bool _refreshFailed;
    private Guid? _pausedJob;
    // Set up event handlers for notifications and update the notification count.
    private void SetupNotifications()
    {
        Inbox.Closed+=CloseInbox;
        Inbox.Navigate=FollowNotice;
        Inbox.Updated+=UpdateNoticeCount;
        Desk.Notifications.Click+=OpenInbox;
        UpdateNoticeCount();
    }

    // Update the notification button text and color based on unread count.
    private void UpdateNoticeCount()
    {
        var count=Inbox.Feed.Unread;
        var title=count==0?"Уведомления":$"Уведомления · {count}";
        SideNotices.Content=TopNotices.Content=Desk.Notifications.Content=title;
        var brush=FindResource(count==0?"TextBrush":"AccentBrush");
        foreach(var button in new[]{SideNotices,TopNotices,Desk.Notifications})
            button.Foreground=(System.Windows.Media.Brush)brush;
    }

    // Open the inbox if it is not already visible and dismiss other panels.
    private void OpenInbox(object sender,RoutedEventArgs e)
    {
        if(StackOverlay.Visibility==Visibility.Visible || Inbox.Visibility==Visibility.Visible) return;
        if(Finder.Visibility==Visibility.Visible) CancelFinder(sender,e);
        if(_drawer) DismissNavigation(sender,e);
        _noticeFocus=Keyboard.FocusedElement;
        Inbox.Present();
    }

    // Close the inbox and return focus to the previously focused element.
    private void CloseInbox()
    {
        Inbox.Visibility=Visibility.Collapsed;
        if(_noticeFocus is UIElement {IsVisible:true,IsEnabled:true} last) last.Focus();
        _noticeFocus=null;
    }

    // Add a new notice to the inbox and refresh the notification list.
    internal void PostNotice(string title,string state,NoticeRoute route,bool problem=false)
    {
        Inbox.Feed.Add(new(Guid.NewGuid(),title,state,route,problem,DateTime.UtcNow));
        Inbox.Refresh();
    }

    // Post a pause notice for an operation and refresh the inbox.
    internal void NotifyPause(Operation op)
    {
        if(_pausedJob==op.LocalId) return;
        _pausedJob=op.LocalId;
        Inbox.Feed.Add(new(Guid.NewGuid(),"Очередь генерации","Проверка задания не пройдена",NoticeRoute.Queue,true,DateTime.UtcNow){Target=op.LocalId});
        Inbox.Refresh();
    }

    // Navigate to the relevant panel based on the notice route and operation.
    private string? FollowNotice(PanelNotice notice)
    {
        if(!Nav.IsEnabled || _actionInProgress || _saving || _updates?.Writing==true)
            return "Дождитесь завершения операции.";
        var op=SessionOperations.FirstOrDefault(x=>x.LocalId==(notice.Target??notice.Id));
        if(notice.Route is NoticeRoute.Operation or NoticeRoute.Gallery or NoticeRoute.Queue && op==null)
            return "Операция уже недоступна в очереди сеанса.";
        CloseInbox();
        switch(notice.Route)
        {
            case NoticeRoute.Gallery when op?.File is string file && File.Exists(file):
                Jump(GalleryTab);
                OpenOutput(file);
                break;
            case NoticeRoute.Inspection: Jump(InspectionTab); break;
            case NoticeRoute.Updates: Jump(Versions); break;
            case NoticeRoute.Setup: Jump(Paths); break;
            default:
                Jump(OperationsTab);
                if(OperationsHost.Content is OperationsPage page && op!=null)
                    page.RevealOperation(op,notice.Route==NoticeRoute.Gallery);
                break;
        }
        return null;
    }
}
