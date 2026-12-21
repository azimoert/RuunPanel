# Exercise log filtering and console sizing through the dashboard. Use controlled messages to distinguish
# visible output from retained history.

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
# Exercise console behavior without a physical input device.
function Invoke-ConsoleHandler($name){$null=$w.GetType().GetMethod($name,$f).Invoke($w,@($w,$null))}
# Feed a controlled message into the console before filtering.
function Add-ConsoleSample([string]$origin,[string]$line){$w.GetType().GetMethod('RecordEvent',$f).Invoke($w,@($origin,$line))}
# Resolve layout before comparing console dimensions.
function Measure-ConsoleLayout {
 $w.Content.Measure([Windows.Size]::new(956,670))
 $w.Content.Arrange([Windows.Rect]::new(0,0,956,670))
 $w.Content.UpdateLayout()
}
$panel=$w.FindName('LogPanel')
$panel.IsExpanded=$true
Measure-ConsoleLayout
Invoke-ConsoleHandler ClearConsole_Click
Add-ConsoleSample ComfyUI 'warning test'
Add-ConsoleSample Ruun 'error diagnostic'
Add-ConsoleSample ComfyUI 'error test'
Add-ConsoleSample ComfyUI 'api_key=SECRET_VALUE'
Invoke-ConsoleHandler RenderConsole
$view=$w.FindName('LogView')
# Compare the visible item count with the expected result.
function Assert-Count($n){
 # Check filter results against known messages.
 Invoke-ConsoleHandler RenderConsole
 if($w.FindName('LogCount').Text -notlike "$n /*"){throw $w.FindName('LogCount').Text}
}
Assert-Count 4
$w.FindName('LogLevel').SelectedIndex=3
Assert-Count 3
$w.FindName('LogSource').SelectedItem='ComfyUI'
Assert-Count 2
$w.FindName('LogSearch').Text='ERROR'
Assert-Count 1
Add-ConsoleSample Ruun 'error ignored'
Assert-Count 1
$w.FindName('LogSearch').Text='SECRET_VALUE'
Invoke-ConsoleHandler RenderConsole
Assert-Count 0
Invoke-ConsoleHandler ResetFilters_Click
Assert-Count 5
$event=[Windows.Controls.Primitives.DragDeltaEventArgs]::new(0,-40)
# Measure the resized, maximized and restored console.
$w.GetType().GetMethod('ConsoleDrag',$f).Invoke($w,@($w,$event))
Measure-ConsoleLayout
$height=$view.ActualHeight
if($height -lt 150){throw "resize $height"}
Invoke-ConsoleHandler MaxConsole_Click
Measure-ConsoleLayout
if($view.ActualHeight -le $height+100){throw "maximize $($view.ActualHeight)"}
Invoke-ConsoleHandler MaxConsole_Click
Measure-ConsoleLayout
if([math]::Abs($view.ActualHeight-$height) -gt 1){throw 'restore'}
'PASS console filters, redaction, drag, maximize, restore'
$w.FindName('LogSearch').Text='ignored'
Assert-Count 1
foreach($i in 1..501){Add-ConsoleSample Ruun "line $i"}
Assert-Count 0
Invoke-ConsoleHandler ResetFilters_Click
Assert-Count 500
Invoke-ConsoleHandler ClearConsole_Click
Assert-Count 0
'PASS filtered eviction, 500 lines, clear'
