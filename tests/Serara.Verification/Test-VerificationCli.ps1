param([string] $Exe, [string] $Output, [string] $Verifier)
$ErrorActionPreference = 'Stop'
$dll = (Resolve-Path $Verifier).Path
function Invoke-Check([int] $Expected, [string[]] $Arguments) {
    "dotnet $dll $($Arguments -join ' ')"
    $lines = @(dotnet $dll @Arguments 2>&1)
    $code = $LASTEXITCODE
    $lines
    "Exit $code"
    if ($code -ne $Expected) { throw "Expected $Expected, got $code." }
}
Invoke-Check 0 @('doctor')
$good = @('run','--scenario','SRCH-001','--seed','713','--executable',$Exe,'--output',$Output,'--zip')
$result = @(Invoke-Check 0 $good)
$result
$owned = $result | Where-Object { $_ -is [string] -and $_ -match '^C:.*[\\/]run-' } | Select-Object -First 1
$report = Get-Content "$owned/results.json" -Raw | ConvertFrom-Json
if ((Split-Path $owned -Parent) -ne $Output -or $report.Seed -ne 713 -or
    $report.Results.Count -ne 1 -or $report.Results[0].Id -ne 'SRCH-001' -or
    $report.Profile -ne 'scenario' -or $report.Selected -ne 'PASS' -or
    $report.BinaryHashes.'Serara.exe' -ne (Get-FileHash $Exe).Hash -or
    !(Test-Path -LiteralPath "$owned.zip")) {
    throw 'Selection, seed, output location, build or ZIP did not match.'
}
Invoke-Check 1 @('run','--scenario','CTL-001','--executable',$Exe,'--output',$Output)
Invoke-Check 2 @('run','--scenario','absent','--output',$Output)
Invoke-Check 2 @('run','--scenario','SRCH-001','--executable','Serara.exe','--output',$Output)

$sentinel = New-Item -ItemType Directory -Path "$Output/outside-owned"
$outside = New-Item -ItemType Directory -Path "$($sentinel.FullName)/run-unowned"
'untouched' | Set-Content "$($outside.FullName)/sentinel.txt"
Invoke-Check 2 @('cleanup',$outside.FullName)
'wrong-owner' | Set-Content "$($outside.FullName)/.serara-verification-run" -NoNewline
Invoke-Check 2 @('cleanup',$outside.FullName)
'run-unowned' | Set-Content "$($outside.FullName)/.serara-verification-run" -NoNewline
$rootLink = New-Item -ItemType Junction -Path "$Output/run-unowned" -Target $outside.FullName
Invoke-Check 2 @('cleanup',$rootLink.FullName)
$null = New-Item -ItemType Junction -Path "$owned/outside-link" -Target $outside.FullName
$rejected = @(Invoke-Check 2 @('cleanup',$owned))
$rejected
if (!($rejected -match 'Cleanup refuses reparse points inside a run') -or
    !(Test-Path -LiteralPath "$owned/.serara-verification-run")) {
    throw 'Cleanup did not reject the nested junction before deleting run evidence.'
}
[IO.Directory]::Delete("$owned/outside-link", $false)
Invoke-Check 0 @('cleanup',$owned)
if ((Test-Path -LiteralPath $owned) -or !(Test-Path -LiteralPath "$owned.zip") -or
    (Get-Content "$($outside.FullName)/sentinel.txt" -Raw).Trim() -ne 'untouched') {
    throw 'Cleanup changed sibling or out-of-run data, or left the owned directory.'
}
'Selection, seed, absolute executable, ZIP and ownership checks passed. The outside sentinel and sibling ZIP survived.'
