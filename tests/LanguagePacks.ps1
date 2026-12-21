# Check external translation discovery and fallback behavior.
# Exercise the UI with a private copy of the binary and a changing set of local packs.
param([string]$Build='publish-portable',[string]$Probe='')
$ErrorActionPreference='Stop'
if(!$Probe){
 $dir=[IO.Directory]::CreateTempSubdirectory('RuunPacks-')
 try {
  Copy-Item -LiteralPath "$PSScriptRoot/../$Build/AIControlPanel.dll" -Destination $dir.FullName
  [IO.File]::WriteAllText("$($dir.FullName)/ruun.portable",'test')
  & pwsh -NoProfile -STA -File $PSCommandPath -Probe $dir.FullName
  if($LASTEXITCODE){throw 'language probe failed'}
 }finally{
  # Only this randomly named directory created above belongs to the test.
  if($dir.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $dir.Name.StartsWith('RuunPacks-')){$dir.Delete($true)}
 }
 return
}
if((Split-Path $Probe -Leaf) -notlike 'RuunPacks-*' -or !(Test-Path "$Probe/ruun.portable")){throw 'expected isolated probe'}
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom("$Probe/AIControlPanel.dll")
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$lang=$a.GetType('AIControlPanel.UiLanguage')
$static=[Reflection.BindingFlags]'Static,NonPublic'
$folder=[IO.Directory]::CreateDirectory("$Probe/Languages").FullName
$sample='{"name":"Deutsch","strings":{"Настройки":"Einstellungen","Галерея":"","Обзор":"Übersicht","old":"Alt"}}'
[IO.File]::WriteAllText("$folder/de.json",$sample)
[IO.File]::WriteAllText("$folder/bad.json",'{')
[IO.File]::WriteAllText("$folder/en.json",$sample)
[IO.File]::WriteAllText("$folder/it.json",'{"name":"Italiano","strings":{"Обзор":"A","Обзор":"B"}}')
[IO.File]::WriteAllText("$folder/template.json",$sample)
$a.GetType('AIControlPanel.Services.PanelPaths')::Prepare()
$w=[AIControlPanel.MainWindow]::new()
$w.GetType().GetField('_session',$f).GetValue($w).Dispose()
$w.GetType().GetMethod('ConfigureDesktop',$f).Invoke($w,@())
$window=[Windows.Window]::new()
$window.ShowActivated=$false
$window.ShowInTaskbar=$false
$window.Opacity=0
$window.Width=1300
$window.Height=800
$body=$w.Content
$w.Content=$null
$window.Content=$body
$window.Show()
try {
 $w.FindName('Paths').IsChecked=$true
 $window.UpdateLayout()
 $window.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
 $form=$w.FindName('SettingsHost').Content
 $picker=$form.FindName('InterfaceLanguage')
 # Refresh the language list after modifying local fixtures.
 function Reload-Packs {
  $form.FindName('ReloadLanguages').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 }
 Reload-Packs
 # Reject malformed packs while keeping valid translations available.
 if($picker.Items.Count -ne 3 -or $picker.Items[2].ToString() -ne 'DE · Deutsch' -or $picker.Items[2].Unknown -ne 1 -or $picker.Items[2].Strings.Count -ne 2){throw 'invalid filtering'}
 $packs=$lang.GetProperty('Packs',$static).GetValue($null)
 if($packs.GetType().GetProperty('Errors',$f).GetValue($packs).Count -ne 3){throw 'diagnostics'}
 $picker.SelectedIndex=1
 $picker.SelectedIndex=2
 # Realize the translated navigation before checking its labels on compact screens.
 if(!$w.FindName('Sidebar').IsVisible){
  $w.GetType().GetMethod('ToggleNavigation',$f).Invoke($w,@($w,[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent)))
  $window.UpdateLayout()
  $window.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
 }
 if(!$w.FindName('Sidebar').IsVisible){throw 'navigation hidden'}
 $tab=$w.FindName('Paths')
 if($tab.Content -ne 'Einstellungen' -or $w.FindName('GalleryTab').Content -ne 'Gallery'){throw "translate $($tab.Content)"}
 $prefs="$Probe/config/desktop.json"
 if((Get-Content $prefs -Raw|ConvertFrom-Json).InterfaceLanguage -ne 'de'){throw 'save'}
 [IO.File]::WriteAllText("$folder/de.json",$sample.Replace('Einstellungen','Optionen'))
 Reload-Packs
 # Reload after file changes and verify fallback behavior.
 if($tab.Content -ne 'Optionen' -or $w.FindName('ActiveTitle').Text -ne 'Optionen'){throw ('hot reload '+$w.FindName('ActiveTitle').Text)}
 [IO.File]::WriteAllText("$folder/de.json",'{')
 Reload-Packs
 if($tab.Content -ne 'Settings' -or (Get-Content $prefs -Raw|ConvertFrom-Json).InterfaceLanguage -ne 'de'){throw 'temporary fallback'}
 [IO.File]::WriteAllText("$folder/de.json",$sample)
 Reload-Packs
 if($tab.Content -ne 'Einstellungen'){throw 'restore'}
 $picker.SelectedIndex=0
 if($tab.Content -ne 'Настройки'){throw 'return to Russian'}
 'PASS third language, validation, fallback, reload, restore, RU'
}finally{$window.Close()}
