# Check how generation requests survive editing and reopening.
# Exercise editor state and disk recovery without contacting ComfyUI.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$w=[AIControlPanel.MainWindow]::new()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$w.GetType().GetField('_session',$f).GetValue($w).Dispose()
$w.FindName('GenerationTab').IsChecked=$true
$page=$w.FindName('GenerationHost').Content
$pending=$w.GetType().GetProperty('PendingEdits',$f)
$prompt=$page.FindName('Prompt')
# Compare the current editor with its last submitted input.
$ref=$page.FindName('Reference')
if($pending.GetValue($w)){throw 'initial'}
$prompt.Text='draft'
if(!$pending.GetValue($w)){throw 'draft'}
$inputPair=[ValueTuple[string,string]]::new('draft','')
$page.GetType().GetField('submittedInput',$f).SetValue($page,$inputPair)
if($pending.GetValue($w)){throw 'submitted'}
$prompt.Text='edited'
if(!$pending.GetValue($w)){throw 'edited'}
$prompt.Text=''
$ref.Text='input.png'
if(!$pending.GetValue($w)){throw 'reference'}
$ref.Text=''
if($pending.GetValue($w)){throw 'empty'}

# Reopen saved state and check the queue before resuming.
$draft=$a.GetType('AIControlPanel.Services.GenerationDraft')
$saved=$a.GetType('AIControlPanel.Services.SavedJob')
$queue=$a.GetType('AIControlPanel.Services.OperationQueue')
$profile=$a.GetType('AIControlPanel.Services.GenerationCatalog')::Defaults().Active
$job=[Activator]::CreateInstance($a.GetType('AIControlPanel.Services.GenerationJob'),[object[]]@('',[datetime]::UtcNow,$profile,'test','','hash',[string[]]@(),'Принято'))
$items=[array]::CreateInstance($saved,2)
foreach($i in 0,1){$items[$i]=[Activator]::CreateInstance($saved,[object[]]@([guid]::NewGuid(),$job))}
$dir=[IO.Directory]::CreateTempSubdirectory('RuunDraft-')
$path=Join-Path $dir.FullName 'draft.json'
try {
 $data=[Activator]::CreateInstance($draft,[object[]]@(1,'moss','пример','image.png',$items))
 $data.Save($path,[guid[]]@())
 $copy=$draft::Read($path)
 if($copy.Prompt -ne 'пример' -or $copy.Reference -ne 'image.png'){throw 'read'}
 # A mismatched workflow must pause before any network call or disk claim.
 $live=$w.GetType().GetProperty('Jobs',$f).GetValue($w)
 $null=$live.Restore($copy,$path)
 $live.Resume()
 $null=$page.GetType().GetMethod('PumpAsync',$f).Invoke($page,@()).GetAwaiter().GetResult()
 if(!$live.Paused -or $draft::Read($path).Waiting.Length -ne 2){throw 'workflow preflight'}
 $q=[Activator]::CreateInstance($queue)
 $other=[Activator]::CreateInstance($queue)
 $ops=$q.Restore($copy,$path)
 $null=$other.Restore($copy,$path)
 if(!$q.Paused -or $q.Start() -or $ops.Length -ne 2){throw 'auto'}
 $blocked=$false
 try{$null=$q.Restore($copy,$path)}catch{$blocked=$true}
 if(!$blocked){throw 'duplicate restore'}
 $guard=[IO.File]::Open($path+'.lock','Create','Write','None')
 try{
  $q.Resume()
  if($q.Start() -or !$q.Paused -or $draft::Read($path).Waiting.Length -ne 2){throw 'locked'}
 }finally{$guard.Dispose()}
 $q.Resume()
 if($q.Start() -ne $ops[0] -or $draft::Read($path).Waiting.Length -ne 1){throw 'claim'}
 $other.Resume()
 if($other.Start() -or !$other.Paused){throw 'replay'}
 if(!$q.Remove($ops[1]) -or $draft::Read($path).Waiting.Length){throw 'remove'}
 $items[1]=$items[0]
 $blocked=$false
 try{[Activator]::CreateInstance($draft,[object[]]@(1,'moss','bad','',$items)).Save($path,[guid[]]@())}catch{$blocked=$true}
 if(!$blocked -or $draft::Read($path).Prompt -ne 'пример'){throw 'invalid overwrite'}
 $draft::Delete($path,[guid[]]@())
 if([IO.File]::Exists($path)){throw 'delete'}
 'PASS editor, reference, paused restore, lock failure, competing queues, cancellation, duplicate IDs, atomic save'
}finally{
 foreach($file in $path,($path+'.lock')){[IO.File]::Delete($file)}
 $dir.Delete()
}
