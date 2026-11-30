# Pane's update helper. Written to %LOCALAPPDATA%\SearchWin\Updates and started by the app when the person
# presses "Update and restart". It waits for Pane to exit, then either runs the new setup wizard silently (an
# installed copy; Windows asks for administrator approval) or copies the unpacked release over Pane's folder (a
# portable copy, the same as unzipping it there). Then it starts Pane again, as the person, never elevated.
# If anything fails, the Pane that is there is started.
param(
    [Parameter(Mandatory)][int]$WaitPid,
    [Parameter(Mandatory)][string]$To,
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Log,
    [string]$From,
    [string]$Setup
)

function Write-Log([string]$Text) {
    try { Add-Content -LiteralPath $Log -Value ('{0:o}  {1}' -f (Get-Date), $Text) } catch { }
}

$applied = $false
try {
    $process = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
    if ($process -and -not $process.WaitForExit(60000)) {
        Write-Log 'Pane did not close within a minute; the update was not applied.'
    } elseif ($Setup) {
        # The setup finds the existing install by its AppId, and asks for administrator approval itself.
        $run = Start-Process -FilePath $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-' -Wait -PassThru
        if ($run.ExitCode -eq 0) {
            $applied = $true
            Write-Log "Installed $Setup."
        } else {
            Write-Log "The setup did not finish (exit code $($run.ExitCode)); it may have been cancelled."
        }
        Remove-Item -LiteralPath $Setup -Force -ErrorAction SilentlyContinue
    } elseif ($From) {
        # /E copies every file and folder; nothing in the app folder is deleted. Locked files are retried.
        & robocopy.exe $From $To /E /R:20 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -lt 8) {
            $applied = $true
            Write-Log "Updated $To from $From."
            Remove-Item -LiteralPath $From -Recurse -Force -ErrorAction SilentlyContinue
        } else {
            Write-Log "Copying the update failed (robocopy exit code $LASTEXITCODE)."
        }
    } else {
        Write-Log 'Nothing to install.'
    }
} catch {
    Write-Log "The update failed: $_"
}

if (-not $applied) { Write-Log 'Starting the existing Pane.' }
Start-Process -FilePath $Exe -WorkingDirectory $To
