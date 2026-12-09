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
$env:GH_PROMPT_DISABLED = '1'

function Invoke-Gh([string[]]$Arguments, [switch]$AllowFailure) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & $script:gh @Arguments 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prev
    }
    if (!$AllowFailure -and $code -ne 0) {
        throw "gh $($Arguments[0]) failed (exit $code): $($out -join ' ')"
    }
    return [pscustomobject]@{ ExitCode = $code; Output = ($out -join "`n") }
}

$gh = (Get-Command gh.exe -ErrorAction SilentlyContinue).Source
if (!$gh -and !$NoPush) {
    throw 'GitHub CLI (gh.exe) not found. Install GitHub CLI and run: gh auth login'
}
if ($gh -and !$NoPush) {
    $auth = Invoke-Gh @('auth', 'status') -AllowFailure
    if ($auth.ExitCode -ne 0) {
        throw 'GitHub CLI is not authenticated. Run: gh auth login'
    }
}

# 1. Read current version and compare with latest GitHub Release
$parcelCsPath = Join-Path $root 'Parcel.cs'
$parcelCs = [IO.File]::ReadAllText($parcelCsPath)
if ($parcelCs -notmatch 'AssemblyFileVersion\("(\d+\.\d+\.\d+)\.0"\)') {
    throw 'Could not read AssemblyFileVersion from Parcel.cs.'
}
$currentVer = $Matches[1]

$latestVer = ''
if ($gh) {
    $rel = Invoke-Gh @('release', 'view', '--repo', $repo, '--json', 'tagName') -AllowFailure
    if ($rel.ExitCode -eq 0 -and $rel.Output) {
        try {
            $relJson = $rel.Output | ConvertFrom-Json
            if ($relJson.tagName -match '^v(\d+\.\d+\.\d+)$') {
                $latestVer = $Matches[1]
            }
        } catch {}
    }
}

if ($Version) {
    $Version = $Version.Trim().TrimStart('v', 'V')
    if ($Version -notmatch '^\d+\.\d+\.\d+$') {
        throw "Invalid -Version '$Version'. Expected X.Y.Z (e.g. 1.7.10)."
    }
} elseif ($latestVer -and ([version]"$currentVer.0" -le [version]"$latestVer.0")) {
    $baseVer = if ([version]"$latestVer.0" -gt [version]"$currentVer.0") { $latestVer } else { $currentVer }
    $parts = $baseVer.Split('.') | ForEach-Object { [int]$_ }
    $Version = "$($parts[0]).$($parts[1]).$($parts[2] + 1)"
    Write-Host "Latest GitHub release is v$latestVer (local: $currentVer) -> auto-bumping to $Version" -ForegroundColor Cyan
} else {
    $Version = $currentVer
}

$tag = "v$Version"
Write-Host "==> Building Parcel $tag..." -ForegroundColor Cyan

# Synchronize all version files in the project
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

# 2. Validate JS syntax & compile Release binary + package ZIP & .sha256 locally
$node = (Get-Command node.exe -ErrorAction SilentlyContinue).Source
if ($node) {
    foreach ($js in Get-ChildItem -LiteralPath (Join-Path $root 'extension') -Filter '*.js') {
        & $node --check $js.FullName
        if ($LASTEXITCODE -ne 0) { throw "JS syntax check failed: $($js.Name)" }
    }
}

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
if ($LASTEXITCODE -ne 0) { throw 'C# compilation failed.' }

$builtVer = [Diagnostics.FileVersionInfo]::GetVersionInfo($exePath).FileVersion
if ($builtVer -ne "$Version.0") { throw "Compiled FileVersion ($builtVer) does not match $Version.0." }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$distDir = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
$zipPath = Join-Path $distDir 'Parcel-Setup.zip'
$shaPath = Join-Path $distDir 'Parcel-Setup.zip.sha256'
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
if (Test-Path -LiteralPath $shaPath) { Remove-Item -LiteralPath $shaPath -Force }

$stage = Join-Path ([IO.Path]::GetTempPath()) ('Parcel-pkg-' + [guid]::NewGuid().ToString('N'))
$pkgRoot = Join-Path $stage 'Parcel'
try {
    New-Item -ItemType Directory -Force -Path $pkgRoot | Out-Null
    foreach ($f in @('Parcel.exe', 'Update.ps1', 'README.md', 'HUONG DAN.txt')) {
        Copy-Item -LiteralPath (Join-Path $root $f) -Destination (Join-Path $pkgRoot $f) -Force
    }
    Copy-Item -LiteralPath (Join-Path $root 'extension') -Destination (Join-Path $pkgRoot 'extension') -Recurse -Force
    [IO.Compression.ZipFile]::CreateFromDirectory($pkgRoot, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $true)

    $checkZip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $entries = $checkZip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') }
        if (($entries -notcontains 'Parcel/Parcel.exe') -or ($entries -notcontains 'Parcel/extension/manifest.json')) {
            throw 'Generated Parcel-Setup.zip is missing required files.'
        }
    } finally { $checkZip.Dispose() }

    $sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($shaPath, "$sha256`n", [Text.Encoding]::ASCII)
    Write-Host "Packaged dist\Parcel-Setup.zip ($([math]::Round((Get-Item $zipPath).Length / 1KB, 1)) KB) | SHA-256: $sha256" -ForegroundColor Green
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($NoPush) {
    Write-Host "Local release build complete (-NoPush specified, skipping git push & GitHub Release)." -ForegroundColor Yellow
    return
}

# 3. Commit & git push origin main (no binary installer files committed to git)
if (!$Message) { $Message = "Parcel $Version" }
git add -A
$staged = @(git diff --cached --name-only --diff-filter=ACM)
$forbidden = @($staged | Where-Object { $_ -match '\.(zip|exe|sha256)$' -or $_ -match '^dist/' })
if ($forbidden.Count -gt 0) {
    throw "Refusing to commit binary/installer artifacts to Git: $($forbidden -join ', ')"
}
if (git status --porcelain) {
    git commit -m $Message
    if ($LASTEXITCODE -ne 0) { throw 'git commit failed.' }
}
git push origin main
if ($LASTEXITCODE -ne 0) { throw 'git push origin main failed.' }
$headSha = (git rev-parse HEAD).Trim()

# 4. Immediately create or update GitHub Release with Parcel-Setup.zip + .sha256 (0s CI wait)
$existing = Invoke-Gh @('release', 'view', $tag, '--repo', $repo, '--json', 'tagName') -AllowFailure
if ($existing.ExitCode -eq 0) {
    Write-Host "==> Tag $tag already exists; uploading fresh assets with --clobber..." -ForegroundColor Cyan
    Invoke-Gh @('release', 'upload', $tag, $zipPath, $shaPath, '--repo', $repo, '--clobber') | Out-Null
} else {
    Write-Host "==> Creating GitHub Release $tag and uploading assets..." -ForegroundColor Cyan
    Invoke-Gh @('release', 'create', $tag, $zipPath, $shaPath, '--repo', $repo, '--target', $headSha, '--title', "Parcel $Version", '--generate-notes') | Out-Null
}

Write-Host "==> Published Parcel $tag on GitHub Releases! Ready for Check for updates immediately." -ForegroundColor Green
