# Check configuration migration and recovery after partial failure.
# Run all writes against isolated profiles, including a simulated interrupted commit.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$t=$a.GetType('AIControlPanel.Services.PanelMaintenance')
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$dir=[IO.Directory]::CreateTempSubdirectory("RuunTransfer-")
# Create isolated storage rooted at the fixture directory.
function New-Store($where){
 $null=[IO.Directory]::CreateDirectory($where)
 [Activator]::CreateInstance($t,[object[]]@([string]$where,[string]"$where/archive"))
}
# Require the expected refusal and propagate unrelated exceptions.
function Assert-Blocked([scriptblock]$action,[string]$message){
 try{& $action}catch{if($_.Exception.GetBaseException().Message -match $message){return};throw}
 throw "Accepted unexpected data: $message"
}
try {
 $from=Join-Path $dir.FullName 'Настройки А'
 $to=Join-Path $dir.FullName 'Настройки Б'
 $src=New-Store $from
 $dst=New-Store $to
 # Recover from malformed sections using factory definitions.
 $names=[string[]]@('settings.json','desktop.json','launch-options.json','models.json','modules.json','generation.json','shells.json','engines.json','tasks.json')
 foreach($name in $names){[IO.File]::WriteAllText("$from/$name",'{')}
 $defaults=$src.ForRepair($true)
 if($defaults.Source.Files.Count -ne 9){throw 'factory profiles'}
 $src.Commit($defaults,$names)
 if($src.ForRepair($false).Source.Files.Count -ne 0){throw 'bad defaults'}
 [IO.File]::WriteAllText("$from/desktop.json",'{"Width":1130}')
 [IO.File]::WriteAllText("$from/private.json",'private')
 [IO.File]::WriteAllText("$from/.env",'secret')
 $file="$from/test.ruunconfig"
 $out=$src.ForExport()
 $src.Export($out,$names,$file)
 Assert-Blocked {$src.Export($out,$names,$file)} 'exist|существ'
 [IO.File]::WriteAllText("$from/desktop.json",'{"Width":1131}')
 Assert-Blocked {$src.Export($out,$names,"$from/stale.ruunconfig")} 'изменились'
 # Inspect exported sections and relocated paths.
 $plan=$dst.ForImport($file)
 if($plan.Source.Files.Count -ne 9 -or $plan.Source.Files.ContainsKey('.env') -or $plan.Source.Files.ContainsKey('private.json')){throw 'allowlist'}
 $packet=Get-Content $file -Raw | ConvertFrom-Json
 $body=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($packet.Content)) | ConvertFrom-Json
 $encoded=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($body.Files.'settings.json'))
 if(!$encoded.Contains('@ai/') -or !$encoded.Contains('@integrations/')){throw "missing relocation markers"}
 $dst.Commit($plan,[string[]]@('desktop.json'))
 if($dst.Interrupted -or (Test-Path "$to/settings.json") -or (Get-Content "$to/desktop.json" -Raw | ConvertFrom-Json).Width -ne 1130){throw 'selection'}
 Assert-Blocked {$dst.Commit($plan,$names)} 'изменились'
 $dst.Commit($dst.ForImport($file),$names)
 $backup=$dst.Backup()
 [IO.File]::WriteAllText("$to/settings.json.bak",'{"SchemaVersion":1}')
 [IO.File]::WriteAllText("$to/settings.json",'{')
 [IO.File]::WriteAllText("$to/desktop.json",'broken')
 # Verify repair choices before simulating a failed commit.
 $repair=$dst.ForRepair($false)
 if($repair.Source.Files.Count -ne 2 -or $repair.Issues.Length -ne 2){throw 'repair count'}
 if(($repair.Issues -join ' ') -notmatch '\.bak' -or ($repair.Issues -join ' ') -notmatch 'стандартные'){throw 'fallback'}
 $dst.Commit($repair,[string[]]@('settings.json','desktop.json'))
 if((Get-Content "$to/settings.json" -Raw) -ne '{"SchemaVersion":1}' -or (Get-Content "$to/settings.json.bak" -Raw) -ne '{"SchemaVersion":1}'){throw 'bak clobbered'}
 $before=$dst.History() | Where-Object Id -like '*-before-*' | Select-Object -First 1
 $healthy=$dst.ForBackup($before.Id)
 if($healthy.Source.Files.Count -ne 7){throw 'partial recovery'}
 $back=$dst.ForBackup($backup)
 $pending=$t.GetMethod('Pack',$flags).Invoke($null,@($back.Source))
 [IO.File]::WriteAllBytes($dst.PendingPath,$pending)
 if(!$dst.Interrupted){throw 'no marker'}
 $dst.Commit($dst.ForPending(),$names)
 if($dst.Interrupted -or (Get-Content "$to/desktop.json" -Raw|ConvertFrom-Json).Width -ne 1130){throw 'resume'}
 [IO.File]::WriteAllText($dst.PendingPath,'broken')
 $dst.SetAside()
 if($dst.Interrupted -or !(Get-ChildItem "$to/*.skipped")){throw 'preserve marker'}

 # Recompute the public integrity field to exercise allowlist checks independently.
 $bad="$from/bad.ruunconfig"
 $packet.Sha256='invalid'
 [IO.File]::WriteAllText($bad,($packet|ConvertTo-Json))
 Assert-Blocked {$dst.ForImport($bad)} 'контрольная'
 $body.Files|Add-Member -NotePropertyName '../escape.json' -NotePropertyValue $body.Files.'desktop.json'
 $bytes=[Text.Encoding]::UTF8.GetBytes(($body|ConvertTo-Json -Depth 10))
 $packet.Sha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
 $packet.Content=[Convert]::ToBase64String($bytes)
 [IO.File]::WriteAllText($bad,($packet|ConvertTo-Json))
 Assert-Blocked {$dst.ForImport($bad)} 'состав'
 $exchange=$a.GetType('AIControlPanel.Services.PortableConfig').GetMethod('Exchange',$flags)
 Assert-Blocked {$exchange.Invoke($null,@('{"Workflow":"@ai/../escape"}',$true))} 'путь'
 $page=[AIControlPanel.UpdatesWindow]::new([Action[string]]{param($msg)})
 $f=[Reflection.BindingFlags]'Instance,NonPublic'
 $page.GetType().GetField('_maintenance',$f).SetValue($page,$dst)
 $page.GetType().GetMethod('TransferClick',$f).Invoke($page,@($page,$null))
 $view=$page.FindName('TransferHost').Content
 $view.GetType().GetMethod('ExportClick',$f).Invoke($view,@($page,$null))
 if(@($view.FindName('Rows').Children | Where-Object {$_ -is [Windows.Controls.CheckBox]}).Count -ne 9 -or $view.FindName('Apply').IsEnabled){throw 'preview'}
 $view.FindName('All').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 if(!$view.FindName('Apply').IsEnabled){throw 'selection UI'}
 $view.FindName('Leave').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 if($page.FindName('NormalUpdates').Visibility -ne 'Visible'){throw 'back'}
 'PASS nine sections, selection, stale data, integrity, local copies, fallback, pending recovery, paths and WPF'
}finally{
 if($dir.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $dir.Name.StartsWith('RuunTransfer-')){
  Remove-Item -LiteralPath $dir.FullName -Recurse -Force
 }
}
