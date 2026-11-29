#requires -Version 7.0
<#
Build the two Windows x64 distributions and smoke-test the executables extracted
from their finished ZIPs. Run from any directory. Existing release assets are
never replaced. This script does not create tags, releases or project licenses.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $Commit,

    [string] $Version,

    [ValidateSet('Release')]
    [string] $Configuration = 'Release',

    [string] $OutputDirectory = 'artifacts/packages'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $IsWindows) { throw 'Packaging and the native WPF smoke tests require Windows.' }
Get-Command dotnet -ErrorAction Stop | Out-Null
Get-Command git -ErrorAction Stop | Out-Null

$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $repository 'src/Win11Cleaner.App/Win11Cleaner.App.csproj'
$guide = Join-Path $repository 'docs/user-guide.md'
$thirdPartyNotices = Join-Path $repository 'THIRD_PARTY_NOTICES.md'
$runtimeIdentifier = 'win-x64'
$Commit = $Commit.ToLowerInvariant()

function Write-Utf8File {
    param([string] $Path, [string] $Text)
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false))
}

function Invoke-DotNet {
    param([string[]] $Arguments)
    & dotnet @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE." }
}

function Get-PublishRuntimePacks {
    param([string] $ProjectPath)
    $arguments = @(
        'msbuild', $ProjectPath, '-nologo', '-verbosity:quiet',
        '-target:ResolveFrameworkReferences',
        "-property:Configuration=$Configuration", "-property:RuntimeIdentifier=$runtimeIdentifier",
        '-property:SelfContained=true', '-getItem:ResolvedRuntimePack'
    )
    $text = & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw 'The exact runtime packs could not be resolved.' }
    $resolved = ($text -join "`n") | ConvertFrom-Json -Depth 40
    $items = @($resolved.Items.ResolvedRuntimePack)
    $expected = @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64')
    foreach ($id in $expected) {
        $packMatches = @($items | Where-Object { $_.NuGetPackageId -eq $id } |
            Sort-Object -Property NuGetPackageVersion, PackageDirectory -Unique)
        if ($packMatches.Count -ne 1) { throw "Expected exactly one resolved runtime pack: $id." }
        $pack = $packMatches[0]
        $packVersion = [string] $pack.NuGetPackageVersion
        if ($packVersion -notmatch '^10\.0\.[0-9]+$') { throw "Unexpected runtime pack version: $id $packVersion." }
        $directory = [string] $pack.PackageDirectory
        if ([string]::IsNullOrWhiteSpace($directory) -or -not [IO.Directory]::Exists($directory)) {
            throw "The restored directory is missing for $id $packVersion."
        }
        # Preserve the exact pack's own license/notice bytes and filename. Desktop
        # packs may use an extensionless LICENSE rather than LICENSE.TXT.
        $notices = @(Get-ChildItem -LiteralPath $directory -File | Where-Object {
            $_.Name -match '^LICENSE(\.[^\\/]+)?$|^THIRD[-_ ]?PARTY[-_ ]?NOTICES?(\.[^\\/]+)?$'
        } | Sort-Object -Property Name)
        if (@($notices | Where-Object { $_.Name -match '^LICENSE(\.[^\\/]+)?$' }).Count -eq 0) {
            throw "No license file was found in the exact restored pack $id $packVersion."
        }
        if (@($notices | Where-Object { $_.Length -eq 0 }).Count -gt 0) {
            throw "An empty runtime notice was found in $id $packVersion."
        }
        [pscustomobject]@{ Id = $id; Version = $packVersion; Directory = $directory; Notices = $notices }
    }
}

function Assert-PublishedLayout {
    param([string] $Directory, [bool] $SelfContained, [object[]] $RuntimePacks)
    foreach ($name in @('Win11Cleaner.exe', 'Win11Cleaner.dll', 'Win11Cleaner.Core.dll',
            'Win11Cleaner.Windows.dll', 'Win11Cleaner.deps.json', 'Win11Cleaner.runtimeconfig.json')) {
        $path = Join-Path $Directory $name
        if (-not [IO.File]::Exists($path) -or ([IO.FileInfo]::new($path)).Length -eq 0) {
            throw "The published application is incomplete: $name."
        }
    }
    $runtimeConfiguration = Get-Content -LiteralPath (Join-Path $Directory 'Win11Cleaner.runtimeconfig.json') -Raw |
        ConvertFrom-Json -AsHashtable -Depth 30
    $options = $runtimeConfiguration['runtimeOptions']
    if ($null -eq $options) { throw 'The published runtime configuration is missing runtimeOptions.' }
    $frameworkKey = if ($SelfContained) { 'includedFrameworks' } else { 'frameworks' }
    $otherKey = if ($SelfContained) { 'frameworks' } else { 'includedFrameworks' }
    if (-not $options.ContainsKey($frameworkKey) -or $options.ContainsKey($otherKey) -or $options.ContainsKey('framework')) {
        throw "The published runtime configuration does not match selfContained=$SelfContained."
    }
    $frameworks = @($options[$frameworkKey])
    foreach ($name in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')) {
        $framework = @($frameworks | Where-Object { $_['name'] -eq $name })
        if ($framework.Count -ne 1 -or ([string] $framework[0]['version']) -notmatch '^10\.0\.[0-9]+$') {
            throw "The published application does not declare the expected .NET 10 framework: $name."
        }
        if ($SelfContained) {
            $packId = "$name.Runtime.$runtimeIdentifier"
            $pack = @($RuntimePacks | Where-Object { $_.Id -eq $packId })
            if ($pack.Count -ne 1 -or $pack[0].Version -ne $framework[0]['version']) {
                throw "Runtime configuration and resolved package version disagree for $name."
            }
        }
    }
    foreach ($name in @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll', 'PresentationFramework.dll')) {
        $path = Join-Path $Directory $name
        if ($SelfContained) {
            if (-not [IO.File]::Exists($path) -or ([IO.FileInfo]::new($path)).Length -eq 0) {
                throw "The portable package is missing its runtime component: $name."
            }
        }
        elseif ([IO.File]::Exists($path)) { throw "The small package unexpectedly contains a runtime component: $name." }
    }
}

function Invoke-PackageSmoke {
    param([string] $Archive, [string] $Variant, [bool] $SelfContained, [object[]] $RuntimePacks)
    # Both the executable path and its output argument intentionally contain spaces.
    $extracted = Join-Path $workDirectory "extracted $Variant package"
    [IO.Compression.ZipFile]::ExtractToDirectory($Archive, $extracted)
    Assert-PublishedLayout -Directory $extracted -SelfContained $SelfContained -RuntimePacks $RuntimePacks
    $smokeDirectory = Join-Path $verificationDirectory "$Variant smoke output"
    [IO.Directory]::CreateDirectory($smokeDirectory) | Out-Null
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = Join-Path $extracted 'Win11Cleaner.exe'
    $start.WorkingDirectory = $extracted
    $start.UseShellExecute = $false
    $start.ArgumentList.Add('--smoke-test')
    $start.ArgumentList.Add($smokeDirectory)
    $process = [Diagnostics.Process]::Start($start)
    if ($null -eq $process) { throw "The $Variant package could not be started." }
    try {
        if (-not $process.WaitForExit(120000)) {
            if (-not $process.HasExited) { $process.Kill($true) }
            $process.WaitForExit()
            throw "The $Variant package smoke test exceeded 120 seconds."
        }
        if ($process.ExitCode -ne 0) {
            $failure = Join-Path $smokeDirectory 'smoke-failure.txt'
            if ([IO.File]::Exists($failure)) { Get-Content -LiteralPath $failure | Out-Host }
            throw "The $Variant package smoke test failed with exit code $($process.ExitCode)."
        }
        $result = Join-Path $smokeDirectory 'smoke-result.txt'
        if (-not [IO.File]::Exists($result) -or -not ([IO.File]::ReadAllText($result).StartsWith('PASS:', [StringComparison]::Ordinal))) {
            throw "The $Variant package did not produce a passing smoke-test result."
        }
        Get-Content -LiteralPath $result | Out-Host
    }
    finally { $process.Dispose() }
}

Push-Location $repository
try {
    foreach ($required in @($project, $guide, $thirdPartyNotices)) {
        if (-not [IO.File]::Exists($required)) { throw "Required packaging input is missing: $required." }
    }
    $head = & git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or ([string] $head).Trim().ToLowerInvariant() -ne $Commit) {
        throw 'Commit must be the full SHA of the checked-out source.'
    }
    [xml] $buildProperties = Get-Content -LiteralPath (Join-Path $repository 'Directory.Build.props') -Raw
    $projectVersion = [string] $buildProperties.Project.PropertyGroup.Version
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = $projectVersion }
    if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$' -or $Version -ne $projectVersion) {
        throw 'Version must match the safe, explicit version in Directory.Build.props.'
    }
    $sdkVersion = (& dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $sdkVersion -notmatch '^10\.[0-9]+\.[0-9]+$') { throw 'A stable .NET 10 SDK is required.' }

    $output = [IO.Path]::GetFullPath($OutputDirectory, $repository)
    $portableName = "Win11Cleaner-$Version-$runtimeIdentifier-portable.zip"
    $dependentName = "Win11Cleaner-$Version-$runtimeIdentifier-framework-dependent.zip"
    $assetNames = @($portableName, $dependentName, 'release-manifest.json', 'SHA256SUMS.txt')
    foreach ($name in $assetNames) {
        if (Test-Path -LiteralPath (Join-Path $output $name)) { throw "An output asset already exists and will not be replaced: $name." }
    }

    $runId = [Guid]::NewGuid().ToString('N')
    $workDirectory = Join-Path $repository "artifacts/package-work/$runId"
    $verificationDirectory = Join-Path $repository "artifacts/package-verification/$runId"
    [IO.Directory]::CreateDirectory($workDirectory) | Out-Null
    [IO.Directory]::CreateDirectory($verificationDirectory) | Out-Null
    $guideText = [IO.File]::ReadAllText($guide)
    # These repository-relative links would otherwise point to files absent from
    # the extracted ZIP. Keep the bundled guide tied to its exact source revision.
    foreach ($document in @('safety-model.md', 'performance-and-recovery.md')) {
        $guideText = $guideText.Replace(
            "]($document)", "](https://github.com/YoungJibbit95/Win11-Cleaner/blob/$Commit/docs/$document)")
    }
    $packages = [Collections.Generic.List[object]]::new()
    $runtimePacks = @()
    $publicRuntimePacks = @()

    foreach ($variant in @(
            [pscustomobject]@{ Name = 'portable'; SelfContained = $true; FileName = $portableName },
            [pscustomobject]@{ Name = 'framework-dependent'; SelfContained = $false; FileName = $dependentName })) {
        $publishDirectory = Join-Path $workDirectory $variant.Name
        $publishArguments = @(
            'publish', $project, '--configuration', $Configuration, '--runtime', $runtimeIdentifier,
            '--self-contained', $variant.SelfContained.ToString().ToLowerInvariant(), '--output', $publishDirectory,
            '-p:UseAppHost=true', '-p:PublishSingleFile=false', '-p:PublishTrimmed=false',
            '-p:PublishAot=false', '-p:EnableCompressionInSingleFile=false',
            "-p:SourceRevisionId=$Commit", '-p:ContinuousIntegrationBuild=true', '-p:DebugType=None', '-p:DebugSymbols=false'
        )
        Write-Host "Publishing $($variant.Name) for $runtimeIdentifier..."
        Invoke-DotNet -Arguments $publishArguments
        if ($variant.SelfContained) {
            $runtimePacks = @(Get-PublishRuntimePacks -ProjectPath $project)
            $publicRuntimePacks = @($runtimePacks | ForEach-Object {
                $pack = $_
                [ordered]@{
                    id = $pack.Id
                    version = $pack.Version
                    noticeFiles = @($pack.Notices | ForEach-Object { "licenses/$($pack.Id)/$($pack.Version)/$($_.Name)" })
                }
            })
        }
        Assert-PublishedLayout -Directory $publishDirectory -SelfContained $variant.SelfContained -RuntimePacks $runtimePacks

        # Keep the exact .NET notice set in both archives. BUILD-INFO distinguishes
        # bundled frameworks from notices included alongside the smaller apphost.
        foreach ($pack in $runtimePacks) {
            $licenseDirectory = Join-Path $publishDirectory "licenses/$($pack.Id)/$($pack.Version)"
            [IO.Directory]::CreateDirectory($licenseDirectory) | Out-Null
            foreach ($notice in $pack.Notices) {
                [IO.File]::Copy($notice.FullName, (Join-Path $licenseDirectory $notice.Name), $false)
            }
        }
        [IO.File]::Copy($thirdPartyNotices, (Join-Path $publishDirectory 'THIRD_PARTY_NOTICES.md'), $false)
        $requirement = if ($variant.SelfContained) {
            'Portable-Version: .NET und WPF liegen bei. Es ist keine .NET- oder SDK-Installation erforderlich.'
        } else {
            'Kleine Version: Sie benötigt die .NET 10 Desktop Runtime für Windows x64. Kein SDK erforderlich. Download: https://dotnet.microsoft.com/download/dotnet/10.0'
        }
        $startText = @"
WIN11 CLEANER $Version - WINDOWS X64

$requirement

1. Den gesamten ZIP-Inhalt in einen eigenen Ordner entpacken.
2. Win11Cleaner.exe in diesem Ordner starten. Die mitgelieferten Dateien zusammenlassen.
3. Die folgenden Hinweise erklären Analyse, Bestätigung und Wiederherstellung.

Code-Stand: $Commit
Dieses Paket legt keinen Dienst und keine geplante Aufgabe an.
Verlauf und Wiederherstellungsdaten werden im lokalen Benutzerordner gespeichert.

BENUTZERHANDBUCH

$guideText
"@
        Write-Utf8File -Path (Join-Path $publishDirectory 'START-HIER.txt') -Text $startText
        $buildInfo = [ordered]@{
            schemaVersion = 1
            version = $Version
            commit = $Commit
            runtimeIdentifier = $runtimeIdentifier
            sdkVersion = $sdkVersion
            selfContained = $variant.SelfContained
            runtimePacks = @($publicRuntimePacks | Where-Object { $variant.SelfContained })
            noticeSources = $publicRuntimePacks
        }
        Write-Utf8File -Path (Join-Path $publishDirectory 'BUILD-INFO.json') -Text ($buildInfo | ConvertTo-Json -Depth 12)

        $archive = Join-Path $workDirectory $variant.FileName
        [IO.Compression.ZipFile]::CreateFromDirectory($publishDirectory, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
        Write-Host "Verifying the extracted $($variant.Name) package..."
        Invoke-PackageSmoke -Archive $archive -Variant $variant.Name -SelfContained $variant.SelfContained -RuntimePacks $runtimePacks
        $packages.Add([ordered]@{
            fileName = $variant.FileName
            sha256 = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
            bytes = ([IO.FileInfo]::new($archive)).Length
            selfContained = $variant.SelfContained
        })
    }

    $manifest = [ordered]@{
        schemaVersion = 1
        version = $Version
        commit = $Commit
        runtimeIdentifier = $runtimeIdentifier
        sdkVersion = $sdkVersion
        runtimePacks = $publicRuntimePacks
        packages = $packages.ToArray()
    }
    $manifestPath = Join-Path $workDirectory 'release-manifest.json'
    Write-Utf8File -Path $manifestPath -Text ($manifest | ConvertTo-Json -Depth 12)
    $checksumLines = @($packages | ForEach-Object { "$($_.sha256)  $($_.fileName)" })
    $checksumLines += "$((Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant())  release-manifest.json"
    Write-Utf8File -Path (Join-Path $workDirectory 'SHA256SUMS.txt') -Text (($checksumLines -join "`n") + "`n")

    # Publish only after both finished archives passed their own executable smoke
    # test. File.Move without overwrite also rejects a conflicting concurrent run.
    [IO.Directory]::CreateDirectory($output) | Out-Null
    foreach ($name in $assetNames) { [IO.File]::Move((Join-Path $workDirectory $name), (Join-Path $output $name)) }
    Write-Host "Verified packages: $output"
    Write-Host "Native UI verification: $verificationDirectory"
}
finally { Pop-Location }
