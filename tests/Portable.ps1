# Probe path resolution from an isolated installation. A separate host lets each run discover its own
# application root.

param([string]$Build='publish-portable',[string]$Probe='')
$ErrorActionPreference='Stop'
if($Probe){
 $parent=[IO.Directory]::GetParent($Probe)
 if(!$parent.Name.StartsWith('RuunPortable-') -or $parent.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or (Get-Content -LiteralPath "$Probe/app/ruun.portable" -Raw) -ne 'test'){throw 'Not a temporary probe'}
 $dll=Join-Path $Probe app/AIControlPanel.dll
 $a=[Reflection.Assembly]::LoadFrom($dll)
 $paths=$a.GetType('AIControlPanel.Services.PanelPaths')
 if($paths::Root -ne $Probe -or !$paths::Portable){throw 'unexpected project mode'}
 $paths::Prepare()
 $store=[Activator]::CreateInstance($a.GetType('AIControlPanel.Services.AppSettingsStore'))
 # Resolve profile files relative to the test installation.
 $config=Join-Path $Probe config
 if($store.FilePath -ne (Join-Path $config settings.json)){throw 'settings path'}
 $gen=$a.GetType('AIControlPanel.Services.GenerationCatalog')
 $models=$a.GetType('AIControlPanel.Services.ModelLibrary')
 if(!(Test-Path -LiteralPath $store.FilePath)){
  $store.Save([AIControlPanel.Services.AppSettings]::CreateDefaults())
  $gen::Defaults().Save("$config/generation.json")
  $models::Defaults().Save("$config/models.json")
  if(!(Get-Content $store.FilePath -Raw).Contains('@ruun/')){throw 'relative settings'}
 }else{
  $read=$store.Load()
  if($read.Item2){throw $read.Item2}
  $warning=$null
  $catalog=$gen::Load("$config/generation.json",[ref]$warning)
  if($warning){throw $warning}
  $library=$models::Load("$config/models.json",[ref]$warning)
  if($warning){throw $warning}
  foreach($path in @($read.Item1.ComfyRoot,$catalog.Active.Workflow)+$library.Folders){
   # Check relocation and reject paths outside the expected root.
   if(!$path.StartsWith("$Probe\",[StringComparison]::OrdinalIgnoreCase)){throw "stale path $path"}
  }
  $text=(Get-Content $store.FilePath -Raw).Replace('@ruun/AI/','@ruun/../escape/')
  [IO.File]::WriteAllText($store.FilePath,$text)
  if(!$store.Load().Item2){throw 'escaped root'}
 }
 return
}
$root=[IO.Directory]::CreateTempSubdirectory('RuunPortable-').FullName
try{
 $first=Join-Path $root 'Пример 1'
 $next=Join-Path $root 'Новая папка'
 # Model the native host without starting it. Move the entire installation between probes.
 $null=[IO.Directory]::CreateDirectory("$first/app")
 $source="$PSScriptRoot/../$Build"
 if(Test-Path "$source/app/AIControlPanel.dll"){$source="$source/app"}
 Copy-Item -LiteralPath "$source/AIControlPanel.dll" -Destination "$first/app"
 [IO.File]::WriteAllText("$first/AIControlPanel.exe",'test')
 [IO.File]::WriteAllText("$first/app/ruun.portable",'test')
 foreach($dir in $first,$next){
  if($dir -eq $next){[IO.Directory]::Move($first,$next)}
  & pwsh -NoProfile -File $PSCommandPath -Probe $dir
  if($LASTEXITCODE){throw 'probe failed'}
  if(@(Get-ChildItem -LiteralPath $dir -File -Force).Count -ne 1){throw 'unexpected root file'}
  foreach($name in 'logs','config','reports','history','backups','cache'){
   if(!(Test-Path -LiteralPath (Join-Path $dir $name) -PathType Container)){throw $name}
  }
 }
 'PASS portable layout, relative settings, models, workflow, relocation, traversal rejection'
}finally{
 $full=[IO.Path]::GetFullPath($root)
 if([IO.Path]::GetDirectoryName($full) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and [IO.Path]::GetFileName($full).StartsWith('RuunPortable-')){
  Remove-Item -LiteralPath $full -Recurse -Force
 }
}
