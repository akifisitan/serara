#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../src/Serara.ConsoleApp'
$config = Get-Content (Join-Path $source 'config.debug.json') -Raw | ConvertFrom-Json
$apps = Get-Content (Join-Path $source 'local-metadata.json') -Raw | ConvertFrom-Json
$fixtureRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'serara'
$options = $config.WinServerModuleOptions
$live = Join-Path $fixtureRoot 'live'
$archive = Join-Path $fixtureRoot 'archive'
if ($options.LiveServerBasePath -ne $live -or $options.ArchiveServerBasePath -ne $archive) {
    throw 'Set the debug configuration roots to the live and archive directories under your local AppData serara directory.'
}

function Get-FixtureDirectory([string[]] $Segments) {
    $directory = Split-Path $fixtureRoot -Parent
    foreach ($segment in @('serara') + $Segments) {
        if ($segment -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]*$') {
            throw "Invalid fixture directory name '$segment'."
        }
        $directory = Join-Path $directory $segment
        $item = [IO.Directory]::CreateDirectory($directory)
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Fixture directory is a reparse point: $directory"
        }
    }
    return $directory
}

function Write-FixtureFile([string] $Path, [scriptblock] $Write) {
    if (Test-Path -LiteralPath $Path) {
        return 0
    }
    $temporary = [IO.Path]::Combine([IO.Path]::GetDirectoryName($Path), [IO.Path]::GetRandomFileName() + '.tmp')
    $stream = [IO.File]::Open($temporary, 'CreateNew', 'Write', 'None')
    try {
        try {
            & $Write $stream
        }
        finally {
            $stream.Dispose()
        }
        [IO.File]::SetLastWriteTime($temporary, $stamp.LocalDateTime)
        try {
            [IO.File]::Move($temporary, $Path)
        }
        catch [IO.IOException] {
            if (Test-Path -LiteralPath $Path) {
                return 0
            }
            throw
        }
    }
    finally {
        [IO.File]::Delete($temporary)
    }
    return 1
}

$stamp = [DateTimeOffset]::Now.AddMinutes(-10)
$day = $stamp.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
$archiveDay = $stamp.ToString('dd.MM.yyyy', [Globalization.CultureInfo]::InvariantCulture)
$created = 0
$total = 0
foreach ($app in $apps) {
    foreach ($server in $app.Servers) {
        $liveDir = Get-FixtureDirectory @('live', $server, $options.LogPathPrefix, $app.LogPath)
        $archiveDir = Get-FixtureDirectory @('archive', $app.ArchiveDirectoryName,
            $server.ToUpperInvariant(), $options.LogPathPrefix, $app.LogPath, 'serara-fixtures')
        $context = "app=$($app.Name) server=$server"
        $liveLog = Join-Path $liveDir "serara-fixture-$day.log"
        $zipFile = Join-Path $archiveDir "$archiveDay.zip"
        $created += Write-FixtureFile $liveLog {
            param($stream)
            $writer = [IO.StreamWriter]::new($stream, [Text.UTF8Encoding]::new($false))
            try {
                $writer.WriteLine("$($stamp.ToString('o')) INFO fixture-heartbeat $context status=running")
                $writer.WriteLine("$($stamp.ToString('o')) WARN fixture-retry $context operation=refresh attempt=2")
            }
            finally {
                $writer.Dispose()
            }
        }
        $created += Write-FixtureFile $zipFile {
            param($stream)
            $zip = [IO.Compression.ZipArchive]::new($stream, 'Create', $true)
            try {
                $entry = $zip.CreateEntry('worker/archived.log')
                $entry.LastWriteTime = $stamp
                $writer = [IO.StreamWriter]::new($entry.Open(), [Text.UTF8Encoding]::new($false))
                try {
                    $writer.WriteLine("$($stamp.ToString('o')) INFO fixture-heartbeat $context status=archived")
                    $writer.WriteLine("$($stamp.ToString('o')) ERROR fixture-archive $context operation=settlement")
                }
                finally {
                    $writer.Dispose()
                }
            }
            finally {
                $zip.Dispose()
            }
        }
        $total += 2
    }
}
Write-Output "Created $created of $total fixture files for $day under $fixtureRoot."
