# Exercise process output after the launching host exits. A separate probe lets the test observe the
# lifetime of redirected streams.

param([string]$Build='publish-portable',[string]$Probe)
$ErrorActionPreference='Stop'
if($Probe){
    Add-Type -AssemblyName PresentationFramework
    # Load the requested build into this isolated test process.
    $a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
    $app=[Windows.Application]::new()
    $window=[Windows.Window]::new()
    $window.ShowInTaskbar=$false
    $window.ShowActivated=$false
    $window.Opacity=0
    $manager=[Activator]::CreateInstance($a.GetType('AIControlPanel.Services.StackManager'),$true)
    $launch=$manager.GetType().GetMethod('LaunchEngine',[Reflection.BindingFlags]'Instance,NonPublic')
    $code="import sys,time,pathlib; time.sleep(2); print(('out'+chr(10))*30000,flush=True); print(('err'+chr(10))*30000,file=sys.stderr,flush=True); pathlib.Path('result').write_text('ok')"
    $launch.Invoke($manager,@($false,(Get-Command python.exe).Source,[string[]]@('-B','-c',$code),$Probe,'test.log'))
    $window.Add_Loaded({$null=$window.Dispatcher.BeginInvoke([action]{$window.Close()})})
    $null=$app.Run($window)
    if(!$app.Dispatcher.HasShutdownFinished){throw 'dispatcher still active'}
    return
}
# Inspect output produced after the original host has returned.
$dir=[IO.Directory]::CreateTempSubdirectory('RuunOutput-').FullName
try {
    $info=[Diagnostics.ProcessStartInfo]::new((Get-Command pwsh.exe).Source)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    foreach($arg in '-NoProfile','-STA','-File',$PSCommandPath,'-Build',$Build,'-Probe',$dir){$info.ArgumentList.Add($arg)}
    $child=[Diagnostics.Process]::Start($info)
    if(!$child.WaitForExit(30000)){throw 'reader did not exit'}
    if($child.ExitCode -or !(Test-Path "$dir/result") -or (Get-Content "$dir/result") -ne 'ok'){throw 'output after return'}
    'PASS delayed stdout and stderr after WPF shutdown, reader exits'
} finally {
    if(Test-Path "$dir/result"){[IO.File]::Delete("$dir/result")}
    [IO.Directory]::Delete($dir)
}
