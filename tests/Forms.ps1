# Check feedback shared by the editing pages. Exercise form state transitions through the WPF controls.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$w.GetType().GetField('_session',$f).GetValue($w).Dispose()
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($w.Dispatcher))
# Apply pending layout changes before comparing state.
function Update-LayoutState {
 $frame=[Windows.Threading.DispatcherFrame]::new()
 $null=$w.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::Background,[Action]{$frame.Continue=$false})
 [Windows.Threading.Dispatcher]::PushFrame($frame)
 $w.Content.Measure([Windows.Size]::new(956,670))
 $w.Content.Arrange([Windows.Rect]::new(0,0,956,670))
 $w.Content.UpdateLayout()
}
# Drive feedback state through the existing control API.
function Invoke-Banner([string]$method,[object[]]$values=@()) {
 $banner.GetType().GetMethod($method,$f).Invoke($banner,$values)
}
foreach($test in @('EngineTab EngineHost Port','ShellTab ShellHost Label','Paths SettingsHost ComfyRootPath')){
 $tab,$hostName,$field=$test.Split(' ')
 $w.FindName($tab).IsChecked=$true
 $page=$w.FindName($hostName).Content
 $banner=$page.FindName('Banner')
 $inputBox=$page.FindName($field)
 Update-LayoutState
 $base=$inputBox.Text
 # Keep drafts intact across navigation.
 $inputBox.Text='123'
 Update-LayoutState
 if($banner.FindName('Draft').Visibility -ne 'Visible'){throw "missing draft $tab"}
 $w.FindName('Home').IsChecked=$true
 $w.FindName($tab).IsChecked=$true
 Update-LayoutState
 if($inputBox.Text -ne '123'){throw "lost draft $tab"}
 $one=Invoke-Banner Begin @('first')
 # Verify that progress and errors cannot silently clear edits.
 $two=Invoke-Banner Begin @('second')
 $one.Dispose()
 if($banner.FindName('Operation').Text -ne 'second'){throw 'early progress end'}
 $null=Invoke-Banner Error @("test error")
 $two.Dispose()
 if(!$banner.FindName('Failure').Text.Contains('test error') -or $banner.FindName('Busy').Visibility -eq 'Visible'){throw 'error'}
 $banner.FindName('Dismiss').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 if($banner.FindName('Draft').Visibility -ne 'Visible'){throw 'draft dismissed'}
 $inputBox.Text=$base
 Update-LayoutState
 if($banner.Visibility -ne 'Collapsed'){throw "stale status $tab"}
}
'PASS drafts, navigation, overlapping loads, error dismissal, original values'
