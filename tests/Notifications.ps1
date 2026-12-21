# Check how events reach the notification center.
# Exercise the session feed and navigation without starting external services.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$w=[AIControlPanel.MainWindow]::new()
$w.GetType().GetField('_session',$f).GetValue($w).Dispose()
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($w.Dispatcher))
# Call an internal method without changing its visibility.
function Invoke-Private($target,$name,[object[]]$values=@()){ $target.GetType().GetMethod($name,$f).Invoke($target,$values) }
# Raise the control event through the WPF event system.
function Click-Panel($b){$b.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))}
$box=$w.FindName('Inbox')
$feed=$box.GetType().GetProperty('Feed',$f).GetValue($box)
$type=$a.GetType('AIControlPanel.Services.Operation')
# Create a controlled operation for tracking state changes.
function New-TestOperation { [Activator]::CreateInstance($type,[object[]]@('demo','sensitive prompt')) }
$op=New-TestOperation
$op.State='Ошибка'
$op.Detail='real reason'
$op.Finished=[DateTime]::UtcNow
Invoke-Private $w Track @($op)
Invoke-Private $w NotifyOperation @($op)
# Check deduplication and filtering before navigating from events.
$feed.Complete($op,$false)
if($feed.Unread -ne 1 -or ($feed.Filter(0,'')|ConvertTo-Json) -match 'sensitive|real reason' -or $feed.Filter(2,'DEMO').Length -ne 1){throw 'privacy or duplicate'}
Click-Panel $w.FindName('SideNotices')
$box.FindName('Query').Text='absent'
if($box.FindName('Items').Items.Count){throw 'filter'}
$box.FindName('Query').Text=''
$b=[Windows.Controls.Button]::new()
$b.DataContext=$box.FindName('Items').Items[0]
$busy=$w.GetType().GetField('_actionInProgress',$f)
$busy.SetValue($w,$true)
Invoke-Private $box Go @($b,$null)
if(!$feed.Unread -or !$box.FindName('Hint').Text){throw 'busy'}
$busy.SetValue($w,$false)
Invoke-Private $box Go @($b,$null)
$page=$w.FindName('OperationsHost').Content
if($page.FindName('Rows').SelectedItem -ne $op -or $page.FindName('Detail').Text -notmatch 'real reason' -or $feed.Unread){throw 'error route'}
$page.FindName('Search').Text='hidden'
$next=New-TestOperation
$next.State='Готово'
$next.File=[IO.Path]::Combine([IO.Path]::GetTempPath(),[IO.Path]::GetRandomFileName())
Invoke-Private $w Track @($next)
Invoke-Private $w NotifyOperation @($next)
Click-Panel $w.FindName('SideNotices')
$box.FindName('Mode').SelectedIndex=3
$b.DataContext=$box.FindName('Items').Items[0]
# Check retention and removal of acknowledged entries.
Invoke-Private $box Go @($b,$null)
if($page.FindName('Rows').SelectedItem -ne $next){throw 'missing output'}
1..105 | ForEach-Object { $feed.Complete((New-TestOperation),$false) }
if($feed.Total -ne 100){throw 'limit'}
Click-Panel $w.FindName('SideNotices')
Click-Panel $box.FindName('ReadAll')
Click-Panel $box.FindName('Clear')
if($feed.Total){throw 'clear'}
Invoke-Private $w CloseInbox
$dir=[IO.Directory]::CreateTempSubdirectory('RuunPin-')
try {
 $store=$w.GetType().GetField('_settingsStore',$f).GetValue($w)
 $store.GetType().GetField('<FilePath>k__BackingField',$f).SetValue($store,"$($dir.FullName)/settings.json")
 Invoke-Private $w ConfigureDesktop
 $w.FindName('MonitorTab').IsChecked=$true
 $charts=$w.FindName('MonitorHost').Content.FindName('Charts')
 $card=$charts.Children[3]
 $pin=$card.Child.Children[0].Children[0]
 Click-Panel $pin
 $saved=Get-Content "$($dir.FullName)/desktop.json" -Raw | ConvertFrom-Json
 if($charts.Children[0] -ne $card -or $saved.PinnedCharts -notcontains $pin.Tag){throw 'pin'}
 Click-Panel $pin
 if($charts.Children[3] -ne $card){throw 'unpin'}
} finally {
 foreach($file in 'desktop.json','desktop.json.bak'){[IO.File]::Delete([IO.Path]::Combine($dir.FullName,$file))}
 $dir.Delete()
}
'Notifications OK' 
