<#
.SYNOPSIS
    Release wizard for Pane: bumps the version, tests, builds the x64 and ARM64
    zips and setup wizards, writes SHA256SUMS.txt, then commits, tags, pushes and publishes the
    GitHub release, asking before each step that leaves the machine.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\release.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 0.2.0 -DryRun
#>
[CmdletBinding()]
param(
    # The new version (X.Y.Z). Asked for when left out.
    [string]$Version,
    # Build and package only: no version commit, tag, push or GitHub release.
    # The version files are restored afterwards.
    [switch]$DryRun,
    # Skip `dotnet test` (not recommended).
    [switch]$SkipTests,
    # Use the notes file as it is instead of opening it in Notepad.
    [switch]$NoEdit,
    # Git remote of the public repo.
    [string]$Remote = 'pane',
    # Branch on that remote the release commit goes to.
    [string]$Branch = 'main'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root      = Split-Path -Parent $PSScriptRoot
$Csproj    = Join-Path $Root 'src\SearchWin\SearchWin.csproj'
$Manifest  = Join-Path $Root 'src\SearchWin\app.manifest'
$Artifacts = Join-Path $Root 'artifacts'
$Arches    = @(
    @{ Rid = 'win-x64';   Platform = 'x64'   },
    @{ Rid = 'win-arm64'; Platform = 'ARM64' }
)
$Bundled   = @('README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md')
$SetupIss  = Join-Path $Root 'installer\Pane.iss'

# ---------------------------------------------------------------- helpers

$script:StepNo = 0
function Write-Step([string]$Title) {
    $script:StepNo++
    Write-Host ''
    Write-Host ("[{0}] {1}" -f $script:StepNo, $Title) -ForegroundColor Cyan
}
function Write-Ok([string]$Text)   { Write-Host "    ok  $Text" -ForegroundColor Green }
function Write-Note([string]$Text) { Write-Host "    $Text" -ForegroundColor DarkGray }
function Stop-Wizard([string]$Text) {
    Write-Host ''
    Write-Host "Stopped: $Text" -ForegroundColor Red
    exit 1
}

function Confirm-Step([string]$Question, [bool]$DefaultYes = $false) {
    $hint = if ($DefaultYes) { '[Y/n]' } else { '[y/N]' }
    while ($true) {
        $answer = (Read-Host "    $Question $hint").Trim().ToLowerInvariant()
        if ($answer -eq '') { return $DefaultYes }
        if ($answer -in 'y', 'yes') { return $true }
        if ($answer -in 'n', 'no')  { return $false }
    }
}

# Runs a native command, echoes it, and stops the wizard if it fails.
function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    Write-Note ("> {0} {1}" -f $Exe, ($Arguments -join ' '))
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { Stop-Wizard "$Exe exited with code $LASTEXITCODE." }
}

function Get-Git([string[]]$Arguments) {
    $out = & git -C $Root @Arguments 2>$null
    if ($LASTEXITCODE -ne 0) { return $null }
    return ($out -join "`n").Trim()
}

# Push through gh's credential helper; plain `git push` cannot prompt here.
function Invoke-GitPush([string[]]$Arguments) {
    Invoke-Native 'git' (@('-C', $Root, '-c', 'credential.helper=', '-c', 'credential.helper=!gh auth git-credential', 'push') + $Arguments)
}

function Get-CurrentVersion {
    $m = Select-String -Path $Csproj -Pattern '<Version>([^<]+)</Version>'
    if (-not $m) { Stop-Wizard "No <Version> in $Csproj." }
    return $m.Matches[0].Groups[1].Value
}

function Set-FileVersion([string]$New) {
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $text = [IO.File]::ReadAllText($Csproj)
    $text = [regex]::Replace($text, '<Version>[^<]+</Version>', "<Version>$New</Version>")
    [IO.File]::WriteAllText($Csproj, $text, $utf8)

    $text = [IO.File]::ReadAllText($Manifest)
    $text = [regex]::Replace($text, '(<assemblyIdentity\s+version=")[^"]+(")', "`${1}$New.0`${2}")
    [IO.File]::WriteAllText($Manifest, $text, $utf8)
}

function Get-GitHubRepo([string]$Url) {
    if ($Url -match 'github\.com[:/](.+?)(\.git)?/?$') { return $Matches[1] }
    Stop-Wizard "Remote '$Remote' ($Url) is not a GitHub repository."
}

# ---------------------------------------------------------------- 1. checks

Write-Host ''
Write-Host 'Pane release wizard' -ForegroundColor White
if ($DryRun) { Write-Host '(dry run: nothing is committed, tagged, pushed or published)' -ForegroundColor Yellow }

Write-Step 'Checking the environment'

foreach ($tool in 'git', 'dotnet', 'gh') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { Stop-Wizard "$tool is not on PATH." }
}
Write-Ok 'git, dotnet and gh are on PATH'

$Iscc = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue | ForEach-Object Source),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $Iscc) { Stop-Wizard 'Inno Setup 6 is not installed. Run: winget install JRSoftware.InnoSetup' }
Write-Ok "Inno Setup: $Iscc"

$status = Get-Git @('status', '--porcelain')
if ($status -and -not $DryRun) {
    Write-Host $status
    Stop-Wizard 'The working tree has uncommitted changes. Commit or stash them first.'
} elseif ($status) {
    Write-Host '    working tree has changes (allowed in a dry run)' -ForegroundColor Yellow
} else {
    Write-Ok 'working tree is clean'
}

$currentBranch = Get-Git @('rev-parse', '--abbrev-ref', 'HEAD')
Write-Ok "on branch $currentBranch"

$remoteUrl = Get-Git @('remote', 'get-url', $Remote)
if (-not $remoteUrl) { Stop-Wizard "No git remote named '$Remote'." }
$Repo = Get-GitHubRepo $remoteUrl
Write-Ok "publishing to $Repo (remote '$Remote', branch '$Branch')"

$email = Get-Git @('config', 'user.email')
if ($email -notlike '*@users.noreply.github.com') {
    Write-Host "    git user.email is '$email', not a GitHub noreply address." -ForegroundColor Yellow
    if (-not (Confirm-Step 'Commit with it anyway?')) { Stop-Wizard 'Set user.email first.' }
}

if (-not $DryRun) {
    & gh auth status -h github.com *> $null
    if ($LASTEXITCODE -ne 0) { Stop-Wizard 'gh is not signed in. Run `gh auth login` first.' }
    Write-Ok 'gh is signed in'

    Invoke-Native 'git' @('-C', $Root, 'fetch', '--quiet', '--tags', $Remote, $Branch)
    $behind = Get-Git @('rev-list', '--count', "HEAD..$Remote/$Branch")
    if ([int]$behind -gt 0) { Stop-Wizard "HEAD is $behind commit(s) behind $Remote/$Branch. Merge or rebase first." }
    Write-Ok "HEAD is up to date with $Remote/$Branch"
}

# ---------------------------------------------------------------- 2. version

Write-Step 'Choosing the version'

$current = Get-CurrentVersion
$parts = $current.Split('.')
$suggest = '{0}.{1}.{2}' -f $parts[0], $parts[1], ([int]$parts[2] + 1)
Write-Note "current version: $current"

while ($true) {
    if (-not $Version) {
        $Version = (Read-Host "    New version [$suggest]").Trim()
        if ($Version -eq '') { $Version = $suggest }
    }
    $Version = $Version.TrimStart('v')
    $problem = $null
    if ($Version -notmatch '^\d+\.\d+\.\d+$') {
        $problem = "'$Version' is not X.Y.Z."
    } elseif ([version]$Version -le [version]$current) {
        $problem = "$Version is not newer than $current."
    } elseif (Get-Git @('rev-parse', '-q', '--verify', "refs/tags/v$Version")) {
        $problem = "tag v$Version already exists."
    }
    if (-not $problem) { break }
    Write-Host "    $problem" -ForegroundColor Yellow
    $Version = $null
}
$Tag = "v$Version"
Write-Ok "releasing $Tag"

# ---------------------------------------------------------------- 3. notes

Write-Step 'Writing the release notes'

New-Item -ItemType Directory -Force $Artifacts | Out-Null
$NotesFile = Join-Path $Artifacts "release-notes-$Tag.md"
$lastTag = Get-Git @('describe', '--tags', '--abbrev=0')
if (-not (Test-Path $NotesFile)) {
    $log = if ($lastTag) { Get-Git @('log', '--no-merges', '--format=- %s', "$lastTag..HEAD") } else { '' }
    $template = @"
<!-- One or two sentences on what this release is about. Lines like this one are removed. -->

## Download

| File | For |
|---|---|
| ``Pane-$Version-win-x64-setup.exe`` | Install on most Windows PCs (Intel / AMD) |
| ``Pane-$Version-win-arm64-setup.exe`` | Install on Windows on ARM (Snapdragon) |
| ``Pane-$Version-win-x64.zip`` / ``-win-arm64.zip`` | Portable, no install |

Run the setup and follow the wizard: it installs Pane under Program Files, with a Start menu shortcut and an uninstaller in Settings > Apps. Or unzip a portable zip anywhere and run ``Pane.exe``. The .NET runtime and Windows App SDK are included; only the WebView2 Runtime is needed, which ships with Windows 10 21H2+ and Windows 11. Check downloads against ``SHA256SUMS.txt``.

## What's new

<!-- Rewrite the commits since $lastTag below into user-facing points, then delete this comment. -->
$log

## Known limits

- **Not code-signed:** Windows SmartScreen may warn on first launch. Choose "More info" $([char]0x2192) "Run anyway".
"@
    [IO.File]::WriteAllText($NotesFile, $template, (New-Object System.Text.UTF8Encoding($false)))
    Write-Note "drafted $NotesFile from the commits since $lastTag"
} else {
    Write-Note "reusing $NotesFile"
}

if (-not $NoEdit) {
    Write-Note 'Opening the notes in Notepad. Save and close it to continue.'
    Start-Process notepad.exe -ArgumentList "`"$NotesFile`"" -Wait
}
$notes = [regex]::Replace([IO.File]::ReadAllText($NotesFile), '(?s)<!--.*?-->\r?\n?', '').Trim()
if (-not $notes) { Stop-Wizard 'The release notes are empty.' }
Write-Ok 'notes saved'

# ---------------------------------------------------------------- 4. bump

Write-Step "Setting the version to $Version"
Set-FileVersion $Version
Write-Ok "SearchWin.csproj <Version>$Version</Version>"
Write-Ok "app.manifest version=`"$Version.0`""

$restoreVersion = $DryRun
try {
    # ------------------------------------------------------------ 5. tests

    Write-Step 'Running the tests'
    if ($SkipTests) {
        Write-Host '    skipped (-SkipTests)' -ForegroundColor Yellow
    } else {
        Invoke-Native 'dotnet' @('test', (Join-Path $Root 'tests\SearchWin.Tests'), '-c', 'Debug', '--nologo')
        Write-Ok 'tests pass'
    }

    # ------------------------------------------------------------ 6. build

    Write-Step 'Building the release zips and setup wizards'
    $zips = @()
    foreach ($a in $Arches) {
        $out = Join-Path $Artifacts "Pane-$($a.Rid)"
        $zip = Join-Path $Artifacts "Pane-$Version-$($a.Rid).zip"
        $setup = Join-Path $Artifacts "Pane-$Version-$($a.Rid)-setup.exe"
        if (Test-Path $out) { Remove-Item -Recurse -Force $out }
        if (Test-Path $zip) { Remove-Item -Force $zip }
        if (Test-Path $setup) { Remove-Item -Force $setup }

        Invoke-Native 'dotnet' @('publish', (Join-Path $Root 'src\SearchWin'), '-c', 'Release',
            '-r', $a.Rid, "-p:Platform=$($a.Platform)", '--self-contained', 'true', '-o', $out, '--nologo')

        Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item -Force
        foreach ($f in $Bundled) { Copy-Item (Join-Path $Root $f) $out -Force }
        if (-not (Test-Path (Join-Path $out 'Pane.exe'))) { Stop-Wizard "Pane.exe is missing from $out." }

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
        $mb = '{0:N1} MB' -f ((Get-Item $zip).Length / 1MB)
        Write-Ok "$(Split-Path -Leaf $zip) ($mb)"
        $zips += $zip

        Invoke-Native $Iscc @('/Q', "/DAppVersion=$Version", "/DRid=$($a.Rid)", "/DSourceDir=$out", "/O$Artifacts", $SetupIss)
        if (-not (Test-Path $setup)) { Stop-Wizard "$setup was not built." }
        Write-Ok "$(Split-Path -Leaf $setup) ($('{0:N1} MB' -f ((Get-Item $setup).Length / 1MB)))"
        $zips += $setup
    }

    $sums = Join-Path $Artifacts 'SHA256SUMS.txt'
    $lines = $zips | Sort-Object | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path -Leaf $_)
    }
    [IO.File]::WriteAllText($sums, (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))
    Write-Ok 'SHA256SUMS.txt'
    $lines | ForEach-Object { Write-Note $_ }

    if ($DryRun) {
        Write-Host ''
        Write-Host "Dry run done. Zips are in $Artifacts; the version files are put back." -ForegroundColor Yellow
        return
    }

    Write-Host ''
    Write-Host '    Try a zip before publishing: unzip it and run Pane.exe.' -ForegroundColor White
    if (-not (Confirm-Step "Publish $Tag?")) {
        Write-Host '    Not published. The version files are put back; the zips stay in artifacts\.' -ForegroundColor Yellow
        return
    }
    $restoreVersion = $false

    # ------------------------------------------------------------ 7. commit + tag

    Write-Step 'Committing and tagging'
    Invoke-Native 'git' @('-C', $Root, 'add', '--', $Csproj, $Manifest)
    Invoke-Native 'git' @('-C', $Root, 'commit', '--quiet', '-m', "meta(release): set the version to $Version")
    Invoke-Native 'git' @('-C', $Root, 'tag', '-a', $Tag, '-m', "Pane $Version")
    Write-Ok "committed $(Get-Git @('rev-parse', '--short', 'HEAD')) and tagged $Tag (local only)"

    # ------------------------------------------------------------ 8. push

    Write-Step "Pushing to $Remote"
    if (-not (Confirm-Step "Push HEAD to $Remote/$Branch and tag $Tag?" $true)) {
        Write-Host "    Stopped before pushing. Commit and tag $Tag are local; push them later with:" -ForegroundColor Yellow
        Write-Note "git push $Remote HEAD:$Branch $Tag"
        return
    }
    Invoke-GitPush @($Remote, "HEAD:refs/heads/$Branch", "refs/tags/$Tag")
    Write-Ok 'pushed'

    # ------------------------------------------------------------ 9. release

    Write-Step 'Publishing the GitHub release'
    $finalNotes = Join-Path $Artifacts "release-notes-$Tag.final.md"
    [IO.File]::WriteAllText($finalNotes, $notes, (New-Object System.Text.UTF8Encoding($false)))
    $draft = -not (Confirm-Step 'Publish it now? (No makes a draft you can publish on GitHub)' $true)
    $ghArgs = @('release', 'create', $Tag, '-R', $Repo, '--verify-tag', '--title', "Pane $Version", '--notes-file', $finalNotes) + $zips + @($sums)
    if ($draft) { $ghArgs += '--draft' }
    Invoke-Native 'gh' $ghArgs

    Write-Host ''
    Write-Host "Released $Tag" -ForegroundColor Green
    Write-Host "    https://github.com/$Repo/releases/tag/$Tag"
    if ($draft) { Write-Host '    (draft: publish it on GitHub when ready)' -ForegroundColor Yellow }
}
finally {
    if ($restoreVersion) {
        Set-FileVersion $current
        Write-Note "version files put back to $current"
    }
}
