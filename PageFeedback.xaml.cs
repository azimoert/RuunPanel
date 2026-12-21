// Show loading, validation and unsaved state consistently across forms. The host page supplies the current
// state and owns any corrective action.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace AIControlPanel;

public partial class PageFeedback : UserControl
{
    private readonly List<Work> _running = [];
    private Func<string?>? _readDraft;
    private bool _queued;
    public PageFeedback() => InitializeComponent();

    // Track user input on page and schedule feedback updates.
    internal void Track(UserControl page, Func<string?> draft)
    {
        _readDraft=draft;
        page.AddHandler(TextBoxBase.TextChangedEvent,new TextChangedEventHandler((_,_)=>Schedule()),true);
        page.AddHandler(Selector.SelectionChangedEvent,new SelectionChangedEventHandler((_,_)=>Schedule()),true);
        foreach(var evt in new[]{ToggleButton.CheckedEvent,ToggleButton.UncheckedEvent,ButtonBase.ClickEvent})
            page.AddHandler(evt,new RoutedEventHandler((_,_)=>Schedule()),true);
        page.IsVisibleChanged+=(_,_)=>Schedule();
        Schedule();
    }

    // Defer feedback refresh until UI is idle.
    private void Schedule()
    {
        if(_queued) return;
        _queued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind,new Action(()=>{ _queued=false; Refresh(); }));
    }

    // Update feedback UI with draft, operation status, and error messages.
    internal void Refresh()
    {
        Draft.Text=_readDraft?.Invoke() ?? "";
        Draft.Visibility=Draft.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        Busy.Visibility=_running.Count>0?Visibility.Visible:Visibility.Collapsed;
        Operation.Text=_running.LastOrDefault()?.Label ?? "";
        Dismiss.Visibility=Failure.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        Visibility=Draft.Text.Length>0 || _running.Count>0 || Failure.Text.Length>0 ? Visibility.Visible:Visibility.Collapsed;
    }

    private sealed class Work(PageFeedback owner,string label) : IDisposable
    {
        public string Label=>label;
        // Remove feedback instance from owner and refresh parent.
        public void Dispose()
        {
            if(!owner.Dispatcher.CheckAccess()) { owner.Dispatcher.BeginInvoke(new Action(Dispose)); return; }
            owner._running.Remove(this);
            owner.Refresh();
        }
    }

    // Start tracking a new operation with a label for feedback display.
    internal IDisposable Begin(string label)
    {
        var job=new Work(this,label);
        _running.Add(job);
        ClearError();
        return job;
    }

    // Display error message in feedback UI and return it for chaining.
    internal string Error(string message)
    {
        if(!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(()=>Error(message))); return message; }
        Failure.Text="Ошибка · "+message.ReplaceLineEndings(" ");
        Failure.ToolTip=new TextBlock { Text=message, MaxWidth=550, TextWrapping=TextWrapping.Wrap };
        Refresh();
        return message;
    }

    private void HideError(object sender,RoutedEventArgs e)=>ClearError();
    // Clear error message and update feedback UI.
    internal void ClearError()
    {
        Failure.Text="";
        Failure.ToolTip=null;
        Refresh();
    }
}
