[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('api', 'backend', 'common', 'contracts', 'domain', 'shared-ui', 'speech-base', 'track-plan-renderer')] [string] $LaneName,
    [Parameter(Mandatory)] [string] $OutputPath,
    # A lane with parts runs one part (its mutate patterns, no break threshold: the verdict job judges the whole lane).
    # Without a part name the lane runs completely with its own threshold.
    [string] $PartName
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = [IO.Path]::GetFullPath($OutputPath, $repositoryRoot)
# A fresh directory prevents an old successful report/TRX from masking a missing or interrupted run.
if (Test-Path -LiteralPath $outputRoot) { throw "Mutation output directory already exists: $outputRoot" }
$coverageParameters = @{ LaneName = $LaneName; PassThru = $true }
if ($PartName) { $coverageParameters.PartName = $PartName }
$inputs = & (Join-Path $PSScriptRoot 'Test-MutationLaneCoverage.ps1') @coverageParameters
$startedAt = [datetime]::UtcNow
[void] [IO.Directory]::CreateDirectory($outputRoot)
$baselinePaths = @()
Push-Location $repositoryRoot
try {
    for ($index = 0; $index -lt $inputs.TestProjects.Count; $index++) {
        $baselineDirectory = Join-Path $outputRoot "baseline/$index"
        & dotnet test $inputs.TestProjects[$index] --configuration $inputs.Configuration --framework $inputs.Framework `
            --logger 'trx;LogFileName=baseline.trx' --results-directory $baselineDirectory
        if ($LASTEXITCODE -ne 0) { throw "Ordinary tests failed for mutation lane '$LaneName'." }
        $baselinePaths += Join-Path $baselineDirectory 'baseline.trx'
    }
    & (Join-Path $PSScriptRoot 'Test-TestRunResults.ps1') -Path $baselinePaths
    Push-Location (Split-Path -Parent $inputs.ConfigPath)
    try {
        # Stryker writes its log below the output root only with --log-to-file; CI archives that directory.
        $strykerArguments = @('--config-file', $inputs.ConfigPath, '--skip-version-check', '--log-to-file', '--output', $outputRoot)
        # One part never breaks on its own score: a part may be weaker than the lane threshold as long as the combined score holds.
        if ($PartName) {
            $strykerArguments += @('--break-at', '0')
            foreach ($pattern in $inputs.MutatePatterns) { $strykerArguments += @('--mutate', $pattern) }
        }
        & dotnet stryker @strykerArguments
        if ($LASTEXITCODE -ne 0) { throw "Stryker failed for mutation lane '$LaneName' (exit $LASTEXITCODE)." }
    }
    finally { Pop-Location }
    $reports = @(Get-ChildItem -LiteralPath $outputRoot -Recurse -File -Filter 'mutation-report.json')
    if ($reports.Count -ne 1) { throw "Expected one fresh mutation report; found $($reports.Count)." }
    & (Join-Path $PSScriptRoot 'Test-MutationRunResults.ps1') -ReportPath $reports[0].FullName `
        -BaselinePath $baselinePaths -TestFilePath $inputs.TestFiles -ProductionRoot $inputs.ProductionRoot -StartedAt $startedAt
    if ($PartName) {
        # The verdict job accepts only parts of one commit, with their duration for the job summary.
        $finishedAt = [datetime]::UtcNow
        $commit = (& git rev-parse HEAD).Trim()
        if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Could not determine the commit of the mutation run.' }
        [ordered] @{
            lane = $LaneName
            part = $PartName
            commit = $commit
            startedUtc = $startedAt.ToString('o')
            finishedUtc = $finishedAt.ToString('o')
            durationSeconds = [int] ($finishedAt - $startedAt).TotalSeconds
            reportPath = [IO.Path]::GetRelativePath($outputRoot, $reports[0].FullName).Replace('\', '/')
            mutate = @($inputs.MutatePatterns)
        } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $outputRoot 'part-result.json') -Encoding utf8
    }
}
finally { Pop-Location }
