# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 umineko73
#
# Runs the quality regression tests and checks that they really ran.
# A run is a success only when: dotnet test succeeded, nothing failed or was skipped, and every class below ran at least its
# minimum number of tests (so that a renamed or removed class, or a filter that matches nothing, is not counted as a pass).
# When tests are added on purpose, raise the numbers below. When tests are removed on purpose, lower them in the same commit.
[CmdletBinding()]
param([string]$ResultsDirectory = (Join-Path ([System.IO.Path]::GetTempPath()) ('MarkPortO-Quality-' + [Guid]::NewGuid().ToString('N'))))

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent

# Class name -> the least number of tests that must run (xUnit counts each Theory row as one test).
$coreMinimums = [ordered]@{
    'TableAndNumberingTests'   = 11
    'DocxTableStructureTests'  = 5
    'DocxChartTests'           = 21
    'DocxPictureCopyTests'     = 4
    'DocxPictureEffectTests'   = 2
    'XlsxNumberRoundingTests'  = 12
    'PptxMathTests'            = 2
    'OmmlLatexTests'           = 19
    'OmmlLatexCorpusTests'     = 15
    'MathLatexTests'           = 15
    'MathStyleSettingsTests'   = 6
    'ChunkBuilderTests'        = 27
    'DocumentReviewTests'      = 10
    'PortableExporterTests'    = 70
    'SetupCheckTests'          = 8
}
$appMinimums = [ordered]@{
    'DocumentReviewViewModelTests' = 5
}

function Test-Trx([string]$Path, $Minimums) {
    if (-not (Test-Path $Path)) { Write-Error "No TRX file: $Path"; return $false }
    [xml]$trx = Get-Content -Raw -LiteralPath $Path
    $ns = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $classOf = @{}
    foreach ($unit in $trx.SelectNodes('//t:UnitTest', $ns)) {
        $classOf[$unit.Execution.id] = ($unit.TestMethod.className -split '\.')[-1]
    }
    $ok = $true
    $perClass = @{}
    foreach ($result in $trx.SelectNodes('//t:UnitTestResult', $ns)) {
        $class = $classOf[$result.executionId]
        if ($result.outcome -ne 'Passed') {
            Write-Host ("NOT PASSED ({0}): {1}.{2}" -f $result.outcome, $class, $result.testName)
            $ok = $false
        }
        elseif ($class) { $perClass[$class] = 1 + [int]$perClass[$class] }
    }
    foreach ($name in $Minimums.Keys) {
        $ran = [int]$perClass[$name]
        $line = '{0,-32} ran {1,3}  minimum {2,3}' -f $name, $ran, $Minimums[$name]
        if ($ran -lt $Minimums[$name]) { $line += '  <-- TOO FEW'; $ok = $false }
        Write-Host $line
    }
    return $ok
}

$classes = @($coreMinimums.Keys)
$filter = ($classes | ForEach-Object { 'FullyQualifiedName~' + $_ }) -join '|'
dotnet test (Join-Path $repoRoot 'tests/MarkPortO.Core.Tests/MarkPortO.Core.Tests.csproj') --no-restore --verbosity minimal -m:1 `
    --filter $filter --results-directory $ResultsDirectory --logger 'trx;LogFileName=quality-core.trx'
$coreExit = $LASTEXITCODE
dotnet test (Join-Path $repoRoot 'tests/MarkPortO.App.Tests/MarkPortO.App.Tests.csproj') --no-restore --verbosity minimal -m:1 `
    --filter 'FullyQualifiedName~DocumentReview' --results-directory $ResultsDirectory --logger 'trx;LogFileName=quality-app.trx'
$appExit = $LASTEXITCODE

$coreOk = Test-Trx (Join-Path $ResultsDirectory 'quality-core.trx') $coreMinimums
$appOk = Test-Trx (Join-Path $ResultsDirectory 'quality-app.trx') $appMinimums
Write-Output ('Quality results: ' + $ResultsDirectory)
if ($coreExit -ne 0 -or $appExit -ne 0 -or -not $coreOk -or -not $appOk) {
    Write-Output 'QUALITY CHECK FAILED'
    exit 1
}
Write-Output 'Quality check passed.'
exit 0
