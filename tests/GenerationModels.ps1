# Exercise model discovery and compatibility with sample assets. Check how model and adapter choices
# affect a workflow.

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
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$previousContext=[Threading.SynchronizationContext]::Current
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($w.Dispatcher))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
# Inspect private state without adding test hooks to the app.
function Read-Field($target,$name) {$target.GetType().GetField($name,$flags).GetValue($target)}
$dir=[IO.Directory]::CreateTempSubdirectory("RuunTest-").FullName
$settings=Read-Field $w '_settingsStore'
$settings.GetType().GetField('<FilePath>k__BackingField',$flags).SetValue($settings,"$dir/settings.json")
$path="$dir/generation.json"
if ($w.GetType().GetProperty('GenerationPath',$flags).GetValue($w) -ne (Join-Path $dir 'generation.json')) {throw 'isolation'}
$session=Read-Field $w '_session'
$session.Dispose()
# Wait for asynchronous catalog loading before reading choices.
function Wait-Catalog {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while(!$page.FindName('Slots').Items.Count -and $timer.Elapsed.TotalSeconds -lt 8){
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $null=$w.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::Background,[Action]{$frame.Continue=$false})
        [Windows.Threading.Dispatcher]::PushFrame($frame)
        Start-Sleep -Milliseconds 15
    }
    if(!$page.FindName('Slots').Items.Count){throw $page.FindName('SelectionInfo').Text}
}
# Exercise the asset editor through its event handler.
function Invoke-AssetAction($name){$page.GetType().GetMethod($name,$flags).Invoke($page,@($page,$null))}
# Create sample weight files for discovery.
function Write-TestWeights($file,$family,$key) {
    $data=@{__metadata__=@{ss_base_model_version=$family};$key=@{dtype='F32';shape=@(1);data_offsets=@(0,4)}}
    $json=($data|ConvertTo-Json -Compress -Depth 6)
    $bytes=[Text.Encoding]::UTF8.GetBytes($json.PadRight([int]([Math]::Ceiling($json.Length/8)*8)))
    [IO.File]::WriteAllBytes($file,[byte[]]([BitConverter]::GetBytes([long]$bytes.Length)+$bytes+@(0,0,0,0)))
}
# Catch only the expected failure for invalid input.
function Assert-Rejected($action,$reason) {
    try {& $action} catch {if($_.Exception.GetBaseException().Message -match $reason){return};throw}
    throw "Expected $reason"
}
$static=[Reflection.BindingFlags]'Static,NonPublic'
$svc=$asm.GetType('AIControlPanel.Services.GenerationModels')
$root=$asm.GetType('AIControlPanel.Services.HostConfiguration')::ComfyRoot
$models=Join-Path $dir 'models'
$loras=Join-Path $models 'loras'
$base=Join-Path $models 'diffusion_models'
try {
    $w.FindName('GenerationTab').IsChecked=$true
    $page=$w.FindName('GenerationHost').Content
    $page.FindName('AssetPanel').IsExpanded=$true
    Wait-Catalog
    # Check which model slots the workflow exposes.
    $slots=$page.FindName('Slots')
    $rows=$page.FindName('AssetRows')
    if($slots.Items.Count -ne 5){throw 'MOSS slots'}
    foreach($slot in $slots.Items){
        if($slot.Key -in '@adapter','@all'){continue}
        $slots.SelectedItem=$slot
        if(!$page.FindName('UseAsset').IsEnabled){throw $page.FindName('Compatibility').Text}
    }
    $slots.SelectedIndex=4
    if($rows.Items.Count -lt 10 -or $page.FindName('UseAsset').IsEnabled){throw 'catalog view'}
    $slots.SelectedItem=@($slots.Items|Where-Object Field -eq 'unet_name')[0]
    # Reject incompatible assets before applying overrides.
    $page.FindName('SearchAsset').Text='wan2.2'
    if($rows.Items.Count -ne 1 -or $page.FindName('UseAsset').IsEnabled){throw 'wrong family'}
    $slots.SelectedItem=@($slots.Items|Where-Object Field -eq 'vae_name')[0]
    $page.FindName('SearchAsset').Text='flux2-vae.safetensors'
    if(!$page.FindName('UseAsset').IsEnabled){throw $page.FindName('Compatibility').Text}
    Invoke-AssetAction ChooseAsset
    if($page.FindName('Run').IsEnabled){throw 'draft'}
    Invoke-AssetAction Save
    $cat=$asm.GetType('AIControlPanel.Services.GenerationCatalog')::Load($path,[ref]$null)
    if($cat.Active.Models.Replacements['18:3/vae_name'] -ne 'flux2-vae.safetensors' -or $cat.Profiles[1].Models.Replacements.Count){throw 'persistence'}
    $actual=$page.GetType().GetMethod('ReadPlan',$flags).Invoke($page,@())
    if($actual.Files -notcontains 'vae/flux2-vae.safetensors'){throw 'override'}
    Invoke-AssetAction ClearAsset
    Invoke-AssetAction Save
    if($page.GetType().GetMethod('ReadPlan',$flags).Invoke($page,@()).Files -notcontains 'vae/flux2-vae_small.safetensors'){throw 'reset'}
    'PASS WPF catalog, local asset headers, search, family conflict, per-profile selection and reset'
    [void][IO.Directory]::CreateDirectory($loras)
    [void][IO.Directory]::CreateDirectory($base)
    Write-TestWeights "$loras/demo.safetensors" 'wan2.2' 'demo.lora_up.weight'
    Write-TestWeights "$base/test.safetensors" 'wan2.2' 'weights'
    $sel=[Activator]::CreateInstance($asm.GetType('AIControlPanel.Services.GenerationSelection'))
    $sel.Adapter='demo.safetensors'
    $sel.Strength=0.65
    $sel.Replacements['37/unet_name']='test.safetensors'
    $buildPlan=$asm.GetType('AIControlPanel.Services.GenerationPlan').GetMethod('Build',$static)
    $file=$cat.Profiles[3].Workflow
    $before=(Get-FileHash $file).Hash
    $plan=$buildPlan.Invoke($null,@($file,$dir,'','test',$sel))
    $graph=$plan.Graph.ToJsonString()|ConvertFrom-Json -AsHashtable
    if($graph['48'].inputs.model[0] -ne 'ruun_lora' -or $graph.ruun_lora.inputs.model[0] -ne '37' -or
       $graph.ruun_lora.inputs.strength_model -ne 0.65 -or $graph['3'].inputs.model[0] -ne '48' -or
       $graph['37'].inputs.unet_name -ne 'test.safetensors' -or (Get-FileHash $file).Hash -ne $before){throw 'graph'}
    $info=[System.Text.Json.Nodes.JsonNode]::Parse('{"LoraLoaderModelOnly":{"input":{"required":{"lora_name":[["other.safetensors"]]}}}}')
    $missing=$asm.GetType('AIControlPanel.Services.StackManager').GetMethod('MissingDependencies',$static).Invoke($null,@($plan,$info))
    if(($missing -join ',') -notmatch 'demo.safetensors'){throw 'server options'}
    $sel.Strength=3
    Assert-Rejected {$buildPlan.Invoke($null,@($file,$dir,'','test',$sel))} 'силу'
    $sel.Strength=1
    $sel.Adapter='../demo.safetensors'
    Assert-Rejected {$buildPlan.Invoke($null,@($file,$dir,'','test',$sel))} 'путь'
    $sel.Adapter='demo.safetensors'
    Write-TestWeights "$loras/demo.safetensors" 'sdxl' 'demo.lora_up.weight'
    Assert-Rejected {$buildPlan.Invoke($null,@($file,$dir,'','test',$sel))} 'семейства'
    [IO.File]::WriteAllText("$loras/demo.safetensors",'bad header')
    Assert-Rejected {$buildPlan.Invoke($null,@($file,$dir,'','test',$sel))} 'заголовок'
    'PASS synthetic LoRA graph, strength, original hash, path guard, metadata, malformed file and server list'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
    foreach($file in "$loras/demo.safetensors","$base/test.safetensors",$path,"$path.bak"){if([IO.File]::Exists($file)){[IO.File]::Delete($file)}}
    foreach($folder in $loras,$base,$models,$dir){if([IO.Directory]::Exists($folder)){[IO.Directory]::Delete($folder)}}
}
