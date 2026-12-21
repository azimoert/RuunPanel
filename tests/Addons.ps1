# Check the catalog of optional tools and its profile rules. Use test definitions to exercise dependency
# handling.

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
$path="$dir/modules.json"
if ($w.GetType().GetProperty('AddonPath',$flags).GetValue($w) -ne (Join-Path $dir 'modules.json')) {throw 'isolation'}
$session=Read-Field $w '_session'
$session.Dispose()
try {
    $w.FindName('AddonsTab').IsChecked=$true
    $page=$w.FindName('AddonsHost').Content
    $list=$page.FindName('Profiles')
    $type=$asm.GetType('AIControlPanel.Services.AddonCatalog')
    # Exercise the editor without opening a separate application.
    function Invoke-Editor($name){$page.GetType().GetMethod($name,$flags).Invoke($page,@($page,$null))}
    # Check that an invalid operation is rejected.
    function Assert-Denied($code) {
        try {& $code} catch {if($_.Exception.GetBaseException() -is [IO.InvalidDataException] -or $_.Exception.GetBaseException() -is [InvalidOperationException]){return}; throw}
        throw 'expected rejection'
    }
    # Check catalog defaults and placeholders before editing profiles.
    if($list.Items.Count -ne 10 -or (Test-Path $path)){throw 'defaults'}
    $list.SelectedIndex=1
    if($page.FindName('Start').IsEnabled){throw 'TTS placeholder'}
    Invoke-Editor Add
    $page.FindName('Label').Text='Test TTS'
    $page.FindName('Description').Text='Isolated test'
    foreach($bad in 'http://example.org','http://127.0.0.1:8000/?token=x','http://user@127.0.0.1/'){
        $page.FindName('Target').Text=$bad
        Invoke-Editor Save
        if(Test-Path $path){throw 'HTTP guard'}
    }
    $page.FindName('Target').Text='http://127.0.0.1:8111/health'
    Invoke-Editor Save
    if($list.Items.Count -ne 11){throw $page.FindName('Report').Text}
    $list.SelectedIndex=1
    # Exercise profile selection and persistence through the editor.
    $p=$list.SelectedItem
    if($p.Name -ne 'Test TTS' -or $page.FindName('Start').IsEnabled){throw 'selection'}
    Invoke-Editor Add
    $page.FindName('Kind').SelectedItem='Docker'
    $page.FindName('Label').Text='Second TTS'
    $page.FindName('Description').Text='Test container'
    $page.FindName('Target').Text='--help'
    Invoke-Editor Save
    if($list.Items.Count -ne 11){throw 'invalid name'}
    $page.FindName('Target').Text='ruun-test'
    ($page.FindName('Dependencies').Children | Where-Object Tag -eq $p.Id).IsChecked=$true
    Invoke-Editor Save
    $cat=$type::Load($path,[ref]$null)
    $active=$cat.Active('TTS')
    if($active.Name -ne 'Second TTS' -or $cat.Plan($active.Id)[0].Id -ne $p.Id){throw 'plan'}
    Assert-Denied {$cat.Remove($p.Id)}
    $cat.Get($p.Id).Dependencies=[string[]]@($active.Id)
    Assert-Denied {$cat.Save($path)}
    $cat=$type::Load($path,[ref]$null)
    if($cat.Plan('rag-api')[0].Id -ne 'vectordb'){throw 'RAG'}
    $m=Read-Field $w '_manager'
    $inspect=$m.GetType().GetMethod('InspectAddon',[Reflection.BindingFlags]'Static,NonPublic')
    $cid='a'*64
    $ok=$inspect.Invoke($null,@('test',"/test|$cid|running|healthy|"))
    if(!$ok.Ready){throw 'inspect'}
    Assert-Denied {$inspect.Invoke($null,@('test',"/test|$cid|running||project"))}
    Assert-Denied {$inspect.Invoke($null,@('test',"/other|$cid|running||"))}
    $file=$m.GetType().GetMethod('ProbeAddonAsync',$flags)
    foreach($id in 'bge','mcp-comfy'){
        if(!$file.Invoke($m,@($cat.Get($id),[Threading.CancellationToken]::None)).GetAwaiter().GetResult().Ready){throw $id}
    }
    [IO.File]::WriteAllText($path,'{')
    if($type::Load($path,[ref]$null).Active('TTS').Name -ne 'Test TTS'){throw 'backup'}
    'PASS 10 roles, editor, selection, local URL, dependencies, cycles, Docker identity, Compose guard, file probes and recovery'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
    foreach($name in 'modules.json','modules.json.bak'){[IO.File]::Delete((Join-Path $dir $name))}
    [IO.Directory]::Delete($dir)
}
