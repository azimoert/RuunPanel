# Test memory estimates for planned workloads. Synthetic capacity values keep the scenarios independent of
# the installed GPU.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$b=$a.GetType('AIControlPanel.Services.VramBudget')
if($null -ne $b::Available(1,2) -or $null -ne $b::Available(0,0) -or $null -ne $b::Available(1,$null) -or
   $b::Available(16GB,4GB) -ne 12 -or $b::Available(1GB,1GB) -ne 0){throw 'free'}
$normal=$b::Estimate(8GB,1MB,2048,$false,11)
if($normal.Warn -or $normal.Required -ne 10 -or $normal.Remaining -ne 1){throw 'margin'}
if(!$b::Estimate(8GB,1MB,2048,$false,10.5).Warn -or $b::Estimate(8GB,1MB,2048,$false,9).Remaining -ne -1 -or
   !$b::Estimate(8GB,0,2048,$false,16).Warn -or !$b::Estimate(8GB,1MB,2048,$false,$null).Warn -or
   # Compare warnings and suggested actions at different memory budgets.
   $b::Estimate(8GB,1MB,2048,$true,0).Warn){throw 'warning'}
if($b::SuggestedContext(8GB,1MB,2048,10.1) -ne 1024 -or $null -ne $b::SuggestedContext(8GB,1MB,2048,8.5) -or
   $null -ne $b::SuggestedContext(8GB,0,2048,12)){throw 'suggestion'}
if(!$b::GenerationRisk(0.5,$null,$false) -or !$b::GenerationRisk(4,8GB,$true) -or $b::GenerationRisk(4,8GB,$false)){throw 'conflict'}
'PASS unknown, invalid, zero, CPU, KV, reserve, deficit and concurrent generation'
$s=$a.GetType('AIControlPanel.Services.ShellCatalog')::Defaults()
$e=$a.GetType('AIControlPanel.Services.EngineCatalog')::Defaults()
$s.Profiles[1].Dependencies=[string[]]@('comfyui')
$e.Profiles[2].Dependencies=[string[]]@('comfyui')
$book=$a.GetType('AIControlPanel.Services.TaskBook')::Load((Join-Path $env:TEMP ([guid]::NewGuid().ToString())),[ref]$null)
$book.Slots['Код']=$a.GetType('AIControlPanel.Services.TaskProfile').GetConstructors()[0].Invoke(@('anything','studio',$null,'moss',$false))
$refs=$b::Dependencies('comfyui',$s,$e,$book)
if($refs.Count -ne 3 -or $refs -notcontains 'Задача · Код'){throw 'links'}
'PASS references across shell, engine and task profiles'
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
# Distinguish missing measurements from stale readings.
$w.FindName('VramTab').IsChecked=$true
if($w.FindName('VramUsage').Visibility -ne 'Collapsed' -or $w.FindName('VramRelease').IsEnabled){throw 'no data'}
$now=[DateTimeOffset]::Now
foreach($age in 0,40){
    $system=[AIControlPanel.Models.SystemSnapshot]::new($null,$null,$null,'GPU',0,4GB,16GB,$null,$null,$null,$now.AddSeconds(-$age))
    $snap=[AIControlPanel.Models.DashboardSnapshot]::new([AIControlPanel.Models.ModuleStatus[]]@(),$system,'','')
    $w.GetType().GetField('_lastSnapshot',$flags).SetValue($w,$snap)
    $w.GetType().GetMethod('UpdateVram',$flags).Invoke($w,@())
    $bar=$w.FindName('VramUsage')
    if(!$age -and ($bar.Value -ne 25 -or $bar.Visibility -ne 'Visible')){throw 'gauge'}
    if($age -and $bar.Visibility -ne 'Collapsed'){throw 'stale'}
}
'PASS dashboard, stale metrics and disabled release without service'
