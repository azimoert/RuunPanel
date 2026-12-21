# Exercise discovery and setup choices with sample installations.
# Run the setup UI and download verifier with temporary fixtures only.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
$discovery=$a.GetType('AIControlPanel.Services.ProfileDiscovery')
$type=$a.GetType('AIControlPanel.Services.SetupRelease')
$pkg=$a.GetType('AIControlPanel.Services.SetupPackage')::Catalog[0]
$token=[Threading.CancellationToken]::None
$dir=[IO.Directory]::CreateTempSubdirectory('RuunSetup-')
$root=$dir.FullName
# Distinguish validation failures from successful execution.
function Assert-Rejection([scriptblock]$Test,[string]$pattern){
 try{& $Test}catch{if($_.Exception.GetBaseException().Message -match $pattern){return};throw}
 throw "Expected rejection: $pattern"
}
# Trigger the same routed event as a user click.
function Invoke-Click($Name){
 $form.FindName($Name).RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
}
# Wait for discovery to finish before checking results.
function Wait-Scan {
 $frame=[Windows.Threading.DispatcherFrame]::new()
 $timer=[Windows.Threading.DispatcherTimer]::new()
 $timer.Interval=[timespan]::FromMilliseconds(25)
 $watch=[Diagnostics.Stopwatch]::StartNew()
 $timer.Add_Tick({if($form.FindName('WizardNext').IsEnabled -or $watch.Elapsed.TotalSeconds -gt 8){$frame.Continue=$false}})
 $timer.Start()
 [Windows.Threading.Dispatcher]::PushFrame($frame)
 $timer.Stop()
 if(!$form.FindName('WizardNext').IsEnabled){throw 'scan timed out'}
}
try {
 $cfg=Join-Path $root 'settings.json'
 # Distinguish initial setup from an intentional return to the wizard.
 $desktop=Join-Path $root 'desktop.json'
 if(!$discovery::FirstRun($cfg,$desktop)){throw 'first run'}
 [IO.File]::WriteAllText($desktop,'{}')
 if($discovery::FirstRun($cfg,$desktop)){throw 'repeat'}
 $fixture=Join-Path $root 'Мои утилиты'
 foreach($name in 'KoboldCpp\koboldcpp.exe','ComfyUI\main.py','python_embeded\python.exe','Models\LLM\demo.gguf','LibreChat\docker-compose.yml','omniroute\compose.yaml','docker.exe'){
  $p=Join-Path $fixture $name
  $null=[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($p))
  [IO.File]::WriteAllText($p,'test')
 }
 $current=[AIControlPanel.Services.AppSettings]::CreateDefaults()
 # Compare detected installations with incomplete projects.
 $rows=$discovery::Scan($current,$fixture)
 foreach($key in 'KoboldExecutable','ComfyRoot','ComfyPython','QwenModel','OmniRouteDirectory','DockerExecutable'){
  if(!(($rows | Where-Object Key -eq $key).Options -like "$fixture*")){throw "missing $key"}
 }
 if(($rows | Where-Object Key -eq LibreChatDirectory).Options -like "$fixture*"){throw 'incomplete project'}
 [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
 $form=[AIControlPanel.SettingsWindow]::new($current,$cfg)
 $form.GetType().GetMethod('BeginSetup',$f).Invoke($form,@($true))
 Wait-Scan
 if($form.FindName('Wizard').Visibility -ne 'Visible'){throw 'welcome'}
 Invoke-Click WizardExit
 $form.FindName('KoboldExecutablePath').Text='unsaved'
 Invoke-Click ProfileSetup
 Wait-Scan
 $form.GetType().GetField('_scanRoot',$f).SetValue($form,$fixture)
 Invoke-Click Rescan
 Wait-Scan
 $picks=$form.GetType().GetField('_picks',$f).GetValue($form)
 $picks['ComfyRoot'].Item2.SelectedItem=Join-Path $fixture 'ComfyUI'
 $picks['ComfyRoot'].Item1.IsChecked=$true
 Invoke-Click WizardNext
 if($form.FindName('PackageList').Items.Count -ne 5 -or $form.FindName('GetRelease').IsEnabled){throw 'network default'}
 Invoke-Click WizardBack
 Invoke-Click WizardNext
 Invoke-Click WizardNext
 if($form.FindName('ComfyRootPath').Text -ne (Join-Path $fixture 'ComfyUI') -or $form.FindName('KoboldExecutablePath').Text -ne 'unsaved' -or [IO.File]::Exists($cfg)){throw 'selection or implicit save'}
 Invoke-Click ProfileSetup
 Wait-Scan
 Invoke-Click WizardExit
 if($form.FindName('PathEditor').Visibility -ne 'Visible' -or $form.FindName('KoboldExecutablePath').Text -ne 'unsaved'){throw 'manual exit'}

 # A mixed installation can be staged directly without querying GitHub or writing configuration.
 Invoke-Click ProfileSetup
 Wait-Scan
 $select=$form.GetType().GetMethod('SelectExisting',$f)
 $manual=Join-Path $fixture 'Custom tools\server.exe'
 $null=[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($manual))
 [IO.File]::WriteAllText($manual,'fixture')
 $select.Invoke($form,@('KoboldExecutable',[string]$manual))
 $select.Invoke($form,@('ComfyRoot',[string]$fixture))
 Assert-Rejection {$select.Invoke($form,@('QwenModel',[string]$manual))} 'тип'
 Assert-Rejection {$select.Invoke($form,@('LibreChatDirectory',[string](Join-Path $fixture 'LibreChat')))} 'override'
 $select.Invoke($form,@('QwenModel',[string](Join-Path $fixture 'Models\LLM\demo.gguf')))
 if($picks['ComfyPython'].Item1.IsChecked -or $picks['ComfyPython'].Item2.SelectedItem -ne (Join-Path $fixture 'python_embeded\python.exe')){throw 'comfy python suggestion'}
 $picks['ComfyPython'].Item1.IsChecked=$true
 Invoke-Click Rescan
 Wait-Scan
 $picks['QwenModel'].Item1.IsChecked=$false
 Invoke-Click LocalReview
 if($form.FindName('KoboldExecutablePath').Text -ne $manual -or $form.FindName('ComfyPythonPath').Text -ne (Join-Path $fixture 'python_embeded\python.exe') -or $form.FindName('QwenModelPath').Text -ne $current.QwenModel -or $form.FindName('PathEditor').Visibility -ne 'Visible' -or [IO.File]::Exists($cfg)){throw 'manual review'}
 $w=[AIControlPanel.MainWindow]::new()
 $w.GetType().GetField('_session',$f).GetValue($w).Dispose()
 $w.FindName('Paths').IsChecked=$true
 $editor=$w.FindName('SettingsHost').Content
 $targets=$editor.FindName('ExistingProfile').Items
 $stage=$w.GetType().GetMethod('StageExistingProfile',$f)
 foreach($case in @('ollama EngineHost ollama.exe','anything ShellHost AnythingLLM.exe')){
  $id,$panel,$name=$case.Split(' ')
  $targetProfile=$targets | Where-Object Id -eq $id | Select-Object -First 1
  if(!$targetProfile){continue}
  $file=Join-Path $fixture $name
  [IO.File]::WriteAllText($file,'test')
  $stage.Invoke($w,@($targetProfile.psobject.BaseObject,[string]$file))
  $page=$w.FindName($panel).Content
  if($page.FindName('Location').Text -ne $file -or $page.FindName('Profiles').SelectedItem.Id -ne $id){throw 'wrong editor'}
  Assert-Rejection {$stage.Invoke($w,@($targetProfile.psobject.BaseObject,[string]$file))} 'правки'
  $w.FindName('Paths').IsChecked=$true
  if($w.FindName('SettingsHost').Content -ne $editor){throw 'lost editor'}
 }
 'PASS manual paths, partial selection, existing profiles and draft guards'

 # Stream fixtures block synchronously, so release the UI dispatcher context first.
 [Threading.SynchronizationContext]::SetSynchronizationContext($null)
 # Check downloaded assets with local fixtures.
 $bytes=[Text.Encoding]::UTF8.GetBytes('verified')
 $sha=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
 $url="https://github.com/$($pkg.Repo)/releases/download/v1.2/$($pkg.File)"
 $json=@{tag_name='v1.2';draft=$false;prerelease=$false;assets=@(@{name=$pkg.File;size=$bytes.Length;digest="sha256:$sha";browser_download_url=$url})}|ConvertTo-Json -Depth 5
 $item=$type::Parse($pkg,$json)
 Assert-Rejection {$type::Parse($pkg,$json.Replace('github.com','other.invalid'))} 'источник'
 Assert-Rejection {$type::Parse($pkg,$json.Replace($sha,'broken'))} 'SHA-256'
 Assert-Rejection {$type::Parse($pkg,$json.Replace('v1.2','../x'))} 'релиза'
 $allowed=$type.GetMethod('Allowed',$static)
 foreach($uri in 'http://github.com/a','https://github.com.example.com/a','https://127.0.0.1/a'){
  if($allowed.Invoke($null,@([uri]$uri))){throw 'redirect'}
 }
 $target=Join-Path $root 'payload.bin'
 # Persist sample data for the next load.
 function Save-Fixture([byte[]]$data,$ct=$token){
  $stream=[IO.MemoryStream]::new($data)
  try{$null=$type.GetMethod('SaveAsync',$f).Invoke($item,@($stream,[string]$target,$null,$ct)).GetAwaiter().GetResult()}
  finally{$stream.Dispose()}
 }
 Assert-Rejection {Save-Fixture ([byte[]]::new($bytes.Length))} 'SHA-256'
 Assert-Rejection {Save-Fixture ([byte[]]::new(1))} 'размер'
 Assert-Rejection {Save-Fixture ([byte[]]::new(16))} 'размер'
 $cts=[Threading.CancellationTokenSource]::new()
 $cts.Cancel()
 Assert-Rejection {Save-Fixture $bytes $cts.Token} 'cancel|отмен'
 $cts.Dispose()
 if([IO.File]::Exists($target) -or [IO.Directory]::GetFiles($root,'*.part').Length){throw 'partial file'}
 Save-Fixture $bytes
 Assert-Rejection {Save-Fixture $bytes} 'уже существует'
 if((Get-FileHash $target).Hash -ne $sha){throw 'checksum'}
 'PASS first run, reentry, selective changes, offline discovery, release validation, partials, cancellation, checksum, overwrite refusal'
}finally{
 if($dir.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $dir.Name.StartsWith('RuunSetup-')){
  Remove-Item -LiteralPath $dir.FullName -Recurse -Force
 }
}
