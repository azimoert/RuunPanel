# Verify the first keystroke after opening a hidden search box on both built-in languages.
# Attach only the view to a WPF host so dashboard polling and tray integration stay inactive.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$app.ShutdownMode='OnExplicitShutdown'
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$select=$a.GetType('AIControlPanel.UiLanguage').GetMethod('Select',[Reflection.BindingFlags]'Static,NonPublic')

# Route the shortcut through the window's normal dispatcher without sending global key events.
function Invoke-TestKey($key,$mods='Control'){
    $e=[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent)
    $null=$panel.GetType().GetMethod('HandleShortcut',$flags).Invoke($panel,@(
        $panel,$e,[Windows.Input.Key]$key,[Enum]::Parse([Windows.Input.ModifierKeys],$mods),$false))
    if(!$e.Handled){throw "Unhandled $key"}
}

# Inspect the actual focus target, then deliver text through WPF's input manager.
function Assert-TestInput($target){
    $focused=[Windows.Input.Keyboard]::FocusedElement
    if($focused -ne $target){throw "$lang expected $($target.Name), got $($focused.Name)"}
    $text=[Windows.Input.TextComposition]::new([Windows.Input.InputManager]::Current,$focused,'1')
    $null=[Windows.Input.TextCompositionManager]::StartComposition($text)
    if($target.Text -ne '1' -or $filter.Text){throw "$lang input leaked to the module filter"}
}

foreach($lang in 'ru','en'){
    $panel=[AIControlPanel.MainWindow]::new()
    $panel.GetType().GetField('_session',$flags).GetValue($panel).Dispose()
    $select.Invoke($null,@($lang))
    $window=[Windows.Window]::new()
    $window.Width=1130
    $window.Height=740
    $window.Opacity=0
    $window.ShowInTaskbar=$false
    try{
        $body=$panel.Content
        $panel.Content=$null
        $window.Content=$body
        $window.Show()
        $window.UpdateLayout()
        $filter=$panel.FindName('ModuleQuery')
        $filter.Clear()
        $panel.FindName('LogPanel').IsExpanded=$false
        $window.UpdateLayout()
        Invoke-TestKey F
        if(!$filter.IsKeyboardFocused){throw "$lang initial focus"}
        Invoke-TestKey J
        $inbox=$panel.FindName('Inbox')
        Assert-TestInput ($inbox.FindName('Query'))
        # Confirm that this pass exercised translated controls, not just a changed preference.
        $window.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
        $caption=if($lang -eq 'ru'){'Отметить все прочитанными'}else{'Mark all as read'}
        if($inbox.FindName('ReadAll').Content -ne $caption){throw "$lang inbox caption"}
        Invoke-TestKey Escape None
        if(!$filter.IsKeyboardFocused){throw "$lang return focus"}
        Invoke-TestKey L
        Assert-TestInput ($panel.FindName('LogSearch'))
        "PASS $lang first Ctrl+J, Escape, first Ctrl+L and text routing"
    }finally{
        $window.Close()
        $select.Invoke($null,@('ru'))
    }
}
