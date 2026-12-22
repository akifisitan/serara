param(
    [Parameter(Mandatory)] [string] $Verifier,
    [Parameter(Mandatory)] [string] $ReferenceRun,
    [Parameter(Mandatory)] [string] $Output
)

$ErrorActionPreference = 'Stop'
$dll = (Resolve-Path -LiteralPath $Verifier).Path
$reference = (Resolve-Path -LiteralPath $ReferenceRun).Path
$expected = (Get-Content -LiteralPath "$reference/results.json" -Raw | ConvertFrom-Json -AsHashtable).BinaryHashes
$canonical = [IO.Path]::Combine($reference, 'build', 'Serara.exe')
$mixed = "$reference/build/Serara.exe"
if ($expected.Count -ne 66 -or !$expected['Serara.exe']) {
    throw 'The reference must identify the 66 expected binaries, including Serara.exe.'
}
foreach ($name in $expected.Keys) {
    if ((Get-FileHash -LiteralPath "$reference/build/$name").Hash -ne $expected[$name]) {
        throw "Reference hash mismatch for $name."
    }
}

$failures = [Collections.Generic.List[string]]::new()
foreach ($scenario in 'EXP-001', 'EXP-006') {
    foreach ($spelling in 'canonical', 'mixed') {
        $executable = if ($spelling -eq 'canonical') { $canonical } else { $mixed }
        $arguments = @('run', '--scenario', $scenario, '--executable', $executable, '--output', "$Output/$spelling")
        "dotnet `"$dll`" $($arguments -join ' ')"
        $lines = @(dotnet $dll @arguments 2>&1)
        $code = $LASTEXITCODE
        $lines
        $run = $lines[0]
        $report = Get-Content -LiteralPath "$run/results.json" -Raw | ConvertFrom-Json -AsHashtable
        $actual = $report.BinaryHashes
        "Exit $code. Selected $($report.Selected). Reported binary count $($actual.Count)."
        if ($code -ne 0 -or $report.Selected -ne 'PASS' -or $report.Results[0].Id -ne $scenario) {
            $failures.Add("$scenario $spelling did not pass.")
        }
        if ($actual.Count -ne $expected.Count -or @(Get-ChildItem -LiteralPath "$run/build" -File).Count -ne $expected.Count) {
            $failures.Add("$scenario $spelling retained the wrong number of binaries.")
        }
        foreach ($name in $expected.Keys) {
            $file = "$run/build/$name"
            if ($actual[$name] -ne $expected[$name] -or !(Test-Path -LiteralPath $file -PathType Leaf) -or
                (Get-FileHash -LiteralPath $file).Hash -ne $expected[$name]) {
                $failures.Add("$scenario $spelling failed the retained hash check for $name.")
            }
        }
    }
}

$missing = "$reference/build/missing.exe"
$destination = "$Output/missing"
$arguments = @('run', '--scenario', 'EXP-006', '--executable', $missing, '--output', $destination)
"dotnet `"$dll`" $($arguments -join ' ')"
$lines = @(dotnet $dll @arguments 2>&1)
$code = $LASTEXITCODE
$lines | ForEach-Object { $_.ToString() }
"Exit $code."
if ($code -ne 2 -or !($lines -match 'absolute path to an existing executable') -or (Test-Path -LiteralPath $destination)) {
    $failures.Add('The missing executable must block the run before the managed contract host can execute.')
}
if ($failures.Count -gt 0) {
    throw ($failures -join "`n")
}
'Both scenarios passed with both path spellings and all 66 reference hashes. The missing executable was rejected.'
