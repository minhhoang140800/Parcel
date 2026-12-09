param(
    [string]$Version = '',
    [string]$Message = '',
    [switch]$NoPush
)
$ErrorActionPreference = 'Stop'
$repo = 'minhhoang140800/Parcel'
$root = $PSScriptRoot
Set-Location -LiteralPath $root
$utf8 = [Text.UTF8Encoding]::new($false)

# 1. Determine target version (X.Y.Z)
$parcelCsPath = Join-Path $root 'Parcel.cs'
$parcelCs = [IO.File]::ReadAllText($parcelCsPath)
if ($parcelCs -notmatch 'AssemblyFileVersion\("(\d+\.\d+\.\d+)\.0"\)') {
    throw 'Could not read AssemblyFileVersion from Parcel.cs.'
}
$currentVer = $Matches[1]

$manifestJsonPath = Join-Path $root 'release\update.json'
$publishedVer = ''
if (Test-Path -LiteralPath $manifestJsonPath) {
    try {
        $prev = Get-Content -LiteralPath $manifestJsonPath -Raw | ConvertFrom-Json
        if ($prev.tag -match '^v(\d+\.\d+\.\d+)$') { $publishedVer = $Matches[1] }
    } catch {}
}

if ($Version) {
    $Version = $Version.Trim().TrimStart('v', 'V')
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version '$Version'. Expected X.Y.Z (e.g. 1.7.8)." }
} elseif ($publishedVer -and ([version]"$currentVer.0" -le [version]"$publishedVer.0")) {
    $parts = $currentVer.Split('.') | ForEach-Object { [int]$_ }
    $Version = "$($parts[0]).$($parts[1]).$($parts[2] + 1)"
    Write-Host "Auto-bumping version: $currentVer -> $Version" -ForegroundColor Cyan
} else {
    $Version = $currentVer
}

$tag = "v$Version"
Write-Host "==> Preparing Parcel $tag..." -ForegroundColor Cyan

# Sync version across Parcel.cs, extension/manifest.json, and README.md
$parcelCsUpdated = $parcelCs `
    -replace 'AssemblyVersion\("\d+\.\d+\.\d+\.0"\)', "AssemblyVersion(`"$Version.0`")" `
    -replace 'AssemblyFileVersion\("\d+\.\d+\.\d+\.0"\)', "AssemblyFileVersion(`"$Version.0`")"
if ($parcelCsUpdated -ne $parcelCs) { [IO.File]::WriteAllText($parcelCsPath, $parcelCsUpdated, $utf8) }

$extManifestPath = Join-Path $root 'extension\manifest.json'
$extManifest = [IO.File]::ReadAllText($extManifestPath)
$extUpdated = [Regex]::Replace($extManifest, '("version"\s*:\s*")\d+\.\d+\.\d+(")', "`${1}$Version`${2}", 1)
if ($extUpdated -ne $extManifest) { [IO.File]::WriteAllText($extManifestPath, $extUpdated, $utf8) }

$readmePath = Join-Path $root 'README.md'
if (Test-Path -LiteralPath $readmePath) {
    $readme = [IO.File]::ReadAllText($readmePath)
    $readmeUpdated = [Regex]::Replace($readme, '^# Parcel \d+\.\d+\.\d+', "# Parcel $Version")
    if ($readmeUpdated -ne $readme) { [IO.File]::WriteAllText($readmePath, $readmeUpdated, $utf8) }
}

# 2. Validate extension JS syntax if Node.js is installed
$node = (Get-Command node.exe -ErrorAction SilentlyContinue).Source
if ($node) {
    foreach ($js in Get-ChildItem -LiteralPath (Join-Path $root 'extension') -Filter '*.js') {
        & $node --check $js.FullName
        if ($LASTEXITCODE -ne 0) { throw "Syntax error in $($js.Name)" }
    }
}

# 3. Compile Parcel.exe using Windows .NET Framework 4.x compiler
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (!(Test-Path -LiteralPath $csc)) { throw 'Windows .NET Framework 4.x compiler (csc.exe) not found.' }

$exePath = Join-Path $root 'Parcel.exe'
& $csc /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:Parcel.ico /out:Parcel.exe `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll `
    /r:System.Security.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Management.dll `
    /r:lib\Microsoft.Web.WebView2.Core.dll /r:lib\Microsoft.Web.WebView2.WinForms.dll `
    /resource:ui.html,ui.html `
    /resource:lib\Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.Core.dll `
    /resource:lib\Microsoft.Web.WebView2.WinForms.dll,Microsoft.Web.WebView2.WinForms.dll `
    /resource:lib\WebView2Loader.dll,WebView2Loader.dll `
    Parcel.cs Setup.cs Updater.cs Profiles.cs WebUi.cs Peer.cs
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }

$builtVer = [Diagnostics.FileVersionInfo]::GetVersionInfo($exePath).FileVersion
if ($builtVer -ne "$Version.0") { throw "Compiled FileVersion ($builtVer) does not match $Version.0." }

# 4. Package immutable Parcel-Setup-vX.Y.Z.zip & release/update.json
Add-Type -AssemblyName System.IO.Compression.FileSystem
$releaseDir = Join-Path $root 'release'
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
Get-ChildItem -LiteralPath $releaseDir -Filter 'Parcel-Setup-*.zip' -ErrorAction SilentlyContinue | Remove-Item -Force

$stage = Join-Path ([IO.Path]::GetTempPath()) ('Parcel-publish-' + [guid]::NewGuid().ToString('N'))
$pkgRoot = Join-Path $stage 'Parcel'
try {
    New-Item -ItemType Directory -Force -Path $pkgRoot | Out-Null
    foreach ($f in @('Parcel.exe', 'Update.ps1', 'README.md', 'HUONG DAN.txt')) {
        Copy-Item -LiteralPath (Join-Path $root $f) -Destination (Join-Path $pkgRoot $f) -Force
    }
    Copy-Item -LiteralPath (Join-Path $root 'extension') -Destination (Join-Path $pkgRoot 'extension') -Recurse -Force

    $zipName = "Parcel-Setup-$tag.zip"
    $zipPath = Join-Path $releaseDir $zipName
    [IO.Compression.ZipFile]::CreateFromDirectory($pkgRoot, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $true)

    # Verify archive structure
    $checkZip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $entryNames = $checkZip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') }
        if (($entryNames -notcontains 'Parcel/Parcel.exe') -or ($entryNames -notcontains 'Parcel/extension/manifest.json')) {
            throw 'Generated ZIP is missing required entries.'
        }
    } finally { $checkZip.Dispose() }

    $sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifestObj = [ordered]@{
        tag     = $tag
        version = "$Version.0"
        sha256  = $sha256
        url     = "https://raw.githubusercontent.com/$repo/main/release/$zipName"
    }
    $manifestText = ($manifestObj | ConvertTo-Json -Depth 4) + "`n"
    [IO.File]::WriteAllText($manifestJsonPath, $manifestText, $utf8)
    Write-Host "Built $zipName ($([math]::Round((Get-Item $zipPath).Length / 1KB, 1)) KB) | SHA-256: $sha256" -ForegroundColor Green
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($NoPush) {
    Write-Host "Build & release package ready (-NoPush set, skipping Git push)." -ForegroundColor Yellow
    return
}

# 5. Commit & push directly to GitHub (instant 0-second update availability)
if (!$Message) { $Message = "Parcel $Version" }
git add -A
$status = git status --porcelain
if ($status) {
    git commit -m $Message
    if ($LASTEXITCODE -ne 0) { throw 'git commit failed.' }
}
git push origin main
if ($LASTEXITCODE -ne 0) { throw 'git push failed.' }

# 6. If gh CLI is signed in locally, also create the GitHub Release immediately without waiting for CI
$gh = (Get-Command gh.exe -ErrorAction SilentlyContinue).Source
if ($gh) {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & $gh auth status 2>&1 | Out-Null
    $ghAuthed = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = $prevEap
    if ($ghAuthed) {
        $relStage = Join-Path ([IO.Path]::GetTempPath()) ('Parcel-ghrel-' + [guid]::NewGuid().ToString('N'))
        try {
            New-Item -ItemType Directory -Force -Path $relStage | Out-Null
            $setupAsset = Join-Path $relStage 'Parcel-Setup.zip'
            $shaAsset = Join-Path $relStage 'Parcel-Setup.zip.sha256'
            Copy-Item -LiteralPath (Join-Path $releaseDir "Parcel-Setup-$tag.zip") -Destination $setupAsset
            [IO.File]::WriteAllText($shaAsset, "$sha256`n", [Text.Encoding]::ASCII)
            $ErrorActionPreference = 'Continue'
            & $gh release view $tag --repo $repo 2>&1 | Out-Null
            $relExists = ($LASTEXITCODE -eq 0)
            if (!$relExists) {
                & $gh release create $tag $setupAsset $shaAsset --repo $repo --target main --generate-notes
            }
            $ErrorActionPreference = $prevEap
        } finally {
            $ErrorActionPreference = $prevEap
            if (Test-Path -LiteralPath $relStage) { Remove-Item -LiteralPath $relStage -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
}

Write-Host "==> Published Parcel $tag! App can Check for updates immediately." -ForegroundColor Green
