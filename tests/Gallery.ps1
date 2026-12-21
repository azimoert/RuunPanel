# Exercise the local result history with sample files. Check what remains available when reopening a
# generation request.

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
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$m=$w.GetType().GetField('_manager',$flags).GetValue($w)
$h=$a.GetType('AIControlPanel.Services.HostConfiguration')
$root=$h::ComfyRoot
$tok=[Threading.CancellationToken]::None
$g=$a.GetType('AIControlPanel.Services.GenerationPlan')
$profiles=$a.GetType('AIControlPanel.Services.GenerationCatalog')::Defaults().Profiles
$read=$g.GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic')
$static=[Reflection.BindingFlags]'Static,NonPublic'
$history=$a.GetType('AIControlPanel.Services.GenerationHistory')
$cat=$a.GetType('AIControlPanel.Services.GenerationCatalog')::Defaults()

$dir=[IO.Directory]::CreateTempSubdirectory("RuunGallery-").FullName
$output=Join-Path $dir 'output'
$ruun=Join-Path $output 'ruun'
$storage=Join-Path $dir 'history'
$null=[IO.Directory]::CreateDirectory($ruun)
$hist=$history.GetConstructors()[0].Invoke(@("$dir","$storage"))
$scan=$history.GetMethod('Scan',$flags)
$jobType=$a.GetType('AIControlPanel.Services.GenerationJob')
$rebuild=$jobType.GetMethod('Rebuild',$flags)
$source=Join-Path $root 'output/ruun'
$images=if($Fixture){@('first.png','second.png','video.mp4','unknown.mp4')}else{@('6d5e6664f1c3470aad3b31f4cdba8d70_00001_.png','9110adb1817e492394aed968fc2f0555_00001_.png','f6174054a8404b1cb4763b290629d60f_00001_.mp4','probe_053da5e331d148cb88badeaf96820817_00001_.mp4')}
$cleanup=[Collections.Generic.List[string]]::new()
try {
    foreach($name in $images){
        $dest=Join-Path $ruun $name
        [IO.File]::Copy((Join-Path $source $name),$dest)
        $cleanup.Add($dest)
    }
    # Read metadata and recover available results.
    $rows=$scan.Invoke($hist,@($cat,$tok))
    if($rows.Count -ne 4 -or @($rows|Where-Object Job).Count -ne 3){throw 'metadata'}
    foreach($entry in $rows){
        if(!$entry.Job){continue}
        $plan=$rebuild.Invoke($entry.Job,@($cat,$root))
        if(!$plan.Graph.ToJsonString().Contains('ruun/') -or !$entry.Prompt){throw 'recover'}
    }
    'PASS PNG and MP4 metadata, three trusted graphs, probe preview only'
    $p=$cat.Active
    $p.Parameters['18:7/KSampler/seed']='2026'
    $p.Models.Replacements['18:3/vae_name']='flux2-vae.safetensors'
    $configure=$g.GetMethod('Configure',$static)
    $plan=$configure.Invoke($null,@($p.Workflow,$root,'','gallery-test',$p.Models,$p.Parameters))
    $job=$jobType.GetMethod('Capture',$static).Invoke($null,@($p,'gallery-test','',$plan))
    $job.Id=[guid]::NewGuid().ToString()
    $save=$history.GetMethod('Save',$flags)
    $cleanup.Add((Join-Path $storage ($job.Id.Replace('-','')+'.json')))
    $save.Invoke($hist,@($job))
    $job.State='Готово'
    $save.Invoke($hist,@($job))
    $p.Parameters.Clear()
    $p.Models.Replacements.Clear()
    # Compare saved requests with their original workflow snapshots.
    $saved=@($scan.Invoke($hist,@($cat,$tok))|Where-Object Prompt -eq 'gallery-test')
    if($saved.Count -ne 1 -or $saved[0].FilePath -or $saved[0].Status -ne 'Файл не найден'){throw 'history'}
    $repeat=$rebuild.Invoke($saved[0].Job,@($cat,$root))
    $graph=$repeat.Graph.ToJsonString()|ConvertFrom-Json -AsHashtable
    if($graph['18:7'].inputs.seed -ne 2026 -or $graph['18:3'].inputs.vae_name -ne 'flux2-vae.safetensors' -or
       $graph['9'].inputs.filename_prefix -eq "ruun/$($job.Prefixes[0])"){throw 'snapshot'}
    # Edit a copy and verify that the original can still be reproduced.
    $values=[Collections.Generic.Dictionary[string,string]]::new()
    $values['18:7/KSampler/seed']='789'
    $variant=$jobType.GetMethod('Variant',$flags).Invoke($saved[0].Job,@('edited',$values,$root))
    $values.Clear()
    $edited=$rebuild.Invoke($variant,@($cat,$root))
    $data=$edited.Graph.ToJsonString()|ConvertFrom-Json -AsHashtable
    if($data['18:7'].inputs.seed -ne 789 -or $variant.Prompt -ne 'edited' -or
       $saved[0].Job.Profile.Parameters['18:7/KSampler/seed'] -ne '2026'){throw 'variant'}
    # Detect workflow changes before repeating a batch.
    $null=$rebuild.Invoke($saved[0].Job,@($cat,$root))
    $saved[0].Job.Fingerprint='different' 
    $blocked=$false
    try {$null=$rebuild.Invoke($saved[0].Job,@($cat,$root))}catch{$blocked=$_.Exception.GetBaseException().Message.Contains('изменился')}
    if(!$blocked){throw 'modified graph'}
    foreach($suffix in '_00001_.png','_00002_.png'){
        $dest=Join-Path $ruun ($job.Prefixes[0]+$suffix)
        [IO.File]::Copy((Join-Path $source $images[0]),$dest)
        $cleanup.Add($dest)
    }
    if(@($scan.Invoke($hist,@($cat,$tok))|Where-Object Prompt -eq 'gallery-test').Count -ne 2){throw 'batch'}
    'PASS local history, missing file, parameter and model snapshot, unique prefix, change guard, batch'
} finally {
    $w.GetType().GetField('_session',$flags).GetValue($w).Dispose()
    foreach($item in $cleanup){[IO.File]::Delete($item)}
    foreach($folder in $storage,$ruun,$output,$dir){if([IO.Directory]::Exists($folder)){[IO.Directory]::Delete($folder)}}
}
