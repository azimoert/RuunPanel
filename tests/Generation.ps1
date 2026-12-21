# Exercise workflow preparation and generation profiles. Keep request construction testable without
# running an image model.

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
try {
    $w.FindName('GenerationTab').IsChecked=$true
    $page=$w.FindName('GenerationHost').Content
    # Prepare each workflow without changing its source file.
    $list=$page.FindName('Profiles')
    if($list.Items.Count -ne 4 -or (Test-Path $path)){throw 'defaults'}
    $file=$list.SelectedItem.Workflow
    $hash=(Get-FileHash $file).Hash
    $t=$asm.GetType('AIControlPanel.Services.GenerationPlan')
    $read=$t.GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic')
    $root=$asm.GetType('AIControlPanel.Services.HostConfiguration')::ComfyRoot
    foreach($p in $list.Items){
        $plan=$read.Invoke($null,@($p.Workflow,$root,'','test'))
        if($plan.Files.Length -ne 3 -or $plan.Errors.Count -ne [int]($p.Id -in 'klein','wan-image')){throw "$($p.Id) $($plan.Errors)"}
        if(!$plan.Graph.ToJsonString().Contains('"text":"test"') -or !$plan.Graph.ToJsonString().Contains('"filename_prefix":"ruun/')){throw 'copy'}
    }
    if($hash -ne (Get-FileHash $file).Hash){throw 'workflow changed'}
    $missing=$read.Invoke($null,@($file,$dir,'','test'))
    if($missing.Errors.Length -ne 3){throw 'missing models'}
    $bad="$dir/bad.json"
    [IO.File]::WriteAllText($bad,'{"1":{"class_type":"LoraLoader","inputs":{"lora_name":"../escape.safetensors"}}}')
    $blocked=$false
    try {$null=$read.Invoke($null,@($bad,$dir,'','test'))} catch {$blocked=$true}
    if(!$blocked){throw 'traversal'}
    # Exercise the editor without opening a separate application.
    function Invoke-Editor($name) {$page.GetType().GetMethod($name,$flags).Invoke($page,@($page,$null))}
    $runtime=Read-Field $w '_manager'
    $static=[Reflection.BindingFlags]'Static,NonPublic'
    # Compare VAE settings and video workflow inputs.
    $command=$runtime.GetType().GetMethod('ComfyArguments',$flags)
    $modes=$page.FindName('VaeMode')
    if($modes.SelectedIndex -ne 0 -or $command.Invoke($runtime,@()) -notcontains '--cpu-vae'){throw 'CPU default'}
    $modes.SelectedIndex=1
    Invoke-Editor SaveVae
    $gpu=$command.Invoke($runtime,@())
    if($gpu -contains '--cpu-vae' -or $gpu -notcontains '--offline' -or $gpu -notcontains '--disable-all-custom-nodes'){throw 'GPU args'}
    foreach($preset in 1,2){
        $runtime.ComfyLaunch=[ValueTuple[bool,int]]::new($false,$preset)
        $expected=if($preset -eq 1){'--lowvram'}else{'--novram'}
        $argsGpu=$command.Invoke($runtime,@())
        if($argsGpu -notcontains $expected -or $argsGpu -contains '--cpu-vae'){throw 'GPU preset'}
        $runtime.GpuVae=$false
        $argsCpu=$command.Invoke($runtime,@())
        if($argsCpu -notcontains $expected -or $argsCpu -notcontains '--cpu-vae'){throw 'CPU preset'}
        $runtime.GpuVae=$true
    }
    $list.SelectedIndex=3
    if($list.SelectedItem.Id -ne 'wan-image' -or $page.FindName('ImageFields').Visibility -ne 'Visible'){throw 'Wan reference'}
    $referenceFile=if($Fixture){'reference.png'}else{'ruun-fox-red-9110adb1.png'}
    $wan=$read.Invoke($null,@($list.SelectedItem.Workflow,$root,$referenceFile,'test'))
    $graph=$wan.Graph.ToJsonString() | ConvertFrom-Json -AsHashtable
    if($wan.Errors.Count -or $graph['55'].inputs.start_image[0] -ne '60' -or $graph['60'].inputs.image -ne $referenceFile -or $graph['58'].inputs.'format.codec' -ne 'h264'){throw 'Wan graph'}
    Invoke-Editor Save
    $catalog=$asm.GetType('AIControlPanel.Services.GenerationCatalog')
    $stored=$catalog::Load($path,[ref]$null)
    if(!$stored.GpuVae -or $stored.ActiveId -ne 'wan-image'){throw 'profile lost mode'}
    $modes.SelectedIndex=0
    Invoke-Editor SaveVae
    if($command.Invoke($runtime,@()) -notcontains '--cpu-vae'){throw 'CPU restore'}
    $legacy="$dir/legacy.json"
    $legacyData=@{ActiveId='custom';Profiles=@(@{Id='custom';Name='Custom';Workflow=$file})}
    [IO.File]::WriteAllText($legacy,($legacyData|ConvertTo-Json -Depth 6))
    $oldHash=(Get-FileHash $legacy).Hash
    $updated=$catalog::Load($legacy,[ref]$null)
    if($updated.Profiles.Count -ne 2 -or $updated.ActiveId -ne 'custom' -or $updated.GpuVae -or $oldHash -ne (Get-FileHash $legacy).Hash){throw 'migration'}
    $updated.Profiles=$updated.Profiles[0..0]
    $updated.Save($legacy)
    if($catalog::Load($legacy,[ref]$null).Profiles.Count -ne 1){throw 'deleted profile returned'}
    $execution=$runtime.GetType().GetMethod('ExecutionError',$static)
    $submission=$runtime.GetType().GetMethod('SubmissionError',$static)
    # Read status from the fixture for comparison.
    function Read-TestStatus([string]$json){
        $node=[System.Text.Json.Nodes.JsonNode]::Parse($json)
        $execution.Invoke($null,(,$node))
    }
    # Distinguish execution errors from submission failures and interruptions.
    $msg=Read-TestStatus '{"status_str":"error","messages":[["execution_error",{"node_id":"8","node_type":"VAEDecode","exception_type":"OutOfMemoryError","exception_message":"CUDA out of memory\nprivate","traceback":["private"],"current_inputs":{"text":"private"}}]]}'
    if($msg -notmatch '8 VAEDecode' -or $msg -notmatch 'CPU' -or $msg -match 'private'){throw "execution $msg"}
    if((Read-TestStatus '{"status_str":"success"}') -or (Read-TestStatus '{"status_str":"error"}') -notmatch 'историю' -or (Read-TestStatus '{"messages":[["execution_interrupted",{}]]}') -notmatch 'прервано'){throw 'status'}
    $msg=$submission.Invoke($null,@(400,'{"node_errors":{"58":{"class_type":"SaveVideo","errors":[{"message":"Invalid format","details":"mp4"}]}}}'))
    if($msg -notmatch '58 SaveVideo.*Invalid format' -or $submission.Invoke($null,@(500,'<html>')) -notmatch 'HTTP 500'){throw 'submit'}
    'PASS VAE, Wan image, migration, execution and validation errors'
    $list.SelectedIndex=1
    if($page.FindName('Run').IsEnabled -or $page.FindName('ImageFields').Visibility -ne 'Visible'){throw 'inactive'}
    Invoke-Editor Save
    if(!$page.FindName('Run').IsEnabled){throw $page.FindName('ProfileNotice').Text}
    Invoke-Editor Add
    $page.FindName('Label').Text='Local test'
    $page.FindName('Workflow').Text=$file
    Invoke-Editor Save
    if($list.Items.Count -ne 5 -or !(Test-Path "$path.bak")){throw 'save'}
    $page.FindName('Label').Text=$list.Items[0].Name
    Invoke-Editor Save
    if(!$page.GetType().GetProperty('HasChanges',$flags).GetValue($page) -or $page.FindName('Run').IsEnabled){throw 'duplicate'}
    Invoke-Editor Undo
    if($page.GetType().GetProperty('HasChanges',$flags).GetValue($page) -or $page.FindName('Label').Text -ne 'Local test'){throw 'undo'}
    [IO.File]::WriteAllText($path,'{')
    $saved=$asm.GetType('AIControlPanel.Services.GenerationCatalog')::Load($path,[ref]$null)
    if($saved.ActiveId -ne 'klein'){throw 'backup'}
    'PASS ComfyUI workflows, dependencies, path guard, selection, draft, duplicate, backup'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
    foreach($name in 'legacy.json','legacy.json.bak','bad.json','generation.json','generation.json.bak'){[IO.File]::Delete((Join-Path $dir $name))}
    # Windows may still have a delete-pending handle on the last fixture.
    for($attempt=0; ; $attempt++){
        try { [IO.Directory]::Delete($dir); break }
        catch [IO.IOException] {
            if($attempt -ge 5 -or $_.Exception.HResult -ne -2147024751){throw}
            Start-Sleep -Milliseconds 100
        }
    }
}
