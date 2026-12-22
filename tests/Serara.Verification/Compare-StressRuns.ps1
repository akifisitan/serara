param(
    [Parameter(Mandatory)][string] $Baseline,
    [Parameter(Mandatory)][string] $Current
)

$ErrorActionPreference = 'Stop'
$baselineRun = Get-Content -LiteralPath "$Baseline/results.json" -Raw | ConvertFrom-Json -AsHashtable
$currentRun = Get-Content -LiteralPath "$Current/results.json" -Raw | ConvertFrom-Json -AsHashtable
if (!$baselineRun.RunDirectory -or !$currentRun.RunDirectory -or
    $baselineRun.RunDirectory -eq $currentRun.RunDirectory) {
    throw 'Supply two distinct runs.'
}
foreach ($field in 'Seed', 'Os', 'Runtime', 'VerifierHash', 'ProcessorCount') {
    if ($null -eq $baselineRun[$field] -or $baselineRun[$field] -cne $currentRun[$field]) {
        throw "Runs differ in $field or lack its provenance."
    }
}
$baselineHashes = $baselineRun.BinaryHashes
$currentHashes = $currentRun.BinaryHashes
if (!$baselineHashes.Count -or $baselineHashes.Count -ne $currentHashes.Count) {
    throw 'The application build file sets differ.'
}
foreach ($file in $baselineHashes.Keys) {
    if ($baselineHashes[$file] -cne $currentHashes[$file]) {
        throw "Application hash differs for $file."
    }
}

function Compare-Sample($Name, $Earlier, $Later) {
    if ($null -eq $Earlier -or $null -eq $Later -or @($Earlier).Count -ne @($Later).Count) {
        throw "Missing or unequal sample counts for $Name."
    }
    $first = @($Earlier | Sort-Object)
    $second = @($Later | Sort-Object)
    $middle = [int][Math]::Floor($first.Count / 2)
    [ordered]@{
        Metric = $Name
        Count = $first.Count
        Baseline = @{ Min = $first[0]; Median = $first[$middle]; Max = $first[-1] }
        Current = @{ Min = $second[0]; Median = $second[$middle]; Max = $second[-1] }
        MedianDelta = $second[$middle] - $first[$middle]
    }
}

function Read-Configuration($Path, $RunDirectory, $Scenario) {
    # Config values embed the absolute scenario workspace path. Normalize that path alone.
    $escapedWorkspace = (Join-Path $RunDirectory "$Scenario/workspace").Replace('/', '\').Replace('\', '\\')
    (Get-Content -LiteralPath "$Path/$Scenario/config.json" -Raw).Replace($escapedWorkspace, '<workspace>')
}

$comparison = foreach ($id in 'STR-001', 'STR-002', 'STR-003', 'STR-004', 'STR-005') {
    foreach ($run in $baselineRun, $currentRun) {
        $scenario = @($run.Results | Where-Object Id -eq $id)
        if ($scenario.Count -ne 1 -or $scenario[0].Verdict -ne 'PASS') {
            throw "$id did not pass in both runs."
        }
    }
    if ((Read-Configuration $Baseline $baselineRun.RunDirectory $id) -cne
        (Read-Configuration $Current $currentRun.RunDirectory $id)) {
        throw "$id configurations differ."
    }
    $earlier = Get-Content -LiteralPath "$Baseline/$id/measurements.json" -Raw | ConvertFrom-Json
    $later = Get-Content -LiteralPath "$Current/$id/measurements.json" -Raw | ConvertFrom-Json
    $metrics = switch ($id) {
        'STR-001' {
            foreach ($name in 'ReadyMs', 'IdleWallMs', 'IdleCpuMs', 'FilterMs', 'ShutdownMs') {
                Compare-Sample $name $earlier.$name $later.$name
            }
            foreach ($name in 'WorkingSetBytes', 'PrivateBytes') {
                Compare-Sample "Idle.$name" $earlier.Idle.$name $later.Idle.$name
            }
            foreach ($name in 'FirstVisibleMs', 'LimitMs', 'ResultsPerSecond') {
                Compare-Sample $name $earlier.Searches.Sample.$name $later.Searches.Sample.$name
            }
            foreach ($name in 'CpuMs', 'WorkingSetBytes', 'PrivateBytes') {
                Compare-Sample "Search.$name" $earlier.Searches.Sample.Process.$name $later.Searches.Sample.Process.$name
            }
        }
        'STR-002' {
            foreach ($name in 'ActiveSlots', 'QueuedAtSaturation', 'SaturationMs', 'DrainMs') {
                Compare-Sample $name $earlier.$name $later.$name
            }
        }
        'STR-003' {
            foreach ($name in 'CancelToPendingMs', 'ReleaseToCancelledMs') {
                Compare-Sample $name $earlier.$name $later.$name
            }
        }
        default {
            foreach ($name in 'DurationMs', 'FilesPerSecond') {
                Compare-Sample $name $earlier.Samples.$name $later.Samples.$name
            }
            foreach ($name in 'CpuMs', 'WorkingSetBytes', 'PrivateBytes') {
                Compare-Sample "Search.$name" $earlier.Samples.Process.$name $later.Samples.Process.$name
            }
        }
    }
    [ordered]@{ Scenario = $id; Metrics = @($metrics) }
}

[ordered]@{
    Baseline = $baselineRun.RunDirectory
    Current = $currentRun.RunDirectory
    Seed = $currentRun.Seed
    Os = $currentRun.Os
    Runtime = $currentRun.Runtime
    VerifierHash = $currentRun.VerifierHash
    ProcessorCount = $currentRun.ProcessorCount
    BinaryHashes = $currentHashes
    Comparisons = @($comparison)
} | ConvertTo-Json -Depth 10
