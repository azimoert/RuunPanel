# Exercise failure handling in the panel's runtime helpers. Keep regression scenarios independent of a
# live model.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$window=[AIControlPanel.MainWindow]::new()
# Read internal state without exposing a production accessor.
function Get-TestField($target,$name) { $target.GetType().GetField($name,$flags).GetValue($target) }
# Fail the acceptance run when a regression condition is observed.
function Assert-Audit($condition,$name) {
    if (!$condition) { throw $name }
    "PASS $name"
}
# Require the expected refusal and propagate unrelated exceptions.
function Assert-Blocked([scriptblock]$action,$name) {
    try { & $action } catch {
        if ($_.Exception.GetBaseException() -isnot [InvalidOperationException]) {throw}
        "PASS $name"
        return
    }
    throw "Not blocked: $name"
}
$dir=[IO.Directory]::CreateTempSubdirectory("RuunAudit-").FullName
$store=Get-TestField $window '_settingsStore'
$store.GetType().GetField('<FilePath>k__BackingField',$flags).SetValue($store,(Join-Path $dir 'settings.json'))
(Get-TestField $window '_session').Dispose()
try {
    foreach($kind in 'Engine','Shell') {
        $type=$asm.GetType("AIControlPanel.Services.${kind}Catalog")
        $path=Join-Path $dir "$kind.json"
        $catalog=$type::Defaults()
        $catalog.Save($path)
        $catalog.Save($path)
        $hash=(Get-FileHash "$path.bak").Hash
        [IO.File]::WriteAllText($path,'{')
        $restored=$type::Load($path)
        Assert-Audit ($restored.ActiveId -eq $catalog.ActiveId -and [IO.File]::ReadAllText($path) -eq '{') "$kind read-only recovery"
        $restored.Save($path)
        Assert-Audit ((Get-FileHash "$path.bak").Hash -eq $hash -and (Get-ChildItem -Path "$path.invalid-*").Count -eq 1) "$kind backup preserved"
        $window.FindName($kind+'Tab').IsChecked=$true
        $page=$window.FindName($kind+'Host').Content
        $list=$page.FindName('Profiles')
        $label=$page.FindName('Label')
        $label.Text='X'*40
        $page.FindName('Choices').Children[0].IsChecked=$true
        $list.SelectedIndex=1
        $list.SelectedIndex=0
        Assert-Audit ($label.Text.Length -eq 40 -and $page.FindName('Choices').Children[0].IsChecked) "$kind draft"
        $page.GetType().GetMethod('Reset',$flags).Invoke($page,@($page,$null))
        Assert-Audit ($label.Text -eq $catalog.Active.Name) "$kind cancel"
    }
    $store.Save([AIControlPanel.Services.AppSettings]::CreateDefaults())
    $store.Save([AIControlPanel.Services.AppSettings]::CreateDefaults())
    [IO.File]::WriteAllText($store.FilePath,'{"SchemaVersion":999}')
    Assert-Audit ($store.Load().Item2 -match 'bak') 'settings schema recovery'
    $path=Join-Path $dir 'launch-options.json'
    [IO.File]::WriteAllText($path,'{')
    [IO.File]::WriteAllText("$path.bak",'{"koboldcpp":{"Mode":1,"Preset":"Config.kcpps"}}')
    $warning=$window.GetType().GetMethod('RestoreLaunchChoices',$flags).Invoke($window,@())
    Assert-Audit ($warning -match 'bak' -and $window.Modules[0].SelectedPreset -eq 'Config.kcpps') 'launch choices recovery'
    $manager=Get-TestField $window '_manager'
    $guard=$manager.GetType().GetMethod('RequireActiveTarget',$flags)
    Assert-Blocked { $guard.Invoke($manager,@('engine')) } 'inactive engine'
    # Block commands for inactive components.
    Assert-Blocked { $guard.Invoke($manager,@('profile')) } 'inactive shell'
    $manager.Engine=$asm.GetType('AIControlPanel.Services.EngineCatalog')::Defaults().Profiles[1]
    $manager.Profile=$asm.GetType('AIControlPanel.Services.ShellCatalog')::Defaults().Profiles[2]
    Assert-Blocked { $guard.Invoke($manager,@('koboldcpp')) } 'old KoboldCpp command'
    Assert-Blocked { $guard.Invoke($manager,@('mongodb')) } 'hidden LibreChat service'
    $manager.Engine.Dependencies=[string[]]@('n8n','comfyui')
    $manager.Profile.Dependencies=[string[]]@('koboldcpp','n8n','stt-local','comfyui')
    # Check deduplication and port conflicts before executing a stack plan.
    $steps=$manager.GetType().GetMethod('ShellSteps',$flags)
    Assert-Audit (($steps.Invoke($manager,@($false)) -join ',') -eq 'koboldcpp,stt-local') 'shared services only once'
    Assert-Audit (($steps.Invoke($manager,@($true)) -join ',') -eq 'stt-local') 'stack dependencies'
    $manager.Profile.Port=$manager.Engine.Port
    Assert-Blocked { $manager.GetType().GetMethod('CheckPorts',$flags).Invoke($manager,@($false)) } 'conflicting ports'
    $status=[AIControlPanel.Models.ModuleStatus]::new('meilisearch','Search','','Warning','restarting','',$true,$false,$false,$true)
    ($window.Modules | Where-Object Id -eq 'meilisearch').Update($status)
    Assert-Audit (!$window.Sections[1].CanStart -and $window.Sections[1].CanStop) 'stop during restart loop'
    foreach($width in 956,1300) {
        $height=if ($width -eq 956) {670} else {870}
        [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($window.Dispatcher))
        foreach($tab in 'Home','InspectionTab','OperationsTab','MonitorTab','VramTab','TasksTab','ShellTab','EngineTab','ModelsTab','GenerationTab','GalleryTab','AddonsTab','Versions','ResourcesTab','Paths') {
            $window.FindName($tab).IsChecked=$true
            $window.Content.Measure([Windows.Size]::new($width,$height))
            $window.Content.Arrange([Windows.Rect]::new(0,0,$width,$height))
            $window.Content.UpdateLayout()
            $shown=@('Dashboard','InspectionHost','OperationsHost','MonitorHost','VramHost','TasksHost','EngineHost','ModelsHost','GenerationHost','GalleryHost','AddonsHost','ShellHost','UpdateHost','Links','SettingsHost' | Where-Object {$window.FindName($_).Visibility -eq 'Visible'})
            if ($shown.Count -ne 1 -or $window.FindName($shown[0]).ActualWidth -lt 1) {throw "layout $tab"}
        }
        "PASS fifteen pages at $width x $height"
    }
} finally {
    foreach($file in Get-ChildItem -LiteralPath $dir -File) {
        if($file.Name -match '^(Engine|Shell|settings|launch-options)\.json(\.bak|\.invalid-[a-f0-9]+)?$'){
            [IO.File]::Delete($file.FullName)
        }
    }
    [IO.Directory]::Delete($dir)
}
