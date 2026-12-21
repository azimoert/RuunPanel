# Check inference engine definitions and selection rules. Keep backend-specific options associated with
# their respective profiles.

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
$path="$dir/engines.json"
if ($w.GetType().GetProperty('EnginePath',$flags).GetValue($w) -ne (Join-Path $dir 'engines.json')) {throw 'isolation'}
$session=Read-Field $w '_session'
$session.Dispose()
$w.FindName('EngineTab').IsChecked=$true
$page=$w.FindName('EngineHost').Content
$list=$page.FindName('Profiles')
# Run a page command against the test instance.
function Invoke-PageAction($method) {
  $page.GetType().GetMethod($method,$flags).Invoke($page,@($page,$null))
  $timer=[Diagnostics.Stopwatch]::StartNew()
  while((Read-Field $w '_saving') -and $timer.Elapsed.TotalSeconds -lt 40) {
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $null=$w.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::Background,[Action]{$frame.Continue=$false})
    [Windows.Threading.Dispatcher]::PushFrame($frame)
    Start-Sleep -Milliseconds 25
  }
  if(Read-Field $w '_saving'){throw 'timeout'}
  $page.FindName('Notice').Text
}
try {
  # Check the built-in engines and reject invalid launch settings.
  $catalog=$asm.GetType('AIControlPanel.Services.EngineCatalog')
  if ($list.Items.Count -ne 3 -or $w.Modules[0].Id -ne 'koboldcpp'){throw 'defaults'}
  $original=$w.Modules[0].SelectedPreset
  foreach ($index in 1,2) {
    $list.SelectedIndex=$index
    $exe=if($index -eq 1){'ollama.exe'}else{'lms.exe'}
    $port=if($index -eq 1){11434}else{1234}
    if ($page.FindName('Endpoint').Text -ne "http://127.0.0.1:$port/v1"){throw 'url'}
    $page.FindName('Location').Text=Join-Path $dir $exe
    Invoke-PageAction 'Activate'
    if ($w.Modules[0].Id -ne $(if($index -eq 1){'koboldcpp'}else{'engine'})){throw 'missing exe'}
    # Empty placeholders only test the profile editor. No launch actions.
    [IO.File]::WriteAllBytes((Join-Path $dir $exe),[byte[]]@())
    $page.FindName('Choices').Children[0].IsChecked=$true
    # Exercise switching and saving profiles without starting inference.
    Invoke-PageAction 'Activate'
    $c=$catalog::Load($path)
    if ($c.Active.Port -ne $port -or $c.Active.Dependencies[0] -ne 'comfyui' -or
        $w.Modules[0].Id -ne 'engine' -or $w.Modules[0].HasLaunchOptions){throw 'switch'}
  }
  $list.SelectedIndex=0
  Invoke-PageAction 'Activate'
  if ($w.Modules[0].SelectedPreset -ne $original -or !$w.Modules[0].IsKobold){throw 'preset'}
  Invoke-PageAction 'Add'
  $page.FindName('Label').Text='Alternative'
  $page.FindName('Port').Text='65536'
  Invoke-PageAction 'Save'
  if ($catalog::Load($path).Profiles.Length -ne 3){throw 'invalid port'}
  $page.FindName('Port').Text='5501'
  Invoke-PageAction 'Save'
  if ($catalog::Load($path).Profiles.Length -ne 4 -or !(Test-Path "$path.bak")){throw 'add and backup'}
  $reader=$asm.GetType('AIControlPanel.Services.StackManager').GetMethod('LoadedModels',[Reflection.BindingFlags]'Static,NonPublic')
  # Exercise model handling with the supplied fixtures.
  function Test-Models([string]$kind,[string]$json,[string]$expected){
    $actual=$reader.Invoke($null,@($kind,$json)) -join ','
    if ($actual -ne $expected){throw "unexpected model list for $kind"}
  }
  Test-Models 'KoboldCpp' '{"data":[{"id":"test"}]}' 'test'
  Test-Models 'Ollama' '{"models":[{"name":"a"},{"name":"b"}]}' 'a,b'
  Test-Models 'Ollama' '{"models":[]}' ''
  Test-Models 'LM Studio' '{"models":[{"type":"llm","key":"a","loaded_instances":[{}]},{"type":"llm","key":"b","loaded_instances":[]},{"type":"embedding","key":"c","loaded_instances":[{}]}]}' 'a'
  Test-Models 'LM Studio' '{"models":[]}' ''
  'PASS'
} finally {
  [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
  foreach($name in 'engines.json','engines.json.bak','ollama.exe','lms.exe') {
    $file=Join-Path $dir $name
    if([IO.File]::Exists($file)){[IO.File]::Delete($file)}
  }
  [IO.Directory]::Delete($dir)
}
