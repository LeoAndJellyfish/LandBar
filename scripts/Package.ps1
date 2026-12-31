[CmdletBinding()]
param(
    [ValidatePattern('^v?\d+\.\d+\.\d+$')][string]$Version,
    [string]$OutputDirectory = 'releases',
    [switch]$PluginsOnly
)
$ErrorActionPreference = 'Stop'
$workspacePath = Split-Path $PSScriptRoot -Parent
if (-not $PluginsOnly -or -not $Version) {
    [xml]$project = Get-Content -LiteralPath (Join-Path $workspacePath 'src/LandBar/LandBar.csproj') -Raw
    $projectVersion = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    if (-not $Version) { $Version = $projectVersion }
}
$Version = $Version.TrimStart('v')
if (-not $PluginsOnly -and $Version -ne $projectVersion) { throw "Release version $Version does not match project version $projectVersion." }
foreach ($part in $Version.Split('.')) {
    if ([int]$part -gt 65535 -or $part -cne [string][int]$part) { throw 'Use canonical version components from 0 to 65535.' }
}
if ([version]$Version -lt [version]'0.9.0') { throw 'Plugin packs require version 0.9.0 or later.' }
if ($PluginsOnly -and -not $PSBoundParameters.ContainsKey('OutputDirectory')) {
    $OutputDirectory = 'releases/plugins'
}
$releasePath = if ([IO.Path]::IsPathRooted($OutputDirectory)) { [IO.Path]::GetFullPath($OutputDirectory) }
    else { [IO.Path]::GetFullPath((Join-Path $workspacePath $OutputDirectory)) }
New-Item -ItemType Directory -Force $releasePath | Out-Null
$approvedExampleFiles = @(
    'focus-timer\plugin.json', 'focus-timer\plugin.ps1', 'focus-timer\README.md',
    'pixel-pet\plugin.json', 'pixel-pet\plugin.ps1', 'pixel-pet\README.md',
    'codex-balance\plugin.json', 'codex-balance\plugin.py', 'codex-balance\README.md',
    'gemini-balance\plugin.json', 'gemini-balance\plugin.py', 'gemini-balance\README.md',
    'screen-layout\plugin.json', 'screen-layout\plugin.ps1', 'screen-layout\README.md',
    'screen-layout\Layout.cs', 'screen-layout\Windows.cs'
)

# Both artifacts use stable ordering and timestamps. Never enumerate a working sample directory.
Add-Type -AssemblyName System.IO.Compression
function New-ReleaseArchive([string]$Destination, [string]$Name, [string]$Root, [string[]]$Files, [string]$Prefix = '') {
    $zipPath = Join-Path $Destination $Name
    $archive = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($relative in ($Files | Sort-Object)) {
            $entry = $archive.CreateEntry($Prefix + $relative.Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $inputStream = [IO.File]::OpenRead((Join-Path $Root $relative))
            $outputStream = $entry.Open()
            try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose(); $inputStream.Dispose() }
        }
    } finally { $archive.Dispose() }
    $digest = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    return "$digest  $Name"
}

function Find-InnoSetupCompiler {
    $fromPath = Get-Command iscc -ErrorAction SilentlyContinue
    if ($fromPath) { return $fromPath.Source }
    foreach ($candidate in @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    throw 'Inno Setup 6 (ISCC.exe) is required to build the Windows installer executable.'
}

function Write-ReleaseFiles([string]$PluginSource, [string]$ApplicationRoot) {
    $stage = Join-Path $releasePath ('.package-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $stage | Out-Null
    $appName = "LandBar-v$Version-win-x64.zip"
    $packName = "LandBar-plugins-v$Version.zip"
    $installerName = "LandBar-Setup-v$Version.exe"
    $tag = if ($ApplicationRoot) { "v$Version" } else { "plugins-v$Version" }
    $outputs = if ($ApplicationRoot) { @($appName, $packName, $installerName, 'SHA256SUMS.txt') } else { @($packName, 'SHA256SUMS.txt') }
    try {
        $checksums = @()
        if ($ApplicationRoot) {
            $files = Get-ChildItem -LiteralPath $ApplicationRoot -File -Recurse |
                ForEach-Object { $_.FullName.Substring($ApplicationRoot.Length + 1) }
            $checksums += New-ReleaseArchive $stage $appName $ApplicationRoot $files
        }
        $checksums += New-ReleaseArchive $stage $packName $PluginSource $approvedExampleFiles 'app/PluginExamples/'
        if ($ApplicationRoot) {
            $iscc = Find-InnoSetupCompiler
            $issPath = Join-Path $workspacePath 'installer\LandBar.iss'
            & $iscc /Q "/DMyAppVersion=$Version" "/DPayloadDir=$ApplicationRoot" "/DOutputDir=$stage" $issPath
            if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE." }
            $installerPath = Join-Path $stage $installerName
            if (-not (Test-Path -LiteralPath $installerPath)) { throw "Installer output missing: $installerPath" }
            $installerDigest = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
            $checksums += "$installerDigest  $installerName"
        }
        & python (Join-Path $PSScriptRoot 'Verify-Release.py') --tag $tag --plugin-pack (Join-Path $stage $packName)
        if ($LASTEXITCODE -ne 0) { throw 'Plugin pack validation failed.' }
        [IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS.txt'), ($checksums -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
        foreach ($name in $outputs) {
            [IO.File]::Move((Join-Path $stage $name), (Join-Path $releasePath $name), $true)
        }
        Write-Host "Release artifacts: $releasePath"
        foreach ($line in $checksums) { Write-Host $line }
    } finally {
        foreach ($name in $outputs) { [IO.File]::Delete((Join-Path $stage $name)) }
        [IO.Directory]::Delete($stage)
    }
}

if ($PluginsOnly) {
    Write-ReleaseFiles -PluginSource (Join-Path $workspacePath 'samples')
    return
}
$buildRoot = Join-Path $workspacePath ('artifacts/package-build/' + [guid]::NewGuid().ToString('N'))
$distributionPath = Join-Path $buildRoot 'dist'
$payloadPath = Join-Path $buildRoot 'payload'
New-Item -ItemType Directory -Force $payloadPath | Out-Null
& (Join-Path $PSScriptRoot 'Build.ps1') -OutputDirectory $distributionPath -SkipStopRunningApp -PackageVersion "$Version.0"

# Only fresh publish outputs and explicitly approved public documents enter the archive.
# No previously running dist directory, diagnostics, settings, screenshots of user apps or old evidence is copied.
$appSource = Join-Path $distributionPath 'app'
$appDestination = Join-Path $payloadPath 'app'
foreach ($file in Get-ChildItem -LiteralPath $appSource -Recurse -File) {
    $relative = $file.FullName.Substring($appSource.Length + 1)
    $allowed = if ($relative.StartsWith('PluginExamples\', [StringComparison]::OrdinalIgnoreCase)) {
        $relative.StartsWith('PluginExamples\', [StringComparison]::Ordinal) -and
            $relative.Substring('PluginExamples\'.Length) -cin $approvedExampleFiles
    } else {
        $file.Extension -in @('.dll', '.exe') -or
            $relative -in @('LandBar.deps.json', 'LandBar.runtimeconfig.json', 'LICENSE.txt', 'ThirdPartyNotices.txt') -or
            ($relative -like 'Assets\*' -and $file.Extension -in @('.png', '.txt', '.md', '.ttf', '.ico'))
    }
    if (-not $allowed) {
        if ($file.Extension -eq '.pdb') { continue }
        throw "Unexpected publish output requires a packaging review: $relative"
    }
    $destination = Join-Path $appDestination $relative
    New-Item -ItemType Directory -Force (Split-Path $destination -Parent) | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $destination
}
foreach ($name in @('LandBar.identity.msix', 'Install.ps1', 'Start.ps1', 'Uninstall.ps1', '安装并启动.cmd', '启动.cmd', '卸载.cmd')) {
    Copy-Item -LiteralPath (Join-Path $distributionPath $name) -Destination $payloadPath
}
Copy-Item -LiteralPath (Join-Path $distributionPath 'identity') -Destination $payloadPath -Recurse
foreach ($name in @('README.md', 'THIRD_PARTY_NOTICES.md', 'docs/installation.md', 'docs/development.md', 'docs/plugins.md')) {
    $destination = Join-Path $payloadPath $name
    New-Item -ItemType Directory -Force (Split-Path $destination -Parent) | Out-Null
    Copy-Item -LiteralPath (Join-Path $workspacePath $name) -Destination $destination
}
if (Test-Path -LiteralPath (Join-Path $workspacePath 'LICENSE')) {
    Copy-Item -LiteralPath (Join-Path $workspacePath 'LICENSE') -Destination $payloadPath
}
$imagesSource = Join-Path $workspacePath 'docs/images'
if (Test-Path -LiteralPath $imagesSource) {
    foreach ($file in Get-ChildItem -LiteralPath $imagesSource -File) {
        if ($file.Extension -notin @('.svg', '.png', '.webp')) { throw "Unexpected README image: $($file.Name)" }
        $imageDestination = Join-Path $payloadPath 'docs/images'
        New-Item -ItemType Directory -Force $imageDestination | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $imageDestination
    }
}

# The deps file identifies the runtime packs actually redistributed, including their exact versions.
$dependencies = Get-Content -LiteralPath (Join-Path $appSource 'LandBar.deps.json') -Raw | ConvertFrom-Json
$assets = Get-Content -LiteralPath (Join-Path $workspacePath 'src/LandBar/obj/project.assets.json') -Raw | ConvertFrom-Json
$packageFolders = @($assets.packageFolders.PSObject.Properties.Name)
$componentLines = [Collections.Generic.List[string]]::new()
foreach ($entry in $dependencies.libraries.PSObject.Properties) {
    if (-not $entry.Name.StartsWith('runtimepack.')) { continue }
    $parts = $entry.Name.Substring('runtimepack.'.Length).Split('/')
    $packageName = $parts[0]; $packageVersion = $parts[1]
    $packageSource = $null
    foreach ($folder in $packageFolders) {
        $candidate = Join-Path $folder ($packageName.ToLowerInvariant() + '/' + $packageVersion)
        if (Test-Path -LiteralPath $candidate) { $packageSource = $candidate; break }
    }
    if (-not $packageSource) { throw "Cannot locate licenses for runtime pack $packageName/$packageVersion." }
    $componentDestination = Join-Path $payloadPath "third_party/dotnet/$packageName/$packageVersion"
    New-Item -ItemType Directory -Force $componentDestination | Out-Null
    $licenses = @(Get-ChildItem -LiteralPath $packageSource -File | Where-Object { $_.Name -match '(?i)license|notice|copyright' })
    foreach ($file in $licenses) { Copy-Item -LiteralPath $file.FullName -Destination $componentDestination }
    $nuspec = Get-ChildItem -LiteralPath $packageSource -File -Filter '*.nuspec' | Select-Object -First 1
    if ($nuspec) { Copy-Item -LiteralPath $nuspec.FullName -Destination $componentDestination }
    if ($packageName -like 'Microsoft.NETCore.*' -or $packageName -like 'Microsoft.WindowsDesktop.*') {
        if ($licenses.Count -eq 0) { throw "Runtime license is missing: $packageName/$packageVersion" }
    }
    $componentLines.Add("$packageName $packageVersion")
}
[IO.File]::WriteAllLines((Join-Path $payloadPath 'third_party/dotnet/COMPONENTS.txt'), $componentLines)
$sdkLicenseSource = Join-Path $workspacePath 'third_party/windows-sdk'
if (-not (Test-Path -LiteralPath (Join-Path $sdkLicenseSource 'sdk_license.rtf'))) {
    throw 'The original Windows SDK license is missing from third_party/windows-sdk.'
}
Copy-Item -LiteralPath $sdkLicenseSource -Destination (Join-Path $payloadPath 'third_party') -Recurse

$binaryVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $appDestination 'LandBar.exe')).FileVersion
if ($binaryVersion -ne "$Version.0") { throw "Packaged binary version is $binaryVersion, expected $Version.0." }
[xml]$manifest = Get-Content -LiteralPath (Join-Path $payloadPath 'identity/AppxManifest.xml') -Raw
if ($manifest.Package.Identity.Version -ne "$Version.0") { throw 'Identity version does not match release version.' }
foreach ($required in @('app/LandBar.exe', 'app/LandBar.dll', 'app/LandBar.Plugins.dll', 'app/coreclr.dll', 'app/Assets/Fonts/OFL.txt', 'app/PluginExamples/focus-timer/plugin.json', 'app/PluginExamples/focus-timer/plugin.ps1', 'LandBar.identity.msix', 'identity/AppxManifest.xml')) {
    if (-not (Test-Path -LiteralPath (Join-Path $payloadPath $required))) { throw "Release file missing: $required" }
}
Write-ReleaseFiles -PluginSource (Join-Path $appDestination 'PluginExamples') -ApplicationRoot $payloadPath
