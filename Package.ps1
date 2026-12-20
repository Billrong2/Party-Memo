#requires -Version 7.2
[CmdletBinding()]
param([switch]$NoRestore)

$ErrorActionPreference = 'Stop'
$restoreArgs = @(if ($NoRestore) { '--no-restore' })
Push-Location -LiteralPath $PSScriptRoot
try {
    dotnet build PartyMemo.csproj -c Release --nologo @restoreArgs
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
    dotnet run --project Tests/Checks.csproj -c Release --no-launch-profile @restoreArgs
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    $build = Join-Path $PSScriptRoot 'bin/Release'
    $manifest = Get-Content -LiteralPath "$build/PartyMemo.json" -Raw | ConvertFrom-Json -AsHashtable
    $assembly = [Reflection.AssemblyName]::GetAssemblyName("$build/PartyMemo.dll")
    $version = $assembly.Version.ToString()
    if ($assembly.Name -cne 'PartyMemo' -or $manifest.InternalName -cne $assembly.Name -or
        $manifest.AssemblyVersion -cne $version -or $manifest.DalamudApiLevel -lt 1) {
        throw 'Check the assembly name, version and API level in PartyMemo.json.'
    }

    $index = Join-Path $PSScriptRoot 'repo.json'
    if (Test-Path -LiteralPath $index) {
        $previous = @(Get-Content -LiteralPath $index -Raw | ConvertFrom-Json)
        if ($previous.Count -ne 1 -or [version]$previous[0].AssemblyVersion -ge [version]$version) {
            throw 'Increment the project and manifest versions before publishing a new build.'
        }
    }
    $dist = Join-Path $PSScriptRoot 'dist'
    [void][IO.Directory]::CreateDirectory($dist)
    $filename = "PartyMemo-$version.zip"
    $target = Join-Path $dist $filename
    if (Test-Path -LiteralPath $target) { throw "Refusing to replace $filename." }

    # Only these three files belong in the public package.
    $files = @('PartyMemo.dll', 'PartyMemo.json', 'PartyMemo.deps.json')
    $buffer = [IO.MemoryStream]::new()
    try {
        $zip = [IO.Compression.ZipArchive]::new($buffer, 'Create', $true)
        try {
            foreach ($file in $files) {
                $source = Join-Path $build $file
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $source, $file)
            }
        } finally { $zip.Dispose() }
        $buffer.Position = 0
        $read = [IO.Compression.ZipArchive]::new($buffer, 'Read', $true)
        try {
            if (Compare-Object $files @($read.Entries.FullName) -CaseSensitive) { throw 'Unexpected archive contents.' }
            foreach ($entry in $read.Entries) {
                $stream = $entry.Open()
                try { $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
                finally { $stream.Dispose() }
                if ($actual -cne (Get-FileHash -LiteralPath (Join-Path $build $entry.FullName)).Hash) {
                    throw "Package verification failed for $($entry.FullName)."
                }
            }
        } finally { $read.Dispose() }
        $url = "https://raw.githubusercontent.com/Billrong2/Party-Memo/main/dist/$filename"
        $manifest.DownloadLinkInstall = $url
        $manifest.DownloadLinkUpdate = $url
        $manifest.DownloadCount = 0
        $manifest.LastUpdate = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        $json = ConvertTo-Json -InputObject @($manifest) -Depth 8
        [IO.File]::WriteAllBytes($target, $buffer.ToArray())
        [IO.File]::WriteAllText($index, $json + [char]10, [Text.UTF8Encoding]::new($false))
        Write-Output "Verified $filename and repo.json"
    } finally { $buffer.Dispose() }
} finally { Pop-Location }
