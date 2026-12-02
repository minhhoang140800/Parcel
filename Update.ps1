param([int]$WaitForProcess = 0, [string]$ReleaseTag, [switch]$StageFirst)
$ErrorActionPreference = 'Stop'
$repo = 'minhhoang140800/Parcel'
$root = $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ('Parcel-' + [guid]::NewGuid().ToString('N'))
$asset = 'Parcel-Windows.zip'
$changed = [Collections.Generic.List[string]]::new()
$app = Join-Path $root 'Parcel.exe'
$updated = $false
$restart = !$StageFirst
$env:GH_PROMPT_DISABLED = "1"

try {
    if ($WaitForProcess -and !$StageFirst) {
        Wait-Process -Id $WaitForProcess -Timeout 15 -ErrorAction SilentlyContinue
        if (Get-Process -Id $WaitForProcess -ErrorAction SilentlyContinue) { throw 'Close Parcel and retry.' }
    }
    $gh = (Get-Command gh.exe -ErrorAction SilentlyContinue).Source
    if (!$gh) { throw 'Install GitHub CLI and sign in with gh auth login to access the private releases.' }
    $tag = $ReleaseTag
    if (!$tag) {
        $tag = & $gh release view --repo $repo --json tagName --jq .tagName
        if ($LASTEXITCODE -ne 0) { throw 'Could not read GitHub releases. Check gh auth status and repository access.' }
    }
    if ($tag -notmatch '^v(\d+\.\d+\.\d+)$') { throw 'Unexpected release version.' }
    $version = [version]($Matches[1] + '.0')
    if ((Test-Path $app) -and $version -le [version]([Diagnostics.FileVersionInfo]::GetVersionInfo($app).FileVersion)) {
        Write-Host "Parcel is already up to date ($tag)."
        return
    }
    New-Item -ItemType Directory $stage | Out-Null
    & $gh release download $tag --repo $repo --pattern $asset --pattern "$asset.sha256" --dir $stage | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the release package.' }
    $zip = Join-Path $stage $asset
    $expected = (Get-Content -LiteralPath (Join-Path $stage "$asset.sha256") -Raw).Trim()
    if ($expected -notmatch '^[A-Fa-f0-9]{64}$' -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected) {
        throw 'GitHub release checksum did not match.'
    }
    $payload = Join-Path $stage 'payload'
    Expand-Archive -LiteralPath $zip -DestinationPath $payload
    $files = @('Parcel.exe','Update.ps1','extension\manifest.json','extension\worker.js','extension\player.js','extension\popup.html','extension\popup.js','extension\icon16.png','extension\icon32.png','extension\icon48.png','extension\icon128.png','tools\yt-dlp.exe','tools\deno.exe','tools\ffmpeg.exe','tools\ffmpeg-LICENSE.txt','tools\README.txt')
    foreach ($file in $files) {
        if (!(Test-Path -LiteralPath (Join-Path $payload $file) -PathType Leaf)) { throw "Release is missing $file." }
    }
    if ([version]([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payload 'Parcel.exe')).FileVersion) -ne $version) { throw 'Release executable version does not match the tag.' }
    if ($StageFirst) {
        [Console]::Out.WriteLine('PARCEL_UPDATE_READY')
        [Console]::Out.Flush()
        if ([Console]::In.ReadLine() -ne 'APPLY') { return }
        Wait-Process -Id $WaitForProcess -Timeout 15 -ErrorAction SilentlyContinue
        if (Get-Process -Id $WaitForProcess -ErrorAction SilentlyContinue) { throw 'Parcel did not close. Update canceled.' }
        $restart = $true
    }
    $backup = Join-Path $stage 'backup'
    foreach ($file in $files) {
        $target = Join-Path $root $file
        $saved = Join-Path $backup $file
        New-Item -ItemType Directory -Force (Split-Path $target),(Split-Path $saved) | Out-Null
        if (Test-Path -LiteralPath $target) { Copy-Item -LiteralPath $target -Destination $saved }
        $changed.Add($file)
        Copy-Item -LiteralPath (Join-Path $payload $file) -Destination $target -Force
    }
    $updated = $true
} catch {
    for ($i = $changed.Count - 1; $i -ge 0; $i--) {
        $file = $changed[$i]
        $target = Join-Path $root $file
        $saved = Join-Path (Join-Path $stage 'backup') $file
        if (Test-Path -LiteralPath $saved) { Copy-Item -LiteralPath $saved -Destination $target -Force -ErrorAction Continue }
        elseif (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force -ErrorAction Continue }
    }
    $message = $_.Exception.Message -replace '[\r\n]+',' '
    if ($StageFirst) {
        [Console]::Error.WriteLine($message)
        if ($restart) {
            $log = Join-Path $env:LOCALAPPDATA 'Parcel\Parcel.log'
            try { Add-Content -LiteralPath $log -Value ("{0:o} [UPDATE] {1}" -f [DateTime]::UtcNow,$message) } catch {}
        }
    } else {
        Add-Type -AssemblyName System.Windows.Forms
        [Windows.Forms.MessageBox]::Show($message,'Parcel update') | Out-Null
    }
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
    if ($restart -and (Test-Path -LiteralPath $app)) {
        if ($updated) { Start-Process -FilePath $app -ArgumentList '--updated' }
        else { Start-Process -FilePath $app -ArgumentList '--update-failed' }
    }
}
