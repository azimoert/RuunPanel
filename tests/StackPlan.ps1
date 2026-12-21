# Check how current state affects proposed stack actions.
# Exercise the stack planner with fixture states and an in-memory executor only.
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
$m=[Activator]::CreateInstance($a.GetType('AIControlPanel.Services.StackManager'))
$m.Engine.Dependencies=[string[]]@('n8n','comfyui','omniroute')
$m.Profile.Dependencies=[string[]]@('koboldcpp','stt-local','n8n','comfyui')
$cancel=[Threading.CancellationTokenSource]::new()
$cancel.Cancel()
$probe=$m.GetType().GetMethod('PlanStackAsync',$f).Invoke($m,@($true,$cancel.Token))
if(!$probe.IsCanceled){throw 'cancel before inspection'}
# Check shared dependencies and conflicting requirements.
$cancel.Dispose()
$order=$m.GetType().GetMethod('StackOrder',$f)
if(($order.Invoke($m,@($true)) -join ',') -ne 'omniroute,comfyui,n8n,engine,stt-local,shell'){throw 'shared start'}
if(($order.Invoke($m,@($false)) -join ',') -ne 'shell,engine,comfyui,omniroute'){throw 'shared stop'}
$m.Engine.Port=8188
$blocked=$false
try{$m.GetType().GetMethod('CheckPorts',$f).Invoke($m,@($true))}catch{$blocked=$_.Exception.Message.Contains('Конфликт')}
if(!$blocked){throw 'conflict'}

$states=[Collections.Generic.Dictionary[string,string]]::new()
$states['redis']='running'
$states['omniroute']='exited'
$ports=[Collections.Generic.List[int]]::new()
$visit=[Action[int,string,bool]]{param($number,$name,$check) if($check){$ports.Add($number)}}
# Model a partially running stack and missing prerequisites.
$json='{"services":{"redis":{},"omniroute":{"depends_on":{"redis":{}},"ports":[{"published":"20128","protocol":"tcp"}]}}}'
$group=$m.GetType().GetMethod('GroupStep',$f)
# Look up the planned action for a group member.
function Get-GroupStep([bool]$start){$group.Invoke($m,@('omniroute',$start,$json,$states,$visit))}
$partial=Get-GroupStep $true
if($partial.Caption -notmatch 'omniroute' -or $partial.Targets.Length -ne 1 -or $partial.Detail -notmatch 'redis' -or $ports[0] -ne 20128){throw 'partial'}
$states['omniroute']='running'
$skip=Get-GroupStep $true
if($skip.Changes -or ((Get-GroupStep $false).Targets -join ',') -ne 'omniroute,redis'){throw 'running/stop'}
$null=$states.Remove('redis')
$blocked=$false
try{Get-GroupStep $true}catch{$blocked=$_.Exception.Message.Contains('redis')}
if(!$blocked){throw 'missing dependency'}

$step=$a.GetType('AIControlPanel.Services.StackStep')
$plan=$a.GetType('AIControlPanel.Services.StackPlan')
# Translate simulated service state into a proposed action list.
function New-TestPlan($items,[string[]]$issues=@()){
 $typed=[array]::CreateInstance($step,$items.Count)
 for($i=0;$i -lt $items.Count;$i++){$typed[$i]=$items[$i]}
 [Activator]::CreateInstance($plan,[object[]]@($true,$typed,$issues))
}
$comfy=[Activator]::CreateInstance($step,[object[]]@('comfyui','ComfyUI',[string[]]@('comfyui'),'',0))
# Check which changes require approval before execution.
$engine=[Activator]::CreateInstance($step,[object[]]@('engine','Engine',[string[]]@('engine'),'',0))
$ok=New-TestPlan @($partial,$comfy,$engine)
$none=New-TestPlan @($skip)
$bad=New-TestPlan @($partial) @('test blocker')
if($none.Allowed -or $bad.Allowed -or !$ok.Allowed){throw 'approval'}
$ok.Verify($ok)
$blocked=$false
try{$ok.Verify((New-TestPlan @($skip,$comfy,$engine)))}catch{$blocked=$_.Exception.Message.Contains('изменилось')}
if(!$blocked){throw 'stale approval'}

# Replacing one pending request must invalidate approval even when the count stays equal.
$identity=$m.GetType().GetMethod('QueueIdentity',[Reflection.BindingFlags]'Static,NonPublic')
$one=[Text.Json.JsonDocument]::Parse('{"queue_running":[],"queue_pending":[[1,"a","private"]]}')
$two=[Text.Json.JsonDocument]::Parse('{"queue_running":[],"queue_pending":[[1,"b","private"]]}')
$comfy.QueueIds=$identity.Invoke($null,@($one.RootElement))
$changed=$comfy.GetType().GetMethod('<Clone>$').Invoke($comfy,@())
$changed.QueueIds=$identity.Invoke($null,@($two.RootElement))
if($comfy.QueueIds.Contains('private')){throw 'prompt leak'}
$blocked=$false
try{$ok.Verify((New-TestPlan @($partial,$changed,$engine)))}catch{$blocked=$_.Exception.Message.Contains('изменилось')}
if(!$blocked){throw 'changed request ID'}

# Check command order and stop at the first error without running services.
$ran=[Collections.Generic.List[string]]::new()
$execType=[Func[object,object]].GetGenericTypeDefinition().MakeGenericType($step,[Threading.Tasks.Task])
$exec={param($item) $ran.Add($item.Id); [Threading.Tasks.Task]::CompletedTask} -as $execType
$log=[Action[string]]{param($line)}
$null=(New-TestPlan @($skip,$comfy,$engine)).RunAsync($exec,$log).GetAwaiter().GetResult()
if(($ran -join ',') -ne 'comfyui,engine'){throw 'no-op skip'}
$ran.Clear()
$failure={param($item) $ran.Add($item.Id); if($item.Id -eq 'comfyui'){return [Threading.Tasks.Task]::FromException([InvalidOperationException]::new('fixture'))}; [Threading.Tasks.Task]::CompletedTask} -as $execType
$blocked=$false
try{$null=$ok.RunAsync($failure,$log).GetAwaiter().GetResult()}catch{$blocked=$_.Exception.Message -match 'OmniRoute' -and $_.Exception.Message -match 'fixture'}
if(!$blocked -or ($ran -join ',') -ne 'omniroute,comfyui'){throw 'partial failure'}

# Confirmation defaults to cancellation, and a blocked plan has no action button.
$review=$w.GetType().GetMethod('ShowStackReview',$f)
foreach($p in $bad,$none,$ok){
 $task=$review.Invoke($w,@($p,''))
 if(($w.FindName('StackConfirm').Visibility -eq 'Visible') -ne $p.Allowed){throw 'confirm visibility'}
 $w.FindName('StackCancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 if(!$task.IsCompleted -or $task.Result){throw 'cancel'}
}
'PASS order, dependencies, conflicts, Compose states, stale plan, skip, failure, review and cancellation'
