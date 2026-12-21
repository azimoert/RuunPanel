// About content is local. Only a deliberate link click starts the default browser.
using System.Windows.Controls;
using System.Windows.Media;

namespace AIControlPanel;

public partial class MainWindow
{
    // Add project and resource links to UI, opening them in browser or showing error.
    private void AddResources()
    {
        (string Name, string Url)[] projects = [
            ("azimoert · автор Ruun Panel", "https://github.com/azimoert"),
            ("MIT · Open Source Initiative", "https://opensource.org/license/mit"),
            (".NET 10 · Desktop Runtime и SDK", "https://dotnet.microsoft.com/en-us/download/dotnet/10.0"),
            ("Python · Windows", "https://www.python.org/downloads/windows/"),
            ("Git · Windows", "https://git-scm.com/downloads/win"),
            ("uv · установка", "https://docs.astral.sh/uv/getting-started/installation/"),
            ("AnythingLLM · приложение", "https://docs.anythingllm.com/installation-desktop/windows"),
            ("Open WebUI · документация", "https://docs.openwebui.com/getting-started/quick-start/"),
            ("LibreChat · чат и администрирование", "https://www.librechat.ai/"),
            ("Ollama · документация", "https://docs.ollama.com/cli"),
            ("LM Studio · сервер", "https://lmstudio.ai/docs/cli/serve/server-start"),
            ("KoboldCpp · языковой движок", "https://github.com/LostRuins/koboldcpp"),
            ("Qwen · языковые модели", "https://qwenlm.github.io/"),
            ("ComfyUI · генерация", "https://github.com/Comfy-Org/ComfyUI"),
            ("Faster-Whisper · речь", "https://github.com/SYSTRAN/faster-whisper"),
            ("OmniRoute · маршрутизация", "https://github.com/cheaper-inference/OmniRoute"),
            ("n8n · автоматизация", "https://n8n.io/"),
            ("RAG API · документы", "https://github.com/danny-avila/rag_api"),
            ("PostgreSQL · база данных", "https://www.postgresql.org/"),
            ("pgvector · векторный поиск", "https://github.com/pgvector/pgvector"),
            ("MongoDB · история чатов", "https://github.com/mongodb/mongo"),
            ("Meilisearch · поиск", "https://www.meilisearch.com/"),
            ("Redis · хранилище", "https://github.com/redis/redis"),
            ("Docker · контейнеры", "https://www.docker.com/")
        ];
        foreach (var (name, url) in projects)
        {
            var button = new System.Windows.Controls.Button {
                Content = name + "   ↗", ToolTip = url, Width = 370, Height = 52,
                Margin = new Thickness(0,0,12,12), HorizontalContentAlignment = HorizontalAlignment.Left,
                Style = (Style)FindResource("QuietButton")
            };
            button.Click += (_,_) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) { UiDialog.Show(this, ex.Message, "Не удалось открыть ссылку"); }
            };
            LinkList.Children.Add(button);
        }
        AboutVersion.Text="Ruun Panel · "+VersionText.Text;
        ShowAbout(0);
    }

    // Switch to specified resources tab and show corresponding about content.
    private void OpenAbout(int index)
    {
        Jump(ResourcesTab);
        ShowAbout(index);
    }

    private void SelectAbout(object sender,RoutedEventArgs e)=>ShowAbout(AboutTabs.Children.IndexOf((Button)sender));
    private void ResetAbout(object sender,RoutedEventArgs e)=>AboutQuery.Clear();

    // Read embedded document content from assembly resources.
    private static string Document(string name)
    {
        using var reader=new System.IO.StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream("Ruun."+name)!);
        return reader.ReadToEnd().Trim();
    }

    // Display about content, filter tabs, and set up search and UI elements.
    private void ShowAbout(int index)
    {
        foreach(Button tab in AboutTabs.Children) tab.IsEnabled=tab!=AboutTabs.Children[index];
        AboutCards.Children.Clear();
        LinkList.Visibility=index==1?Visibility.Visible:Visibility.Collapsed;
        AboutQuery.Parent.SetCurrentValue(UIElement.VisibilityProperty,index==3?Visibility.Collapsed:Visibility.Visible);
        AboutHint.Text=index switch {
            1=>"Сайты открываются во внешнем браузере. Наведите курсор на кнопку, чтобы увидеть адрес.",
            2=>"Изменения по версиям · введите номер сборки или название функции.",
            3=>"Лицензия кода Ruun Panel. Сторонние программы, модели и workflow имеют собственные условия.",
            _=>"Поиск по справке · Ctrl+F    /    Поиск по панели · Ctrl+K" };
        if(index==0)
        {
            Card("Первый запуск","В «Настройках» откройте мастер профиля. Укажите существующие программы или выберите загрузку. Проверьте найденные пути перед сохранением.");
            Card("Чат и языковые модели","Выберите движок, затем модель и оболочку. На главной проверьте зависимости и план запуска. Если порт занят, откройте диагностику до повторной попытки.");
            Card("Изображения и видео","Запустите ComfyUI. В «Генерации» выберите доверенный workflow, проверьте модели и запрос. В галерее нажмите «Изменить…» для разового повтора с другими параметрами.");
            Card("Очередь и ошибки","Ctrl+J открывает уведомления. Нажмите «Причина» для перехода к операции. Ctrl+L открывает консоль. После устранения ошибки проверьте очередь и продолжите её вручную.");
            Card("Перенос и восстановление","В «Обновлениях» экспортируйте настройки. На другом ПК проверьте пути. Для аварийного входа удерживайте Shift при запуске. Параметр --safe открывает временный профиль.");
            Card("Перед отправкой отчёта","Проверьте отчёт на личные данные. Запросы, черновики и история могут содержать конфиденциальную информацию. Не публикуйте рабочую папку целиком.");
        }
        else if(index==2)
        {
            foreach(var section in Document("Versions").ReplaceLineEndings("\n").Split("\n## ").Skip(1))
            {
                var parts=section.Split('\n',2);
                Card(parts[0],parts.Length>1?parts[1].Trim():"");
            }
        }
        else if(index==3)
        {
            Card("Автор оригинала · azimoert","При публикации производной версии прошу указать автора оригинала и ссылку https://github.com/azimoert в описании проекта. Это добровольная просьба. Условия MIT приведены ниже.");
            AboutCards.Children.Add(new TextBox {Text=Document("License"),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                Background=Brushes.Transparent,Foreground=(Brush)FindResource("TextBrush"),BorderThickness=new Thickness(0),Padding=new Thickness(10)});
        }
        AboutQuery.Clear();
        FilterAbout(this,null);
    }

    // Create and add a styled card with title and body to the about section.
    private void Card(string title,string body)
    {
        var stack=new StackPanel();
        stack.Children.Add(new TextBlock {Text=title,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        stack.Children.Add(new TextBlock {Text=body,Margin=new Thickness(0,5,0,0),TextWrapping=TextWrapping.Wrap});
        AboutCards.Children.Add(new Border {Child=stack,Tag=title+" "+body,CornerRadius=new CornerRadius(8),
            Padding=new Thickness(14),Margin=new Thickness(0,0,8,8),Background=(Brush)FindResource("PanelBrush")});
    }

    // Filter visible items in about or link list based on search query.
    private void FilterAbout(object sender,TextChangedEventArgs? e)
    {
        if(AboutEmpty==null) return;
        var panel=LinkList.Visibility==Visibility.Visible? (Panel)LinkList:AboutCards;
        var query=AboutQuery.Text.Trim();
        var count=0;
        foreach(FrameworkElement row in panel.Children)
        {
            var text=row is Button b?$"{b.Content} {b.ToolTip}":row.Tag?.ToString()??"";
            var show=UiLanguage.Matches(text,query);
            row.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            if(show) count++;
        }
        AboutEmpty.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
        AboutScroll.ScrollToTop();
    }
}
