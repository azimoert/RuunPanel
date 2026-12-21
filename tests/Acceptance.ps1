# Reproduce issues found during live acceptance.
# Regress empty executable paths and exercise WPF scaling without changing Windows settings.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
if($a.GetType('AIControlPanel.Services.ProcessTreeController')::IsExecutableRunning('')){throw 'empty path'}
$w=[AIControlPanel.MainWindow]::new()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
# Exercise each scale factor before testing image decoding.
$w.GetType().GetField('_session',$f).GetValue($w).Dispose()
$w.FindName('ResourcesTab').IsChecked=$true
foreach($scale in 1.0,1.25,1.5,2.0){
 [Windows.Media.VisualTreeHelper]::SetRootDpi($w.Content,[Windows.DpiScale]::new($scale,$scale))
 $w.Content.Measure([Windows.Size]::new(956,670))
 $w.Content.Arrange([Windows.Rect]::new(0,0,956,670))
 $w.Content.UpdateLayout()
 $tabs=$w.FindName('AboutTabs')
 if([Windows.Media.VisualTreeHelper]::GetDpi($tabs).DpiScaleX -ne $scale){throw "scale $scale"}
 foreach($b in $tabs.Children){
  $pos=$b.TranslatePoint([Windows.Point]::new(0,0),$tabs)
  if($pos.X+$b.ActualWidth -gt $tabs.ActualWidth+1 -or $b.ActualHeight -le 0){throw "tab $scale"}
 }
 if($w.FindName('AboutScroll').ActualHeight -lt 100){throw "scroll $scale"}
}
# Decode a small portrait at both preview sizes and confirm that the file is released.
$path=[IO.Path]::GetTempFileName()
try {
 $bitmap=[Windows.Media.Imaging.BitmapSource]::Create(64,256,96,96,[Windows.Media.PixelFormats]::Bgra32,$null,[byte[]]::new(65536),256)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
 $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
 $stream=[IO.File]::Create($path)
 try{$encoder.Save($stream)}finally{$stream.Dispose()}
 $decode=$a.GetType('AIControlPanel.GalleryPage').GetMethod('Decode',[Reflection.BindingFlags]'Static,NonPublic')
 $small=$decode.Invoke($null,@($path,128))
 $large=$decode.Invoke($null,@($path,2048))
 if($small.PixelWidth -ne 32 -or $small.PixelHeight -ne 128 -or $large.PixelWidth -ne 64 -or $large.PixelHeight -ne 256){throw 'decode'}
}finally{[IO.File]::Delete($path)}
'PASS empty executable, WPF layout 100/125/150/200%, preview bounds' 
