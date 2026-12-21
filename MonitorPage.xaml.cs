// Render resource history and performance measurements. Pinning changes chart order while the samples
// remain associated with their metric identifiers.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class MonitorPage : UserControl
{
    private readonly MonitorHistory history;
    private readonly List<(TextBlock Value,TextBlock Stats,Trend Chart)> cards=[];
    private readonly HashSet<string> pinned;
    private readonly Action save;
    private readonly List<(string Key,Border Container,Button Pin)> layout=[];
    // Initialize the monitor page with metrics, charts, and color-coded cards.
    internal MonitorPage(MonitorHistory source,HashSet<string> favorites,Action saveView)
    {
        history=source;
        pinned=favorites;
        save=saveView;
        InitializeComponent();
        string[] colors=["#54C6FC","#65DFB3","#B7A1FF","#FFC579"];
        foreach(var metric in MonitorHistory.Metrics)
        {
            var accent=new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[cards.Count%4]));
            var card=new StackPanel();
            var header=new DockPanel();
            var pin=new Button {Tag=metric.Id,Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,8,0),FontSize=15};
            DockPanel.SetDock(pin,Dock.Left);
            pin.Click+=TogglePin;
            header.Children.Add(pin);
            var value=new TextBlock {Foreground=accent,FontSize=16,FontWeight=FontWeights.SemiBold};
            DockPanel.SetDock(value,Dock.Right);
            header.Children.Add(value);
            header.Children.Add(new TextBlock {Text=metric.Name,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
            card.Children.Add(header);
            var chart=new Trend(metric,accent){Height=66,Margin=new Thickness(0,8,0,6)};
            card.Children.Add(chart);
            var stats=new TextBlock {Foreground=(Brush)FindResource("MutedBrush"),FontSize=12,TextWrapping=TextWrapping.Wrap};
            card.Children.Add(stats);
            layout.Add((metric.Id,new Border {Background=(Brush)FindResource("PanelBrush"),CornerRadius=new CornerRadius(10),
                Margin=new Thickness(0,0,10,10),Padding=new Thickness(15,12,15,12),Child=card,ToolTip=metric.Hint},pin));
            cards.Add((value,stats,chart));
        }
        ArrangeCharts();
    }

    // Toggle a metric as a favorite and update the UI and saved view.
    private void TogglePin(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {Tag:string key} button) return;
        if(!pinned.Add(key)) pinned.Remove(key);
        ArrangeCharts();
        button.Focus();
        button.BringIntoView();
        save();
    }

    // Only the visual order changes. Sample indices always match MonitorHistory.Metrics.
    internal void ArrangeCharts()
    {
        Charts.Children.Clear();
        foreach(var (key,container,button) in layout.OrderByDescending(row=>pinned.Contains(row.Key)))
        {
            var active=pinned.Contains(key);
            button.Content=active?"★":"☆";
            button.ToolTip=active?"Открепить график":"Закрепить график вверху";
            System.Windows.Automation.AutomationProperties.SetName(button,button.ToolTip+" · "+MonitorHistory.Metrics.First(m=>m.Id==key).Name);
            Charts.Children.Add(container);
        }
    }

    // Refresh the chart data when the time range selection changes.
    private void RangeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(cards.Count>0) Refresh();
    }

    // Clear the monitoring history and refresh the display after user confirmation.
    private void Clear(object sender,RoutedEventArgs e)
    {
        if(UiDialog.Show(Window.GetWindow(this),"Очистить графики и замеры текущего сеанса?","Мониторинг",
           MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        history.Clear();
        Refresh();
    }

    // Update the monitor page with current data, charts, and summary statistics.
    internal void Refresh()
    {
        var end=DateTimeOffset.Now;
        int minutes=Range.SelectedIndex switch {1=>15,2=>60,_=>5};
        var rows=history.Window(end,minutes);
        var events=history.Events(end,minutes);
        var start=end.AddMinutes(-minutes);
        Summary.Text=$"{start:HH:mm:ss} — {end:HH:mm:ss}   ·   точек {rows.Length}   ·   { (rows.Length==0 ? "ожидание данных" : $"последняя {rows[^1].Time:HH:mm:ss}") }   ·   только текущий сеанс";
        TimesHeader.Text=events.Length==0 ? "Время загрузки и генерации · пока нет замеров" :
            $"Замеры ({events.Length})   ·   {events[0].Operation}   ·   {events[0].Seconds:0.00} с";
        Durations.ItemsSource=events.Select(x=>$"{x.Time:HH:mm:ss}     {x.Operation}     {x.Seconds:0.00} с").ToArray();
        for(int i=0;i<cards.Count;i++)
        {
            var (value,stats,chart)=cards[i];
            var metric=MonitorHistory.Metrics[i];
            var valid=rows.Select(x=>x.Values[i]).OfType<double>().Where(double.IsFinite).ToArray();
            var last=rows.LastOrDefault();
            value.Text=last!=null && end-last.Time<=TimeSpan.FromSeconds(30) && last.Values[i] is double v ?
                $"{v:0.##} {metric.Unit}" : "—";
            stats.Text=valid.Length==0 ? "Нет данных · "+metric.Hint :
                $"Мин. {valid.Min():0.##}    Сред. {valid.Average():0.##}    Макс. {valid.Max():0.##} {metric.Unit}    ·    {valid.Length}/{rows.Length}";
            chart.Show(rows,i,start,end,metric.Ceiling??Math.Max(1,valid.DefaultIfEmpty().Max()));
        }
    }

    private sealed class Trend : FrameworkElement
    {
        private readonly Metric metric;
        private readonly Pen stroke;
        private readonly Pen grid=new(new SolidColorBrush(Color.FromArgb(42,160,190,220)),1);
        private readonly ToolTip hover=new();
        private Observation[] samples=[];
        private int index;
        private DateTimeOffset from,to;
        private double top;
        // Draw a time series line with tooltip showing metric value at cursor position.
        public Trend(Metric series,Brush color)
        {
            metric=series;
            stroke=new Pen(color,1.8);
            ToolTip=hover;
            ToolTipService.SetInitialShowDelay(this,80);
            MouseMove+=(_,e)=>{
                if(ActualWidth<=0) return;
                var t=from+(to-from)*Math.Clamp(e.GetPosition(this).X/ActualWidth,0,1);
                var row=samples.MinBy(r=>Math.Abs((r.Time-t).TotalSeconds));
                hover.Content=row!=null && Math.Abs((row.Time-t).TotalSeconds)<=10 && row.Values[index] is double n ?
                    $"{row.Time:HH:mm:ss} · {n:0.##} {metric.Unit}" : $"{t:HH:mm:ss} · нет данных";
            };
        }
        // Set data and visualization parameters for the monitor chart.
        internal void Show(Observation[] data,int id,DateTimeOffset start,DateTimeOffset end,double max)
        {
            samples=data;index=id;from=start;to=end;top=max;InvalidateVisual();
        }
        // Render grid lines and data points with dynamic drawing based on time and value.
        protected override void OnRender(DrawingContext dc)
        {
            double w=ActualWidth,h=ActualHeight;
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,w,h));
            if(w<6 || h<6) return;
            for(int i=0;i<3;i++) dc.DrawLine(grid,new Point(0,3+i*(h-6)/2),new Point(w,3+i*(h-6)/2));
            Point? previous=null;
            DateTimeOffset time=default;
            foreach(var row in samples)
            {
                if(row.Values[index] is not double n || !double.IsFinite(n)){previous=null;continue;}
                var p=new Point(3+(w-6)*(row.Time-from).TotalSeconds/(to-from).TotalSeconds,
                    h-3-(h-6)*Math.Clamp(n/top,0,1));
                if(previous.HasValue && (row.Time-time).TotalSeconds<=15) dc.DrawLine(stroke,previous.Value,p);
                else dc.DrawEllipse(stroke.Brush,null,p,2,2);
                previous=p;time=row.Time;
            }
            if(previous.HasValue) dc.DrawEllipse(stroke.Brush,null,previous.Value,2.5,2.5);
        }
    }
}
