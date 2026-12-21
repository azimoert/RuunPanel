# Use explicit file lists so local configuration stays outside the release.
# Verify the published payload before creating the binary and source distributions.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$bin=Join-Path $root $Build
$version=([xml](Get-Content -Raw (Join-Path $root AIControlPanel.csproj))).Project.PropertyGroup.Version
if($version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or (Get-Item (Join-Path $bin AIControlPanel.exe)).VersionInfo.FileVersion -ne $version){throw 'Build version mismatch'}
$revision=([xml](Get-Content -Raw (Join-Path $root AIControlPanel.csproj))).Project.PropertyGroup.InformationalVersion
if($revision -match ('^'+[regex]::Escape($version)+'-r[0-9]+$')){
 if((Get-Item (Join-Path $bin AIControlPanel.exe)).VersionInfo.ProductVersion.Split('+')[0] -ne $revision){throw 'Build revision mismatch'}
 $version=$revision
}
# Reject mixed builds even when the file version was not bumped after a documentation edit.
$dll=Join-Path $bin app/AIControlPanel.dll
$assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll))
$numeric=([xml](Get-Content -Raw (Join-Path $root AIControlPanel.csproj))).Project.PropertyGroup.Version
# Reject stale candidate labels and unrelated parent repository hashes in both binaries.
foreach($file in 'AIControlPanel.exe','app/AIControlPanel.dll'){
 if((Get-Item (Join-Path $bin $file)).VersionInfo.ProductVersion -cne $revision.Replace('$(Version)',$numeric)){throw "Unexpected product version in $file"}
}
if($assembly.GetName().Version.ToString() -ne $numeric -or (Get-Item $dll).VersionInfo.FileVersion -ne $numeric){throw 'DLL version mismatch'}
if($revision -and (Get-Item $dll).VersionInfo.ProductVersion.Split('+')[0] -ne $revision.Replace('$(Version)',$numeric)){throw 'Build channel mismatch'}
foreach($pair in @{'Ruun.English'='English.tsv';'Ruun.Versions'='VERSIONS.md';'Ruun.License'='LICENSE'}.GetEnumerator()){
 $stream=$assembly.GetManifestResourceStream($pair.Key)
 if(!$stream){throw "Missing resource $($pair.Key)"}
 try{$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}finally{$stream.Dispose()}
 if($hash -ne (Get-FileHash -LiteralPath (Join-Path $root $pair.Value)).Hash){throw "Stale resource $($pair.Value)"}
}
if((Get-FileHash (Join-Path $root maintenance.py)).Hash -ne (Get-FileHash (Join-Path $bin app/maintenance.py)).Hash){throw 'Stale maintenance.py'}
if((Get-Content (Join-Path $root VERSIONS.md)|Where-Object { $_ -like '## *' }|Select-Object -First 1) -notlike "## $version *"){throw 'Version history mismatch'}
$dist=[IO.Directory]::CreateDirectory((Join-Path $root dist)).FullName
# Copy an explicitly selected file under its portable entry name.
function Add-ArchiveFile($file,$name){
 $item=Get-Item -LiteralPath $file
 if($item.LinkType){throw "Unexpected link $name"}
 $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$item.FullName,$name)
}
# Encode generated content directly into a ZIP entry.
function Add-ArchiveText($name,$text){
 $writer=[IO.StreamWriter]::new($archive.CreateEntry($name).Open())
 try{$writer.Write($text)}finally{$writer.Dispose()}
}
# Process both distributions with the same version and shared resources.
foreach($kind in 'win-x64','source'){
 $target=Join-Path $dist "RuunPanel-$version-$kind.zip"
 $temp=$target+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
 $archive=[IO.Compression.ZipFile]::Open($temp,'Create')
 try {
  $readme=Join-Path $root PORTABLE.md
  if(!(Test-Path -LiteralPath $readme)){$readme=Join-Path $root README.md}
  # Source files stay at project level; installed guides live together under docs.
  $docs=if($kind -eq 'win-x64'){'docs/'}else{''}
  $runtime=if($kind -eq 'win-x64'){'app/'}else{''}
  if($docs){
   Add-ArchiveText 'docs/README.md' ([IO.File]::ReadAllText($readme).Replace('](Languages/','](../Languages/'))
  }else{Add-ArchiveFile $readme 'README.md'}
  # Only an unpacked source ZIP keeps the public history at its root.
  $history=Join-Path $root 'public/CHANGELOG.md'
  if(!(Test-Path -LiteralPath $history) -and !(Test-Path (Join-Path $root PORTABLE.md))){
   $history=Join-Path $root CHANGELOG.md
  }
  if((Get-Content -LiteralPath $history -First 1) -cne '# Ruun Panel release history'){throw 'Public history required'}
  Add-ArchiveFile $history ($docs+'CHANGELOG.md')
  foreach($doc in 'LICENSE','VERSIONS.md'){Add-ArchiveFile (Join-Path $root $doc) ($docs+$doc)}
  Add-ArchiveText ($runtime+'ruun.portable') 'Ruun Panel portable'
  # Export only the shipped catalog. Personal language files stay outside release archives.
  $strings=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
  foreach($line in Get-Content -Encoding utf8 -LiteralPath (Join-Path $root English.tsv)){
   if(!$line){continue}
   $pair=$line.Split([char]9,2)
   $strings.Add($pair[0].Replace('\n',"`n"),$pair[1].Replace('\n',"`n"))
  }
  $template=[ordered]@{name='English';strings=$strings}
  Add-ArchiveText 'Languages/template.json' ($template|ConvertTo-Json -Depth 4)
  Add-ArchiveFile (Join-Path $root 'Languages/README.md') 'Languages/README.md'
  if($kind -eq 'win-x64'){
   foreach($file in 'AIControlPanel.exe','app/AIControlPanel.dll','app/AIControlPanel.runtimeconfig.json','app/AIControlPanel.deps.json','app/maintenance.py'){
    Add-ArchiveFile (Join-Path $bin $file) $file
   }
  }else{
   foreach($file in 'AIControlPanel.csproj','English.tsv','app.manifest','Assets/RuunPanel.ico','Assets/RuunPanel.png','maintenance.py','Pack-Portable.ps1','Test-Release.ps1','Test-Stability.ps1'){
    Add-ArchiveFile (Join-Path $root $file) $file
   }
   foreach($pattern in '*.cs','*.xaml','Models/*.cs','Services/*.cs','tests/*.ps1','tests/*.py'){
    foreach($file in Get-ChildItem -Path (Join-Path $root $pattern) -File){
     Add-ArchiveFile $file.FullName ([IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/'))
    }
   }
   Add-ArchiveText '.gitignore' (@('bin/','obj/','dist/','publish*/','config/','logs/','history/','reports/','cache/','downloads/','backups/','AI/','integrations/','tools/','.vs/','.env*','*.json','*.bak','*.ruunconfig','recovery.pending*','*.tmp','*.user','*.log','*.zip','__pycache__/') -join [Environment]::NewLine)
  }
 }finally{$archive.Dispose()}
 [IO.File]::Move($temp,$target,$true)
 Get-FileHash -LiteralPath $target -Algorithm SHA256
}

& (Join-Path $root Test-Release.ps1) -Version $version -WriteChecksums
