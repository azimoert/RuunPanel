// Resolve each selected notice to its destination in the main window.
// Reading and filtering never change the underlying operations or their history.
using AIControlPanel.Services;
using System.Windows;
using System.Windows.Controls;

namespace AIControlPanel;

public partial class NotificationCenter : UserControl
{
    internal NotificationFeed Feed {get;}=new();
    internal event Action? Closed,Updated;
    internal Func<PanelNotice,string?>? Navigate;
    // Initialize UI with event mode options for filtering notifications.
    public NotificationCenter()
    {
        InitializeComponent();
        Mode.ItemsSource=new[]{"Все события","Непрочитанные","Требуют внимания","Результаты"};
        Mode.SelectedIndex=0;
    }
    // Make notification panel visible and reset its state for new input.
    internal void Present()
    {
        Visibility=Visibility.Visible;
        Hint.Text="";
        Query.Clear();
        Mode.SelectedIndex=0;
        Refresh();
        Scroll.ScrollToTop();
        // Materialize the newly visible input before routing the first keystroke.
        UpdateLayout();
        Query.Focus();
    }
    // Update notification list based on filter, query, and visibility state.
    internal void Refresh()
    {
        Updated?.Invoke();
        if(Visibility!=Visibility.Visible || Items==null) return;
        var rows=Feed.Filter(Mode.SelectedIndex,Query.Text);
        Items.ItemsSource=rows;
        Empty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        Empty.Text=Feed.Total==0?"Здесь появятся события текущего сеанса.":"Нет событий по выбранным условиям.";
        Summary.Text=$"Новых · {Feed.Unread}     Показано · {rows.Length} из {Feed.Total}     Последние 100 событий сеанса";
        ReadAll.IsEnabled=Feed.Unread>0;
        Clear.IsEnabled=Feed.Total>Feed.Unread;
    }
    private void Changed(object s,RoutedEventArgs e) { if(Items!=null) { Refresh(); Scroll.ScrollToTop(); } }
    // Clear the displayed error without discarding editor input.
    private void Dismiss(object s,RoutedEventArgs e)=>Closed?.Invoke();
    // Toggle read status of selected notification and refresh display.
    private void ToggleRead(object s,RoutedEventArgs e)
    {
        if(s is Button {DataContext:PanelNotice item}) { item.Read=!item.Read; Refresh(); }
    }
    // Mark the current feed as read.
    private void MarkAll(object s,RoutedEventArgs e) { Feed.MarkAll(); Refresh(); }
    // Remove acknowledged entries from the feed.
    private void ClearRead(object s,RoutedEventArgs e) { Feed.ClearRead(); Refresh(); }
    // Handle navigation request from notification and mark it as read.
    private void Go(object s,RoutedEventArgs e)
    {
        if(s is not Button {DataContext:PanelNotice item} || Navigate==null) return;
        var reason=Navigate(item);
        if(reason!=null){Hint.Text=reason;return;}
        item.Read=true;
        Refresh();
    }
}
