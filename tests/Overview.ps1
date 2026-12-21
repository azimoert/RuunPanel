# Check dashboard rows and filters against sample module states. Exercise quick actions through the view.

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
# Drive dashboard behavior through the window's handlers.
function Invoke-Overview($method,$arguments=@()){
 $null=$w.GetType().GetMethod($method,$f).Invoke($w,$arguments)
}
# Arrange the dashboard for the target window size.
function Measure-Overview {
 $w.Content.Measure([Windows.Size]::new(956,670))
 $w.Content.Arrange([Windows.Rect]::new(0,0,956,670))
 $w.Content.UpdateLayout()
}
# Check visual resources before filtering module rows.
$icons=$w.FindName('Nav').Children | Where-Object {$_ -is [Windows.Controls.RadioButton]} | ForEach-Object {
 if([Windows.Media.Geometry]::Parse($_.Tag).Bounds.IsEmpty){throw $_.Name}
 $_.Tag
}
if(($icons | Sort-Object -Unique).Count -ne 15){throw 'icons'}
$desktop=$w.GetType().GetField('_desktop',$f).GetValue($w)
$desktop.Hidden.Clear()
$desktop.Favorites.Clear()
Invoke-Overview RebuildSections
$group=$w.Sections | Where-Object Controls -eq Visible | Select-Object -First 1
$m=$group.Items[0]
# Combine search and favorites with the displayed service state.
$m.Expanded=$true
$w.FindName('ModuleQuery').Text=$m.Id
if($w.Sections.DisplayItems.Id -notcontains $m.Id){throw 'search'}
$w.FindName('OnlyStars').IsChecked=$true
Invoke-Overview OverviewStar @([Windows.Controls.Button]@{DataContext=$m},$null)
Measure-Overview
if($w.Sections.DisplayItems.Count -ne 1 -or $w.Sections[0].Items.Length -ne $group.Items.Length -or !$m.Expanded){throw 'group or favorite'}
$w.FindName('OnlyIssues').IsChecked=$true
foreach($health in 'Offline','Warning','Online','Unknown'){
 $m.Update([AIControlPanel.Models.ModuleStatus]::new($m.Id,'Test','info',$health,'state','details',($health -eq 'Online'),$false,$false,$false))
 Invoke-Overview RebuildSections
 if(($w.Sections.Count -eq 1) -ne ($health -in 'Warning','Unknown')){throw $health}
 if(($m.StopVisibility -eq 'Visible') -ne ($health -eq 'Online')){throw 'action'}
}
Invoke-Overview ResetOverview @($w,$null)
Measure-Overview
if($w.Sections.DisplayItems.Count -ne $w.Modules.Count -or $m.Star -ne '★'){throw 'reset'}
'PASS icons, search, favorites, full group, issues, actions, reset'
