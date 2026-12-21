# Verify gallery tiles and linked dimensions.
# Exercise WPF templates and dimension linking without a ComfyUI installation.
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
$page=$a.GetType('AIControlPanel.GalleryPage').GetConstructors($f)[0].Invoke(@($w))
$rows=$page.FindName('Rows')
$tiles=$page.FindName('Tiles')
# Recalculate layout before reading control geometry.
function Update-Layout {
 $page.Measure([Windows.Size]::new(1080,680))
 $page.Arrange([Windows.Rect]::new(0,0,1080,680))
 $page.UpdateLayout()
}
1..6 | ForEach-Object { $null=$rows.Items.Add([pscustomobject]@{Title="Test $_";Caption='PNG';Kind='PNG';Summary='test';FilePath='';Thumb=$null}) }
Update-Layout
# Compare positions to verify dependency ordering.
function Get-Position($index){
 # Compare tile and list modes.
 $rows.ItemContainerGenerator.ContainerFromIndex($index).TranslatePoint([Windows.Point]::new(0,0),$rows)
}
if((Get-Position 1).X -le (Get-Position 0).X){throw 'grid'}
$tiles.IsChecked=$false
Update-Layout
if((Get-Position 1).Y -le (Get-Position 0).Y){throw 'list'}
$static=[Reflection.BindingFlags]'Static,NonPublic'
$buildFields=$a.GetType('AIControlPanel.GenerationPage').GetMethod('BuildFields',$static)
$fields=$a.GetType('AIControlPanel.Services.GenerationParameters').GetMethod('Describe',$static)
$graph=[Text.Json.Nodes.JsonNode]::Parse('{"1":{"class_type":"EmptyLatentImage","inputs":{"width":1280,"height":720}}}')
$params=$fields.Invoke($null,(,$graph))
$panel=$page.FindName('EditFields')
$controls=[Activator]::CreateInstance($buildFields.GetParameters()[3].ParameterType)
$callback=[Management.Automation.LanguagePrimitives]::ConvertTo({},$buildFields.GetParameters()[4].ParameterType)
$buildFields.Invoke($null,@($panel,$params,[Collections.Generic.Dictionary[string,string]]::new(),$controls,$callback))
$x=$controls[$params[0]]
$y=$controls[$params[1]]
# Check dimension rounding and repeated edits with aspect locking enabled.
$link=$panel.Children[2]
$link.IsChecked=$true
$x.Text='640'
if($y.Text -ne '360'){throw 'width'}
$y.Text='720'
if($x.Text -ne '1280'){throw 'height'}
$x.Text='1000'
if($y.Text -ne '560'){throw 'rounding'}
$x.Text='640'
if($y.Text -ne '360'){throw 'drift'}
$link.IsChecked=$false
$x.Text='1280'
if($y.Text -ne '360'){throw 'unlock'}
'PASS grid, list, aspect lock, rounding, unlock'
