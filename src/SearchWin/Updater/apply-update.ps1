# Pane's update helper. Written to %LOCALAPPDATA%\SearchWin\Updates and started by the app when the person
# presses "Update and restart". It waits for Pane to exit, copies the checked, unpacked release over Pane's
# folder (the same as unzipping it there), and starts Pane again. If anything fails, the old Pane is started.
param(
    [Parameter(Mandatory)][int]$WaitPid,
    [Parameter(Mandatory)][string]$From,
    [Parameter(Mandatory)][string]$To,
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Log
)

function Write-Log([string]$Text) {
    try { Add-Content -LiteralPath $Log -Value ('{0:o}  {1}' -f (Get-Date), $Text) } catch { }
}

$applied = $false
try {
    $process = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
    if ($process -and -not $process.WaitForExit(60000)) {
        Write-Log 'Pane did not close within a minute; the update was not applied.'
    } else {
        # /E copies every file and folder; nothing in the app folder is deleted. Locked files are retried.
        & robocopy.exe $From $To /E /R:20 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -lt 8) {
            $applied = $true
            Write-Log "Updated $To from $From."
            Remove-Item -LiteralPath $From -Recurse -Force -ErrorAction SilentlyContinue
        } else {
            Write-Log "Copying the update failed (robocopy exit code $LASTEXITCODE)."
        }
    }
} catch {
    Write-Log "The update failed: $_"
}

if (-not $applied) { Write-Log 'Starting the existing Pane.' }
Start-Process -FilePath $Exe -WorkingDirectory $To
