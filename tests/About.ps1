# Exercise the help pages through their WPF controls.
# Verify offline content and navigation without opening a browser.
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
$e=[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent)
$w.GetType().GetMethod('HandleShortcut',$f).Invoke($w,@($w,$e,[Windows.Input.Key]::F1,[Windows.Input.ModifierKeys]::None,$false))
$cards=$w.FindName('AboutCards').Children
if(!$e.Handled -or !$w.FindName('ResourcesTab').IsChecked -or $cards.Count -lt 5){throw 'F1'}
# Switch help sections through the tab button.
function Select-InfoTab($i){
 $w.FindName('AboutTabs').Children[$i].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
}
# Check project links and history search independently of the license page.
Select-InfoTab 1
$links=$w.FindName('LinkList').Children
if($links.Count -lt 20 -or @($links|Where-Object ToolTip -NotLike 'https://*').Count){throw 'links'}
$w.FindName('AboutQuery').Text='meilisearch'
if(@($links|Where-Object Visibility -eq Visible).Count -ne 1){throw 'link search'}
Select-InfoTab 2
$v=$a.GetName().Version.ToString()
if($cards.Count -lt 36 -or !$cards[0].Tag.StartsWith($v) -or !$w.FindName('AboutVersion').Text.Contains($v)){throw 'versions'}
$w.FindName('AboutQuery').Text='0.6.2.2'
if(@($cards|Where-Object Visibility -eq Visible).Count -ne 1){throw 'search'}
Select-InfoTab 3
$license=$cards[1].Text
if($license -notmatch '2026 azimoert' -or $license -ne (Get-Content "$PSScriptRoot/../LICENSE" -Raw).Trim()){throw 'license'}
Select-InfoTab 0
if($w.FindName('AboutQuery').Text){throw 'reset'}
'PASS F1, links, version history, filters, license'
