# Observe an isolated dashboard over time. Each sample records process counters and the presence
# of the dashboard search box. This is a desktop soak test, not a model or service benchmark.
param(
    [string]$Build='publish-portable',
    [ValidateRange(1,1440)][int]$Minutes=30
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if(Get-Process AIControlPanel -ErrorAction SilentlyContinue){throw 'Close the existing panel before testing.'}
$source=Resolve-Path -LiteralPath (Join-Path $PSScriptRoot $Build)
$root=[IO.Directory]::CreateTempSubdirectory('RuunSoak-').FullName
$csv=Join-Path $root 'samples.csv'
"Test directory: $root"

# Use only the published runtime files. Keep the profile and report for inspection.
$runtime=if(Test-Path (Join-Path $source 'app/AIControlPanel.dll')){'app'}else{'.'}
Copy-Item -LiteralPath (Join-Path $source AIControlPanel.exe) -Destination $root
$target=[IO.Directory]::CreateDirectory((Join-Path $root $runtime)).FullName
foreach($file in 'AIControlPanel.dll','AIControlPanel.deps.json','AIControlPanel.runtimeconfig.json','maintenance.py'){
    Copy-Item -LiteralPath (Join-Path (Join-Path $source $runtime) $file) -Destination $target
}
Set-Content -LiteralPath (Join-Path $target 'ruun.portable') -Value 'test'
$null=New-Item -ItemType Directory -Path (Join-Path $root 'config')
Set-Content -LiteralPath (Join-Path $root 'config/desktop.json') -Value '{"Width":1130,"Height":740,"InterfaceLanguage":"ru"}'
$exe=Join-Path $root 'AIControlPanel.exe'
$proc=Start-Process -FilePath $exe -WorkingDirectory $root -PassThru
try{
    # Bind automation to this process only. Do not send clicks or keys to other windows.
    $condition=[Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty,'ModuleQuery')
    $scope=[Windows.Automation.TreeScope]::Descendants
    $ready=$false
    for($i=0;$i -lt 100;$i++){
        Start-Sleep -Milliseconds 200
        $proc.Refresh()
        if($proc.HasExited){throw "Early exit: $($proc.ExitCode)"}
        # PowerShell treats IntPtr.Zero as truthy. Wait for a real top-level window.
        if($proc.MainWindowHandle -eq [IntPtr]::Zero){continue}
        $window=[Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
        if($window.FindFirst($scope,$condition)){$ready=$true;break}
    }
    if(!$ready){throw 'Dashboard not found'}

    # Use elapsed time rather than the sample count to allow for slow UI responses.
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $failures=0
    do{
        $proc.Refresh()
        if($proc.HasExited){throw "Unexpected exit: $($proc.ExitCode)"}
        $alive=$proc.Responding
        $dashboard=$alive -and [bool]$window.FindFirst($scope,$condition)
        if(!$dashboard){$failures++}
        [pscustomobject]@{
            Seconds=[math]::Round($timer.Elapsed.TotalSeconds,2)
            WorkingMiB=[math]::Round($proc.WorkingSet64/1MB,1)
            PrivateMiB=[math]::Round($proc.PrivateMemorySize64/1MB,1)
            CpuSeconds=$proc.TotalProcessorTime.TotalSeconds
            Handles=$proc.HandleCount
            Threads=$proc.Threads.Count
            Responding=$alive
            Dashboard=$dashboard
        }|Export-Csv -LiteralPath $csv -Append
        if($timer.Elapsed.TotalMinutes -ge $Minutes){break}
        Start-Sleep -Seconds 10
    }while($true)
    if($failures){throw "$failures samples without a responsive dashboard"}
}finally{
    # Close only the test process and report a timeout instead of forcing termination.
    if(!$proc.HasExited){
        # A failed startup probe may finish before the main handle becomes available.
        for($i=0;$i -lt 50 -and !$proc.HasExited;$i++){
            $proc.Refresh()
            if($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.CloseMainWindow()){break}
            Start-Sleep -Milliseconds 200
        }
        if(!$proc.WaitForExit(10000)){throw "Test window still running: $($proc.Id)"}
    }
}
if($proc.ExitCode){throw "Exit code $($proc.ExitCode)"}
"PASS $Minutes min, report: $csv"
