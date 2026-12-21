# Test how runtime observations become dashboard history. Use sample measurements to exercise time ranges
# and summaries.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$static=[Reflection.BindingFlags]'Static,NonPublic'
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$gpu=$a.GetType('AIControlPanel.Services.SystemMetricsService').GetMethod('ParseGpu',$static)
$r=$gpu.Invoke($null,@('GPU, N/A, 4096, 16384, 40.5, 26.71'))
if($null -ne $r.Utilization -or $r.MemoryUsed -ne 4GB -or $r.MemoryTotal -ne 16GB -or $r.Watts -ne 26.71 -or $r.Temperature -ne 40.5){throw 'partial'}
$r=$gpu.Invoke($null,@('GPU, 0, 4, 1, N/A, [Not Supported]'))
if($null -ne $r.MemoryUsed -or $null -ne $r.Temperature -or $null -ne $r.Watts -or $r.Utilization -ne 0){throw 'invalid'}
$speed=$a.GetType('AIControlPanel.Services.StackManager').GetMethod('ParseSpeed',$static)
if($speed.Invoke($null,@('{"last_eval_speed":38.2}')) -ne 38.2 -or $null -ne $speed.Invoke($null,@('{}')) -or
    $null -ne $speed.Invoke($null,@('{"last_eval_speed":0}'))){throw 'speed'}
'PASS partial GPU data, unsupported sensors, zero load, last speed'
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$h=$w.GetType().GetField('_history',$flags).GetValue($w)
$now=[DateTimeOffset]::Now
# Supply a known sample so the result is predictable.
function Add-Sample($time){
    $s=[AIControlPanel.Models.SystemSnapshot]::new(0,8GB,16GB,'GPU',42,4GB,16GB,40,50GB,100GB,$time)
    $s.GpuWatts=38.5
    $sample=[AIControlPanel.Models.DashboardSnapshot]::new([AIControlPanel.Models.ModuleStatus[]]@(),$s,'','')
    $sample.RunningContainers=0
    $h.Add($sample)
}
Add-Sample $now.AddMinutes(-61)
Add-Sample $now.AddMinutes(-14)
$h.Gap($now.AddMinutes(-3))
Add-Sample $now.AddSeconds(-1)
# Compare history windows before checking the rendered chart data.
$rows=$h.Window($now,5)
if($rows.Count -ne 2 -or $h.Window($now,15).Count -ne 3 -or $h.Window($now,120).Count -ne 3){throw 'ranges'}
if($null -ne $rows[0].Values[0] -or $rows[1].Values[1] -ne 50 -or $rows[1].Values[3] -ne 25 -or
   $rows[1].Values[5] -ne 38.5 -or $null -ne $rows[1].Values[6] -or $rows[1].Values[9] -ne 100 -or
   $rows[1].Values[10] -ne 0 -or $null -ne $rows[1].Values[11]){throw 'series'}
$h.Record('test',-1)
if($h.Events([DateTimeOffset]::Now,5).Count){throw 'invalid time'}
foreach($i in 1..105){$h.Record('test',$i)}
$w.FindName('MonitorTab').IsChecked=$true
$p=$w.FindName('MonitorHost').Content
$p.FindName('Range').SelectedIndex=1
if($p.FindName('Charts').Children.Count -ne 12 -or $p.FindName('Durations').Items.Count -ne 100){throw 'cards and timings'}
if($p.FindName('Summary').Text -notmatch 'точек 3'){throw 'range'}
$h.Clear()
if($h.Window($now,60).Count -or $h.Events([DateTimeOffset]::Now,60).Count){throw 'clear'}
foreach($i in 1..1450){$h.Gap($now.AddMilliseconds($i))}
if($h.Window($now.AddSeconds(2),60).Count -ne 1440){throw 'bound'}
'PASS twelve charts, gaps, range selection, retention, durations, reset'
