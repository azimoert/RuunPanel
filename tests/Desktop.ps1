# Check desktop preferences and window behavior in a test host. Keep integration with Windows separate
# from the settings under test.

param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$dir=[IO.Directory]::CreateTempSubdirectory('RuunDesktop-').FullName
# Reach desktop integration code from the test window.
function Invoke-DesktopMethod($name,[object[]]$arguments=@()){
 $null=$w.GetType().GetMethod($name,$f).Invoke($w,$arguments)
}
# Construct a panel instance for this scenario.
function New-TestPanel {
 $w=[AIControlPanel.MainWindow]::new()
 $w.GetType().GetField('_session',$f).GetValue($w).Dispose()
 $store=$w.GetType().GetField('_settingsStore',$f).GetValue($w)
 $store.GetType().GetField('<FilePath>k__BackingField',$f).SetValue($store,"$dir/settings.json")
 Invoke-DesktopMethod ConfigureDesktop
 $w
}
try {
 $w=New-TestPanel
 $d=$w.FindName('Desk')
 Invoke-DesktopMethod SetDesktopMode @($true,$true,$false)
 $w.Width=545
 $w.Height=420
 $w.Content.Measure([Windows.Size]::new(484,310))
 $w.Content.Arrange([Windows.Rect]::new(0,0,484,310))
 $w.Content.UpdateLayout()
 $group=$w.Sections | Where-Object Controls -eq Visible | Select-Object -First 1
 $id=$group.Items[0].Id
 $size=$group.Items.Length
 # Check menu discovery and restoration of the selected view.
 $d.FindName('Query').Text=$id
 if(!$d.FindName('Rows').Items.Count -or !$d.FindName('Map').Text -or $d.FindName('Startup').IsEnabled){throw 'menu'}
 $d.FindName('Query').Text='absent_____'
 if($d.FindName('Rows').Items.Count){throw 'search'}
 Invoke-DesktopMethod MarkModule @($id,$true)
 Invoke-DesktopMethod MarkModule @($id,$false)
 $w=New-TestPanel
 $d=$w.FindName('Desk')
 if($w.Width -ne 545 -or $w.Height -ne 420 -or $d.Visibility -ne 'Visible' -or $w.Sections.DisplayItems.Id -contains $id){throw 'restore'}
 $restored=$w.Sections | Where-Object Controls -eq Visible | Select-Object -First 1
 if($restored.Items.Length -ne $size -or $restored.Items.Id -notcontains $id){throw 'group membership'}
 # Change favorites and visibility against the same set of modules.
 $d.FindName('Hidden').IsChecked=$true
 $d.FindName('Stars').IsChecked=$true
 Invoke-DesktopMethod RefreshDesktop
 if($d.FindName('Rows').Items.Count -ne 1){throw 'favorites'}
 Invoke-DesktopMethod MarkModule @($id,$false)
 if($w.Sections.DisplayItems.Id -notcontains $id){throw 'unhide'}
 Invoke-DesktopMethod SetDesktopMode @($false,$false,$false)
 if($w.MinWidth -le 500 -or $d.Visibility -ne 'Collapsed'){throw 'full'}
 'PASS desktop'
} finally {
 foreach($file in 'desktop.json','desktop.json.bak'){
  if(Test-Path -LiteralPath "$dir/$file"){Remove-Item -LiteralPath "$dir/$file"}
 }
 # Windows may briefly retain a pending delete. Never remove unknown files.
 for($attempt=0; $attempt -lt 4; $attempt++){
  try { [IO.Directory]::Delete($dir); break }
  catch [IO.IOException] {
   if($attempt -eq 3){throw}
   Start-Sleep -Milliseconds 150
  }
 }
}

