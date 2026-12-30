param([switch]$Test,[switch]$Package)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
  $v='26.06'
  $cache=Join-Path $PSScriptRoot '.cache'
  $engine=Join-Path $cache 'engine'
  New-Item -ItemType Directory -Force -Path $cache,'build','dist' | Out-Null
  function Confirm-FileHash($file,$sha) {
    if(!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $sha) {throw "Integrity check failed for $file"}
  }
  if(!(Test-Path -LiteralPath "$engine\7z.dll")){
    $sources=@{'7zr.exe'='e80db2dad715a6c5adabe292d31ed54e11f4e9b99ca349827b50573b175891bc'
      '7z2606-x64.exe'='9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec'}
    foreach($name in $sources.Keys){
      $out=Join-Path $cache $name
      if(!(Test-Path -LiteralPath $out)){Invoke-WebRequest "https://github.com/ip7z/7zip/releases/download/$v/$name" -OutFile $out -UseBasicParsing}
      Confirm-FileHash $out $sources[$name]
    }
    & "$cache/7zr.exe" x "$cache/7z2606-x64.exe" "-o$engine" -y '7z.exe' '7z.dll' 'License.txt' | Out-Null
    if($LASTEXITCODE){throw 'Could not unpack the official 7-Zip distribution'}
  }
  Confirm-FileHash "$engine\7z.exe" 'DC0493429FE28136FCB177A0E77C9875CBB3B0BFF5F2F8EEBA4DF302E98CEF76'
  Confirm-FileHash "$engine\7z.dll" '500DB9EB17F3C21B729BA41DD02ECFE1823DA05028C7E4BA129084CC74CC364E'
  Confirm-FileHash "$engine\License.txt" '519AC0A4BDED9C18EA02E0AFB71F663D8C47373BD9FACD3AC96A79F51D77765D'
  $framework="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
  $csc=Join-Path $framework 'csc.exe'
  $argsList=@('/nologo','/codepage:65001','/platform:x64','/optimize+','/r:System.Xaml.dll','/r:System.Security.dll','/r:System.IO.Compression.dll',
    '/r:System.IO.Compression.FileSystem.dll','/win32manifest:app.manifest','/resource:Window.xaml,Window.xaml',
    "/resource:$engine\7z.exe,7z.exe","/resource:$engine\7z.dll,7z.dll","/resource:$engine\License.txt,7zip-license.txt")
  foreach($lib in 'PresentationCore','PresentationFramework','WindowsBase'){$argsList+="/r:$framework\WPF\$lib.dll"}
  & $csc /nologo /out:build\Icon.exe tools\Icon.cs
  if($LASTEXITCODE){throw 'Icon compilation failed'}
  & .\build\Icon.exe
  if($LASTEXITCODE){throw 'Icon export failed'}
  $argsList+=@('/win32icon:build\Fragment.ico','/resource:build\Fragment.ico,Fragment.ico')
  foreach($layer in 'base','middle','lid') { $argsList+="/resource:assets\$layer.png,$layer.png" }
  if($Test){$argsList+=@('/target:exe','/out:build\Checks.exe','/main:Fragment.Checks','tests\Checks.cs','tests\WindowChecks.cs','tests\SaverChecks.cs')}
  else{$argsList+=@('/target:winexe','/out:dist\Fragment.exe')}
  $argsList+=Get-ChildItem -LiteralPath 'src' -Filter '*.cs'|ForEach-Object FullName
  & $csc @argsList
  if($LASTEXITCODE){throw 'Build failed'}
  if($Package -and !$Test){
    Copy-Item "$engine\License.txt" 'dist\7zip-license.txt' -Force
    Copy-Item -LiteralPath 'README.md' -Destination 'dist\README.md' -Force
    Compress-Archive -LiteralPath @('dist\Fragment.exe','dist\7zip-license.txt','dist\README.md') -DestinationPath 'dist\Fragment-Windows-x64.zip' -Force
    $sum = (Get-FileHash -LiteralPath 'dist\Fragment-Windows-x64.zip' -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sum  Fragment-Windows-x64.zip" | Set-Content -LiteralPath 'dist\SHA256SUMS.txt' -Encoding ascii
  }
} finally { Pop-Location }
