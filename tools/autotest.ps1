<#
.SYNOPSIS
  Runs a BeaverBuddies test scenario with the TimberbornAutomation test mod:
  builds both mods, starts a host and a client Timberborn instance on
  localhost with no user input, and checks the results.

.EXAMPLE
  ./tools/autotest.ps1 -Scenario tools/scenarios/resync.json

.NOTES
  Needs a checkout of TimberbornAutomation, by default next to this repo
  (..\TimberbornAutomation); override with -AutomationDir or the
  TIMBERBORN_AUTOMATION environment variable. Scenarios are described in
  tools/scenarios/README.md. Exit codes: 0 = pass, 1 = fail, 2 = setup problem.
  Results go to autotest-results\<timestamp>-<scenario>\.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Scenario,
    [switch] $NoBuild,
    [switch] $AllowErrors,
    [int] $TimeoutSec,
    [string] $AutomationDir = $(if ($env:TIMBERBORN_AUTOMATION) { $env:TIMBERBORN_AUTOMATION } else { Join-Path $PSScriptRoot '..\..\TimberbornAutomation' })
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$runner = Join-Path $AutomationDir 'tools\Run-Scenario.ps1'
if (-not (Test-Path $runner)) {
    Write-Host "[autotest] SETUP ERROR: TimberbornAutomation not found at $AutomationDir (clone it there, or pass -AutomationDir)" -ForegroundColor Red
    exit 2
}

$runArgs = @{
    Scenario   = $Scenario
    ResultsDir = Join-Path $repo 'autotest-results'
}
if (-not $NoBuild) {
    $runArgs.Build = @(
        (Join-Path $AutomationDir 'TimberbornAutomation\TimberbornAutomation.csproj'),
        (Join-Path $repo 'BeaverBuddies\BeaverBuddies.csproj')
    )
}
if ($AllowErrors) { $runArgs.AllowErrors = $true }
if ($PSBoundParameters.ContainsKey('TimeoutSec')) { $runArgs.TimeoutSec = $TimeoutSec }

& $runner @runArgs
exit $LASTEXITCODE
