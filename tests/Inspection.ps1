# Check diagnostic results and their presentation. Use controlled conditions to exercise reporting without
# repairing the host.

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
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
$inspect=$a.GetType('AIControlPanel.Services.Inspection')
$service=$inspect.GetMethod('Service',$static)
$port=$inspect.GetMethod('Port',$static)
$cuda=$a.GetType('AIControlPanel.Services.StackManager').GetMethod('DeviceCuda',$static)
foreach($json in '{"type":"cuda"}','{"type":"cpu"}','{}'){
    $doc=[Text.Json.JsonDocument]::Parse($json)
    $v=$cuda.Invoke($null,@($doc.RootElement))
    if(($json -match 'cuda' -and $v -ne $true) -or ($json -match 'cpu' -and $v -ne $false) -or ($json -eq '{}' -and $null -ne $v)){throw 'device'}
    $doc.Dispose()
}
$secret='PRIVATE-FIXTURE-042'
# Distinguish unavailable services from configuration warnings.
$module=[AIControlPanel.Models.ModuleStatus]::new('engine',$secret,$secret,'Warning','Порт занят',"Bearer $secret", $false,$false,$false,$false)
$rag=[AIControlPanel.Models.ModuleStatus]::new('rag-api','rag','rag','Warning','test','test',$true,$false,$false,$false)
if($service.Invoke($null,@('RAG',$rag,'Docker')).Level -ne 'Attention'){throw 'rag warning'}
$rag.GetType().GetProperty("ContainerOnly").SetValue($rag,$true)
if($service.Invoke($null,@('RAG',$rag,'Docker')).Level -ne 'Ready'){throw 'rag container'}
$warning=$service.Invoke($null,@('LLM',$module,'API'))
if($warning.Level -ne 'Attention' -or !$warning.Advice){throw 'guidance'}
$conflict=$port.Invoke($null,@('API',54321,$true,$false,$null))
$idle=$port.Invoke($null,@('API',54321,$false,$false,$null))
$unknown=$port.Invoke($null,@('API',54321,$false,$null,$null))
if($conflict.Level -ne 'Attention' -or $idle.Level -ne 'Stopped' -or $unknown.Level -ne 'Unknown'){throw 'ports'}
'PASS CUDA, CPU, unknown device, port conflict, inactive listener, API warning'
$type=$a.GetType('AIControlPanel.Services.CheckRow')
$data=[Array]::CreateInstance($type,5)
$data[0]=$warning
$data[1]=$conflict
$data[2]=$idle
$data[3]=$unknown
$data[4]=$type.GetConstructors()[0].Invoke(@('Программы','Оболочка',$a.GetType('AIControlPanel.Services.Finding')::Ready,'Файл найден.',"","C:\Users\$secret\file.exe"))
$report=$inspect.GetConstructors()[0].Invoke(@([DateTimeOffset]::Now,$data))
# Check the exported report and the filtered view.
$md=$report.Markdown()
if($md -match "$secret|Bearer|54321|C:\\" -or $md -notmatch 'Оболочка' -or $md -notmatch 'Порт назначен'){throw 'report'}
$w.FindName('InspectionTab').IsChecked=$true
$p=$w.FindName('InspectionHost').Content
if($p.FindName('Export').IsEnabled){throw 'early export'}
$p.GetType().GetMethod('Present',$f).Invoke($p,@($report))
if($p.FindName('Rows').Items.Count -ne 5 -or !$p.FindName('Export').IsEnabled){throw 'binding'}
$p.FindName('Filter').SelectedIndex=1
if($p.FindName('Rows').Items.Count -ne 2){throw 'filter'}
$p.FindName('Filter').SelectedIndex=0
$p.FindName('Query').Text=$secret
if($p.FindName('Rows').Items.Count -ne 1 -or $p.FindName('Jump').Tag -ne $w.FindName('ShellTab') -or $md -ne $report.Markdown()){throw 'local search and navigation'}
'PASS UI, local details, recommendations, filter-independent Markdown without secrets'
$catalog=$a.GetType('AIControlPanel.Services.GenerationCatalog')::Defaults()
$plan=$a.GetType('AIControlPanel.Services.GenerationPlan')
$read=$plan.GetMethod('Read',$static)
$root=$a.GetType('AIControlPanel.Services.HostConfiguration')::ComfyRoot
foreach($profile in $catalog.Profiles){
    $graph=$read.Invoke($null,@($profile.Workflow,$root,'',''))
    if($graph.Errors.Length -ne $plan.GetProperty('MissingReferenceCount',$f).GetValue($graph)){throw 'workflow'}
}
'PASS four workflows, including missing per-request reference'


