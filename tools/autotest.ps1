<#
.SYNOPSIS
  Builds BeaverBuddies, runs a host and a client Timberborn instance on
  localhost with no user input, and compares their per-tick determinism hashes.

.EXAMPLE
  ./tools/autotest.ps1 -Scenario tools/scenarios/basic.json

.EXAMPLE
  ./tools/autotest.ps1 -Scenario tools/scenarios/resync.json -NoBuild -Ticks 500

.NOTES
  A scenario (tools/scenarios/*.json, see tools/scenarios/README.md) sets the
  save, run length and expected outcome, and lists triggers: actions the mod
  runs at checkpoints (a tick, a desync, a load). -SaveFile/-Ticks/-Speed/
  -TimeoutSec override the scenario's values.

.NOTES
  Exit codes: 0 = pass, 1 = fail (desync / mismatch / errors / timeout), 2 = setup problem.
  Results go to autotest-results\<timestamp>\ (logs, result-*.json, summary.txt).
  Both instances are launched directly (not via Steam) with a temporary
  steam_appid.txt in the game folder, which lets two copies run at once. They
  still connect to Steam and load Workshop mods (Harmony, ModSettings).
  The mod manager screen is passed by clicking each game window and pressing
  Enter (real injected input), so the mouse briefly jumps while each instance
  starts; avoid typing until "Running N ticks" is printed.
#>
[CmdletBinding()]
param(
    [string] $Scenario,
    [string] $SaveFile,
    [int] $Ticks,
    [double] $Speed,
    [int] $Port = 25599,
    [int] $TimeoutSec,
    [switch] $NoBuild,
    [switch] $Trace,
    [switch] $AllowErrors,
    # Logged errors matching these regexes don't fail the run.
    # "Unable to read PAT": desync-report token only exists in official release builds.
    [string[]] $IgnoreErrors = @('Unable to read PAT'),
    [string] $GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\Timberborn',
    [string] $WorkshopDir = 'C:\Program Files (x86)\Steam\steamapps\workshop\content\1062090'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$docs = [Environment]::GetFolderPath('MyDocuments')
$modsDir = Join-Path $docs 'Timberborn\Mods'
$savesDir = Join-Path $docs 'Timberborn\Saves'
$exe = Join-Path $GameDir 'Timberborn.exe'
$settlement = 'BBAutotest'
$saveName = 'scenario'
$runDir = Join-Path $repo ('autotest-results\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$started = @()
$tempMods = @()

# ---------------------------------------------------------------- scenario
$scenarioData = $null
if ($Scenario) {
    if (-not (Test-Path $Scenario)) { Write-Host "[autotest] SETUP ERROR: Scenario not found: $Scenario" -ForegroundColor Red; exit 2 }
    $Scenario = (Resolve-Path $Scenario).Path
    $scenarioData = Get-Content $Scenario -Raw | ConvertFrom-Json
}
if (-not $PSBoundParameters.ContainsKey('SaveFile')) { $SaveFile = if ($scenarioData) { $scenarioData.save } else { $null } }
if (-not $PSBoundParameters.ContainsKey('Ticks')) { $Ticks = if ($scenarioData.ticks) { [int]$scenarioData.ticks } else { 300 } }
if (-not $PSBoundParameters.ContainsKey('Speed')) { $Speed = if ($scenarioData.speed) { [double]$scenarioData.speed } else { 3 } }
if (-not $PSBoundParameters.ContainsKey('TimeoutSec')) { $TimeoutSec = if ($scenarioData.timeoutSec) { [int]$scenarioData.timeoutSec } else { 600 } }
# Relative save paths are relative to Documents\Timberborn\Saves.
if ($SaveFile -and -not [System.IO.Path]::IsPathRooted($SaveFile)) { $SaveFile = Join-Path $savesDir $SaveFile }
$expectOutcome = if ($scenarioData.expect.outcome) { $scenarioData.expect.outcome } else { 'completed' }
$expectResyncs = if ($null -ne $scenarioData.expect.resyncs) { [int]$scenarioData.expect.resyncs } else { 0 }

Add-Type -Path (Join-Path $PSScriptRoot 'WinInput.cs')

function Write-Step($msg) { Write-Host "[autotest] $msg" -ForegroundColor Cyan }

function Fail-Setup($msg) {
    Write-Host "[autotest] SETUP ERROR: $msg" -ForegroundColor Red
    exit 2
}

function Read-Log($path) {
    if (-not (Test-Path $path)) { return '' }
    # The game holds the log open; read with shared access.
    $fs = [System.IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
    try { (New-Object System.IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Close() }
}

function Wait-ForLog($proc, $log, $pattern, $seconds, $what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if ((Read-Log $log) -match $pattern) { return }
        if ($proc.HasExited) { throw "$what`: process exited (code $($proc.ExitCode)) before '$pattern'" }
        Start-Sleep -Milliseconds 500
    }
    throw "$what`: timed out after ${seconds}s waiting for '$pattern'"
}

# The game always shows its mod manager first; Enter starts the game with
# the enabled mods. Keep pressing Enter (with the window focused) until the
# mod reports it has loaded.
function Pass-ModManager($proc, $log, $what) {
    $deadline = (Get-Date).AddSeconds(120)
    while ((Get-Date) -lt $deadline) {
        if ((Read-Log $log) -match 'BeaverBuddies v\S+ is loaded!') { return }
        if ($proc.HasExited) { throw "$what`: exited at mod manager (code $($proc.ExitCode))" }
        $proc.Refresh()
        # Wait until the mod manager is likely up (Steam connects just before it).
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero -and (Read-Log $log) -match 'Steam client') {
            $null = [WinInput]::ClickAndEnter($proc.MainWindowHandle)
        }
        Start-Sleep -Seconds 3
    }
    throw "$what`: never got past the mod manager"
}

function Start-Instance($role) {
    $log = Join-Path $runDir "$role.log"
    $argList = @(
        '-logFile', "`"$log`"",
        '-screen-fullscreen', '0', '-screen-width', '960', '-screen-height', '540',
        '-bbAutotest', '-bbRole', $role,
        '-bbSettlement', $settlement, '-bbSave', $saveName,
        '-bbTicks', $Ticks, '-bbSpeed', $Speed, '-bbClients', 1,
        '-bbPort', $Port, '-bbTimeout', $TimeoutSec,
        '-bbOut', "`"$runDir`""
    )
    if ($Trace) { $argList += '-bbTrace' }
    if ($Scenario) { $argList += @('-bbScenario', "`"$Scenario`"") }
    $p = Start-Process -FilePath $exe -ArgumentList $argList -WorkingDirectory $GameDir -PassThru
    $null = $p.Handle  # cache handle so ExitCode is available after exit
    $script:started += $p
    Write-Step "Started $role (pid $($p.Id)), log: $log"
    return @{ Proc = $p; Log = $log; Role = $role }
}

function Compare-Epoch($hostTicks, $clientTicks) {
    # Returns @{ Compared = n; Bad = @(host, client) or $null }
    $byTick = @{}
    foreach ($t in $hostTicks) { $byTick[[int]$t.tick] = $t }
    $compared = 0
    foreach ($c in $clientTicks) {
        $h = $byTick[[int]$c.tick]
        if ($null -eq $h) { continue }
        $compared++
        if ($h.order -ne $c.order -or $h.move -ne $c.move -or $h.s0 -ne $c.s0) {
            return @{ Compared = $compared; Bad = @($h, $c) }
        }
    }
    return @{ Compared = $compared; Bad = $null }
}

function Compare-Results {
    $summary = New-Object System.Collections.Generic.List[string]
    $ok = $true
    $res = @{}
    $summary.Add("expect: outcome=$expectOutcome resyncs=$expectResyncs")
    foreach ($role in 'host', 'client') {
        $path = Join-Path $runDir "result-$role.json"
        if (-not (Test-Path $path)) {
            $summary.Add("$role`: NO RESULT FILE (crashed or killed)"); $ok = $false; continue
        }
        $r = Get-Content $path -Raw | ConvertFrom-Json
        $res[$role] = $r
        $ignored = @($r.errors | Where-Object { $e = $_; @($IgnoreErrors | Where-Object { $e -match $_ }).Count -gt 0 })
        $real = @($r.errors | Where-Object { $ignored -notcontains $_ })
        # errorCount can exceed the captured list (capped at 50); treat the overflow as real.
        $realCount = $r.errorCount - $ignored.Count
        $summary.Add("$role`: status=$($r.status) lastTick=$($r.lastTick)/$($r.targetTicks) desyncs=$($r.desyncs) resyncs=$($r.resyncs) errors=$realCount (+$($ignored.Count) ignored) time=$([math]::Round($r.realtimeSeconds))s")
        if ($r.status -ne $expectOutcome) { $ok = $false; $summary.Add("  expected status $expectOutcome; detail: $(($r.detail -split "`n")[0])") }
        if ($expectOutcome -eq 'completed' -and [int]$r.resyncs -ne $expectResyncs) {
            $ok = $false; $summary.Add("  expected $expectResyncs resync(s), got $($r.resyncs)")
        }
        foreach ($cp in $r.checkpoints) { $summary.Add("  trigger: epoch $($cp.epoch) tick $($cp.tick) $($cp.checkpoint) -> $($cp.action)") }
        if ($realCount -gt 0) {
            if (-not $AllowErrors) { $ok = $false }
            $real | Select-Object -First 5 | ForEach-Object { $summary.Add("  error: " + ($_ -split "`n")[0]) }
        }
    }

    if ($res.ContainsKey('host') -and $res.ContainsKey('client')) {
        $epochs = @($res['client'].ticks | ForEach-Object { [int]$_.epoch } | Sort-Object -Unique)
        if ($epochs.Count -eq 0) { $epochs = @(0) }
        $finalEpoch = $epochs[-1]
        $anyMismatch = $false
        foreach ($ep in $epochs) {
            $cmp = Compare-Epoch @($res['host'].ticks | Where-Object { [int]$_.epoch -eq $ep }) @($res['client'].ticks | Where-Object { [int]$_.epoch -eq $ep })
            $label = "epoch $ep"
            if ($cmp.Bad) {
                $anyMismatch = $true
                $h, $c = $cmp.Bad
                # Before the final epoch a desync is what triggered the resync.
                $expected = ($expectOutcome -eq 'desync') -or ($ep -ne $finalEpoch -and $expectResyncs -gt 0)
                if (-not $expected) { $ok = $false }
                $summary.Add("$label`: DESYNC at tick $($h.tick)$(if ($expected) { ' (expected)' })")
                $summary.Add("  host   order=$($h.order) move=$($h.move) s0=$($h.s0)")
                $summary.Add("  client order=$($c.order) move=$($c.move) s0=$($c.s0)")
            } elseif ($cmp.Compared -eq 0) {
                if ($ep -eq $finalEpoch) { $ok = $false }
                $summary.Add("$label`: no overlapping ticks to compare")
            } else {
                $summary.Add("$label`: hashes match for all $($cmp.Compared) compared ticks")
            }
        }
        if ($expectOutcome -eq 'desync' -and -not $anyMismatch) {
            $ok = $false; $summary.Add("Expected a desync, but all hashes matched")
        }
    }

    $summary.Insert(0, $(if ($ok) { 'RESULT: PASS' } else { 'RESULT: FAIL' }))
    $summary | Set-Content (Join-Path $runDir 'summary.txt') -Encoding utf8
    $summary | ForEach-Object { Write-Host $_ }
    return $ok
}

# ---------------------------------------------------------------- setup
if (-not (Test-Path $exe)) { Fail-Setup "Timberborn.exe not found at $exe" }
if (-not $SaveFile) { Fail-Setup 'No save: pass -Scenario (with "save") or -SaveFile' }
if (-not (Test-Path $SaveFile)) { Fail-Setup "Save file not found: $SaveFile" }
if (Get-Process Timberborn -ErrorAction SilentlyContinue) {
    Fail-Setup 'Timberborn is already running. Close it first (the script will not close a game it did not start).'
}
New-Item -ItemType Directory -Force $runDir | Out-Null

try {
    if (-not $NoBuild) {
        Write-Step 'Building...'
        $buildLog = Join-Path $runDir 'build.log'
        & dotnet build (Join-Path $repo 'BeaverBuddies\BeaverBuddies.csproj') -c Release *> $buildLog
        if ($LASTEXITCODE -ne 0) {
            Get-Content $buildLog | Select-String ' error ' | Select-Object -First 20 | ForEach-Object { Write-Host $_ }
            Fail-Setup "Build failed (see $buildLog)"
        }
    }

    # Test save, isolated in its own settlement folder.
    $saveDir = Join-Path $savesDir $settlement
    New-Item -ItemType Directory -Force $saveDir | Out-Null
    Get-ChildItem $saveDir -File | Remove-Item -Force
    Copy-Item $SaveFile (Join-Path $saveDir "$saveName.timber")
    Write-Step "Scenario: $(if ($scenarioData) { $scenarioData.name } else { '(none)' }); save: $SaveFile"

    # Without steam_appid.txt, a directly launched Timberborn.exe quits
    # immediately (Steam DRM restart). It also lets two instances run at once.
    $appIdFile = Join-Path $GameDir 'steam_appid.txt'
    if (-not (Test-Path $appIdFile)) {
        Set-Content $appIdFile '1062090' -Encoding ascii -NoNewline
        $createdAppId = $true
    }

    # Both instances load Workshop mods through Steam, so Harmony and
    # ModSettings must be subscribed there (and NOT also copied into Mods:
    # duplicate ModSettings asset bundles crash the game).
    $deps = @{ 'Harmony' = $null; 'eMka.ModSettings' = $null }
    foreach ($m in Get-ChildItem $WorkshopDir -Directory) {
        $manifest = Get-ChildItem $m.FullName -Recurse -Depth 1 -Filter manifest.json | Select-Object -First 1
        if (-not $manifest) { continue }
        $id = (Get-Content $manifest.FullName -Raw | ConvertFrom-Json).Id
        if ($deps.ContainsKey($id)) { $deps[$id] = $m.FullName }
    }
    foreach ($id in @($deps.Keys)) {
        if (-not $deps[$id]) { Fail-Setup "Dependency $id not found in Workshop folder; subscribe to it in Steam" }
    }

    # ------------------------------------------------------------ run
    $hostInst = Start-Instance 'host'
    Pass-ModManager $hostInst.Proc $hostInst.Log 'host'
    Wait-ForLog $hostInst.Proc $hostInst.Log '\[Autotest\] Host listening' 120 'host'
    Write-Step 'Host is listening'

    $clientInst = Start-Instance 'client'
    Pass-ModManager $clientInst.Proc $clientInst.Log 'client'
    Write-Step "Running $Ticks ticks at speed $Speed (timeout ${TimeoutSec}s)..."

    $deadline = (Get-Date).AddSeconds($TimeoutSec + 60)
    while ((Get-Date) -lt $deadline -and -not ($hostInst.Proc.HasExited -and $clientInst.Proc.HasExited)) {
        Start-Sleep -Seconds 2
        # The game shows a crash screen (and never quits) on fatal errors.
        foreach ($inst in $hostInst, $clientInst) {
            if (-not $inst.Proc.HasExited -and (Read-Log $inst.Log) -match 'Creating an error report') {
                throw "$($inst.Role) crashed (see $($inst.Log))"
            }
        }
    }
}
catch {
    Write-Host "[autotest] $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    foreach ($p in $started) {
        if (-not $p.HasExited) {
            Write-Step "Stopping pid $($p.Id)"
            Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        }
    }
    Start-Sleep -Seconds 1
    foreach ($d in $tempMods) { Remove-Item -Recurse -Force $d -ErrorAction SilentlyContinue }
    if ($createdAppId) { Remove-Item -Force $appIdFile -ErrorAction SilentlyContinue }
}

$pass = Compare-Results
Write-Step "Results in $runDir"
if ($pass) { exit 0 } else { exit 1 }
