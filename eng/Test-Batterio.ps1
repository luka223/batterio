[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

# Runs the automated test suites used by CI (pull requests to main and releases).
# Not included on purpose:
#   tests\Batterio.NotificationProbe and tests\Batterio.StartupProbe are manual probes, not test projects.
#   HardwareSmokeTests and AnalyticsSeedTests skip themselves unless BATTERIO_HARDWARE_TESTS /
#   BATTERIO_ANALYTICS_SEED is set; CI never sets them, so they show up as skipped.

$ErrorActionPreference = "Stop"
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))

$projects = @(
    "tests\Batterio.Core.Tests\Batterio.Core.Tests.csproj",
    "tests\Batterio.Startup.Tests\Batterio.Startup.Tests.csproj",
    "tests\Batterio.Windows.Tests\Batterio.Windows.Tests.csproj"
)

foreach ($name in @("BATTERIO_HARDWARE_TESTS", "BATTERIO_ANALYTICS_SEED")) {
    if ([Environment]::GetEnvironmentVariable($name)) {
        throw "$name is set; unset it so the opt-in tests stay skipped."
    }
}

$failed = @()
foreach ($project in $projects) {
    $path = Join-Path $repository $project
    Write-Host "::group::$project"
    dotnet test $path --configuration $Configuration --nologo
    $exitCode = $LASTEXITCODE
    Write-Host "::endgroup::"
    if ($exitCode -ne 0) {
        Write-Host "::error::$project failed with exit code $exitCode."
        $failed += $project
    }
}

if ($failed.Count -gt 0) {
    throw "Test projects failed: $($failed -join ', ')"
}
