param(
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][ValidateSet('win-x64', 'osx-arm64')][string]$RuntimeIdentifier
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$assetsPath = Join-Path $project 'desktop/OscForge.Desktop/obj/project.assets.json'
$assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
$destination = Join-Path $PublishDir 'licenses'

function Get-PackageDir([string]$Name) {
    $entry = @($assets.libraries.GetEnumerator() | Where-Object { ($_.Key -split '/')[0] -ieq $Name })
    if ($entry.Count -eq 1 -and $entry[0].Value.path) {
        $relative = $entry[0].Value.path
    } else {
        $download = @($assets.project.frameworks.Values.downloadDependencies | Where-Object { $_.name -ieq $Name })
        if ($download.Count -ne 1 -or $download[0].version -notmatch '^\[([^,]+), \1\]$') {
            throw "No exact restored version for $Name in $assetsPath."
        }
        $relative = "$($Name.ToLowerInvariant())/$($Matches[1])"
    }
    foreach ($folder in $assets.packageFolders.Keys) {
        $path = Join-Path $folder $relative
        if (Test-Path -LiteralPath $path -PathType Container) { return $path }
    }
    throw "Restored package $relative was not found."
}

function Copy-PackageNotices([string]$Name, [string[]]$Files) {
    $package = Get-PackageDir $Name
    $output = Join-Path $destination $Name
    [IO.Directory]::CreateDirectory($output) | Out-Null
    foreach ($file in $Files) {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $output
    }
}

function Copy-UpstreamNotices([string]$Name, [string]$Repository, [string[]]$Files) {
    $package = Get-PackageDir $Name
    $manifest = Join-Path $package "$($Name.ToLowerInvariant()).nuspec"
    $metadata = ([xml](Get-Content -LiteralPath $manifest -Raw)).package.metadata
    $commit = $metadata.repository.commit
    if ($commit -notmatch '^[0-9a-f]{40}$') {
        throw "No source commit for $Name in $manifest."
    }
    $output = Join-Path $destination $Name
    [IO.Directory]::CreateDirectory($output) | Out-Null
    foreach ($file in $Files) {
        Invoke-WebRequest -Uri "https://raw.githubusercontent.com/$Repository/$commit/$file" `
            -TimeoutSec 30 -OutFile (Join-Path $output $file)
    }
}

[IO.Directory]::CreateDirectory($destination) | Out-Null
foreach ($file in 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
    Copy-Item -LiteralPath (Join-Path $project $file) -Destination $PublishDir
}
$firmwareLicenses = Join-Path $project '.pio/build/seeed_xiao_esp32c3/firmware-package/licenses/firmware'
Copy-Item -LiteralPath $firmwareLicenses -Destination $destination -Recurse -Force

Copy-UpstreamNotices 'Avalonia' 'AvaloniaUI/Avalonia' @('licence.md', 'NOTICE.md')
Copy-UpstreamNotices 'Google.Protobuf' 'protocolbuffers/protobuf' @('LICENSE')
Copy-UpstreamNotices 'MeaMod.DNS' 'MeaMod/MeaMod.DNS' @('LICENSE')
Copy-UpstreamNotices 'MicroCom.Runtime' 'kekekeks/MicroCom' @('LICENSE')
Copy-UpstreamNotices 'Tmds.DBus.Protocol' 'tmds/Tmds.DBus' @('COPYING')
Copy-PackageNotices 'CommunityToolkit.Mvvm' @('License.md', 'ThirdPartyNotices.txt')
Copy-PackageNotices "Microsoft.NETCore.App.Runtime.NativeAOT.$RuntimeIdentifier" @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
Copy-PackageNotices 'System.IO.Ports' @('THIRD-PARTY-NOTICES.TXT')
$native = if ($RuntimeIdentifier -eq 'win-x64') { 'Win32' } else { 'macOS' }
foreach ($library in 'HarfBuzzSharp', 'SkiaSharp') {
    Copy-PackageNotices $library @('LICENSE.txt')
    Copy-PackageNotices "$library.NativeAssets.$native" @('LICENSE.txt', 'THIRD-PARTY-NOTICES.txt')
}
if ($RuntimeIdentifier -eq 'win-x64') {
    Copy-PackageNotices 'Avalonia.Angle.Windows.Natives' @('LICENSE')
} else {
    Copy-PackageNotices 'runtime.osx-arm64.runtime.native.System.IO.Ports' @('THIRD-PARTY-NOTICES.TXT')
}
