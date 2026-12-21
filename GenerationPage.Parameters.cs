// Build controls for supported workflow inputs in both editors. Keep temporary values separate and apply
// the node's size, duration and range constraints.

using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class GenerationPage
{
    private Dictionary<string,string> parameterEdits=new();
    private readonly Dictionary<GenerationParameter,Control> editors=new();
    private GenerationParameter? frames,fps;

    // Reset parameter UI by collapsing panels, clearing editors, and updating the header message.
    private void ResetParameterView()
    {
        ParameterPanel.IsExpanded=false;
        editors.Clear();
        ParameterFields.Children.Clear();
        Seconds.Text="";
        ParameterPanel.Header=parameterEdits.Count==0 ? "Параметры генерации" : $"Параметры генерации · изменено {parameterEdits.Count}";
    }

    // Populate parameter fields when the panel is expanded, triggering UI updates and data loading.
    private void ExpandParameters(object s,RoutedEventArgs e)
    {
        if(e.OriginalSource==ParameterPanel) PopulateParameters();
    }

    // Load and display generation parameters from the workflow, updating UI elements and error handling.
    private void PopulateParameters()
    {
        editors.Clear();
        ParameterFields.Children.Clear();
        DurationRow.Visibility=Visibility.Collapsed;
        try
        {
            var fields=GenerationParameters.Describe(GenerationPlan.ReadGraph(Workflow.Text.Trim()));
            BuildFields(ParameterFields,fields,parameterEdits,editors,ChangeParameter);
            frames=fields.Count(p=>p.Field=="length")==1 ? fields.First(p=>p.Field=="length") : null;
            fps=fields.Count(p=>p.Field=="fps")==1 ? fields.First(p=>p.Field=="fps") : null;
            if(frames!=null && fps!=null) DurationRow.Visibility=Visibility.Visible;
            UpdateParameterInfo();
        }
        catch(Exception ex) { ParameterError(ex.Message); }
    }

    // Update resolution parameter based on user input and synchronize related fields.
    private void ChangeParameter(GenerationParameter field,string value)
    {
        if(field.Field=="resolution" && value=="keep resolution")
        {
            var size=editors.Keys.FirstOrDefault(p=>p.Id==field.Id && p.Field=="resolution.megapixels");
            if(size!=null) ((TextBox)editors[size]).Text=size.Original;
        }
        if(value==field.Original) parameterEdits.Remove(field.Key);
        else parameterEdits[field.Key]=value;
        HasChanges=true;
        revision++;
        ProfileNotice.Text="Черновик · нажмите «Сохранить и выбрать» для применения.";
        Report.Text="Параметры изменены. Нажмите «Проверить» для повторной проверки.";
        UpdateRun();
        UpdateParameterInfo();
    }

    // Display error message in parameter info with a light salmon foreground.
    private void ParameterError(string text)
    {
        ParameterInfo.Foreground=Brushes.LightSalmon;
        ParameterInfo.Text=text;
    }

    private decimal Number(GenerationParameter field)=>decimal.Parse(
        field.Normalize(parameterEdits.GetValueOrDefault(field.Key,field.Original)),CultureInfo.InvariantCulture);

    // Update parameter panel header and enable/disable controls based on parameter edits.
    private void UpdateParameterInfo()
    {
        ParameterPanel.Header=parameterEdits.Count==0 ? "Параметры генерации" : $"Параметры генерации · изменено {parameterEdits.Count}";
        try
        {
            foreach(var (field,control) in editors)
            {
                if(field.Field=="resolution.megapixels")
                {
                    var mode=editors.Keys.FirstOrDefault(p=>p.Id==field.Id && p.Field=="resolution");
                    control.IsEnabled=mode==null || parameterEdits.GetValueOrDefault(mode.Key,mode.Original)=="resize";
                }
                if(control.IsEnabled && parameterEdits.TryGetValue(field.Key,out var value)) field.Normalize(value);
            }
            if(parameterEdits.Keys.Except(editors.Keys.Select(p=>p.Key)).Any())
                throw new InvalidDataException("Состав узлов изменился. Сбросьте параметры.");
            ParameterInfo.Foreground=(Brush)FindResource("GreenBrush");
            ParameterInfo.Text=editors.Count==0 ? "Нет поддерживаемых числовых полей." :
                frames!=null && fps!=null ? $"{Number(frames)} кадров · {Number(fps)} FPS · {Number(frames)/Number(fps):0.###} с" :
                "Исходные значения доступны в подсказках.";
        }
        catch(Exception ex) { ParameterError(ex.Message); }
    }

    // Calculate and set frame count based on input seconds and FPS value.
    private void CalculateFrames(object s,RoutedEventArgs e)
    {
        try
        {
            if(frames==null || fps==null) return;
            if(!decimal.TryParse(Seconds.Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var seconds))
                throw new InvalidDataException("Введите длительность в секундах.");
            ((TextBox)editors[frames]).Text=GenerationParameters.Frames(seconds,Number(fps)).ToString(CultureInfo.InvariantCulture);
            UpdateParameterInfo();
        }
        catch(Exception ex) { ParameterError(ex.Message); }
    }

    // Clear all parameter edits and restore original workflow values to draft.
    private void ClearParameters(object s,RoutedEventArgs e)
    {
        parameterEdits.Clear();
        Seconds.Text="";
        HasChanges=true;
        ProfileNotice.Text="Параметры из workflow восстановлены в черновике.";
        PopulateParameters();
        ShowPlan();
    }

    // Both editors use the same workflow controls, with independent change handlers.
    internal static void BuildFields(Panel panel,List<GenerationParameter> fields,
        Dictionary<string,string> parameterEdits,Dictionary<GenerationParameter,Control> editors,
        Action<GenerationParameter,string> changed)
    {
            foreach(var group in fields.GroupBy(p=>p.Id))
            {
                panel.Children.Add(new TextBlock {Text=group.First().Type+" · "+group.Key,FontWeight=FontWeights.SemiBold});
                var grid=new UniformGrid {Columns=2};
                panel.Children.Add(grid);
                foreach(var field in group)
                {
                    var value=parameterEdits.GetValueOrDefault(field.Key,field.Original);
                    var box=new DockPanel {Margin=new Thickness(0,0,10,2),ToolTip=field.Hint+"\nИсходное значение · "+field.Original};
                    var label=new TextBlock {Text=field.Label,Foreground=(Brush)panel.FindResource("MutedBrush"),Margin=new Thickness(0,4,0,3)};
                    DockPanel.SetDock(label,Dock.Top);
                    box.Children.Add(label);
                    Control editor;
                    if(field.Options is {} options)
                    {
                        var combo=new ComboBox {ItemsSource=options,SelectedItem=value,Padding=new Thickness(6,5,6,5)};
                        combo.SelectionChanged+=(_,_)=>changed(field,combo.SelectedItem?.ToString() ?? "");
                        editor=combo;
                    }
                    else
                    {
                        var input=new TextBox {Text=value,MaxLength=32,MinWidth=65};
                        if(field.Field=="seed")
                        {
                            var random=new Button {Content="Новый",ToolTip="Сгенерировать одно новое значение Seed",Padding=new Thickness(7,3,7,3)};
                            random.Click+=(_,_)=>input.Text=BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)).ToString(CultureInfo.InvariantCulture);
                            DockPanel.SetDock(random,Dock.Right);
                            box.Children.Add(random);
                        }
                        input.TextChanged+=(_,_)=>changed(field,input.Text);
                        editor=input;
                    }
                    editor.Tag=field.Key;
                    editors.Add(field,editor);
                    box.Children.Add(editor);
                    grid.Children.Add(box);
                }
                LinkDimensions(panel,group,editors);
            }
    }

    // Link width and height fields to maintain aspect ratio when one changes.
    private static void LinkDimensions(Panel panel,IEnumerable<GenerationParameter> group,
        Dictionary<GenerationParameter,Control> editors)
    {
        var width=group.FirstOrDefault(x=>x.Field=="width");
        var height=group.FirstOrDefault(x=>x.Field=="height");
        if(width==null || height==null) return;
        var w=(TextBox)editors[width];
        var h=(TextBox)editors[height];
        var link=new CheckBox { Content="Сохранять пропорции",Margin=new Thickness(0,6,0,10),
            ToolTip=$"Зафиксировать текущее соотношение сторон. Вторая сторона округляется до шага {width.Step} px." };
        panel.Children.Add(link);
        decimal ratio=1;
        bool updating=false;
        decimal Read(GenerationParameter field,TextBox input)=>decimal.Parse(field.Normalize(input.Text),CultureInfo.InvariantCulture);
        link.Checked+=(_,_)=>{
            try {
                var x=Read(width,w);
                var y=Read(height,h);
                ratio=x/y;
                link.Content=$"Сохранять пропорции · {x}:{y}";
            } catch(InvalidDataException) {
                link.IsChecked=false;
                link.Content="Сначала исправьте размеры";
            }
        };
        link.Unchecked+=(_,_)=>link.Content="Сохранять пропорции";
        // Keep the original ratio through successive edits to avoid rounding drift.
        void Sync(bool horizontal)
        {
            if(updating || link.IsChecked!=true) return;
            updating=true;
            try {
                var target=horizontal?height:width;
                var size=horizontal?Read(width,w)/ratio:Read(height,h)*ratio;
                var rounded=Math.Max(1,Math.Round(size/target.Step,MidpointRounding.AwayFromZero))*target.Step;
                (horizontal?h:w).Text=rounded.ToString(CultureInfo.InvariantCulture);
            } catch(InvalidDataException) { /* Incomplete input is validated by the form. */ }
            finally { updating=false; }
        }
        w.TextChanged+=(_,_)=>Sync(true);
        h.TextChanged+=(_,_)=>Sync(false);
    }
}
