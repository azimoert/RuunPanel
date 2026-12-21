# Check frontend definitions and profile selection. Cover the different configuration needs of local and
# containerized tools.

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
$path="$dir/shells.json"
if ($w.GetType().GetProperty('CatalogPath',$flags).GetValue($w) -ne (Join-Path $dir 'shells.json')) {throw 'isolation'}
$session=Read-Field $w '_session'
$session.Dispose()
$w.FindName('ShellTab').IsChecked=$true
$page=$w.FindName('ShellHost').Content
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
  $list.SelectedIndex=2
  $page.FindName('Choices').Children[1].IsChecked=$true
  # Switch the active frontend and reload the saved catalog.
  Invoke-PageAction 'Activate'
  if($w.Sections[1].Hint -ne 'Open WebUI'){throw 'switch'}
  $catalog=$asm.GetType('AIControlPanel.Services.ShellCatalog')
  $c=$catalog::Load($path)
  if($c.Active.Id -ne 'openweb' -or $c.Active.Dependencies[0] -ne 'comfyui'){throw 'round trip'}
  Invoke-PageAction 'Add'
  $page.FindName('Label').Text='Test shell'
  $page.FindName('Location').Text=$c.Active.FilePath
  Invoke-PageAction 'Save'
  $c=$catalog::Load($path)
  if ($c.Profiles.Length -ne 4 -or $c.Active.Id -ne 'openweb'){throw 'add'}
  $list.SelectedIndex=0
  Invoke-PageAction 'Activate'
  if($w.Sections[1].Items.Count -ne 6 -or $catalog::Load($path).ActiveId -ne 'libre'){throw 'restore'}
  if(!(Test-Path "$path.bak")){throw 'backup'}
  # Reject incomplete projects and invalid endpoint settings.
  $item=[AIControlPanel.Models.ModuleViewModel]::new([AIControlPanel.Models.ModuleStatus]::new('profile','Test','Compose','Warning','1/2','', $true,$false,$true,$false))
  if(!$item.CanStart -or !$item.CanStop){throw 'partial compose'}
  $list.SelectedIndex=2
  $page.FindName('Port').Text='65536'
  Invoke-PageAction 'Activate'
  if ($catalog::Load($path).ActiveId -ne 'libre') {throw 'invalid port'}
  $list.SelectedIndex=3
  $page.FindName('Label').Text='LibreChat'
  Invoke-PageAction 'Save'
  if ($catalog::Load($path).Profiles[3].Name -ne 'Test shell'){throw 'duplicate name'}
  'PASS' 
} finally {
  [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
  foreach($name in 'shells.json','shells.json.bak','shells.json.tmp') {
    $file=Join-Path $dir $name
    if([IO.File]::Exists($file)){[IO.File]::Delete($file)}
  }
  [IO.Directory]::Delete($dir)
}
