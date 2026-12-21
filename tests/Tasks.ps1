# Test profiles that combine tools for a task. Check the relationship between saved choices and the active
# configuration.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
# Inspect private state without adding test hooks to the app.
function Read-Field($target,$name){$target.GetType().GetField($name,$flags).GetValue($target)}
# Call an internal handler through reflection.
function Invoke-Hidden($target,$name,[object[]]$values){$target.GetType().GetMethod($name,$flags).Invoke($target,$values)}
# Catch only the expected failure for invalid input.
function Assert-Rejected([scriptblock]$block){try{& $block}catch{return};throw 'unexpected acceptance'}
$dir=[IO.Directory]::CreateTempSubdirectory("RuunTasks-").FullName
try {
    $store=Read-Field $w '_settingsStore'
    $store.GetType().GetField('<FilePath>k__BackingField',$flags).SetValue($store,"$dir/settings.json")
    (Read-Field $w '_session').Dispose()
    $path=Join-Path $dir 'tasks.json'
    if($w.GetType().GetProperty('TasksPath',$flags).GetValue($w) -ne $path){throw 'path'}
    $model=$a.GetType('AIControlPanel.Services.ModelChoice')
    $lib=$a.GetType('AIControlPanel.Services.ModelLibrary')::Defaults()
    $saved=$model.GetConstructors()[0].Invoke(@('private/model-A','Ollama',2048,$true))
    $lib.Selected['ollama']=$saved
    $w.GetType().GetField('_library',$flags).SetValue($w,$lib)
    $lib.Save("$dir/models.json")
    $w.FindName('TasksTab').IsChecked=$true
    $page=$w.FindName('TasksHost').Content
    $slots=$page.FindName('Slot')
    # Compare the presets for different workload types.
    if(!$page.IsEnabled -or $slots.Items.Count -ne 6 -or (Test-Path $path)){throw $page.FindName('Notice').Text}
    $slots.SelectedIndex=3
    if($page.FindName('Generation').SelectedItem.Id -ne 'moss'){throw 'graphics'}
    $slots.SelectedIndex=5
    if($page.FindName('Gpu').IsChecked){throw 'economy VAE'}
    $slots.SelectedIndex=4
    if($page.FindName('Generation').SelectedItem.Id -ne 'wan-image'){throw 'video'}
    $page.FindName('Engine').SelectedIndex=1
    $page.FindName('Shell').SelectedIndex=2
    Invoke-Hidden $page Save @($page,$null)
    if(!$page.FindName('ApplyButton').IsEnabled){throw $page.FindName('Notice').Text}
    $bookType=$a.GetType('AIControlPanel.Services.TaskBook')
    $book=$bookType::Load($path,[ref]$null)
    # Keep task-specific choices separate across save and reload.
    $p=$book.Slots['Видео']
    if($p.Engine -ne 'ollama' -or $p.Model.Key -ne $saved.Key){throw 'association'}
    $before=Read-Field $page state
    $json=Invoke-Hidden $p Export @()
    if($json -match 'private|model-A|ollama|openweb'){throw 'leak'}
    $import=$p.GetType().GetMethod('Import',[Reflection.BindingFlags]'Static,NonPublic')
    $values=$lib.Selected.Values
    if(!$p.Equals($import.Invoke($null,@($json,$before,$values)))){throw 'round trip'}
    Assert-Rejected {$import.Invoke($null,@($json.Replace('{','{"key":"secret",'),$before,$values))}
    $wrong=$p.GetType().GetConstructors()[0].Invoke(@('libre','studio',$saved,'moss',$false))
    Assert-Rejected {Invoke-Hidden $before Select @($wrong,$null)}
    'PASS six slots, preview, export, import, unsupported fields and incompatible model'
    $target=$p.GetType().GetConstructors()[0].Invoke(@($p.Shell,$p.Engine,$null,$p.Generation,$true))
    $next=Invoke-Hidden $before Select @($target,$null)
    $book.Undo=Invoke-Hidden $before Snapshot @($p.Engine)
    $blocked=Join-Path $dir 'generation.json'
    $null=[IO.Directory]::CreateDirectory($blocked)
    Assert-Rejected {Invoke-Hidden $before Commit @($dir,$next,$book)}
    [IO.Directory]::Delete($blocked)
    if($a.GetType('AIControlPanel.Services.ShellCatalog')::Load("$dir/shells.json").ActiveId -ne $before.Shells.ActiveId -or
       $a.GetType('AIControlPanel.Services.EngineCatalog')::Load("$dir/engines.json").ActiveId -ne $before.Engines.ActiveId -or
       !$lib.Selected['ollama'].Equals($lib.GetType()::Load("$dir/models.json",[ref]$null).Selected['ollama'])){throw 'rollback'}
    'PASS simulated write failure rolls back three catalogs'
    $null=(Invoke-Hidden $w ApplyTaskAsync @($before,$next,$book)).GetAwaiter().GetResult()
    $after=Invoke-Hidden $w TaskStateNow @()
    if($a.GetType('AIControlPanel.Services.ShellCatalog')::Load("$dir/shells.json").ActiveId -ne $p.Shell -or
       $a.GetType('AIControlPanel.Services.EngineCatalog')::Load("$dir/engines.json").ActiveId -ne $p.Engine -or
       $lib.GetType()::Load("$dir/models.json",[ref]$null).Selected.ContainsKey('ollama') -or
       $after.Generation.ActiveId -ne 'wan-image'){throw 'reload'}
    if($after.Engines.ActiveId -ne 'ollama' -or $after.Library.Selected.ContainsKey('ollama') -or !$after.Generation.GpuVae -or
       (Read-Field $w '_manager').Profile.Id -ne $p.Shell){throw 'apply'}
    $book=$bookType::Load($path,[ref]$null)
    $back=Invoke-Hidden $after Select @($book.Undo.Previous,$book.Undo)
    $book.Undo=$null
    $null=(Invoke-Hidden $w ApplyTaskAsync @($after,$back,$book)).GetAwaiter().GetResult()
    $final=Invoke-Hidden $w TaskStateNow @()
    if(!$final.Library.Selected['ollama'].Equals($saved) -or $final.Generation.GpuVae -or
       $final.Generation.ActiveId -ne $before.Generation.ActiveId -or $final.Engines.ActiveId -ne $before.Engines.ActiveId -or
       $final.Shells.ActiveId -ne $before.Shells.ActiveId -or $bookType::Load($path,[ref]$null).Undo){throw 'undo'}
    'PASS apply, persisted undo, previous model for second engine and VAE'
} finally {
    foreach($name in 'tasks','shells','engines','models','generation'){
        foreach($ext in '.json','.json.bak'){[IO.File]::Delete((Join-Path $dir ($name+$ext)))}
    }
    [IO.Directory]::Delete($dir)
}

