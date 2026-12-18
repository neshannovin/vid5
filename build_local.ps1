# Local build: needs the .NET 8 SDK; Inno Setup 6 is optional (for Setup.exe).
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$dest = "src/BatchVideoStudio/ffmpeg"
if (-not (Test-Path "$dest/ffmpeg.exe")) {
    Write-Host "Downloading FFmpeg..."
    $ProgressPreference = "SilentlyContinue"
    Invoke-WebRequest "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl-shared.zip" -OutFile ffmpeg.zip
    Expand-Archive ffmpeg.zip -DestinationPath ffmpeg_tmp -Force
    $root = Get-ChildItem ffmpeg_tmp -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item "$($root.FullName)/bin/*" $dest -Recurse -Force
    Remove-Item "$dest/ffplay.exe" -ErrorAction SilentlyContinue
    if (Test-Path "$($root.FullName)/LICENSE.txt") { Copy-Item "$($root.FullName)/LICENSE.txt" "$dest/LICENSE.txt" }
    Remove-Item ffmpeg.zip, ffmpeg_tmp -Recurse -Force
}

dotnet publish src/BatchVideoStudio/BatchVideoStudio.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o publish
Write-Host "App: publish\BatchVideoStudio.exe"

$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (Test-Path $iscc) {
    & $iscc installer/BatchVideoStudio.iss
    Write-Host "Installer: dist\"
} else {
    Write-Host "Inno Setup 6 not found: skipped Setup.exe (the app in 'publish' works as is)."
}
