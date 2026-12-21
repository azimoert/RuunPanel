# Exercise the main window's page routing. Check that the selected control and displayed page agree.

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
# Apply the target width before measuring controls.
function Set-TestWidth([int]$width){
 $w.Content.Measure([Windows.Size]::new($width,670))
 $w.Content.Arrange([Windows.Rect]::new(0,0,$width,670))
 $w.Content.UpdateLayout()
}
# Simulate changing the navigation state.
function Invoke-NavToggle {
 $w.FindName('OpenNav').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
}
$side=$w.FindName('Sidebar')
$work=$w.FindName('Workspace')
# Exercise navigation in wide and compact layouts.
$nav=$w.FindName('Nav')
if(@($nav.Children | Where-Object {$_ -is [Windows.Controls.RadioButton]}).Count -ne 15){throw 'sections'}
Set-TestWidth 956
if($side.Visibility -ne 'Collapsed' -or $work.ActualWidth -lt 955){throw 'small'}
Invoke-NavToggle
Set-TestWidth 956
if($side.Visibility -ne 'Visible' -or $work.IsEnabled){throw 'overlay'}
$w.FindName('TasksTab').IsChecked=$true
Set-TestWidth 956
$page=$w.FindName('TasksHost').Content
# Check selection and retention after folding the sidebar.
if(!$page -or !$work.IsEnabled -or $side.Visibility -ne 'Collapsed'){throw 'selection'}
Set-TestWidth 1160
if($side.Visibility -ne 'Visible' -or $work.ActualWidth -lt 956){throw 'pinned'}
Invoke-NavToggle
Set-TestWidth 1300
if($side.Visibility -ne 'Collapsed'){throw 'fold'}
Invoke-NavToggle
Set-TestWidth 1300
if($side.Visibility -ne 'Visible' -or $page -ne $w.FindName('TasksHost').Content){throw 'retention'}
'PASS sidebar, overlay, selection, fold, retention'
