[CmdletBinding()]
param(
    [ValidateSet('x64','arm64')][string]$Architecture='x64',
    [string]$Version='0.3.6.0'
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'Use a four-part version.' }
Push-Location (Join-Path $PSScriptRoot '..')
$stage=$null
try {
    # A fresh directory prevents stale dependencies from entering the archive.
    $name="Barback-$Version-$Architecture-portable"
    $stage=Join-Path (Get-Location) "artifacts/portable/$name-$([guid]::NewGuid().ToString('N'))"
    New-Item $stage -ItemType Directory -Force | Out-Null
    foreach ($project in @('src/Barback.App','src/Barback.ConsoleHost')) {
        # English resources are embedded; the UI additionally supports simplified Chinese.
        & dotnet publish $project -c Release -r "win-$Architecture" --self-contained true -p:SatelliteResourceLanguages=zh-Hans -p:Platform=$Architecture -p:AppVersion=$Version -p:RestoreLockedMode=true -p:NuGetAudit=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -m:1 -o $stage
        if ($LASTEXITCODE) { throw "Portable publish failed: $project" }
    }
    Copy-Item packaging/Assets $stage -Recurse -Force
    $requiredFiles=@('Barback.App.exe','Barback.ConsoleHost.exe','Assets/Barback.ico','zh-Hans/Barback.App.resources.dll','coreclr.dll','hostfxr.dll')
    foreach ($required in $requiredFiles) {
        if (!(Test-Path (Join-Path $stage $required) -PathType Leaf)) { throw "Portable output is missing: $required" }
    }
    @"
Barback for Windows (self-contained portable)

Extract the entire ZIP into a folder, then launch Barback.App.exe as a standard user.
Keep Barback.ConsoleHost.exe, Assets and all DLLs alongside the application.
Includes the .NET runtime; no separate .NET runtime or MSIX installation is required.
Requires Windows 10 build 19041 or later, with the matching CPU architecture.
Includes English and simplified Chinese resources; other locales fall back to English.

Data is stored in %LOCALAPPDATA%\Barback. Export configuration from Settings to move it
to another PC. Secrets use Windows user DPAPI and must be entered again on another
PC/user account. Close the application and stop its tasks before replacing its files
for an upgrade.
"@ | Set-Content (Join-Path $stage 'README-portable.txt') -Encoding UTF8
    New-Item dist -ItemType Directory -Force | Out-Null
    $archive=Join-Path (Get-Location) "dist/$name.zip"
    if (Test-Path $archive) { Remove-Item $archive -Force }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -CompressionLevel Optimal
    $hash=(Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path $archive -Leaf)" | Set-Content "$archive.sha256" -Encoding ascii
    Write-Output "Portable archive: $archive"
    Write-Output "SHA256: $hash"
}
finally {
    if ($stage -and (Test-Path $stage)) { Remove-Item $stage -Recurse -Force }
    Pop-Location
}
