# Compare shared resources, build numbers and translation keys across distributions.
# Check ZIPs without executing the packaged application or extracting untrusted paths.
param([string]$Version, [string]$Directory=(Join-Path $PSScriptRoot dist),[switch]$WriteChecksums)
$ErrorActionPreference='Stop'
if(!$Version){$Version=([xml](Get-Content -Raw (Join-Path $PSScriptRoot AIControlPanel.csproj))).Project.PropertyGroup.Version}
if($Version -notmatch '^\d+\.\d+\.\d+\.\d+(-r\d+)?$'){throw 'Invalid version'}
$base="RuunPanel-$Version"
$common=@('README.md','CHANGELOG.md','LICENSE','VERSIONS.md','ruun.portable','Languages/README.md','Languages/template.json','maintenance.py')
# Enforce the one-file root and keep validation of older flat releases available.
$nested=([version]($Version -split '-')[0]).Revision -ge 43
$binary=if($nested){
 @('AIControlPanel.exe','app/AIControlPanel.dll','app/AIControlPanel.runtimeconfig.json','app/AIControlPanel.deps.json','app/maintenance.py','app/ruun.portable','docs/README.md','docs/CHANGELOG.md','docs/LICENSE','docs/VERSIONS.md','Languages/README.md','Languages/template.json')
}else{$common+@('AIControlPanel.exe','AIControlPanel.dll','AIControlPanel.runtimeconfig.json','AIControlPanel.deps.json')}
$source=$common+@('AIControlPanel.csproj','Assets/RuunPanel.ico','Assets/RuunPanel.png','app.manifest','.gitignore','English.tsv','Pack-Portable.ps1','Test-Release.ps1','Test-Stability.ps1','App.xaml','MainWindow.xaml.cs','tests/LanguagePacks.ps1','tests/Offline.py','tests/Fixtures.py','tests/Focus.ps1')
$checks=@()
$shared=@{}
# Process both distributions with the same version and shared resources.
foreach($kind in 'win-x64','source'){
 $name="$base-$kind.zip"
 $path=Join-Path $Directory $name
 $checks+=((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()+"  "+$name)
 $zip=[IO.Compression.ZipFile]::OpenRead($path)
 try{
  $histories=@{}
  $expected=if($kind -eq 'win-x64'){$binary}else{$source}
  $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
  # Reject unexpected paths and malformed entries before reading text.
  foreach($entry in $zip.Entries){
   $n=$entry.FullName
   if(!$seen.Add($n) -or $entry.Length -lt 1 -or $entry.Length -gt 32MB){throw "Duplicate or invalid entry $n"}
   if($n -cnotin $expected -and ($kind -eq 'win-x64' -or $n -cnotmatch '^((Models/|Services/)?[\w.-]+\.cs|[\w.-]+\.xaml|tests/[\w.-]+\.(py|ps1))$')){throw "Unexpected file $n"}
   $stream=$entry.Open()
   $memory=[IO.MemoryStream]::new()
   try{
    $stream.CopyTo($memory)
    if($entry.Length -ne $memory.Length){throw "Truncated file $n"}
    $bytes=$memory.ToArray()
   }finally{$stream.Dispose();$memory.Dispose()}
   # Compare matching resources under their logical names after checking exact ZIP paths.
   $inDocs=$n -ceq 'docs/README.md'
   if($kind -eq 'win-x64' -and $nested){$n=$n -creplace '^(docs|app)/',''}
   if($inDocs){
    $bytes=[Text.Encoding]::UTF8.GetBytes([Text.Encoding]::UTF8.GetString($bytes).Replace('](../Languages/','](Languages/'))
   }
   if($n -in $common){
    $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    if($shared.ContainsKey($n) -and $shared[$n] -ne $digest){throw "Different copies of $n"}
    $shared[$n]=$digest
   }
   if($n -match '\.(dll|exe|ico|png)$'){continue}
   $text=[Text.UTF8Encoding]::new($false,$true).GetString($bytes).TrimStart([char]0xfeff)
   if($text -match '(?i)[a-z]:[\\/]+AI[\\/]+CODEX[\\/]+control-panel|[a-z]:[\\/]+Users[\\/]+[a-z0-9._-]+[\\/]|(?:ghp_|github_pat_|sk-)[a-z0-9_-]{24,}'){throw "Review private data in $n"}
   # Compare the complete timeline, including the review that produced no binary.
   if($n -in 'VERSIONS.md','CHANGELOG.md'){
    $rows=[regex]::Matches($text,'(?m)^## (\d+\.\d+\.\d+\.\d+) · .+')
    $histories[$n]=($rows | ForEach-Object {$_.Groups[1].Value}) -join ','
    $serial=([version]$Version).Revision
    foreach($row in $rows){
     $id=$row.Groups[1].Value
     if($id -eq '0.9.6.0'){continue}
     if(([version]$id).Revision -ne $serial -or $serial -lt 1){throw "Unexpected build number $id in $n"}
     $serial--
    }
    if($serial -ne 0){throw "Incomplete build history in $n"}
   }
   if($n -eq 'VERSIONS.md' -and ($text -split '\r?\n'|Where-Object {$_ -like '## *'}|Select-Object -First 1) -notlike "## $Version *"){throw 'History mismatch'}
   if($n -eq 'Languages/template.json'){$template=($text|ConvertFrom-Json -AsHashtable).strings}
   if($n -eq 'English.tsv'){$catalog=$text}
   if($n -eq 'README.md'){
    foreach($link in [regex]::Matches($text,'\]\(([^)]+)\)')){
     $url=$link.Groups[1].Value.Split('#')[0]
     if($inDocs -and $url -and $url -notmatch '^(https://|Languages/)'){$url='docs/'+$url}
     if($url -and $url -notmatch '^https://' -and $url -cnotin $zip.Entries.FullName){throw "Invalid README link $url"}
    }
   }
  }
  foreach($n in $expected){if(!$seen.Contains($n)){throw "Missing $n"}}
  if($histories["VERSIONS.md"] -ne $histories["CHANGELOG.md"]){throw "History mismatch between languages"}
  "PASS $kind · $($seen.Count) files"
 }finally{$zip.Dispose()}
}
$count=0
# Match each template entry against the English source catalog.
foreach($line in $catalog -split '\r?\n'){
 if(!$line){continue}
 $pair=$line.Split([char]9,2)
 if($template[$pair[0]] -cne $pair[1]){throw 'Translation template mismatch'}
 $count++
}
if(!$count -or $template.Count -ne $count){throw 'Translation count mismatch'}
# Bind the checksum manifest to both finished ZIP files.
$manifest=Join-Path $Directory "$base.sha256"
if($WriteChecksums){[IO.File]::WriteAllLines($manifest,[string[]]$checks,[Text.Encoding]::ASCII)}
if([IO.File]::ReadAllText($manifest).ReplaceLineEndings().TrimEnd() -cne ($checks -join [Environment]::NewLine)){throw 'SHA-256 mismatch'}
"PASS SHA-256 · $count translations"
