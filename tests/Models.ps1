# Exercise language model discovery and launch configuration. Use fixture entries to check how presets map
# to inference options.

param([string]$Build='publish-portable',[switch]$Installed,[switch]$Fixture)
# Use an isolated copy unless the caller explicitly requests the installed integration environment.
if($Installed -and $Fixture){throw 'Choose one asset source'}
if(!$Installed -and !$Fixture){
    & python -B "$PSScriptRoot/Offline.py" $Build ([IO.Path]::GetFileNameWithoutExtension($PSCommandPath))
    if($LASTEXITCODE){throw 'Offline scenario failed'}
    return
}
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$previousContext=[Threading.SynchronizationContext]::Current
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($w.Dispatcher))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
# Inspect private state without adding test hooks to the app.
function Read-Field($target,$name) {$target.GetType().GetField($name,$flags).GetValue($target)}
$dir=[IO.Directory]::CreateTempSubdirectory("RuunTest-").FullName
$settings=Read-Field $w '_settingsStore'
$settings.GetType().GetField('<FilePath>k__BackingField',$flags).SetValue($settings,"$dir/settings.json")
$path="$dir/models.json"
if ($w.GetType().GetProperty('ModelPath',$flags).GetValue($w) -ne (Join-Path $dir 'models.json')) {throw 'isolation'}
$session=Read-Field $w '_session'
$session.Dispose()
try {
    $lib=$asm.GetType('AIControlPanel.Services.ModelLibrary')::Defaults()
    $lib.Folders=[string[]]@($lib.Folders[0],$lib.Folders[1],$dir,$lib.Folders[0])
    [IO.File]::WriteAllText("$dir/bad.gguf","bad")
    $w.GetType().GetField('_library',$flags).SetValue($w,$lib)
    $manager=Read-Field $w '_manager'
    $manager.Engine=$asm.GetType('AIControlPanel.Services.EngineCatalog')::Defaults().Active
    $w.FindName('ModelsTab').IsChecked=$true
    $page=$w.FindName('ModelsHost').Content
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while((Read-Field $page 'scan') -and $timer.Elapsed.TotalSeconds -lt 15) {
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $null=$w.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::Background,[Action]{$frame.Continue=$false})
        [Windows.Threading.Dispatcher]::PushFrame($frame)
        Start-Sleep -Milliseconds 20
    }
    $list=$page.FindName('Rows')
    $query=$page.FindName('Query')
    # Separate usable language models from unrelated files.
    $query.Text='bad.gguf'
    if(!$list.SelectedItem.Problem -or $page.FindName('Start').IsEnabled){throw 'bad GGUF'}
    $query.Text='bge-m3'
    if(!$list.SelectedItem.Embedding -or $page.FindName('Choose').IsEnabled){throw 'embedding'}
    $query.Text='Qwen3-14B-Q4_K_M.gguf'
    if($list.Items.Count -ne 1 -or $list.SelectedItem.Context -ne 40960 -or !$page.FindName('Start').IsEnabled){throw $page.FindName('Notice').Text}
    $w.Content.Measure([Windows.Size]::new(956,670))
    $w.Content.Arrange([Windows.Rect]::new(0,0,956,670))
    $w.Content.UpdateLayout()
    if($page.FindName('Choose').ActualWidth -lt 10){throw 'layout'}
    # Exercise a model command through its button.
    function Invoke-ModelButton($name) {
        $page.FindName($name).RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    }
    # Check context validation and launch settings.
    $page.FindName('Tokens').Text='99999'
    Invoke-ModelButton Choose
    if(Test-Path $path){throw 'invalid context'}
    $page.FindName('Tokens').Text='2048'
    Invoke-ModelButton Choose
    $arguments=$manager.GetType().GetMethod('KoboldArguments',$flags).Invoke($manager,@())
    if($arguments -notcontains '--usecpu' -or $arguments -notcontains $list.SelectedItem.Key){throw 'direct launch'}
    $page.FindName('TaskLabel').Text='test-label'
    Invoke-ModelButton TagButton
    $query.Text='test-label'
    if($list.Items.Count -ne 1){throw 'label'}
    $reload=$lib.GetType()::Load($path,[ref]$null)
    if($reload.Selected['koboldcpp'].Context -ne 2048){throw 'read saved profile'}
    Invoke-ModelButton Reset
    if($manager.Preferred -or !(Test-Path "$path.bak")){throw 'reset'}
    'PASS GGUF, WPF, selection, launch arguments, label and backup'
    $static=[Reflection.BindingFlags]'Static,NonPublic'
    $parse=$manager.GetType().GetMethod('ParseCatalog',$static)
    $request=$manager.GetType().GetMethod('ModelRequest',$static)
    $json='{"models":[{"name":"qwen:14b","size":8000}]}'
    $o=$parse.Invoke($null,@('Ollama',$json,$json))[0]
    $lm=$parse.Invoke($null,@('LM Studio','{"models":[{"key":"m","type":"llm","loaded_instances":[{"id":"m-1"}]}]}',$null))[0]
    if($o.Instance -ne 'qwen:14b' -or $request.Invoke($null,@($o,$false)).Item2.keep_alive -ne '0s'){throw 'Ollama'}
    if($lm.Instance -ne 'm-1' -or $request.Invoke($null,@($lm,$false)).Item2.instance_id -ne 'm-1'){throw 'LM Studio'}
    'PASS server catalogs and unload payloads'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
    foreach($name in 'bad.gguf','models.json','models.json.bak'){[IO.File]::Delete((Join-Path $dir $name))}
    [IO.Directory]::Delete($dir)
}
