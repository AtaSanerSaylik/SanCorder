<#
.SYNOPSIS
  Builds SanCorder and its installer.

.EXAMPLE
  .\build.ps1                  # Surumler\v<version>\SanCorder-Setup-<version>.exe
  .\build.ps1 -Version 0.2.0   # stamp a different version
  .\build.ps1 -DepsOnly        # only fetch FFmpeg (enough for `dotnet run`)
#>
param(
    [string]$Version,
    [string]$OutDir,
    [switch]$DepsOnly
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot

# FFmpeg is pinned: capture relies on its gfxcapture filter and hardware encoders.
$FFmpegVersion = '9.1'
# SHA-256 of bin\ffmpeg.exe in that build. The download is checked against it, so a changed or tampered
# archive stops the build instead of ending up inside the installer.
$FFmpegSha256 = 'ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07'
$FFmpegUrls = @(
    "https://github.com/GyanD/codexffmpeg/releases/download/$FFmpegVersion/ffmpeg-$FFmpegVersion-essentials_build.zip",
    "https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-$FFmpegVersion-essentials_build.zip"
)

function Step($text) { Write-Host "-> $text" -ForegroundColor DarkCyan }

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed ($LASTEXITCODE)" }
}

# --------------------------------------------------------------- FFmpeg
$depsDir = Join-Path $root "_deps\ffmpeg"
$ffDir = Join-Path $depsDir "ffmpeg-$FFmpegVersion-essentials_build"
$ffExe = Join-Path $ffDir "bin\ffmpeg.exe"
if (-not (Test-Path $ffExe)) {
    Step "Downloading FFmpeg $FFmpegVersion"
    New-Item -ItemType Directory -Force $depsDir | Out-Null
    $zip = Join-Path $depsDir "ffmpeg.zip"
    $ok = $false
    foreach ($u in $FFmpegUrls) {
        try { Invoke-WebRequest -Uri $u -OutFile $zip -UseBasicParsing; $ok = $true; break }
        catch { Write-Warning "$u : $($_.Exception.Message)" }
    }
    if (-not $ok) { throw "Could not download FFmpeg." }
    Expand-Archive -Path $zip -DestinationPath $depsDir -Force
    Remove-Item $zip
    if (-not (Test-Path $ffExe)) { throw "ffmpeg.exe not found after extracting." }
}
$got = (Get-FileHash $ffExe -Algorithm SHA256).Hash
if ($got -ne $FFmpegSha256) {
    throw "ffmpeg.exe does not match the pinned SHA-256 (got $got). Delete _deps and run again; if it persists, do not ship this build."
}
if ($DepsOnly) { Step "FFmpeg ready: $ffExe"; return }

# --------------------------------------------------------------- version
$appProj = Join-Path $root "src\SanCorder\SanCorder.csproj"
$setupProj = Join-Path $root "src\SanCorder.Setup\SanCorder.Setup.csproj"
if (-not $Version) {
    $Version = ([xml](Get-Content $appProj -Raw)).Project.PropertyGroup |
        ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
}
if (-not $OutDir) { $OutDir = Join-Path $root "Surumler\v$Version" }
$work = Join-Path $root "artifacts"
$app = Join-Path $work "app"
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $app, $OutDir | Out-Null

# --------------------------------------------------------------- app
Step "Publishing SanCorder $Version (self-contained, win-x64)"
# Every "-x:y" argument is quoted: PowerShell 7 splits unquoted ones when they are passed on through @args.
Invoke-Dotnet publish $appProj -c Release -r win-x64 --self-contained true `
    "-p:Version=$Version" "-p:DebugType=none" "-p:IncludeSourceRevisionInInformationalVersion=false" `
    -o $app --nologo "-v:minimal"

Copy-Item $ffExe $app
$lic = New-Item -ItemType Directory -Force (Join-Path $app "licenses")
Copy-Item (Join-Path $root "LICENSE") (Join-Path $lic "SanCorder-LICENSE.txt")
Copy-Item (Join-Path $root "THIRD_PARTY_NOTICES.md") (Join-Path $lic "THIRD_PARTY_NOTICES.md")
Copy-Item (Join-Path $ffDir "LICENSE") (Join-Path $lic "FFmpeg-LICENSE.txt")
Copy-Item (Join-Path $ffDir "README.txt") (Join-Path $lic "FFmpeg-README.txt")

# --------------------------------------------------------------- uninstaller
Step "Building uninstaller"
$un = Join-Path $work "uninstaller"
Invoke-Dotnet build $setupProj -c Release "-p:Version=$Version" --no-incremental -o $un --nologo "-v:minimal"
Copy-Item (Join-Path $un "SanCorder.Setup.exe") (Join-Path $app "Uninstall SanCorder.exe")

# --------------------------------------------------------------- payload
Step "Packing payload"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$payload = Join-Path $work "payload.zip"
$fs = [System.IO.File]::Open($payload, 'Create')
$archive = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $base = (Resolve-Path $app).Path.TrimEnd('\') + '\'
    foreach ($f in Get-ChildItem $app -Recurse -File) {
        $name = $f.FullName.Substring($base.Length).Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $name, [System.IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $archive.Dispose(); $fs.Dispose() }

# --------------------------------------------------------------- setup
Step "Building installer"
$st = Join-Path $work "setup"
Invoke-Dotnet build $setupProj -c Release "-p:Version=$Version" "-p:Payload=$payload" --no-incremental -o $st --nologo "-v:minimal"
$setup = Join-Path $OutDir "SanCorder-Setup-$Version.exe"
Copy-Item (Join-Path $st "SanCorder.Setup.exe") $setup -Force

$mb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Step "Done: $setup ($mb MB)"
