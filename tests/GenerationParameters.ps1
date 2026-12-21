# Test editing and validating workflow inputs. Compare the prepared request with the original parameter
# values.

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
    $profiles=$page.FindName('Profiles')
    $panel=$page.FindName('ParameterPanel')
    # Drive a parameter change through the editor.
    function Invoke-ParameterAction($name){$page.GetType().GetMethod($name,$flags).Invoke($page,@($page,$null))}
    # Locate an input created dynamically from the workflow.
    function Get-ParameterControl($key){
        $editors=Read-Field $page 'editors'
        $item=$editors.Values | Where-Object Tag -eq $key
        if(!$item){throw "Missing $key"}
        return $item
    }
    # Inspect the prepared graph before submission.
    function Get-ParameterGraph {
        $plan=$page.GetType().GetMethod('ReadPlan',$flags).Invoke($page,@())
        return ($plan.Graph.ToJsonString() | ConvertFrom-Json -AsHashtable)
    }
    $profiles.SelectedIndex=3
    $file=$profiles.SelectedItem.Workflow
    $hash=(Get-FileHash $file).Hash
    $panel.IsExpanded=$true
    $width=Get-ParameterControl '55/Wan22ImageToVideoLatent/width'
    $width.Text='610'
    # Check video duration against frame and rate constraints.
    Invoke-ParameterAction Save
    if((Test-Path $path) -or $page.FindName('ProfileNotice').Text -notmatch '32'){throw 'Wan grid'}
    $width.Text='640'
    (Get-ParameterControl '55/Wan22ImageToVideoLatent/length').Text='50'
    Invoke-ParameterAction Save
    if(Test-Path $path){throw 'length'}
    $page.FindName('Seconds').Text='2,5'
    Invoke-ParameterAction CalculateFrames
    if((Get-ParameterControl '55/Wan22ImageToVideoLatent/length').Text -ne '61'){throw 'round'}
    (Get-ParameterControl '57/CreateVideo/fps').Text='20'
    Invoke-ParameterAction CalculateFrames
    if($page.FindName('ParameterInfo').Text -notmatch '49 кадров'){throw 'fps'}
    (Get-ParameterControl '3/KSampler/seed').Text='18446744073709551616'
    Invoke-ParameterAction Save
    if(Test-Path $path){throw 'overflow'}
    (Get-ParameterControl '3/KSampler/seed').Text='18446744073709551615'
    (Get-ParameterControl '3/KSampler/cfg').Text='3,75'
    (Get-ParameterControl '3/KSampler/denoise').Text='0.85'
    (Get-ParameterControl '3/KSampler/steps').Text='12'
    (Get-ParameterControl '3/KSampler/sampler_name').SelectedItem='euler'
    (Get-ParameterControl '3/KSampler/scheduler').SelectedItem='karras'
    (Get-ParameterControl '48/ModelSamplingSD3/shift').Text='5'
    # Verify that edits stay within the selected profile.
    Invoke-ParameterAction Save
    if(!(Test-Path $path)){throw $page.FindName('ProfileNotice').Text}
    $saved=$asm.GetType('AIControlPanel.Services.GenerationCatalog')::Load($path,[ref]$null)
    if($saved.Active.Parameters.Count -lt 8 -or $saved.Profiles[0].Parameters.Count){throw 'scope'}
    $graph=Get-ParameterGraph
    $args3=$graph['3'].inputs
    if($args3.cfg -ne 3.75 -or $args3.denoise -ne 0.85 -or $args3.seed.ToString() -ne '18446744073709551615' -or
      $args3.steps -ne 12 -or $args3.sampler_name -ne 'euler' -or $args3.scheduler -ne 'karras' -or
      $graph['55'].inputs.width -ne 640 -or $graph['57'].inputs.fps -ne 20 -or $graph['48'].inputs.shift -ne 5){throw 'graph'}
    $plan=$page.GetType().GetMethod('ReadPlan',$flags).Invoke($page,@())
    $info=[System.Text.Json.Nodes.JsonNode]::Parse('{"KSampler":{"input":{"required":{"sampler_name":[["uni_pc"]],"scheduler":[["karras"]]}}}}')
    $missing=$asm.GetType('AIControlPanel.Services.StackManager').GetMethod('MissingDependencies',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($plan,$info))
    if(($missing -join ',') -notmatch 'euler' -or ($missing -join ',') -match 'karras'){throw 'server choices'}
    Invoke-ParameterAction ClearParameters
    Invoke-ParameterAction Save
    if((Get-ParameterGraph)['55'].inputs.width -ne 608 -or $hash -ne (Get-FileHash $file).Hash){throw 'reset'}
    'PASS Wan grid, duration, seed boundaries, numeric conversion, choices, profile save, reset and hash'
    $profiles.SelectedIndex=1
    $panel.IsExpanded=$true
    (Get-ParameterControl '17/ReferenceMultiLatent/resolution').SelectedItem='keep resolution'
    $graph=Get-ParameterGraph
    if($graph['17'].inputs.ContainsKey('resolution.megapixels') -or $graph['17'].inputs.resolution -ne 'keep resolution'){throw 'FLUX'}
    Invoke-ParameterAction Undo
    $profiles.SelectedIndex=0
    $panel.IsExpanded=$true
    (Get-ParameterControl '18:6/EmptyFlux2LatentImage/height').Text='656'
    (Get-ParameterControl '18:6/EmptyFlux2LatentImage/batch_size').Text='2'
    $graph=Get-ParameterGraph
    if($graph['18:6'].inputs.height -ne 656 -or $graph['18:6'].inputs.batch_size -ne 2){throw 'MOSS'}
    'PASS FLUX original resolution mode and MOSS dimensions and batch'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
    foreach($name in 'generation.json','generation.json.bak'){[IO.File]::Delete((Join-Path $dir $name))}
    [IO.Directory]::Delete($dir)
}
