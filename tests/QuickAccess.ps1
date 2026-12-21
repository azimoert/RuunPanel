# Check how search results and keyboard commands reach the interface. Exercise user preferences through
# the same window.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$dir=[IO.Directory]::CreateTempSubdirectory('RuunQuick-').FullName
# Reach desktop integration code from the test window.
function Invoke-DesktopMethod($name,[object[]]$arguments=@()){
 $null=$w.GetType().GetMethod($name,$f).Invoke($w,$arguments)
}
# Construct a panel instance for this scenario.
function New-TestPanel {
 $w=[AIControlPanel.MainWindow]::new()
 $w.GetType().GetField('_session',$f).GetValue($w).Dispose()
 $store=$w.GetType().GetField('_settingsStore',$f).GetValue($w)
 $store.GetType().GetField('<FilePath>k__BackingField',$f).SetValue($store,"$dir/settings.json")
 Invoke-DesktopMethod ConfigureDesktop
 $w
}
# Run a search command against the current window.
function Invoke-FinderAction($method){
 $argsForClick=[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent)
 Invoke-DesktopMethod $method @($w,$argsForClick)
}
# Supply the key and modifier state directly to the handler.
function Invoke-Shortcut($key,$mods='Control',[bool]$handled=$true) {
 $e=[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent)
 Invoke-DesktopMethod HandleShortcut @($w,$e,[Windows.Input.Key]$key,[Enum]::Parse([Windows.Input.ModifierKeys],$mods),$false)
 if($e.Handled -ne $handled){throw "shortcut $key"}
}
# Locate the control needed for the next interaction.
function Find-PanelItem($query,$kind){
 Invoke-Shortcut K
 $w.FindName('FinderQuery').Text=$query
 $results=$w.FindName('Matches')
 if($results.SelectedItem.Kind -ne $kind){throw "unexpected hit for $query"}
 Invoke-Shortcut Enter None
}
try {
 [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($app.Dispatcher))
 # Exercise keyboard routing while search is active.
 $w=New-TestPanel
 Invoke-Shortcut F
 Invoke-Shortcut L
 if(!$w.FindName('LogPanel').IsExpanded){throw 'console key'}
 Invoke-Shortcut K
 Invoke-Shortcut Down None
 if($w.FindName('Matches').SelectedIndex -ne 1){throw 'down'}
 Invoke-Shortcut Up None
 Invoke-Shortcut Escape None
 $w.FindName('EngineTab').IsChecked=$true
 Invoke-Shortcut F Control $false
 Invoke-Shortcut Z Control $false
 Invoke-Shortcut K 'Control,Shift' $false
 $page=$w.FindName('EngineHost').Content
 $initial=$page.FindName('Profiles').SelectedItem.Name
 $page.FindName('Port').Text='2345'
 Invoke-Shortcut K
 # Dismiss search and check that editor state survives navigation.
 $w.FindName('FinderQuery').Text='xyz_no_match'
 if($w.FindName('Matches').Items.Count){throw 'empty search'}
 Invoke-Shortcut Escape None
 if($w.FindName('Finder').Visibility -ne 'Collapsed'){throw 'dismiss'}
 $alt=if($initial -eq 'Ollama'){'LM Studio'}else{'Ollama'}
 Find-PanelItem $alt 'Профиль движка'
 if($page.FindName('Profiles').SelectedItem.Name -ne $alt){throw 'selection'}
 Find-PanelItem $initial 'Профиль движка'
 if($page.FindName('Port').Text -ne '2345'){throw 'draft lost'}
 Find-PanelItem 'Диагностика' 'Раздел'
 if(!$w.FindName('InspectionTab').IsChecked){throw 'navigation'}
 $d=$w.FindName('Desk')
 Find-PanelItem 'интерфейс клавиши' 'Настройка'
 if(!$d.FindName('Preferences').IsExpanded){throw 'preferences'}
 $d.FindName('Dense').IsChecked=$true
 $d.FindName('Metrics').IsChecked=$false
 $d.FindName('ResumeTab').IsChecked=$true
 $w.GetType().GetField('_consoleHeight',$f).SetValue($w,[double]202)
 $w.GetType().GetField('_folded',$f).SetValue($w,$true)
 Invoke-FinderAction ChangeView
 $w=New-TestPanel
 if(!$w.DenseRows -or !$w.FindName('InspectionTab').IsChecked -or $w.FindName('MetricsPanel').Visibility -ne 'Collapsed'){throw 'preferences not restored'}
 if(!$w.GetType().GetField('_folded',$f).GetValue($w) -or $w.GetType().GetField('_consoleHeight',$f).GetValue($w) -ne 202){throw 'view persistence'}
 $w.FindName('Desk').FindName('Defaults').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 if($w.DenseRows -or $w.FindName('MetricsPanel').Visibility -ne 'Visible'){throw 'defaults'}
 Find-PanelItem 'Консоль' 'Ctrl+L'
 if(!$w.FindName('LogPanel').IsExpanded){throw 'console'}
 Find-PanelItem 'comfyui' 'Модуль'
 if($w.FindName('Desk').FindName('Query').Text -ne 'comfyui'){throw 'module'}
 'PASS finder, draft, personalization, persistence, reset, console, module'
} finally {
 foreach($file in 'desktop.json','desktop.json.bak'){
  if(Test-Path -LiteralPath "$dir/$file"){Remove-Item -LiteralPath "$dir/$file"}
 }
 # Windows may briefly retain a pending delete. Never remove unknown files.
 for($attempt=0; $attempt -lt 4; $attempt++){
  try { [IO.Directory]::Delete($dir); break }
  catch [IO.IOException] {
   if($attempt -eq 3){throw}
   Start-Sleep -Milliseconds 150
  }
 }
}


