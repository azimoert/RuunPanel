# Exercise maintenance actions against temporary data. Check recovery paths without changing the working
# installation.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$dir=[IO.Directory]::CreateTempSubdirectory("RuunMaintenance-").FullName
$store=Join-Path $dir backups
$m=[Activator]::CreateInstance($a.GetType('AIControlPanel.Services.PanelMaintenance'),[object[]]@([string]$dir,[string]$store))
# Require a refusal for the supplied case.
function Assert-Refused([scriptblock]$action) {
 try { & $action } catch {return}
 throw "Unexpected success $action"
}
try {
 $files=@{'desktop.json'='{"Width":1000,"Favorites":["comfyui"]}';'settings.json'='{"SchemaVersion":1}';'launch-options.json'='{"koboldcpp":{"Mode":1,"Preset":"A"}}'}
 foreach($name in $files.Keys){[IO.File]::WriteAllText("$dir/$name",$files[$name])}
 foreach($pair in @('shells:ShellCatalog','engines:EngineCatalog','generation:GenerationCatalog','modules:AddonCatalog')){
  $name,$type=$pair.Split(':')
  $data=$a.GetType("AIControlPanel.Services.$type").GetMethod('Defaults').Invoke($null,@())
  $data.Save("$dir/$name.json")
 }
 [IO.File]::WriteAllText("$dir/models.json",'{"Folders":[],"Selected":{},"Tasks":{}}')
 [IO.File]::WriteAllText("$dir/tasks.json",'{"Slots":{},"Undo":null}')
 # Restore only the requested files and check undo behavior.
 $id=$m.Backup()
 if($m.Verify($id).Files.Count -ne 9){throw 'file list'}
 [IO.File]::WriteAllText("$dir/desktop.json",'{"Width":1234}')
 [IO.File]::WriteAllText("$dir/user.json",'keep')
 $locked=[IO.File]::Open("$dir/launch-options.json",'Open','Read','Read')
 try { Assert-Refused {$m.Restore($id)} } finally { $locked.Dispose() }
 if([IO.File]::ReadAllText("$dir/desktop.json") -ne '{"Width":1234}'){throw 'partial restore'}
 $m.Restore($id)
 foreach($name in $files.Keys){if([IO.File]::ReadAllText("$dir/$name") -ne $files[$name]){throw $name}}
 $before=$m.History() | Where-Object Id -like '*-before-*' | Select-Object -First 1
 $m.Restore($before.Id)
 if([IO.File]::ReadAllText("$dir/desktop.json") -ne '{"Width":1234}'){throw 'undo'}
 [IO.File]::AppendAllText("$store/panel/$id",' ')
 Assert-Refused {$m.Restore($id)}
 Assert-Refused {$m.Restore('../settings.json')}
 [IO.File]::WriteAllText("$dir/settings.json",'{"SchemaVersion":999}')
 Assert-Refused {$m.Backup()}
 $old="$dir/desktop.json.$([guid]::NewGuid().ToString('N')).tmp"
 $recent="$dir/tasks.json.$([guid]::NewGuid().ToString('N')).tmp"
 foreach($path in $old,$recent,$m.Cache,"$dir/other.tmp","$dir/desktop.json.bak"){[IO.File]::WriteAllText($path,'keep')}
 [IO.File]::SetLastWriteTimeUtc($old,[datetime]::UtcNow.AddDays(-2))
 # Compare the cleanup preview with the files actually removed.
 $preview=$m.Preview()
 if($preview.Count -ne 2){throw 'preview'}
 [IO.File]::AppendAllText($m.Cache,'changed')
 Assert-Refused {$m.Clean($preview)}
 $m.Clean($m.Preview())
 if($m.Preview().Count){throw 'cleanup'}
 foreach($path in $recent,"$dir/other.tmp","$dir/desktop.json.bak","$dir/user.json"){
  if([IO.File]::ReadAllText($path) -ne 'keep'){throw $path}
 }
 $folder=[IO.Directory]::CreateDirectory("$store/kobold-20261220-015000-123456")
 [IO.File]::WriteAllText("$folder/state.json",'{"key":"kobold","old":"1","new":"2"}')
 if(!($m.History() | Where-Object CanRollback)){throw 'history'}
 [IO.File]::WriteAllText("$folder/restored",'')
 if($m.History() | Where-Object CanRollback){throw 'spent'}
 $page=[AIControlPanel.UpdatesWindow]::new([Action[string]]{param($msg)})
 $flags=[Reflection.BindingFlags]'Instance,NonPublic'
 $page.GetType().GetField('_maintenance',$flags).SetValue($page,$m)
 $m.CacheVersions([Text.Encoding]::UTF8.GetBytes('[{"Id":"api","Name":"test","Installed":"Не найден","Local":"1","Target":"2","Ready":true,"Rollback":true}]'))
 foreach($method in 'CacheClick','HistoryClick'){
  $null=$page.GetType().GetMethod($method,$flags).Invoke($page,@($page,$null))
 }
 $grid=$page.FindName('Table')
 $grid.SelectedIndex=0
 $page.Measure([Windows.Size]::new(956,580))
 $page.Arrange([Windows.Rect]::new(0,0,956,580))
 $page.UpdateLayout()
 if($grid.Items.Count -ne 1 -or $page.FindName('Update').IsEnabled -or $page.FindName('Rollback').IsEnabled -or $page.FindName('Create').Visibility -eq 'Visible'){throw 'cache actions'}
 if($page.FindName('Copies').Items.Count -lt 2 -or $grid.ActualHeight -lt 120){throw 'history layout'}
 $w=[AIControlPanel.MainWindow]::new()
 $settings=$w.GetType().GetField('_settingsStore',$flags).GetValue($w)
 $settings.GetType().GetField('<FilePath>k__BackingField',$flags).SetValue($settings,"$dir/settings.json")
 $w.GetType().GetField('_canSaveDesktop',$flags).SetValue($w,$true)
 $w.GetType().GetField('_restored',$flags).SetValue($w,$true)
 $cancel=[ComponentModel.CancelEventArgs]::new()
 $null=$w.GetType().GetMethod('Window_Closing',$flags).Invoke($w,@($w,$cancel))
 if($cancel.Cancel -or [IO.File]::ReadAllText("$dir/desktop.json") -ne '{"Width":1234}' -or [IO.File]::ReadAllText("$dir/launch-options.json") -ne $files['launch-options.json']){throw 'close overwrote restored data'}
 'PASS partial restore, offline cache, history UI, close after restore'
 'PASS nine settings, undo, corruption, compatibility, cleanup, history'
} finally {
 $full=[IO.Path]::GetFullPath($dir)
 if([IO.Path]::GetDirectoryName($full) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and [IO.Path]::GetFileName($full).StartsWith('RuunMaintenance-')){
  Remove-Item -LiteralPath $full -Recurse -Force
 }
}

