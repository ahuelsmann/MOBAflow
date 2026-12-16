# One verdict for a mutation lane that runs as parallel parts (#592). Every part delivered one fresh report of the
# same commit and the same tests, every mutant was judged in exactly one part, and the combined score, calculated as
# Stryker does, reaches the unchanged break threshold of the lane's Stryker configuration.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $LaneName,
    [Parameter(Mandatory)] [string] $PartsDirectory,
    # Result of the workflow job that ran the parts; a failed, cancelled or skipped part is never green.
    [Parameter(Mandatory)] [AllowEmptyString()] [string] $PartsJobResult,
    [string] $ExpectedCommit,
    [string] $RegistryPath = 'MutationTest/mutation-lanes.json',
    [string] $RepositoryRoot = (Split-Path -Parent $PSScriptRoot)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'MutationLaneParts.ps1')

$repositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)
$registry = Get-Content -Raw -LiteralPath (Join-Path $repositoryRoot $RegistryPath) | ConvertFrom-Json
$lane = @($registry.lanes | Where-Object { $_.name -eq $LaneName -and $_.status -eq 'active' })
if ($lane.Count -ne 1) { throw "Expected one active mutation lane named '$LaneName'." }
$parts = @(Get-MutationLaneParts $lane[0])
if ($parts.Count -eq 0) { throw "Mutation lane '$LaneName' has no parts." }
$config = (Get-Content -Raw -LiteralPath (Join-Path $repositoryRoot $lane[0].'stryker-config') | ConvertFrom-Json).'stryker-config'
$thresholds = $config.PSObject.Properties['thresholds']
if ($null -eq $thresholds -or $null -eq $thresholds.Value.PSObject.Properties['break']) {
    throw "Stryker configuration of lane '$LaneName' has no break threshold."
}
[decimal] $breakThreshold = $thresholds.Value.'break'

if ($PartsJobResult -ne 'success') { throw "The mutation parts of lane '$LaneName' did not succeed (job result: '$PartsJobResult')." }
if (-not (Test-Path -LiteralPath $PartsDirectory -PathType Container)) { throw "Mutation parts directory does not exist: $PartsDirectory" }

$resultFiles = @(Get-ChildItem -LiteralPath $PartsDirectory -Recurse -File -Filter 'part-result.json')
$results = @{}
foreach ($file in $resultFiles) {
    $result = Get-Content -Raw -LiteralPath $file.FullName | ConvertFrom-Json
    $name = [string] $result.part
    if (@($parts | Where-Object { $_.Name -eq $name }).Count -eq 0) { throw "Mutation part '$name' is not in the registry for lane '$LaneName'." }
    if ($results.ContainsKey($name)) { throw "Mutation part '$name' was delivered more than once." }
    if ($result.lane -ne $LaneName) { throw "Mutation part '$name' belongs to lane '$($result.lane)', not '$LaneName'." }
    $results[$name] = [pscustomobject] @{ Result = $result; Directory = $file.Directory.FullName }
}
foreach ($part in $parts) {
    if (-not $results.ContainsKey($part.Name)) { throw "Missing mutation part '$($part.Name)' of lane '$LaneName'; no result was delivered." }
}
$commits = @($results.Values | ForEach-Object { [string] $_.Result.commit } | Sort-Object -Unique)
if ($commits.Count -ne 1 -or ($ExpectedCommit -and $commits[0] -ne $ExpectedCommit)) {
    throw "Mutation parts come from different commits: $($commits -join ', ')$(if ($ExpectedCommit) { " (run: $ExpectedCommit)" })."
}

$scoredStatuses = @('Killed', 'Survived', 'Timeout', 'NoCoverage')
$mutateFilterReason = 'Removed by mutate filter'
$seen = @{}          # id -> source description, to detect parts built from different sources
$scoredIn = @{}      # id -> part that scored it
$pathOf = @{}        # id -> source file, to find the part that owns it
$reportedBy = @{}    # part -> ids it reported itself, not as removed by the mutate filter
$testNames = $null
$sourceFiles = $null
$rows = [Collections.Generic.List[object]]::new()
$outside = [Collections.Generic.List[string]]::new()
foreach ($part in $parts) {
    $entry = $results[$part.Name]
    $reportFile = Join-Path $entry.Directory ([string] $entry.Result.reportPath)
    if (-not (Test-Path -LiteralPath $reportFile -PathType Leaf)) { throw "Missing mutation report of part '$($part.Name)': $reportFile" }
    $report = Get-Content -Raw -LiteralPath $reportFile | ConvertFrom-Json
    $root = [IO.Path]::GetFullPath([string] $report.projectRoot)

    $names = @($report.testFiles.PSObject.Properties | ForEach-Object { @($_.Value.tests) } | ForEach-Object { [string] $_.name } | Sort-Object -CaseSensitive) -join "`n"
    if ($null -eq $testNames) { $testNames = $names }
    elseif ($names -cne $testNames) { throw "Mutation parts ran different tests (part '$($part.Name)' differs)." }

    $counts = @{ Killed = 0; Survived = 0; Timeout = 0; NoCoverage = 0 }
    $files = [Collections.Generic.List[string]]::new()
    $idsInReport = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $reportedBy[$part.Name] = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($fileProperty in $report.files.PSObject.Properties) {
        $relative = [IO.Path]::GetRelativePath($root, [IO.Path]::GetFullPath($fileProperty.Name)).Replace('\', '/')
        $files.Add($relative)
        foreach ($mutant in @($fileProperty.Value.mutants)) {
            $id = [string] $mutant.id
            $location = $mutant.location
            $source = "$relative|$($mutant.mutatorName)|$($mutant.replacement)|$($location.start.line):$($location.start.column)-$($location.end.line):$($location.end.column)"
            if ($seen.ContainsKey($id) -and $seen[$id] -ne $source) {
                throw "Mutation parts were built from different sources: mutant $id is '$($seen[$id])' in one part and '$source' in part '$($part.Name)'."
            }
            $seen[$id] = $source
            $pathOf[$id] = $relative
            if (-not $idsInReport.Add($id)) { throw "Mutant $id ($source) is listed more than once in part '$($part.Name)'." }
            $status = [string] $mutant.status
            $reasonProperty = $mutant.PSObject.Properties['statusReason']
            $reason = if ($null -eq $reasonProperty) { '' } else { [string] $reasonProperty.Value }
            if ($status -eq 'Ignored' -and $reason -eq $mutateFilterReason) { continue }
            [void] $reportedBy[$part.Name].Add($id)
            if ($status -notin $scoredStatuses) { continue }
            if ($scoredIn.ContainsKey($id) -and $scoredIn[$id] -ne $part.Name) {
                throw "Mutant $id ($source) was judged in more than one part: '$($scoredIn[$id])' and '$($part.Name)'."
            }
            $scoredIn[$id] = $part.Name
            if (@(Get-MutationPartsOfPath @($part) $relative).Count -eq 0) {
                $outside.Add("Mutant $id was judged in part '$($part.Name)' although its file '$relative' lies outside its part.")
            }
            $counts[$status]++
        }
    }
    $fileList = @($files | Sort-Object) -join "`n"
    if ($null -eq $sourceFiles) { $sourceFiles = $fileList }
    elseif ($fileList -ne $sourceFiles) { throw "Mutation parts were built from different sources: the source files of part '$($part.Name)' differ." }

    $tested = $counts.Killed + $counts.Survived + $counts.Timeout
    if ($tested -eq 0) { throw "No mutant was tested in part '$($part.Name)'." }
    $rows.Add([pscustomobject] @{ Name = $part.Name; Seconds = [int] $entry.Result.durationSeconds; Counts = $counts; Tested = $tested })
}
if ($outside.Count -gt 0) { throw $outside[0] }
# The part that owns a file must report each of its mutants itself; a status in a foreign part does not replace that.
$ownerOfPath = @{}
foreach ($id in $seen.Keys) {
    $path = $pathOf[$id]
    if (-not $ownerOfPath.ContainsKey($path)) { $ownerOfPath[$path] = @(Get-MutationPartsOfPath $parts $path) }
    $owners = $ownerOfPath[$path]
    if ($owners.Count -ne 1 -or -not $reportedBy[$owners[0]].Contains($id)) { throw "Mutant $id ($($seen[$id])) was judged in no part that owns its file." }
}

function Get-Score($Counts) {
    $denominator = [decimal] ($Counts.Killed + $Counts.Timeout + $Counts.Survived + $Counts.NoCoverage)
    if ($denominator -eq 0) { return $null }
    return [decimal] ($Counts.Killed + $Counts.Timeout) * 100 / $denominator
}
function Format-Score($Score) { if ($null -eq $Score) { 'n/a' } else { $Score.ToString('F2', [Globalization.CultureInfo]::InvariantCulture) + ' %' } }
function Format-Duration([int] $Seconds) { '{0}:{1:00}:{2:00}' -f [math]::Floor($Seconds / 3600), [math]::Floor(($Seconds % 3600) / 60), ($Seconds % 60) }

$combined = @{ Killed = 0; Survived = 0; Timeout = 0; NoCoverage = 0 }
foreach ($row in $rows) { foreach ($status in $combined.Keys.Clone()) { $combined[$status] += $row.Counts[$status] } }
$lines = [Collections.Generic.List[string]]::new()
$lines.Add(('{0,-24} {1,10} {2,8} {3,10}' -f 'Part', 'Duration', 'Tested', 'Score'))
foreach ($row in $rows) {
    $lines.Add(('{0,-24} {1,10} {2,8} {3,10}' -f $row.Name, (Format-Duration $row.Seconds), $row.Tested, (Format-Score (Get-Score $row.Counts))))
}
$combinedScore = Get-Score $combined
$combinedTested = $combined.Killed + $combined.Survived + $combined.Timeout
$longest = ($rows | Measure-Object -Property Seconds -Maximum).Maximum
$lines.Add(('{0,-24} {1,10} {2,8} {3,10}' -f 'Combined (slowest part)', (Format-Duration ([int] $longest)), $combinedTested, (Format-Score $combinedScore)))
$lines | ForEach-Object { Write-Host $_ }
Write-Host "Killed $($combined.Killed), survived $($combined.Survived), timeout $($combined.Timeout), no coverage $($combined.NoCoverage); break threshold $breakThreshold %."
if ($env:GITHUB_STEP_SUMMARY) {
    $summary = @("### $LaneName mutation lane", '', '| Part | Duration | Tested | Score |', '|---|---|---|---|')
    foreach ($row in $rows) { $summary += "| $($row.Name) | $(Format-Duration $row.Seconds) | $($row.Tested) | $(Format-Score (Get-Score $row.Counts)) |" }
    $summary += "| **Combined** | $(Format-Duration ([int] $longest)) | $combinedTested | **$(Format-Score $combinedScore)** (break $breakThreshold %) |"
    $summary | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
}
if ($null -eq $combinedScore) { throw "No scored mutant in lane '$LaneName'." }
# Stryker fails below the threshold, not at it, and compares the unrounded score.
if ($combinedScore -lt $breakThreshold) {
    throw "Combined mutation score $(Format-Score $combinedScore) is below the break threshold $breakThreshold % of lane '$LaneName'."
}
Write-Host "Mutation lane '$LaneName' passed with $(Format-Score $combinedScore)."
