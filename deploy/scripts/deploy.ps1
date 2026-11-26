<#
.SYNOPSIS
    Builds DeskDashboard for the Pi and deploys it (plan/06-deployment-and-operations.md).

.EXAMPLE
    ./deploy/scripts/deploy.ps1 -PiHost deskdash.local -FirstTime   # bootstrap the Pi (runs setup.sh with sudo), then deploy
    ./deploy/scripts/deploy.ps1                                      # build, copy, restart, show the log
    ./deploy/scripts/deploy.ps1 -SkipAgent                           # keep the Windows agent already on the Pi (faster)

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
    [switch]$SkipAgent,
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
    if (-not $SkipAgent) {
        # The Windows KVM agent, served as a per-PC package by the admin site's KVM page (plan/phases/phase-3-kvm.md § 3.9).
        $agentOut = Join-Path $out "agent"
        Invoke-Native "Publish the KVM agent (win-x64)" {
            dotnet publish (Join-Path $repo "src/DeskDashboard.KvmAgent") -c Release -r win-x64 --self-contained `
                -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
                -p:DebugType=None -o (Join-Path $repo "artifacts/agent") -nologo
        }
        # The Claude Code status line relay (Phase 5B): trimmed and uncompressed, so it starts in ~30 ms.
        Invoke-Native "Publish ddstatus (win-x64)" {
            dotnet publish (Join-Path $repo "src/DeskDashboard.StatusRelay") -c Release -r win-x64 --self-contained `
                -p:PublishSingleFile=true -p:PublishTrimmed=true -p:PublishReadyToRun=true -p:DebugType=None `
                -o (Join-Path $repo "artifacts/ddstatus") -nologo
        }
        New-Item -ItemType Directory -Force $agentOut | Out-Null
        Copy-Item (Join-Path $repo "artifacts/agent/KvmAgent.exe") $agentOut
        Copy-Item (Join-Path $repo "artifacts/ddstatus/ddstatus.exe") $agentOut
        Copy-Item (Join-Path $repo "deploy/agent/README.txt") $agentOut
        $version = (Get-Item (Join-Path $agentOut "KvmAgent.exe")).VersionInfo.ProductVersion
        # Line 3, UTC: agents only offer themselves a newer build than the one running (Phase 8.9 self-update).
        Set-Content (Join-Path $agentOut "version.txt") "$version`n$((Get-Date).ToString('yyyy-MM-dd HH:mm'))`n$((Get-Date).ToUniversalTime().ToString('o'))" -NoNewline
        Write-Host ("    KvmAgent {0}, {1:N1} MB" -f $version, ((Get-Item (Join-Path $agentOut "KvmAgent.exe")).Length / 1MB))
    }
    Invoke-Native "Pack" { tar -czf $tarball -C $out . }
    Write-Host ("    {0:N1} MB" -f ((Get-Item $tarball).Length / 1MB))
}

if ($FirstTime) {
    # Clear it first: if ~/deskdash-setup exists, scp -r would copy into ~/deskdash-setup/pi and setup.sh would run stale files.
    Invoke-Native "Copy setup files" {
        ssh $target "rm -rf ~/deskdash-setup"
        if ($LASTEXITCODE -eq 0) { scp -q -r (Join-Path $repo "deploy/pi") "${target}:~/deskdash-setup" }
    }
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
    # -SkipAgent: keep the agent package already there; otherwise the tarball brings a new one.
    $(if ($SkipAgent) { "find /opt/deskdashboard -mindepth 1 -not -path '/opt/deskdashboard/agent' -not -path '/opt/deskdashboard/agent/*' -delete" } else { "find /opt/deskdashboard -mindepth 1 -delete" }),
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
