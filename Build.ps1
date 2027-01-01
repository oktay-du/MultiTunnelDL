param(
    [string]$Destination = (Join-Path $PSScriptRoot 'dist/Windows'),
    [string]$GoExecutable,
    [string]$FastTrackSourceArchive,
    [string]$SnapcastVcpkgRoot,
    [switch]$RequireJuicityUnderlay,
    [switch]$Standalone,
    [switch]$RefreshBundledProfiles,
    [switch]$RefreshBundledFilters,
    [switch]$IncludeLocalFilters,
    [switch]$IncludeBootstrapCore,
    [switch]$IncludeByeDpi = $true,
    [switch]$CompileOnly,
    [switch]$InspectManagedBuild,
    [switch]$CompareCompiledOutputs,
    [switch]$RequireMatchingCompiledOutputs,
    [switch]$RequireConsistentCompiledOutputs,
    [string]$CompareManagedManifest,
    [string]$ExpectedManagedManifest,
    [string]$ExpectedManagedSha256,
    [string]$ExpectedCompiledSha256,
    [string]$CompareReleaseArchive,
    [string]$ExpectedReleaseSha256,
    [switch]$RequireMatchingReleaseArchive,
    [switch]$RequireWindowsRuntime
)
$ErrorActionPreference = 'Stop'
$managedProjects = @('Desktop', 'Cli', 'Api', 'Recovery')

function Get-ManagedContentSha256($Entries) {
    $material = [Text.Encoding]::UTF8.GetBytes(($Entries | ForEach-Object {
        "$($_.Name)|$($_.Bytes.ToString([Globalization.CultureInfo]::InvariantCulture))|$($_.Sha256)"
    }) -join [char]10)
    $hasher = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($hasher.ComputeHash($material)).Replace('-', '') }
    finally { $hasher.Dispose() }
}

function Read-ManagedProjectMetadata([string]$Base, [string]$Program, [string]$AssemblyVersion) {
    $appHost = Get-Item -LiteralPath "$Base.exe"
    $assembly = [Reflection.AssemblyName]::GetAssemblyName("$Base.dll")
    if ($assembly.Name -ne $Program -or $assembly.Version.ToString() -ne $AssemblyVersion -or
        $appHost.VersionInfo.FileVersion -ne $AssemblyVersion) {
        throw "$Program has a different program or assembly version than Core.dll."
    }
    $deps = Get-Content -LiteralPath "$Base.deps.json" -Raw | ConvertFrom-Json
    $runtime = Get-Content -LiteralPath "$Base.runtimeconfig.json" -Raw | ConvertFrom-Json
    $project = @($deps.libraries.PSObject.Properties | Where-Object { $_.Name.StartsWith("$Program/") -and $_.Value.type -eq 'project' })
    $target = $deps.runtimeTarget.name
    $framework = $runtime.runtimeOptions.tfm
    if ($project.Count -ne 1 -or [string]::IsNullOrWhiteSpace($target) -or [string]::IsNullOrWhiteSpace($framework)) {
        throw "$Program does not have complete project or runtime metadata."
    }
    $version = $project[0].Name.Substring($Program.Length + 1)
    $targetEntry = $deps.targets.PSObject.Properties[$target]
    $programEntry = if ($targetEntry) { $targetEntry.Value.PSObject.Properties[$project[0].Name] }
    if ($programEntry.Value.dependencies.Core -ne $version) {
        throw "$Program refers to another core version."
    }
    [pscustomobject][ordered]@{ PackageVersion = $version; RuntimeTarget = $target; RuntimeFramework = $framework }
}

function Get-PeMachine([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return 'missing' }
    try {
        $stream = [IO.File]::OpenRead($Path)
        try {
            $reader = [Reflection.PortableExecutable.PEReader]::new($stream)
            try { return $reader.PEHeaders.CoffHeader.Machine.ToString() }
            finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
    } catch [BadImageFormatException] { return 'invalid-pe' }
}

function Read-WindowsRuntimeInventory([string]$Root, [string[]]$Programs) {
    $allAssets = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $projectReports = @(
        foreach ($program in $Programs) {
            $base = Join-Path $Root $program
            $manifest = Get-Content -LiteralPath "$base.deps.json" -Raw | ConvertFrom-Json -AsHashtable
            $runtime = (Get-Content -LiteralPath "$base.runtimeconfig.json" -Raw | ConvertFrom-Json -AsHashtable).runtimeOptions
            $targetName = $manifest.runtimeTarget.name
            $target = $manifest.targets[$targetName]
            $assets = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach ($package in $target.Values) {
                foreach ($kind in @('runtime', 'native', 'resources')) {
                    if (!$package[$kind]) { continue }
                    foreach ($asset in $package[$kind].GetEnumerator()) {
                        $name = [IO.Path]::GetFileName([string]$asset.Key)
                        if ($name -notmatch '^[a-z0-9._-]+\.(dll|exe)$') { throw "Invalid runtime filename for $program." }
                        $relative = $name
                        if ($kind -eq 'resources') {
                            $culture = [string]$asset.Value.locale
                            if ($culture -notmatch '^[a-z0-9-]{1,40}$') { throw "Invalid resource language for $program." }
                            $relative = "$culture/$name"
                        }
                        [void]$assets.Add($relative)
                        [void]$allAssets.Add($relative)
                    }
                }
            }
            $frameworks = @($runtime.includedFrameworks)
            $needed = @('Microsoft.NETCore.App')
            if ($program -eq 'MultiTunnelDL') { $needed += 'Microsoft.WindowsDesktop.App' }
            if ($program -eq 'multitunneldl-api') { $needed += 'Microsoft.AspNetCore.App' }
            $unbundled = @($needed | Where-Object { $_ -notin $frameworks.name })
            $missing = @($assets | Where-Object { !(Test-Path -LiteralPath (Join-Path $Root $_) -PathType Leaf) } | Sort-Object)
            $complete = $targetName -like '*/win-x64' -and $assets.Count -gt 0 -and $missing.Count -eq 0 -and $unbundled.Count -eq 0
            [pscustomobject][ordered]@{
                Program = $program; Target = $targetName; IncludedFrameworks = $frameworks; DeclaredFiles = $assets.Count
                MissingFiles = $missing; UnbundledFrameworks = $unbundled; Complete = $complete
            }
        }
    )
    $nativeFiles = @($Programs | ForEach-Object { "$_.exe" }) + @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll')
    $architecture = @(
        foreach ($name in $nativeFiles) {
            [pscustomobject][ordered]@{ Name = $name; Machine = Get-PeMachine (Join-Path $Root $name) }
        }
    )
    [pscustomobject][ordered]@{
        Complete = @($projectReports | Where-Object { !$_.Complete }).Count -eq 0 -and
            @($architecture | Where-Object Machine -ne 'Amd64').Count -eq 0
        DeclaredFiles = $allAssets.Count; Programs = $projectReports; Architecture = $architecture
    }
}

function Read-ManagedManifest([string]$Path, [string[]]$FileNames) {
    $item = Get-Item -LiteralPath $Path
    if ($item.PSIsContainer -or $item.Length -gt 1MB) { throw "Invalid or too large a build list: $Path" }
    $document = Get-Content -LiteralPath $item.FullName -Raw | ConvertFrom-Json
    if ($document.Schema -ne 1 -or @($document.Files).Count -ne $FileNames.Count -or
        !$document.AssemblyVersion -or !$document.PackageVersion -or !$document.RuntimeTarget -or !$document.RuntimeFramework) {
        throw "Invalid metadata or file list in the build document: $Path"
    }
    $byName = @{}
    foreach ($entry in $document.Files) {
        $name = [string]$entry.Name
        $size = 0L
        if ($name -notin $FileNames -or $byName.ContainsKey($name) -or $entry.Sha256 -notmatch "^[0-9a-f]{64}$" -or
            ![long]::TryParse([string]$entry.Bytes, [Globalization.NumberStyles]::None,
                [Globalization.CultureInfo]::InvariantCulture, [ref]$size)) {
            throw "Invalid or multiple file entry in the stored build list: $Path"
        }
        $byName[$name] = [pscustomobject]@{ Name = $name; Bytes = $size; Sha256 = ([string]$entry.Sha256).ToUpperInvariant() }
    }
    $canonical = @(foreach ($name in $FileNames) {
        $entry = $byName[$name]
        [pscustomobject]@{ Name = $name; Bytes = $entry.Bytes; Sha256 = $entry.Sha256 }
    })
    $fingerprint = Get-ManagedContentSha256 $canonical
    if ($document.ContentSha256 -and $document.ContentSha256 -ne $fingerprint) {
        throw "The contents of the stored build list do not correspond to their checksum: $Path"
    }
    [pscustomobject]@{ Document = $document; ContentSha256 = $fingerprint; Files = $byName }
}

function Compare-ReleaseArchive([string]$ArchivePath, [string]$Root, [string[]]$ManagedFiles, [string]$ExpectedSha256) {
    if ($ExpectedSha256 -and $ExpectedSha256 -notmatch '^[0-9a-f]{64}$') {
        throw 'The expected ZIP checksum must contain 64 witch characters.'
    }
    $archiveItem = Get-Item -LiteralPath $ArchivePath
    $rootItem = Get-Item -LiteralPath $Root
    if (!$rootItem.PSIsContainer -or ($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The production folder must be a direct directory.'
    }
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $checkedFolders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $stream = [IO.File]::OpenRead($archiveItem.FullName)
    try {
        $archiveHash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
        if ($ExpectedSha256 -and $ExpectedSha256 -ne $archiveHash) {
            throw "ZIP content diverges. Expected $ExpectedSha256. Found $archiveHash."
        }
        $stream.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
        try {
            $hasWindowsFolder = $null -ne $archive.GetEntry('Windows/Core.dll') -or $null -ne $archive.GetEntry('Windows\Core.dll')
            if ($hasWindowsFolder -and $null -ne $archive.GetEntry('Core.dll')) {
                throw 'The ZIP contains two possible roots for the program files.'
            }
            $outsideWindows = 0
            $entries = @(foreach ($entry in $archive.Entries) {
                $name = $entry.FullName.Replace('\', '/')
                $directory = $name.EndsWith('/')
                if ($directory) { $name = $name.Substring(0, $name.Length - 1) }
                $segments = $name.Split('/')
                foreach ($segment in $segments) {
                    if (!$segment -or $segment -match '[. ]$|[<>:"|?*\x00-\x1f]' -or
                        $segment -match '^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)') {
                        throw "Invalid path in the ZIP: $($entry.FullName)"
                    }
                }
                if (!$names.Add($name)) { throw "Multiple path in the ZIP: $name" }
                if ($directory) { continue }
                if ($hasWindowsFolder) {
                    if (!$name.StartsWith('Windows/', [StringComparison]::OrdinalIgnoreCase)) {
                        $outsideWindows++
                        continue
                    }
                    $name = $name.Substring('Windows/'.Length)
                    $segments = $name.Split('/')
                }
                $base = $rootItem.FullName
                foreach ($segment in ($segments | Select-Object -SkipLast 1)) {
                    $base = Join-Path $base $segment
                    if ($checkedFolders.Add($base) -and (Test-Path -LiteralPath $base) -and
                        ((Get-Item -LiteralPath $base).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                        throw "Linked directory in the production path: $name"
                    }
                }
                $localPath = Join-Path $base $segments[-1]
                $localSize = $null
                $entryHash = $null
                $localHash = $null
                $state = 'missing'
                if ([IO.File]::Exists($localPath)) {
                    $local = Get-Item -LiteralPath $localPath -Force
                    if ($local.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                        throw "Linked file in the production path: $name"
                    }
                    $localSize = $local.Length
                    $state = 'different'
                    if ($localSize -eq $entry.Length) {
                        $memberStream = $entry.Open()
                        try { $entryHash = (Get-FileHash -InputStream $memberStream -Algorithm SHA256).Hash }
                        finally { $memberStream.Dispose() }
                        $localHash = (Get-FileHash -LiteralPath $local.FullName -Algorithm SHA256).Hash
                        if ($entryHash -eq $localHash) { $state = 'match' }
                    }
                }
                [pscustomobject][ordered]@{
                    Name = $name; State = $state; ArchiveBytes = $entry.Length; ProductionBytes = $localSize
                    ArchiveSha256 = $entryHash; ProductionSha256 = $localHash
                }
            })
        }
        finally { $archive.Dispose() }
    }
    finally { $stream.Dispose() }
    $entryNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $entries) { [void]$entryNames.Add($entry.Name) }
    $missingManaged = @($ManagedFiles | Where-Object { !$entryNames.Contains($_) })
    $differences = @($entries | Where-Object State -ne 'match')
    [pscustomobject][ordered]@{
        Name = $archiveItem.Name; Sha256 = $archiveHash; Compared = $entries.Count
        ArchiveRoot = if ($hasWindowsFolder) { 'Windows/' } else { '/' }
        OutsideProgramFolder = $outsideWindows
        Matching = $entries.Count - $differences.Count; MissingManaged = $missingManaged
        Matches = $missingManaged.Count -eq 0 -and $differences.Count -eq 0; Differences = $differences
    }
}

if ($RequireWindowsRuntime -and !$InspectManagedBuild) {
    throw 'The Windows runtime check is part of the read-only check with InspectManagedBuild.'
}
if (($CompareReleaseArchive -or $ExpectedReleaseSha256 -or $RequireMatchingReleaseArchive) -and !$InspectManagedBuild) {
    throw 'The ZIP comparison is part of the read-only check with InspectManagedBuild.'
}
if (($ExpectedReleaseSha256 -or $RequireMatchingReleaseArchive) -and !$CompareReleaseArchive) {
    throw 'For the ZIP match, specify the archive path in CompareReleaseArchive.'
}
if (($ExpectedManagedManifest -or $ExpectedManagedSha256 -or $ExpectedCompiledSha256 -or $CompareCompiledOutputs -or $RequireMatchingCompiledOutputs -or $RequireConsistentCompiledOutputs -or $CompareManagedManifest) -and !$InspectManagedBuild) {
    throw 'Expected build list and compiler matching are part of the read-only check with InspectManagedBuild.'
}
if ($InspectManagedBuild) {
    $buildOptions = @($PSBoundParameters.Keys | Where-Object { $_ -notin @('Destination', 'InspectManagedBuild', 'ExpectedManagedManifest', 'ExpectedManagedSha256', 'ExpectedCompiledSha256', 'CompareCompiledOutputs', 'RequireMatchingCompiledOutputs', 'RequireConsistentCompiledOutputs', 'CompareManagedManifest', 'CompareReleaseArchive', 'ExpectedReleaseSha256', 'RequireMatchingReleaseArchive', 'RequireWindowsRuntime') })
    if ($buildOptions.Count -gt 0) {
        throw ('Use InspectManagedBuild only without build or package options: ' + ($buildOptions -join ', '))
    }

    $Destination = [IO.Path]::GetFullPath($Destination)
    $programs = @('MultiTunnelDL', 'multitunneldl-cli', 'multitunneldl-api', 'multitunneldl-recovery')
    $coreDll = Join-Path $Destination 'Core.dll'
    $assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($coreDll).Version.ToString()
    $sourceProps = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Directory.Build.props') -Raw)
    $sourceVersion = [string]$sourceProps.Project.PropertyGroup.Version
    $sourceFramework = [string]$sourceProps.Project.PropertyGroup.TargetFramework
    $packageVersion = $null
    $runtimeTarget = $null
    $runtimeFramework = $null

    foreach ($program in $programs) {
        $metadata = Read-ManagedProjectMetadata (Join-Path $Destination $program) $program $assemblyVersion
        if ($null -eq $packageVersion) {
            $packageVersion = $metadata.PackageVersion
            $runtimeTarget = $metadata.RuntimeTarget
            $runtimeFramework = $metadata.RuntimeFramework
        }
        if ($metadata.PackageVersion -ne $packageVersion -or $metadata.RuntimeTarget -ne $runtimeTarget -or
            $metadata.RuntimeFramework -ne $runtimeFramework) {
            throw "$program refers to a different package version or term."
        }
    }

    $windowsRuntime = if ($RequireWindowsRuntime) { Read-WindowsRuntimeInventory $Destination $programs }
    if ($RequireWindowsRuntime -and !$windowsRuntime.Complete) {
        $runtimeProblems = @($windowsRuntime.Programs | Where-Object { !$_.Complete } | ForEach-Object {
            "$($_.Program) · $($_.Target) · fehlend: $($_.MissingFiles -join ', ') · Laufzeit: $($_.UnbundledFrameworks -join ', ')"
        })
        $architectureProblems = @($windowsRuntime.Architecture | Where-Object Machine -ne 'Amd64' | ForEach-Object {
            "$($_.Name) · $($_.Machine)"
        })
        throw "The Windows runtime check failed. $(($runtimeProblems + $architectureProblems) -join ',')"
    }

    $files = @('Core.dll')
    foreach ($program in $programs) {
        $files += @("$program.exe", "$program.dll", "$program.deps.json", "$program.runtimeconfig.json")
    }
    $entries = @(
        foreach ($file in $files) {
            $item = Get-Item -LiteralPath (Join-Path $Destination $file)
            [pscustomobject][ordered]@{
                Name = $file
                Bytes = $item.Length
                Sha256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
            }
        }
    )
    $contentId = Get-ManagedContentSha256 $entries
    if ($ExpectedManagedSha256) {
        if ($ExpectedManagedSha256 -notmatch '^[0-9a-f]{64}$') { throw 'The expected packet checksum must contain 64 witch characters.' }
        if ($ExpectedManagedSha256 -ne $contentId) {
            throw "The package contents differ. Expect $ExpectedManagedSha256. Found $contentId."
        }
    }
    if ($ExpectedManagedManifest) {
        $expected = Read-ManagedManifest $ExpectedManagedManifest $files
        if ($expected.Document.AssemblyVersion -ne $assemblyVersion -or $expected.Document.PackageVersion -ne $packageVersion -or
            $expected.Document.RuntimeTarget -ne $runtimeTarget -or $expected.Document.RuntimeFramework -ne $runtimeFramework) {
            throw 'The stored build list does not fit the package version and runtime.'
        }
        if ($expected.ContentSha256 -ne $contentId) {
            $first = $entries | Where-Object {
                $_.Sha256 -ne $expected.Files[$_.Name].Sha256 -or $_.Bytes -ne $expected.Files[$_.Name].Bytes
            } | Select-Object -First 1
            throw "Build file differs from the stored list: $($first.Name)"
        }
    }
    $baselineComparison = $null
    if ($CompareManagedManifest) {
        $baseline = Read-ManagedManifest $CompareManagedManifest $files
        $changes = @(
            foreach ($entry in $entries) {
                $old = $baseline.Files[$entry.Name]
                if ($old.Sha256 -ne $entry.Sha256 -or $old.Bytes -ne $entry.Bytes) {
                    [pscustomobject][ordered]@{
                        Name = $entry.Name; PreviousBytes = $old.Bytes; CurrentBytes = $entry.Bytes
                        PreviousSha256 = $old.Sha256; CurrentSha256 = $entry.Sha256
                    }
                }
            }
        )
        $baselineComparison = [pscustomobject][ordered]@{
            ContentSha256 = $baseline.ContentSha256
            AssemblyVersion = $baseline.Document.AssemblyVersion
            PackageVersion = $baseline.Document.PackageVersion
            RuntimeTarget = $baseline.Document.RuntimeTarget
            RuntimeFramework = $baseline.Document.RuntimeFramework
            Matching = $entries.Count - $changes.Count
            Different = $changes.Count
            Changes = $changes
        }
    }
    $releaseComparison = if ($CompareReleaseArchive) {
        Compare-ReleaseArchive $CompareReleaseArchive $Destination $files $ExpectedReleaseSha256
    }
    if ($RequireMatchingReleaseArchive -and !$releaseComparison.Matches) {
        throw "ZIP and production folders differ. Different files: $($releaseComparison.Differences.Count). Missing program files in the ZIP: $($releaseComparison.MissingManaged.Count)."
    }
    $sourceComparison = $null
    if ($ExpectedCompiledSha256 -and $ExpectedCompiledSha256 -notmatch '^[0-9a-f]{64}$') {
        throw 'The expected sourcebuild checksum must contain 64 witch characters.'
    }
    if ($CompareCompiledOutputs -or $RequireMatchingCompiledOutputs -or $RequireConsistentCompiledOutputs -or $ExpectedCompiledSha256) {
        if ($sourceFramework -notmatch '^[a-zA-Z0-9.-]+$') { throw "The source project does not contain a clear target framework." }
        $comparisons = @(
            for ($index = 0; $index -lt $managedProjects.Count; $index++) {
                $project = $managedProjects[$index]
                $program = $programs[$index]
                $buildFolder = Join-Path $PSScriptRoot "src/$project/bin/Release/$sourceFramework"
                foreach ($file in @('Core.dll', "$program.exe", "$program.dll", "$program.deps.json", "$program.runtimeconfig.json")) {
                    $production = $entries | Where-Object Name -eq $file
                    $compiled = Join-Path $buildFolder $file
                    $existing = if ([IO.File]::Exists($compiled)) { Get-Item -LiteralPath $compiled }
                    $hash = if ($existing) { (Get-FileHash -LiteralPath $compiled -Algorithm SHA256).Hash }
                    $status = if (!$hash) { 'missing' } elseif ($hash -eq $production.Sha256) { 'match' } else { 'different' }
                    $compiledAssembly = $null
                    $assemblyReadable = if ($file.EndsWith('.dll')) { $false } else { $null }
                    if ($false -eq $assemblyReadable -and $existing) {
                        try {
                            $identity = [Reflection.AssemblyName]::GetAssemblyName($compiled)
                            $compiledAssembly = $identity.Version.ToString()
                            $assemblyReadable = $identity.Name -eq [IO.Path]::GetFileNameWithoutExtension($file)
                        }
                        catch { $assemblyReadable = $false }
                    }
                    [pscustomobject][ordered]@{
                        Project = $project
                        Name = $file
                        State = $status
                        CompiledBytes = if ($existing) { $existing.Length }
                        CompiledSha256 = $hash
                        CompiledAssemblyVersion = $compiledAssembly
                        CompiledAssemblyReadable = $assemblyReadable
                        ProductionBytes = $production.Bytes
                        ProductionSha256 = $production.Sha256
                    }
                }
            }
        )
        $coreHashes = @($comparisons | Where-Object { $_.Name -eq 'Core.dll' -and $_.CompiledSha256 } | Select-Object -ExpandProperty CompiledSha256)
        $sameCore = $coreHashes.Count -eq $managedProjects.Count -and @($coreHashes | Select-Object -Unique).Count -eq 1
        $missing = @($comparisons | Where-Object State -eq 'missing').Count
        $different = @($comparisons | Where-Object State -eq 'different').Count
        $compiledContentId = $null
        if ($sameCore -and $missing -eq 0) {
            $compiledEntries = @(
                foreach ($name in $files) {
                    $built = $comparisons | Where-Object Name -eq $name | Select-Object -First 1
                    [pscustomobject]@{ Name = $name; Bytes = $built.CompiledBytes; Sha256 = $built.CompiledSha256 }
                }
            )
            $compiledContentId = Get-ManagedContentSha256 $compiledEntries
        }
        if ($ExpectedCompiledSha256 -and $ExpectedCompiledSha256 -ne $compiledContentId) {
            $found = if ($compiledContentId) { $compiledContentId } else { 'No complete source build' }
            throw "The source build is different. Expected $ExpectedCompiledSha256. Found $found."
        }
        $matches = $null -ne $compiledContentId -and $compiledContentId -eq $contentId
        if ($RequireMatchingCompiledOutputs -and !$matches) {
            throw "Source build and production folder differ. $different different, $missing missing, consistent core copies: $sameCore."
        }
        $compiledAssemblies = @($comparisons | Where-Object { $null -ne $_.CompiledAssemblyReadable })
        $compiledVersions = @($compiledAssemblies | Where-Object CompiledAssemblyReadable |
            Select-Object -ExpandProperty CompiledAssemblyVersion -Unique)
        $assemblyVersionsConsistent = $compiledVersions.Count -eq 1 -and
            @($compiledAssemblies | Where-Object { !$_.CompiledAssemblyReadable }).Count -eq 0
        $projectMetadata = @(
            for ($index = 0; $index -lt $managedProjects.Count; $index++) {
                $project = $managedProjects[$index]
                $program = $programs[$index]
                $base = Join-Path $PSScriptRoot "src/$project/bin/Release/$sourceFramework/$program"
                try {
                    $core = $comparisons | Where-Object { $_.Project -eq $project -and $_.Name -eq "Core.dll" }
                    $metadata = Read-ManagedProjectMetadata $base $program $core.CompiledAssemblyVersion
                    [pscustomobject][ordered]@{ Project = $project; Valid = $true; Metadata = $metadata; Error = $null }
                }
                catch { [pscustomobject][ordered]@{ Project = $project; Valid = $false; Metadata = $null; Error = $_.Exception.Message } }
            }
        )
        $validMetadata = @($projectMetadata | Where-Object Valid | Select-Object -ExpandProperty Metadata)
        $projectMetadataConsistent = $validMetadata.Count -eq $managedProjects.Count -and
            @($validMetadata.PackageVersion | Select-Object -Unique).Count -eq 1 -and
            @($validMetadata.RuntimeTarget | Select-Object -Unique).Count -eq 1 -and
            @($validMetadata.RuntimeFramework | Select-Object -Unique).Count -eq 1
        $sourceMetadataMatches = $projectMetadataConsistent -and $validMetadata[0].PackageVersion -eq $sourceVersion -and
            $validMetadata[0].RuntimeFramework -eq ($sourceFramework -split "-", 2)[0]
        $consistent = $missing -eq 0 -and $sameCore -and $assemblyVersionsConsistent -and $sourceMetadataMatches
        if ($RequireConsistentCompiledOutputs -and !$consistent) {
            throw "The source build is incomplete or inconsistent. Missing files: $missing. Core: $sameCore. Assemblys: $assemblyVersionsConsistent. Project metadata: $sourceMetadataMatches."
        }
        $sourceComparison = [pscustomobject][ordered]@{
            ConsistentWithSource = $consistent
            ProjectMetadataConsistent = $projectMetadataConsistent
            ProjectMetadataMatchesSourceVersion = $projectMetadataConsistent -and $validMetadata[0].PackageVersion -eq $sourceVersion
            ProjectMetadata = $projectMetadata
            Framework = $sourceFramework
            Matching = @($comparisons | Where-Object State -eq 'match').Count
            Different = $different
            Missing = $missing
            CoreCopiesConsistent = $sameCore
            AssemblyVersionsConsistent = $assemblyVersionsConsistent
            AssemblyVersion = if ($assemblyVersionsConsistent) { $compiledVersions[0] }
            ContentSha256 = $compiledContentId
            MatchesProduction = $matches
            Files = $comparisons
        }
    }
    [pscustomobject][ordered]@{
        Schema = 1
        AssemblyVersion = $assemblyVersion
        PackageVersion = $packageVersion
        SourceVersion = $sourceVersion
        SameSourceVersion = $sourceVersion -eq $packageVersion
        RuntimeTarget = $runtimeTarget
        RuntimeFramework = $runtimeFramework
        ContentSha256 = $contentId
        CompiledComparison = $sourceComparison
        BaselineComparison = $baselineComparison
        ReleaseArchiveComparison = $releaseComparison
        WindowsRuntime = $windowsRuntime
        Files = $entries
    } | ConvertTo-Json -Depth 6
    return
}

if ($CompileOnly) {
    $publishOptions = @($PSBoundParameters.Keys | Where-Object { $_ -ne 'CompileOnly' })
    if ($publishOptions.Count -gt 0) {
        throw ('Use CompileOnly only without package options: ' + ($publishOptions -join ', '))
    }
    $compileProjects = @($managedProjects | ForEach-Object { "src/$_/$_.csproj" })
    $compileProjects += 'tests/DownloadIntake/DownloadIntake.csproj'
    foreach ($relativePath in $compileProjects) {
        $projectPath = Join-Path $PSScriptRoot $relativePath
        dotnet build $projectPath --configuration Release --no-restore --nologo
        if ($LASTEXITCODE -ne 0) { throw "SourceBuild Failed: $relativePath" }
    }
    return
}

$Destination = [IO.Path]::GetFullPath($Destination)
if ($env:GITHUB_ACTIONS -eq 'true' -and ($IncludeLocalFilters -or
    ((Test-Path -LiteralPath $Destination) -and (Get-ChildItem -Force -LiteralPath $Destination | Select-Object -First 1)))) {
    throw 'CI requires a clean destination and public filters.'
}
$runtimeOptions = if ($Standalone) { @('--runtime', 'win-x64', '--self-contained') } else { @('--no-self-contained') }
foreach ($projectName in $managedProjects) {
    $projectPath = Join-Path $PSScriptRoot "src/$projectName/$projectName.csproj"
    dotnet publish $projectPath --configuration Release @runtimeOptions -p:DebugType=None -p:DebugSymbols=false --nologo --output $Destination
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $projectName" }
}
# Keep the optional player installation portable. User-selected DLL locations
# live in LocalAppData and are never copied to a new machine.
$rtxRoot=Join-Path $PSScriptRoot 'dist/Windows'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-PlayerRTX.ps1') -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-PlayerMFG.ps1') -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'MFG-Unlocker-LICENSE.txt') -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'VideoRTX-Ezio-LICENSE.txt') -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-PlayerGPU.ps1') -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-WebRTC.ps1') -Destination $Destination -Force
$snapcastTarget = Join-Path $Destination 'Protocols/Snapcast'
$snapcastSource = Join-Path $PSScriptRoot 'dist/Windows/Protocols/Snapcast'
if ($SnapcastVcpkgRoot) {
    & (Join-Path $PSScriptRoot 'Build-SnapcastCodec.ps1') -VcpkgRoot $SnapcastVcpkgRoot -Destination $snapcastTarget
} elseif ([IO.Path]::GetFullPath($snapcastSource) -ne [IO.Path]::GetFullPath($snapcastTarget) -and
          (Test-Path -LiteralPath (Join-Path $snapcastSource 'snapcast-codec.runtime.json') -PathType Leaf)) {
    $snapcastFiles = @('MultiTunnelDL.SnapcastCodec.dll','snapcast-codec.runtime.json','opus-LICENSE.txt','libogg-LICENSE.txt','libvorbis-LICENSE.txt')
    $snapcastManifest = Get-Content -LiteralPath (Join-Path $snapcastSource 'snapcast-codec.runtime.json') -Raw | ConvertFrom-Json
    $snapcastHash = (Get-FileHash -LiteralPath (Join-Path $snapcastSource 'MultiTunnelDL.SnapcastCodec.dll') -Algorithm SHA256).Hash
    if ($snapcastManifest.schema -ne 1 -or $snapcastManifest.architecture -ne 'x64' -or $snapcastManifest.sha256 -ne $snapcastHash) {
        throw 'The existing Snapcast runtime does not match the Windows output.'
    }
    New-Item -ItemType Directory -Force -Path $snapcastTarget | Out-Null
    foreach ($file in $snapcastFiles) {
        Copy-Item -LiteralPath (Join-Path $snapcastSource $file) -Destination $snapcastTarget -Force
    }
}
if([IO.Path]::GetFullPath($rtxRoot).TrimEnd('\') -ne [IO.Path]::GetFullPath($Destination).TrimEnd('\') -and
   (Test-Path -LiteralPath (Join-Path $rtxRoot 'MultiTunnelDL.VideoRTX.exe'))){
    $policy=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'src/Desktop/VideoRtx.cs')
    foreach($leaf in 'MultiTunnelDL.VideoRTX.exe','libxess.dll','libxell.dll','libxess_fg.dll','gitc-uplift-helper64.exe',
        'FidelityFX_v1_LICENSE.md.txt','FidelityFX_v2_LICENSE.md.txt','Intel-XeSS-LICENSE.txt.txt','FidelityFX-2.4.0.license.txt',
        'GITC-Uplift.LICENSE.txt','GITC-Uplift.THIRD_PARTY_NOTICES.md.txt','nvngx_dlss.license.txt'){
        $source=Join-Path $rtxRoot $leaf
        # A worker-only build has no optional runtime files. Never copy an add-on without its notices.
        if(!(Test-Path -LiteralPath $source -PathType Leaf)){continue}
        if($leaf -eq 'gitc-uplift-helper64.exe'){
            foreach($required in 'GITC-Uplift.LICENSE.txt','GITC-Uplift.THIRD_PARTY_NOTICES.md.txt'){
                if(!(Test-Path -LiteralPath (Join-Path $rtxRoot $required) -PathType Leaf)){throw "Missing notice: $required"}
            }
        }
        if($leaf -like 'libxe*.dll' -and !(Test-Path -LiteralPath (Join-Path $rtxRoot 'Intel-XeSS-LICENSE.txt.txt') -PathType Leaf)){
            throw 'Missing Intel XeSS license.'
        }
        if($leaf -notlike '*.txt'){
            $digest=(Get-FileHash -LiteralPath $source).Hash
            if($leaf -eq 'gitc-uplift-helper64.exe'){
                if($digest -ne '95709062C8D34477C66C54018117D79291E2629FFFDB6482A094A4BAF14F1847'){throw 'GITC helpers are not suitable.'}
            }elseif(!$policy.Contains('("'+$leaf+'","'+$digest+'")')){throw "Unexpected RTX file $leaf"}
        }
        Copy-Item -LiteralPath $source -Destination $Destination -Force
    }
}
$notice = Join-Path $PSScriptRoot 'THIRD_PARTY.md'
$license = Join-Path $PSScriptRoot 'licenses/NPVT-Terminal-Converter.txt'
$qrLicense = Join-Path $PSScriptRoot 'licenses/QRCoder.txt'
$archiveLicense = Join-Path $PSScriptRoot 'licenses/SharpCompress.txt'
$sshLicense = Join-Path $PSScriptRoot 'licenses/SSH.NET.txt'
$bouncyCastleLicense = Join-Path $PSScriptRoot 'licenses/BouncyCastle.txt'
$loggingLicense = Join-Path $PSScriptRoot 'licenses/DotNet-Logging.txt'
$webRtcLicense = Join-Path $PSScriptRoot 'licenses/libdatachannel.txt'
Copy-Item -LiteralPath $notice, $license, $qrLicense, $archiveLicense, $sshLicense, $bouncyCastleLicense, $loggingLicense, $webRtcLicense -Destination $Destination
if ($FastTrackSourceArchive) {
    $fastTrack = @{
        SourceArchive = $FastTrackSourceArchive
        Destination = (Join-Path $Destination 'Protocols/FastTrack')
        WithSources = $true
    }
    & (Join-Path $PSScriptRoot 'Build-FastTrackCodec.ps1') @fastTrack
}
# Public profiles come exclusively from a fresh request to the declared public feeds.
$bundledTarget = Join-Path $Destination 'tunnel-bootstrap.json'
if ($RefreshBundledProfiles) {
    & (Join-Path $PSScriptRoot 'Update-BundledProfiles.ps1') -Destination $bundledTarget
}
# Never reuse a local filter archive, even if the output directory changes.
$filtersTarget = Join-Path $Destination 'dns-filters.zip'
& (Join-Path $PSScriptRoot 'Update-BundledFilters.ps1') -Destination $filtersTarget -IncludeLocalOnly:$IncludeLocalFilters
if ($IncludeBootstrapCore) {
    & (Join-Path $PSScriptRoot 'Install-Cores.ps1') -Core xray -Destination $Destination
}
if ($IncludeByeDpi) {
    & (Join-Path $PSScriptRoot 'Install-Cores.ps1') -Core byedpi -Destination $Destination -ArchiveCache ([IO.Path]::GetTempPath())
}

if (!$GoExecutable) {
    $go = Get-Command go -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($go) { $GoExecutable = $go.Source }
}
if (!$GoExecutable) {
    if ($RequireJuicityUnderlay) { throw 'Go 1.27+ is required for the Juicity Underlay build.' }
    return
}
$GoExecutable = (Resolve-Path -LiteralPath $GoExecutable).ProviderPath
$protocols = Join-Path $Destination 'Protocols'
New-Item -ItemType Directory -Force -Path $protocols | Out-Null
$previousGoOs = $env:GOOS
$previousGoArch = $env:GOARCH
$previousCgo = $env:CGO_ENABLED
Push-Location (Join-Path $PSScriptRoot 'src/JuicityUnderlay')
try {
    $env:GOOS = 'windows'
    $env:GOARCH = 'amd64'
    $env:CGO_ENABLED = '0'
    & $GoExecutable build -mod=readonly -trimpath -ldflags '-s -w' -o (Join-Path $protocols 'juicity-underlay.exe') .
    if ($LASTEXITCODE -ne 0) { throw 'Juicity-Underlay-Build fehlgeschlagen.' }
    Copy-Item -LiteralPath 'THIRD-PARTY-LICENSES.txt' -Destination (Join-Path $protocols 'juicity-underlay-LICENSES.txt')
}
finally {
    $env:GOOS = $previousGoOs
    $env:GOARCH = $previousGoArch
    $env:CGO_ENABLED = $previousCgo
    Pop-Location
}
