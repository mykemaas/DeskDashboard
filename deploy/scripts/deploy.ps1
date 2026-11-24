<#
.SYNOPSIS
    Builds DeskDashboard for the Pi and deploys it (plan/06-deployment-and-operations.md).

.EXAMPLE
    ./deploy/scripts/deploy.ps1 -PiHost deskdash.local -FirstTime   # bootstrap the Pi (runs setup.sh with sudo), then deploy
    ./deploy/scripts/deploy.ps1                                      # build, copy, restart, show the log

.NOTES
    Needs the OpenSSH client (built into Windows) and an SSH key for the Pi.
    After -FirstTime, restarts need no password (setup.sh adds a narrow sudoers rule).
#>
[CmdletBinding()]
param(
    [string]$PiHost = "deskdash.local",
    [string]$User = "pi",
    [switch]$FirstTime,
    [switch]$SkipBuild,
    [switch]$NoRestart
)

$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "../..")
$out = Join-Path $repo "artifacts/pi"
$tarball = Join-Path $repo "artifacts/deskdashboard-linux-arm64.tar.gz"
$target = "$User@$PiHost"

function Invoke-Native {
    param([string]$What, [scriptblock]$Command)
    Write-Host "==> $What" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit code $LASTEXITCODE)" }
}

if (-not $SkipBuild) {
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    Invoke-Native "Publish linux-arm64" {
        dotnet publish (Join-Path $repo "src/DeskDashboard.App") -c Release -r linux-arm64 --self-contained `
            -p:PublishReadyToRun=true -o $out -nologo
    }
    Invoke-Native "Pack" { tar -czf $tarball -C $out . }
    Write-Host ("    {0:N1} MB" -f ((Get-Item $tarball).Length / 1MB))
}

if ($FirstTime) {
    Invoke-Native "Copy setup files" { scp -q -r (Join-Path $repo "deploy/pi") "${target}:~/deskdash-setup" }
    # -t: sudo may need a password the first time.
    Invoke-Native "Run setup.sh on the Pi" { ssh -t $target "sudo DEPLOY_USER=$User bash ~/deskdash-setup/setup.sh" }
}

Invoke-Native "Copy build" { scp -q $tarball "${target}:/tmp/deskdashboard.tar.gz" }

$restart = if ($NoRestart) { "" } else {
    "sudo systemctl start deskdashboard && sleep 4 && journalctl -u deskdashboard -n 25 --no-pager -o short-monotonic"
}
$remote = @(
    "set -e",
    "sudo systemctl stop deskdashboard || true",
    "find /opt/deskdashboard -mindepth 1 -delete",
    "tar -xzf /tmp/deskdashboard.tar.gz -C /opt/deskdashboard",
    "chmod +x /opt/deskdashboard/DeskDashboard.App /opt/deskdashboard/createdump 2>/dev/null || true",
    "rm /tmp/deskdashboard.tar.gz",
    "echo installed: `$(du -sh /opt/deskdashboard | cut -f1)",
    $restart
) -join "`n"
# Send LF-only script text: bash chokes on CRLF.
Invoke-Native "Install and restart on $PiHost" { ssh $target ($remote -replace "`r", "") }

if (-not $NoRestart) {
    Write-Host "==> Health" -ForegroundColor Cyan
    try {
        Invoke-RestMethod "http://$PiHost/api/v1/health" -TimeoutSec 10 | Format-List
    } catch {
        Write-Warning "Health check failed: $($_.Exception.Message). Check the log: ssh $target journalctl -u deskdashboard -e"
    }
}
