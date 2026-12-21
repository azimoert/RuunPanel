# Exercise tracking and cancellation of queued work. Use controlled operations to make state changes
# observable.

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
$m=$a.GetType('AIControlPanel.Services.StackManager')
$cat=$a.GetType('AIControlPanel.Services.GenerationCatalog')::Defaults()
$p=$cat.Active
$root=$a.GetType('AIControlPanel.Services.HostConfiguration')::ComfyRoot
$plan=$a.GetType('AIControlPanel.Services.GenerationPlan').GetMethod('Read',$static).Invoke($null,@($p.Workflow,$root,'','audit'))
$jobType=$a.GetType('AIControlPanel.Services.GenerationJob')
$j=$jobType.GetMethod('Capture',$static).Invoke($null,@($p,'audit','',$plan))
$q=$w.GetType().GetProperty('Jobs',$f).GetValue($w)
$one=$q.Enqueue($j)
$two=$q.Enqueue($j)
$three=$q.Enqueue($j)
$p.Parameters['invalid']='new'
$rebuilt=$jobType.GetMethod('Rebuild',$f).Invoke($one.Request,@($cat,$root))
# Preserve the queued request independently of later edits.
$cid=$plan.GetType().GetProperty('ClientId',$f)
if($one.Request.Profile.Parameters.Count -or $cid.GetValue($rebuilt) -eq $cid.GetValue($plan)){throw 'snapshot'}
if(!$q.Remove($two) -or $two.State -ne 'Отменено' -or $q.Start() -ne $one -or $q.Remove($one) -or $q.Start()){throw 'queue'}
$one.ServerId=[guid]::NewGuid().ToString()
$one.State='В ComfyUI'
$track=$w.GetType().GetMethod('Track',$f)
foreach($op in $one,$two,$three){$track.Invoke($w,@($op))}
$read=$m.GetMethod('ReadProgress',$static)
# Ignore unrelated progress messages.
$msg='{"type":"progress","data":{"prompt_id":"ID","node":"18:7","value":7,"max":20}}'
if($read.Invoke($null,@($one,$msg))){throw 'foreign'}
if(!$read.Invoke($null,@($one,$msg.Replace('ID',$one.ServerId))) -or $one.Progress -ne 35){throw 'progress'}
if($read.Invoke($null,@($one,$msg.Replace('ID',$one.ServerId).Replace(':20',':0')))){throw 'bad progress'}
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($w.Dispatcher))
$w.FindName('OperationsTab').IsChecked=$true
$page=$w.FindName('OperationsHost').Content
$page.FindName('Search').Text='audit'
$page.FindName('Filter').SelectedIndex=2
if($page.FindName('Rows').Items.Count -ne 1 -or $page.FindName('Bar').Value -ne 35 -or !$page.FindName('Cancel').IsEnabled){throw 'active'}
$page.FindName('Filter').SelectedIndex=4
if($page.FindName('Rows').SelectedItem -ne $two -or $page.FindName('Cancel').IsEnabled){throw 'filter'}
'PASS immutable request, FIFO, cancellation before submit, isolated progress, filters'
$route=$m.GetMethod('JobRoute',$static)
if($route.Invoke($null,@($one.ServerId)) -ne "api/jobs/$($one.ServerId)"){throw 'id'}
# Check job identity before allowing cancellation.
$blocked=$false
try{$route.Invoke($null,@('../interrupt'))}catch{$blocked=$true}
if(!$blocked){throw 'invalid id'}
$cancel=$m.GetMethod('CancelJobAsync',$static)
$blocked=$false
try{$cancel.Invoke($null,@($q,$two,[Threading.CancellationToken]::None)).GetAwaiter().GetResult()}catch{$blocked=$_.Exception.GetBaseException().Message -like '*текущее*'}
if(!$blocked){throw 'foreign cancel'}
$status=[System.Text.Json.Nodes.JsonNode]::Parse('{"messages":[["execution_interrupted",{}]]}')
if(!$m.GetMethod('Interrupted',$static).Invoke($null,(,$status))){throw 'interruption'}
$one.State='Отменено'
$q.Complete($one)
if(!$q.Paused -or $q.Start()){throw 'pause'}
$q.Resume()
if($q.Start() -ne $three){throw 'resume'}
$three.State='Готово'
$q.Complete($three)
if($q.Busy -or $q.Paused){throw 'idle'}
'PASS targeted route, blocked noncurrent cancellation, interruption, pause and resume'


$png=if($Fixture){Join-Path $root 'output/ruun/first.png'}else{Join-Path $root 'output/ruun/6d5e6664f1c3470aad3b31f4cdba8d70_00001_.png'}
$w.GetType().GetMethod('OpenOutput',$f).Invoke($w,@("$png"))
$gallery=$w.FindName('GalleryHost').Content
$limit=[DateTime]::UtcNow.AddSeconds(12)
do{
    $w.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    Start-Sleep -Milliseconds 50
}while(!$gallery.FindName('Rows').SelectedItem -and [DateTime]::UtcNow -lt $limit)
if($gallery.FindName('Rows').SelectedItem.FilePath -ne $png){throw 'gallery link'}
$gallery.GetType().GetMethod('Stop',$f).Invoke($gallery,@())
'PASS direct gallery selection for existing output'


