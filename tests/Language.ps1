# Check the built-in language catalog against the actual interface.
# Load real templates without starting dashboard polling or writing to the working profile.
param([string]$Build='publish-portable')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
# Load the requested build into this isolated test process.
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../$Build/AIControlPanel.dll"))
$app=[AIControlPanel.App]::new()
$app.InitializeComponent()
$f=[Reflection.BindingFlags]'Instance,NonPublic'
$lang=$a.GetType('AIControlPanel.UiLanguage')
$static=[Reflection.BindingFlags]'Static,NonPublic'
$select=$lang.GetMethod('Select',$static)
# Keep all XAML captions and embedded release notes covered by the same catalog.
$catalog=$lang.GetField('EnglishText',$static).GetValue($null)
foreach($entry in $catalog.GetEnumerator()){
 if(!$entry.Value.Trim() -or $entry.Value -match '[а-яё]|/no_think'){throw "invalid translation $($entry.Key)"}
}
foreach($file in Get-ChildItem "$PSScriptRoot/../*.xaml"){
 $xml=[xml](Get-Content $file.FullName -Raw)
 foreach($node in $xml.SelectNodes('//@* | //text()')){
  $value=$node.Value.Trim()
  if($value -match '[а-яё]' -and !$value.StartsWith('{') -and !$catalog.ContainsKey($value)){throw "missing $value"}
 }
}
foreach($line in Get-Content "$PSScriptRoot/../VERSIONS.md"){
 $value=$line -replace '^## ',''
 if($value -match '[а-яё]' -and !$catalog.ContainsKey($value)){throw "version $value"}
}
# Call an internal method without changing its visibility.
function Invoke-Private($target,$name,[object[]]$arguments=@()){
 $target.GetType().GetMethod($name,$f).Invoke($target,$arguments)
}
# Allow WPF to process pending work before assertions.
function Update-Frame {
 $hostWindow.UpdateLayout()
 $hostWindow.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
}
$dir=[IO.Directory]::CreateTempSubdirectory("RuunLanguage-")
$w=[AIControlPanel.MainWindow]::new()
$w.GetType().GetField('_session',$f).GetValue($w).Dispose()
$store=$w.GetType().GetField('_settingsStore',$f).GetValue($w)
$store.GetType().GetField('<FilePath>k__BackingField',$f).SetValue($store,"$($dir.FullName)/settings.json")
$hostWindow=[Windows.Window]::new()
$hostWindow.Width=1310
$hostWindow.Height=810
$hostWindow.Opacity=0
$hostWindow.ShowActivated=$false
$hostWindow.ShowInTaskbar=$false
try {
 Invoke-Private $w ConfigureDesktop
 $body=$w.Content
 $w.Content=$null
 $hostWindow.Content=$body
 $hostWindow.Show()
 Update-Frame
 $w.FindName('GenerationTab').IsChecked=$true
 Update-Frame
 $page=$w.FindName('GenerationHost').Content
 $page.FindName('Prompt').Text='Остановить · Настройки'
 $jobs=$w.GetType().GetProperty('Jobs',$f).GetValue($w)
 $profile=$a.GetType('AIControlPanel.Services.GenerationCatalog')::Defaults().Active
 $job=[Activator]::CreateInstance($a.GetType('AIControlPanel.Services.GenerationJob'),[object[]]@('',[datetime]::UtcNow,$profile,'Остановить','','hash',[string[]]@(),'Принято'))
 $queued=$jobs.Enqueue($job)
 $jobs.Pause('Тест')
 $w.FindName('Paths').IsChecked=$true
 Update-Frame
 $form=$w.FindName('SettingsHost').Content
 # Check default language selection and preserve literal user input.
 $combo=$form.FindName('InterfaceLanguage')
 if($combo.SelectedIndex -ne 0){throw 'legacy default'}
 $combo.SelectedIndex=1
 Update-Frame
 $nav=$w.FindName('Paths')
 $raw='Остановить · Настройки'
 $confirm=$lang.GetMethod('ConfirmRepeat',$static).Invoke($null,@('MOSS',$raw,'',''))
 if(!$confirm.Contains($raw) -or !$confirm.StartsWith('Queue')){throw 'literal prompt'}
 # A narrow desktop defers WPF translation until the drawer is first displayed.
 if(!$w.FindName('Sidebar').IsVisible){
  if($w.FindName('TopNotices').Content -ne 'Notifications'){throw 'compact notifications'}
  Invoke-Private $w ToggleNavigation @($w,[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
  Update-Frame
 }
 if(!$w.FindName('Sidebar').IsVisible){throw 'navigation hidden'}
 $w.FindName('SideNotices').Content='Уведомления · 2'
 if($w.FindName('SideNotices').Content -ne 'Notifications · 2'){throw 'dynamic updates'}
 $profile=$form.FindName('ProfileSetup')

 # Exercise changes to live controls after switching languages.
 if($nav.Content -ne 'Settings' -or $profile.Content -ne 'Set up profile'){throw "English $($nav.Content) $($profile.Content)"}
 if(!$jobs.Paused -or @($jobs.Waiting)[0] -ne $queued -or $queued.Query -ne 'Остановить'){throw 'queue changed'}
 $desktop="$($dir.FullName)/desktop.json"
 if((Get-Content $desktop -Raw|ConvertFrom-Json).InterfaceLanguage -ne 'en'){throw 'persist'}
 Invoke-Private $w OpenFinder @($w,[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 $w.FindName('FinderQuery').Text='notifications'
 Update-Frame
 if(!$w.FindName('Matches').Items.Count){throw 'English finder'}
 Invoke-Private $w CancelFinder @($w,[Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 $w.FindName('ResourcesTab').IsChecked=$true
 Update-Frame
 $w.FindName('AboutQuery').Text='first'
 Update-Frame
 if(!@($w.FindName('AboutCards').Children|Where-Object Visibility -eq Visible).Count){throw 'English help search'}
 $w.FindName('Paths').IsChecked=$true
 Update-Frame
 $w.FindName('SettingsHost').Content.FindName('InterfaceLanguage').SelectedIndex=0
 Update-Frame
 if($nav.Content -ne 'Настройки' -or $page.FindName('Prompt').Text -ne 'Остановить · Настройки'){throw 'round trip'}
 if((Get-Content $desktop -Raw|ConvertFrom-Json).InterfaceLanguage -ne 'ru'){throw 'persist RU'}
 'PASS RU/EN, templates, preference, help, paused queue, pending prompt'
}finally{
 $select.Invoke($null,@('ru'))
 $hostWindow.Close()
 foreach($name in 'desktop.json','desktop.json.bak'){[IO.File]::Delete([IO.Path]::Combine($dir.FullName,$name))}
 $dir.Delete()
}
