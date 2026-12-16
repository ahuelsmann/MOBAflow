[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('mobaflow-mutation-guards-' + [guid]::NewGuid().ToString('N'))
[void] [IO.Directory]::CreateDirectory($fixture)
$checks = 0
$laneGuard = Join-Path $PSScriptRoot 'Test-MutationLaneCoverage.ps1'
$runGuard = Join-Path $PSScriptRoot 'Test-MutationRunResults.ps1'

function Write-Fixture([string] $RelativePath, [string] $Content) {
    $path = Join-Path $fixture $RelativePath
    [void] [IO.Directory]::CreateDirectory((Split-Path -Parent $path))
    [IO.File]::WriteAllText($path, $Content)
    return $path
}
function Assert-Succeeds([string] $Script, [hashtable] $Parameters, [string] $Scenario) {
    try { & $Script @Parameters | Out-Null }
    catch { throw "Expected success for '$Scenario': $($_.Exception.Message)" }
    $script:checks++
}
function Assert-Fails([string] $Script, [hashtable] $Parameters, [string] $Scenario, [string] $ExpectedMessage) {
    $message = $null
    try { & $Script @Parameters | Out-Null }
    catch { $message = $_.Exception.Message }
    if ($null -eq $message -or $message -notlike "*$ExpectedMessage*") {
        throw "Expected '$ExpectedMessage' for '$Scenario', got '$message'."
    }
    $script:checks++
}
function Write-HostProject([string] $CompileItems) {
    [void] (Write-Fixture 'MutationTest/Host.csproj' @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup>
  <ItemGroup>$CompileItems<ProjectReference Include="../Common/Common.csproj" /></ItemGroup>
</Project>
"@)
}
function Write-Report([string] $Status = 'Killed', [string] $TestId = 'test-1', [string] $FilePath = $script:testFile) {
    $report = @{
        projectRoot = Join-Path $fixture 'Common'
        testFiles = @{ $FilePath = @{ tests = @(@{ id = $TestId; name = 'SettingsTests.SettingsTest' }) } }
        files = @{ 'Settings.cs' = @{ mutants = @(@{ id = '0'; status = $Status; killedBy = @($TestId); coveredBy = @($TestId) }) } }
    }
    return Write-Fixture 'mutation-report.json' ($report | ConvertTo-Json -Depth 12)
}

try {
    $script:testFile = Write-Fixture 'Test/Speech/SpeechSettingsTests.cs' '[TestFixture] class SettingsTests { [Test] void SettingsTest() {} }'
    [void] (Write-Fixture 'Common/Common.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>')
    $registry = @{ lanes = @(
        @{ name = 'common'; status = 'active'; 'test-directories' = @(); 'test-files' = @('Test/Speech/SpeechSettingsTests.cs');
            'production-projects' = @('Common/Common.csproj'); 'stryker-config' = 'MutationTest/stryker-config.json' },
        @{ name = 'speech'; status = 'planned'; 'test-directories' = @('Test/Speech'); 'production-projects' = @() }
    ) }
    [void] (Write-Fixture 'MutationTest/mutation-lanes.json' ($registry | ConvertTo-Json -Depth 8))
    $config = @{ 'stryker-config' = @{ project = 'Common.csproj'; 'test-projects' = @('Host.csproj');
        'target-framework' = 'net10.0'; configuration = 'Debug' } }
    [void] (Write-Fixture 'MutationTest/stryker-config.json' ($config | ConvertTo-Json -Depth 8))
    $laneParameters = @{ RepositoryRoot = $fixture }
    Write-HostProject ''
    Assert-Fails $laneGuard $laneParameters 'registered Speech tests omitted from host' 'Registered tests missing'
    Write-HostProject '<Compile Include="../Test/Speech/*.cs" />'
    $projectPath = Join-Path $fixture 'MutationTest/Host.csproj'
    $validProject = Get-Content -Raw -LiteralPath $projectPath
    [void] (Write-Fixture 'MutationTest/Host.csproj' ($validProject.Replace('<ProjectReference Include="../Common/Common.csproj" />', '')))
    Assert-Fails $laneGuard $laneParameters 'host does not reference mutation target' 'does not reference'
    [void] (Write-Fixture 'MutationTest/Host.csproj' $validProject)
    Assert-Succeeds $laneGuard $laneParameters 'wildcard includes Speech tests'

    # Lanes may be split into parts with their own Stryker mutate patterns (#592). Every production file must fall into
    # exactly one part, otherwise a mutant would be tested twice or never.
    [void] (Write-Fixture 'Common/A.cs' 'class A {}')
    [void] (Write-Fixture 'Common/Sub/B.cs' 'class B {}')
    [void] (Write-Fixture 'Common/obj/Generated.cs' 'class Generated {}')
    function Set-Parts($Parts) {
        if ($null -eq $Parts) { $registry.lanes[0].Remove('parts') } else { $registry.lanes[0]['parts'] = $Parts }
        [void] (Write-Fixture 'MutationTest/mutation-lanes.json' ($registry | ConvertTo-Json -Depth 8))
    }
    $splitParts = @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'sub'; mutate = @('Sub/**') })
    Set-Parts $splitParts
    Assert-Succeeds $laneGuard $laneParameters 'parts that cover every production file exactly once'
    Assert-Succeeds $laneGuard @{ RepositoryRoot = $fixture; LaneName = 'common'; PartName = 'sub' } 'known part name'
    $selected = & $laneGuard -RepositoryRoot $fixture -LaneName common -PartName sub -PassThru
    if (($selected.MutatePatterns -join '|') -ne 'Sub/**' -or $selected.PartName -ne 'sub') { throw 'Expected the part patterns from the registry.' }
    $checks++
    $whole = & $laneGuard -RepositoryRoot $fixture -LaneName common -PassThru
    if ($whole.MutatePatterns.Count -ne 0 -or $null -ne $whole.PartName) { throw 'A lane run without a part name must run completely.' }
    $checks++
    Assert-Fails $laneGuard @{ RepositoryRoot = $fixture; LaneName = 'common'; PartName = 'nope' } 'unknown part name' 'Unknown mutation part'
    Assert-Fails $laneGuard @{ RepositoryRoot = $fixture; PartName = 'sub' } 'part name without a lane' 'requires a lane name'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'sub'; mutate = @() })
    Assert-Fails $laneGuard $laneParameters 'part without patterns' 'has no mutate patterns'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'sub'; mutate = @('Sub/**', ' ') })
    Assert-Fails $laneGuard $laneParameters 'blank pattern' 'has no mutate patterns'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'rest'; mutate = @('Sub/**') })
    Assert-Fails $laneGuard $laneParameters 'duplicate part names' 'Duplicate mutation part'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'REST'; mutate = @('Sub/**') })
    Assert-Fails $laneGuard $laneParameters 'part names that differ only by case' 'Duplicate mutation part'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ mutate = @('Sub/**') })
    Assert-Fails $laneGuard $laneParameters 'part without a name' 'has no name'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs') }, @{ name = 'sub'; mutate = @('Sub/**') })
    Assert-Fails $laneGuard $laneParameters 'file in two parts' 'more than one mutation part'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') })
    Assert-Fails $laneGuard $laneParameters 'file in no part' 'not covered by any mutation part'
    Set-Parts @(@{ name = 'rest'; mutate = @('!Sub/**', '**/*.cs') }, @{ name = 'sub'; mutate = @('Sub/**') })
    Assert-Fails $laneGuard $laneParameters 'inclusion after exclusion is ambiguous' 'must come after all inclusions'
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**', '!A.cs') }, @{ name = 'sub'; mutate = @('Sub/**', 'A.cs') })
    Assert-Succeeds $laneGuard $laneParameters 'literal file pattern moves one file to another part'
    [void] (Write-Fixture 'Common/Sub/Deeper/C.cs' 'class C {}')
    # Stryker compares case-sensitively and reads './', blanks, brackets and braces in its own way. A pattern that the two
    # could read differently would leave files untested without any failure, so the guard rejects it.
    Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'sub'; mutate = @('sub/**') })
    Assert-Fails $laneGuard $laneParameters 'pattern with another case than the folder' 'not covered by any mutation part'
    foreach ($pattern in @('./Sub/**', ' Sub/**', 'Sub/** ', '/Sub/**', 'Sub\**', 'Sub/../Sub/**', 'Sub/[A-Z]*.cs', 'Sub/B.cs{1..50}', 'Sub**', '! Sub/**', '!!Sub/**', '!Su*/**', '!**/Common/Sub/**', '**/Sub/**', 'Sub/*.cs', 'Sub/?.cs', '**', 'Sub', 'Sub/B.CS', "**/*$([char] 0xAD).cs", "Sub/B$([char] 0xAD).cs")) {
        Set-Parts @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'sub'; mutate = @('Sub/**', $pattern) })
        Assert-Fails $laneGuard $laneParameters "ambiguous pattern '$pattern'" 'unsupported mutate pattern'
    }

    Set-Parts $splitParts
    Assert-Succeeds $laneGuard $laneParameters 'new file below a part folder lands in that part'
    Remove-Item -LiteralPath (Join-Path $fixture 'Common/Sub/Deeper') -Recurse -Force
    Set-Parts $null
    Assert-Fails $laneGuard @{ RepositoryRoot = $fixture; LaneName = 'common'; PartName = 'sub' } 'part of a lane without parts' 'has no parts'
    Assert-Succeeds $laneGuard $laneParameters 'lane without parts works as before'
    $validTest = Get-Content -Raw -LiteralPath $testFile
    foreach ($name in 'TestName = "Short frame"', 'TestName="label"', 'TestName = nameof(Label)') {
        [void] (Write-Fixture 'Test/Speech/SpeechSettingsTests.cs' "[TestFixture] class SettingsTests { [TestCase(1, $name)] void SettingsTest(int n) {} }")
        Assert-Fails $laneGuard $laneParameters "renamed case without its method name: $name" 'without the method name'
    }
    foreach ($call in '.SetName("label")', '.SetName ("label")', ".SetName(`n    `"label`")") {
        [void] (Write-Fixture 'Test/Speech/SpeechSettingsTests.cs' "[TestFixture] class SettingsTests { [TestCaseSource(nameof(Cases))] void SettingsTest(int n) {} static object[] Cases = [new TestCaseData(1)$call]; }")
        Assert-Fails $laneGuard $laneParameters "SetName without the method name: $call" 'without the method name'
    }
    [void] (Write-Fixture 'Test/Speech/SpeechSettingsTests.cs' "// not TestName = `"label`"`n[TestFixture] class SettingsTests {`n    /// <summary>Never TestName = `"label`".</summary>`n    [Test] void SettingsTest() {} }")
    Assert-Succeeds $laneGuard $laneParameters 'comment lines may show the rejected form'
    [void] (Write-Fixture 'Test/Speech/SpeechSettingsTests.cs' '[TestFixture] class SettingsTests { [TestCase(1, TestName = "{m}(one)")] void SettingsTest(int n) {} static object[] Cases = [new TestCaseData(1).SetName("{m}(two)"), new TestCaseData(2).SetArgDisplayNames("three")]; }')
    Assert-Succeeds $laneGuard $laneParameters 'renamed cases that keep their method name'
    [void] (Write-Fixture 'Test/Speech/SpeechSettingsTests.cs' $validTest)
    Assert-Succeeds $laneGuard @{ RepositoryRoot = $fixture; RequireActive = $true } 'active and planned overlap is active'
    Write-HostProject '<Compile Include="../Test/Speech/*.cs" /><Compile Remove="../Test/Speech/SpeechSettingsTests.cs" Condition="''$(Configuration)'' == ''Debug''" />'
    Assert-Fails $laneGuard $laneParameters 'effective conditional Compile Remove' 'Registered tests missing'
    Write-HostProject '<Compile Include="../Test/Speech/*.cs" />'
    $config.'stryker-config'['test-case-filter'] = 'FullyQualifiedName~OtherTests'
    [void] (Write-Fixture 'MutationTest/stryker-config.json' ($config | ConvertTo-Json -Depth 8))
    Assert-Fails $laneGuard $laneParameters 'filtered test cases' 'must not filter'
    $config.'stryker-config'.Remove('test-case-filter')
    $config.'stryker-config'.project = 'Wrong.csproj'
    [void] (Write-Fixture 'MutationTest/stryker-config.json' ($config | ConvertTo-Json -Depth 8))
    Assert-Fails $laneGuard $laneParameters 'wrong mutation target' 'production project does not match'
    Assert-Fails $laneGuard @{ RepositoryRoot = $fixture; LaneName = 'speech' } 'planned lane cannot be executed' 'Expected one active'
    [void] (Write-Fixture 'Test/Unmapped.cs' '[Test] class OtherTests {}')
    Assert-Fails $laneGuard $laneParameters 'unregistered new test fixture' 'without a mutation lane'
    Remove-Item -LiteralPath (Join-Path $fixture 'Test/Unmapped.cs')
    $registry.lanes[0].status = 'planned'
    [void] (Write-Fixture 'MutationTest/mutation-lanes.json' ($registry | ConvertTo-Json -Depth 8))
    Assert-Fails $laneGuard @{ RepositoryRoot = $fixture; RequireActive = $true } 'only planned is not active' 'only to planned'

    # Activating Speech.Base must include its cache fixture and reference the actual production assembly.
    [void] (Write-Fixture 'Test/Speech/AudioCacheTests.cs' '[TestFixture] class AudioCacheTests { [Test] void CacheTest() {} }')
    [void] (Write-Fixture 'Speech.Base/Speech.Base.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>')
    $registry.lanes += @{
        name = 'speech-base'; status = 'active'; 'test-directories' = @(); 'test-files' = @('Test/Speech/AudioCacheTests.cs');
        'production-projects' = @('Speech.Base/Speech.Base.csproj'); 'stryker-config' = 'MutationTest/stryker-speech-base-config.json'
    }
    [void] (Write-Fixture 'MutationTest/mutation-lanes.json' ($registry | ConvertTo-Json -Depth 8))
    [void] (Write-Fixture 'MutationTest/stryker-speech-base-config.json' (@{
        'stryker-config' = @{ project = 'Speech.Base.csproj'; 'test-projects' = @('Speech.csproj');
            'target-framework' = 'net10.0'; configuration = 'Debug' }
    } | ConvertTo-Json -Depth 8))
    $speechProject = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><ProjectReference Include="../Speech.Base/Speech.Base.csproj" />{0}</ItemGroup></Project>'
    [void] (Write-Fixture 'MutationTest/Speech.csproj' ($speechProject -f ''))
    $speechParameters = @{ RepositoryRoot = $fixture; LaneName = 'speech-base' }
    Assert-Fails $laneGuard $speechParameters 'active Speech.Base host omits AudioCacheTests' 'Registered tests missing'
    $speechCompile = '<Compile Include="../Test/Speech/AudioCacheTests.cs" />'
    [void] (Write-Fixture 'MutationTest/Speech.csproj' ($speechProject -f $speechCompile))
    Assert-Succeeds $laneGuard $speechParameters 'active Speech.Base host includes its cache fixture'
    [void] (Write-Fixture 'MutationTest/Speech.csproj' (($speechProject -f $speechCompile).Replace('../Speech.Base/Speech.Base.csproj', '../Common/Common.csproj')))
    Assert-Fails $laneGuard $speechParameters 'Speech.Base host references only Common' 'does not reference'

    $started = [datetime]::UtcNow.AddSeconds(-2)
    $passingBaseline = '<TestRun><TestDefinitions><UnitTest><TestMethod className="SettingsTests" name="SettingsTest" /></UnitTest></TestDefinitions><ResultSummary><Counters total="1" executed="1" passed="1" /></ResultSummary></TestRun>'
    $baseline = Write-Fixture 'baseline.trx' $passingBaseline
    $parameters = @{ ReportPath = (Write-Report); BaselinePath = @($baseline); TestFilePath = @($testFile);
        ProductionRoot = (Join-Path $fixture 'Common'); StartedAt = $started }
    Assert-Succeeds $runGuard $parameters 'completed mutation run'
    [void] (Write-Fixture 'baseline.trx' ($passingBaseline.Replace('SettingsTest"', 'OtherTest"')))
    Assert-Fails $runGuard $parameters 'same count but different test cases' 'test cases do not match'
    [void] (Write-Fixture 'baseline.trx' $passingBaseline)
    $unicodeBaseline = $passingBaseline.Replace('SettingsTest"', 'SettingsTest(\ud83d\udd0d)"')
    [void] (Write-Fixture 'baseline.trx' $unicodeBaseline)
    $unicodeReport = Get-Content -Raw -LiteralPath $parameters.ReportPath | ConvertFrom-Json -AsHashtable
    $unicodeReport.testFiles[$testFile].tests[0].name = 'SettingsTests.SettingsTest(' + [char]::ConvertFromUtf32(0x1F50D) + ')'
    [void] (Write-Fixture 'mutation-report.json' ($unicodeReport | ConvertTo-Json -Depth 12))
    Assert-Succeeds $runGuard $parameters 'TRX escaped surrogate pairs match Stryker Unicode names'
    [void] (Write-Fixture 'baseline.trx' $passingBaseline)
    [void] (Write-Report)
    $invalidReport = Get-Content -Raw -LiteralPath $parameters.ReportPath | ConvertFrom-Json -AsHashtable
    $invalidReport.files['Settings.cs'].mutants[0].killedBy = @('absent-test')
    [void] (Write-Fixture 'mutation-report.json' ($invalidReport | ConvertTo-Json -Depth 12))
    Assert-Fails $runGuard $parameters 'unknown test reference' 'test absent from the report'
    $invalidReport.files['Settings.cs'].mutants[0].killedBy = @()
    [void] (Write-Fixture 'mutation-report.json' ($invalidReport | ConvertTo-Json -Depth 12))
    Assert-Fails $runGuard $parameters 'killed mutant without executed test' 'no test execution evidence'
    [void] (Write-Report)
    $invalidReport = Get-Content -Raw -LiteralPath $parameters.ReportPath | ConvertFrom-Json -AsHashtable
    $invalidReport.testFiles[$testFile].tests += $invalidReport.testFiles[$testFile].tests[0]
    [void] (Write-Fixture 'mutation-report.json' ($invalidReport | ConvertTo-Json -Depth 12))
    Assert-Fails $runGuard $parameters 'duplicate test IDs' 'empty or duplicate'
    [void] (Write-Report)
    $invalidReport = Get-Content -Raw -LiteralPath $parameters.ReportPath | ConvertFrom-Json -AsHashtable
    $invalidReport.files['Settings.cs'].mutants = @()
    [void] (Write-Fixture 'mutation-report.json' ($invalidReport | ConvertTo-Json -Depth 12))
    Assert-Fails $runGuard $parameters 'zero mutants' 'No mutants were executed'
    [void] (Write-Report)
    [void] (Write-Report 'Survived')
    Assert-Succeeds $runGuard $parameters 'surviving mutant is measured, not unfinished'
    foreach ($status in @('Pending', 'NotRun', 'Unexpected')) {
        [void] (Write-Report $status)
        Assert-Fails $runGuard $parameters "unfinished status $status" 'unfinished or unknown'
    }
    foreach ($status in @('Ignored', 'CompileError', 'NoCoverage')) {
        [void] (Write-Report $status)
        Assert-Fails $runGuard $parameters "no executed mutants ($status)" 'No mutants were executed'
    }
    [void] (Write-Report 'Killed' 'test-1' (Join-Path $fixture 'Test/Other.cs'))
    Assert-Fails $runGuard $parameters 'missing registered test in report' 'missing from mutation report'
    [void] (Write-Report)
    [IO.File]::SetLastWriteTimeUtc($parameters.ReportPath, $started.AddMinutes(-1))
    Assert-Fails $runGuard $parameters 'stale successful report' 'older than this run'
    [void] (Write-Report)
    [IO.File]::SetLastWriteTimeUtc($baseline, $started.AddMinutes(-1))
    Assert-Fails $runGuard $parameters 'stale ordinary baseline' 'baseline is older'
    [void] (Write-Fixture 'baseline.trx' $passingBaseline)
    $parameters.ProductionRoot = Join-Path $fixture 'Wrong'
    Assert-Fails $runGuard $parameters 'report for wrong production assembly' 'different production project'
    $parameters.ProductionRoot = Join-Path $fixture 'Common'
    [void] (Write-Fixture 'baseline.trx' ($passingBaseline.Replace('total="1" executed="1" passed="1"', 'total="2" executed="2" passed="2"')))
    Assert-Fails $runGuard $parameters 'report omits a discovered case' 'ordinary baseline passed 2'
    [void] (Write-Fixture 'baseline.trx' '<TestRun><ResultSummary><Counters total="2" executed="1" passed="1" /></ResultSummary></TestRun>')
    Assert-Fails $runGuard $parameters 'ordinary tests skip themselves' 'did not run'
    [void] (Write-Fixture 'baseline.trx' '<TestRun><ResultSummary><Counters total="1" executed="1" passed="0" /></ResultSummary></TestRun>')
    Assert-Fails $runGuard $parameters 'ordinary tests fail' 'did not pass'
    [void] (Write-Fixture 'baseline.trx' '<TestRun><ResultSummary><Counters total="0" executed="0" passed="0" /></ResultSummary></TestRun>')
    Assert-Fails $runGuard $parameters 'zero tests is not validation' 'Only 0 tests passed'
    Remove-Item -LiteralPath $parameters.ReportPath
    Assert-Fails $runGuard $parameters 'missing mutation report' 'does not exist'
    foreach ($lane in @('api', 'backend', 'common', 'contracts', 'domain', 'shared-ui', 'speech-base', 'track-plan-renderer')) {
        Assert-Fails (Join-Path $PSScriptRoot 'Invoke-MutationLane.ps1') @{ LaneName = $lane; OutputPath = $fixture } `
            "runner accepts $lane but rejects pre-existing outputs" 'already exists'
    }

    # The runner rejects an unknown or misplaced part before it builds or tests anything (#592).
    $runner = Join-Path $PSScriptRoot 'Invoke-MutationLane.ps1'
    Assert-Fails $runner @{ LaneName = 'backend'; PartName = 'nope'; OutputPath = (Join-Path $fixture 'runner-unknown') } 'runner with unknown part' 'Unknown mutation part'
    Assert-Fails $runner @{ LaneName = 'domain'; PartName = 'core'; OutputPath = (Join-Path $fixture 'runner-no-parts') } 'runner with part on a lane without parts' 'has no parts'

    # One verdict for a split lane: every part delivered one fresh report, the mutants are judged exactly once and the
    # combined score uses Stryker's formula (#592).
    $verdictScript = Join-Path $PSScriptRoot 'Test-MutationLaneVerdict.ps1'
    $verdictRoot = Join-Path $fixture 'verdict'
    $verdictParts = Join-Path $verdictRoot 'parts'
    [void] (Write-Fixture 'verdict/MutationTest/mutation-lanes.json' (@{ lanes = @(@{
        name = 'common'; status = 'active'; 'stryker-config' = 'MutationTest/stryker-config.json'
        'production-projects' = @('Common/Common.csproj')
        parts = @(@{ name = 'rest'; mutate = @('**/*.cs', '!Sub/**') }, @{ name = 'sub'; mutate = @('Sub/**') })
    }) } | ConvertTo-Json -Depth 8))
    [void] (Write-Fixture 'verdict/MutationTest/stryker-config.json' (@{ 'stryker-config' = @{ project = 'Common.csproj'
        thresholds = @{ high = 80; low = 60; 'break' = 47 } } } | ConvertTo-Json -Depth 8))
    $commit = 'a' * 40
    $script:mutantId = 0
    function New-Mutants([string] $File, [hashtable] $Counts, [string] $Reason = $null) {
        foreach ($status in $Counts.Keys) {
            for ($i = 0; $i -lt $Counts[$status]; $i++) {
                $id = [string] $script:mutantId++
                $mutant = [ordered] @{ id = $id; mutatorName = 'Boolean'; replacement = 'false'; status = $status
                    location = @{ start = @{ line = $script:mutantId; column = 1 }; end = @{ line = $script:mutantId; column = 5 } } }
                if ($Reason) { $mutant.statusReason = $Reason }
                if ($status -eq 'Killed') { $mutant.killedBy = @('t1') }
                [pscustomobject] $mutant
            }
        }
    }
    function Write-Part([string] $Name, [object[]] $Mutants, [hashtable] $Overrides = @{}) {
        $directory = Join-Path $verdictParts $Name
        if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Recurse -Force }
        $root = Join-Path $verdictRoot 'Common'
        $tests = if ($Overrides.ContainsKey('Tests')) { $Overrides['Tests'] } else { @('Moba.Tests.A', 'Moba.Tests.B') }
        $byFile = @{}
        foreach ($mutant in $Mutants) {
            $file = Join-Path $root $(if ($mutant.File) { $mutant.File } else { 'A.cs' })
            if (-not $byFile.ContainsKey($file)) { $byFile[$file] = @() }
            $byFile[$file] += $mutant.Mutant
        }
        $files = @{}
        foreach ($file in @((Join-Path $root 'A.cs'), (Join-Path $root 'Sub/B.cs'))) { $files[$file] = @{ mutants = @() } }
        foreach ($file in $byFile.Keys) { $files[$file] = @{ mutants = @($byFile[$file]) } }
        $report = @{ projectRoot = $root; testFiles = @{ 'Test/T.cs' = @{ tests = @($tests | ForEach-Object { @{ id = "id-$_"; name = $_ } }) } }; files = $files }
        [void] (Write-Fixture "verdict/parts/$Name/reports/mutation-report.json" ($report | ConvertTo-Json -Depth 12))
        $result = @{ lane = 'common'; part = $Name; commit = $(if ($Overrides.ContainsKey('Commit')) { $Overrides['Commit'] } else { $commit })
            startedUtc = '2026-12-16T08:00:00Z'; finishedUtc = '2026-12-16T09:30:00Z'; durationSeconds = 5400
            reportPath = 'reports/mutation-report.json'; mutate = @('x') }
        [void] (Write-Fixture "verdict/parts/$Name/part-result.json" ($result | ConvertTo-Json -Depth 4))
    }
    function Select-InPart([string] $File, [object[]] $Mutants) { foreach ($m in $Mutants) { [pscustomobject] @{ File = $File; Mutant = $m } } }
    function New-Part([string] $File, [hashtable] $Counts) { @(Select-InPart $File @(New-Mutants $File $Counts)) }
    function Invoke-Verdict([hashtable] $Extra = @{}) {
        $parameters = @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts
            PartsJobResult = 'success'; ExpectedCommit = $commit } + $Extra
        return (& $verdictScript @parameters *>&1 | Out-String)
    }
    function Reset-Parts {
        $script:mutantId = 0
        Write-Part 'rest' (New-Part 'A.cs' @{ Killed = 6; Survived = 2; NoCoverage = 2 })
        Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 5; Survived = 3; Timeout = 1; NoCoverage = 1; CompileError = 2; Ignored = 1 })
    }
    Reset-Parts
    $output = Invoke-Verdict
    if ($output -notmatch '(?m)^\s*rest\b.*\b8\b' -or $output -notmatch '(?m)^\s*sub\b.*\b9\b' -or $output -notmatch 'Combined .*60\.00 %') {
        throw "Expected the verdict to list tested mutants and score per part and combined, got: $output"
    }
    $checks++
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'failure'; ExpectedCommit = $commit } 'a failed part job' 'did not succeed'
    foreach ($result in 'cancelled', 'skipped', '') {
        Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = $result; ExpectedCommit = $commit } "parts job result '$result' is never green" 'did not succeed'
    }
    Remove-Item -LiteralPath (Join-Path $verdictParts 'sub/part-result.json')
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'part result missing' 'Missing mutation part'
    Reset-Parts
    Remove-Item -LiteralPath (Join-Path $verdictParts 'sub/reports/mutation-report.json')
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'part report missing' 'Missing mutation report'
    Reset-Parts
    Remove-Item -LiteralPath (Join-Path $verdictParts 'sub') -Recurse -Force
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'part directory missing' 'Missing mutation part'
    Reset-Parts
    Copy-Item -LiteralPath (Join-Path $verdictParts 'sub') -Destination (Join-Path $verdictParts 'sub-copy') -Recurse
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'part delivered twice' 'more than once'
    Remove-Item -LiteralPath (Join-Path $verdictParts 'sub-copy') -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $verdictParts 'sub') -Destination (Join-Path $verdictParts 'extra') -Recurse
    $extraResult = Get-Content -Raw -LiteralPath (Join-Path $verdictParts 'extra/part-result.json') | ConvertFrom-Json -AsHashtable
    $extraResult.part = 'extra'
    [void] (Write-Fixture 'verdict/parts/extra/part-result.json' ($extraResult | ConvertTo-Json -Depth 4))
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'report of a part that is not in the registry' 'not in the registry'
    Remove-Item -LiteralPath (Join-Path $verdictParts 'extra') -Recurse -Force

    # A mutant judged in two parts, or in none.
    $script:mutantId = 0
    $restMutants = New-Part 'A.cs' @{ Killed = 6; Survived = 2; NoCoverage = 2 }
    $subMutants = @(Select-InPart 'Sub/B.cs' @(New-Mutants 'Sub/B.cs' @{ Killed = 5; Survived = 3; Timeout = 1; NoCoverage = 1 }))
    $twice = [pscustomobject] @{ File = 'Sub/B.cs'; Mutant = $subMutants[0].Mutant }
    Write-Part 'rest' (@($restMutants) + $twice)
    Write-Part 'sub' $subMutants
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'mutant judged in two parts' 'judged in more than one part'
    $filtered = $subMutants[0].Mutant.PSObject.Copy()
    $filtered.status = 'Ignored'; $filtered | Add-Member -NotePropertyName statusReason -NotePropertyValue 'Removed by mutate filter'
    $subMutants[0] = [pscustomobject] @{ File = 'Sub/B.cs'; Mutant = $filtered }
    Write-Part 'sub' $subMutants
    $restFiltered = @($restMutants) + [pscustomobject] @{ File = 'Sub/B.cs'; Mutant = $filtered }
    Write-Part 'rest' $restFiltered
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'mutant removed by the mutate filter in every part' 'judged in no part'
    # Compile errors are reported in every part and are not scored, so they are no overlap.
    Reset-Parts
    $report = Get-Content -Raw -LiteralPath (Join-Path $verdictParts 'rest/reports/mutation-report.json') | ConvertFrom-Json -AsHashtable
    $compileError = @{ id = '9000'; mutatorName = 'String'; replacement = '""'; status = 'CompileError'; statusReason = 'Mutant caused compile errors'
        location = @{ start = @{ line = 1; column = 1 }; end = @{ line = 1; column = 2 } } }
    foreach ($name in 'rest', 'sub') {
        $partReport = Get-Content -Raw -LiteralPath (Join-Path $verdictParts "$name/reports/mutation-report.json") | ConvertFrom-Json -AsHashtable
        $partReport.files[(Join-Path $verdictRoot 'Common/A.cs')].mutants += $compileError
        [void] (Write-Fixture "verdict/parts/$name/reports/mutation-report.json" ($partReport | ConvertTo-Json -Depth 12))
    }
    [void] (Invoke-Verdict)
    $checks++
    # The same id with another location means the parts were built from different sources.
    $partReport = Get-Content -Raw -LiteralPath (Join-Path $verdictParts 'sub/reports/mutation-report.json') | ConvertFrom-Json -AsHashtable
    $partReport.files[(Join-Path $verdictRoot 'Common/A.cs')].mutants[-1].location.start.line = 77
    [void] (Write-Fixture 'verdict/parts/sub/reports/mutation-report.json' ($partReport | ConvertTo-Json -Depth 12))
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'same mutant id at another location' 'different sources'

    # Reports from other tests or another commit.
    Reset-Parts
    $script:mutantId = 0
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 5; Survived = 3 }) @{ Tests = @('Moba.Tests.A', 'Moba.Tests.Other') }
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'parts ran different tests' 'different tests'
    Write-Part 'rest' (New-Part 'A.cs' @{ Killed = 6; Survived = 2 }) @{ Tests = @('Moba.Tests.A', 'Moba.Tests.Reset') }
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 5; Survived = 3 }) @{ Tests = @('Moba.Tests.A', 'Moba.Tests.reset') }
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'test names that differ only by case' 'different tests'
    Reset-Parts

    # The part that owns the file must report the mutant itself; a status in a foreign part does not replace it.
    $foreign = @(New-Part 'Sub/B.cs' @{ CompileError = 1 })
    Write-Part 'rest' (@(New-Part 'A.cs' @{ Killed = 6; Survived = 2 }) + $foreign)
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 5; Survived = 3 })
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'mutant reported only by a part that does not own its file' 'judged in no part'

    # A mutant listed twice in one report must not count twice: 46 of 100 would become 48 of 102 and pass.
    $weak = New-Part 'A.cs' @{ Killed = 41; Survived = 51 }
    Write-Part 'rest' (@($weak) + @($weak | Where-Object { $_.Mutant.status -eq 'Killed' } | Select-Object -First 2))
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 5; Survived = 3 })
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'mutant listed twice in one report' 'listed more than once in part'
    Reset-Parts
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 5; Survived = 3 }) @{ Commit = ('b' * 40) }
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'parts from different commits' 'different commits'
    Reset-Parts
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = ('c' * 40) } 'reports from another commit than the run' 'different commits'

    # A judged mutant must lie in a file of its own part.
    Write-Part 'sub' (New-Part 'A.cs' @{ Killed = 5; Survived = 3 })
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'mutant judged outside the patterns of its part' 'outside its part'

    # A part without a tested mutant fails, even when the combined score is fine.
    $script:mutantId = 0
    Write-Part 'rest' (New-Part 'A.cs' @{ Killed = 6; Survived = 2 })
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ NoCoverage = 2; Ignored = 3 })
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'part without a tested mutant' 'No mutant was tested'

    # Combined score at and just below the break threshold of 47 (Stryker fails below, not at the threshold).
    $script:mutantId = 0
    Write-Part 'rest' (New-Part 'A.cs' @{ Killed = 400; Survived = 400 })
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 70; Survived = 130 })
    $output = Invoke-Verdict
    if ($output -notmatch 'Combined .*47\.00 %') { throw "Expected exactly 47.00 % at the threshold, got: $output" }
    $checks++
    $script:mutantId = 0
    Write-Part 'rest' (New-Part 'A.cs' @{ Killed = 400; Survived = 400 })
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 69; Survived = 131 })
    Assert-Fails $verdictScript @{ RepositoryRoot = $verdictRoot; LaneName = 'common'; PartsDirectory = $verdictParts; PartsJobResult = 'success'; ExpectedCommit = $commit } 'combined score just below the threshold' 'below the break threshold'
    # One weak part does not fail the lane, and it is visible in the output.
    $script:mutantId = 0
    Write-Part 'rest' (New-Part 'A.cs' @{ Killed = 90; Survived = 10 })
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 5; Survived = 45; NoCoverage = 10 })
    $output = Invoke-Verdict
    if ($output -notmatch '(?m)^\s*sub\b.*\b8\.33 %' -or $output -notmatch 'Combined .*59\.3\d %') { throw "Expected the weak part and the combined score, got: $output" }
    $checks++

    # Stryker's formula on the last main run: (killed + timeout) / (killed + timeout + survived + no coverage).
    $script:mutantId = 0
    Write-Part 'rest' (New-Part 'A.cs' @{ Killed = 3000; Survived = 1800; NoCoverage = 700 })
    Write-Part 'sub' (New-Part 'Sub/B.cs' @{ Killed = 1985; Timeout = 153; Survived = 1039; NoCoverage = 533; CompileError = 1214; Ignored = 800 })
    $output = Invoke-Verdict
    if ($output -notmatch 'Combined .*7977 .*55\.79 %') { throw "Expected 7977 tested mutants and 55.79 % for the reference run, got: $output" }
    $checks++
    Write-Host "Mutation guard self-tests passed ($checks checks)."
}
finally {
    Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue
}
