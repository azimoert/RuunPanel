# Verify dependency order for a group of frontend services.
# Run in a fresh PowerShell 7 process. Synthetic states only, no Docker commands.
param([string]$Build = 'publish-portable')
$ErrorActionPreference = 'Stop'
# Load the requested build into this isolated test process.
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$group = $assembly.GetType('AIControlPanel.Services.ShellGroup').GetField('LibreChat').GetValue($null)
$states = [Collections.Generic.Dictionary[string,string]]::new()
$services = @{}
$order = 'mongodb,meilisearch,vectordb,rag_api,api,admin-panel'
foreach ($key in ($order.Split(',') + 'stt-local')) {
    $services[$key] = @{}
    $states[$key] = 'exited'
}
# Compare planned frontend actions with the expected sequence.
function Test-ShellPlan([bool]$Start, [string]$Expected, [string]$Single = '', [string]$Blocked = '') {
    $config = @{services=$services} | ConvertTo-Json -Depth 8 -Compress
    try {
        $arguments = [object[]]@($Start,$config.psobject.BaseObject,$states,$null)
        if ($Single) { $arguments[3] = $Single }
        $actual = $group.GetType().GetMethod('Plan').Invoke($group,$arguments) -join ','
    } catch {
        if ($Blocked -and $_.Exception.GetBaseException().Message.Contains($Blocked)) { return }
        throw
    }
    if ($Blocked -or $actual -ne $Expected) { throw "Expected [$Expected] or block [$Blocked], received [$actual]" }
}
Test-ShellPlan $true $order
Test-ShellPlan $true $order 'admin-panel'
Test-ShellPlan $false ''
# Compare the planned order with the expected dependency sequence.
$states['stt-local'] = 'running'
$states['mongodb'] = 'running'
Test-ShellPlan $true 'meilisearch,vectordb,rag_api,api,admin-panel'
Test-ShellPlan $false 'mongodb'
foreach ($key in $order.Split(',')) { $states[$key] = 'running' }
Test-ShellPlan $true ''
Test-ShellPlan $false 'admin-panel,api,rag_api,vectordb,meilisearch,mongodb'
Test-ShellPlan $false '' 'vectordb' 'rag_api'
Test-ShellPlan $false '' 'api' 'admin-panel'
$services['stt-local'] = @{depends_on=@{mongodb=@{}}}
Test-ShellPlan $false '' '' 'stt-local'
$services['stt-local'] = @{}
$states['meilisearch']='restarting'
Test-ShellPlan $true '' '' 'meilisearch'
Test-ShellPlan $false 'admin-panel,api,rag_api,vectordb,meilisearch,mongodb'
$states['meilisearch']='running'
$states['mongodb'] = 'paused' 
Test-ShellPlan $true '' '' 'paused'
$null = $states.Remove('mongodb')
Test-ShellPlan $true '' '' 'mongodb'
$services['mongodb'] = @{depends_on=@{api=@{}}}
Test-ShellPlan $true '' '' 'Циклическая'
$services['mongodb'] = @{depends_on=@{'stt-local'=@{}}}
Test-ShellPlan $true '' '' 'stt-local'
'16 shell dependency tests passed'

