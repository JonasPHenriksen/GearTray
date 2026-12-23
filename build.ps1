<#
  GearTray's build, started by build.bat (see the notes there). It makes publish\GearTray.exe: one file with .NET
  included, so the PC needs nothing else to run it. It asks before it downloads or installs anything. What the build
  needs stays inside this folder; only the PawnIO driver (optional, for the CPU temperature) is installed system-wide,
  by its own installer.

  build.bat               asks each question
  build.bat -Yes          yes to every question (unattended)
  build.bat -NoOptional   yes to what the build needs, no to everything optional (CPU temperature, installing)
  build.bat -Check        also runs every offline check after the build (GearTray.exe --self-test); stops if one fails
  build.bat -Update       what update.bat runs, and GearTray's Update button with it: compares the source with GitHub,
                          fetches a newer .NET, builds, checks, has Microsoft Defender scan the exe, and installs it.
                          If the new GearTray doesn't come up, the one from before is put back

  Kept to ASCII: Windows PowerShell 5.1 reads a script without a byte-order mark in the PC's ANSI code page.
#>
[CmdletBinding()] # a mistyped switch (-Chek) is an error, not silently ignored
param([switch]$Yes, [switch]$NoOptional, [switch]$Check, [switch]$Update)
if ($Update) { $Check = $true }

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # Windows PowerShell's progress bar slows downloads to a crawl
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$Root = $PSScriptRoot
$Publish = Join-Path $Root 'publish'
$Exe = Join-Path $Publish 'GearTray.exe'
$DotnetDir = Join-Path $Root '.dotnet'
$NugetDir = Join-Path $Root '.nuget'
$ProgramFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$PawnIOKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO'

function Say([string]$text) { Write-Host $text }
function Step([string]$title) { Write-Host ''; Write-Host "== $title" -ForegroundColor Cyan }

# A yes/no question. $needed: the build can't go on without it (-NoOptional says yes to those only).
function Ask([string]$question, [bool]$needed, [bool]$default) {
    if ($Yes) { Say "$question yes (-Yes)"; return $true }
    if ($Update) { Say "$question yes (part of the update)"; return $true }
    if ($NoOptional) { Say "$question $(if ($needed) { 'yes' } else { 'no' }) (-NoOptional)"; return $needed }
    $choices = if ($default) { '[Y/n]' } else { '[y/N]' }
    while ($true) {
        $answer = "$(Read-Host "$question $choices")".Trim().ToLowerInvariant()
        if ($answer -eq '') { return $default }
        if ($answer -in 'y', 'yes') { return $true }
        if ($answer -in 'n', 'no') { return $false }
        Say 'Please answer y or n.'
    }
}

# For a person only: an update stops here for an answer, and no answer is no.
function Confirm-Person([string]$question) {
    if ($Yes) { Say "$question yes (-Yes)"; return $true }
    try { return "$(Read-Host "$question [y/N]")".Trim().ToLowerInvariant() -in 'y', 'yes' } catch { return $false }
}

# The name git gives a file's contents.
function Get-BlobHash([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $head = [Text.Encoding]::ASCII.GetBytes("blob $($bytes.Length)`0")
    $sha = [Security.Cryptography.SHA1]::Create()
    try {
        [void]$sha.TransformBlock($head, 0, $head.Length, $head, 0)
        [void]$sha.TransformFinalBlock($bytes, 0, $bytes.Length)
        return -join ($sha.Hash | ForEach-Object { $_.ToString('x2') })
    }
    finally { $sha.Dispose() }
}

# An update builds what's in this folder, and any program can change that. So every file is compared with the version on
# GitHub, by its contents: not with what git thinks has changed, since its notes lie in this folder too. Files that
# GitHub doesn't have count as well (the build takes in every source file it finds). $true: go on.
function Test-Source {
    $git = if (Test-Path (Join-Path $Root '.mingit\cmd\git.exe')) { Join-Path $Root 'git.bat' } else { (Get-Command git.exe -ErrorAction SilentlyContinue).Source }
    if (-not $git -or -not (Test-Path (Join-Path $Root '.git'))) {
        Say "The source can't be compared with GitHub: there's no git here, or this folder isn't a clone."
        return (Confirm-Person 'Build it as it is?')
    }
    Push-Location $Root
    try {
        & $git fetch --quiet --no-tags origin main | Out-Null
        $version = 'FETCH_HEAD'
        if ($LASTEXITCODE -ne 0) { Say "GitHub can't be reached now: compared with the version last fetched from it."; $version = 'origin/main' }
        $commit = "$(& $git rev-parse --short $version)"
        $tree = @(& $git ls-tree -r $version)
    }
    finally { Pop-Location }
    $listed = @{}
    foreach ($line in $tree) { if ($line -match '^\d+ blob ([0-9a-f]{40})\t(.+)$') { $listed[$Matches[2]] = $Matches[1] } }
    if ($listed.Count -eq 0) {
        Say "The source can't be compared: git has no version from GitHub here."
        return (Confirm-Person 'Build it as it is?')
    }

    $differ = @()
    foreach ($name in $listed.Keys) {
        $path = Join-Path $Root $name.Replace('/', '\')
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { $differ += "missing: $name" }
        elseif ((Get-BlobHash $path) -ne $listed[$name]) { $differ += "changed: $name" }
    }
    # What the build makes or keeps for itself, and git with its files.
    $own = '.git', '.mingit', 'git.bat', '.dotnet', '.dotnet.new', '.dotnet.old', '.nuget', 'publish', '.claude', 'GearTray\bin', 'GearTray\obj'
    $folders = New-Object Collections.Queue
    $folders.Enqueue($Root)
    while ($folders.Count -gt 0) {
        foreach ($entry in Get-ChildItem -LiteralPath $folders.Dequeue() -Force) {
            $name = $entry.FullName.Substring($Root.Length).TrimStart('\')
            if ($name -in $own) { continue }
            if ($entry.PSIsContainer) { $folders.Enqueue($entry.FullName) }
            elseif (-not $listed.ContainsKey($name.Replace('\', '/')) -and $entry.Name -notin 'desktop.ini', 'Thumbs.db') { $differ += "not on GitHub: $name" }
        }
    }
    if ($differ.Count -eq 0) { Say "The source is the version on GitHub ($commit), all $($listed.Count) files."; return $true }
    Write-Host "The source isn't the version on GitHub ($commit):" -ForegroundColor Yellow
    $differ | Sort-Object | Select-Object -First 40 | ForEach-Object { Say "  $_" }
    if ($differ.Count -gt 40) { Say "  ... and $($differ.Count - 40) more" }
    Say 'That is fine if you, or a coding agent for you, changed these since the last push. It also looks like this when GitHub'
    Say 'has a newer GearTray than this folder (git pull gets it). If neither is so, answer no: another program changed them.'
    return (Confirm-Person 'Build it with these differences?')
}

# Microsoft Defender's own command-line scan of one file. It finds malware it knows; it's no proof that there's none.
function Test-WithDefender([string]$path) {
    $status = try { Get-MpComputerStatus -ErrorAction Stop } catch { $null }
    if (-not $status -or -not $status.AntivirusEnabled) { Say "Microsoft Defender isn't this PC's antivirus now: not scanned."; return }
    $data = [Environment]::GetFolderPath('CommonApplicationData')
    # The one that came with Windows, then those its updates brought, oldest first: the last is the newest.
    $tool = @(Get-Item (Join-Path $ProgramFiles 'Windows Defender\MpCmdRun.exe') -ErrorAction SilentlyContinue) +
            @(Get-Item (Join-Path $data 'Microsoft\Windows Defender\Platform\*\MpCmdRun.exe') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime) | Select-Object -Last 1
    if (-not $tool) { Say "Microsoft Defender's scanner isn't there: not scanned."; return }
    $output = & $tool.FullName -Scan -ScanType 3 -File $path -DisableRemediation
    if ($LASTEXITCODE -eq 0) { Say 'Microsoft Defender finds nothing in it.'; return }
    $output | Where-Object { $_ } | ForEach-Object { Say "  $_" }
    throw "Microsoft Defender didn't pass the new GearTray.exe (see above): it wasn't installed."
}

function Get-File([string]$url, [string]$path, [string]$what) {
    Say "Downloading $what ..."
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $path
}

# A download is used only if it matches the checksum its publisher lists for it.
function Assert-Hash([string]$path, [string]$algorithm, [string]$expected, [string]$what) {
    if (-not $expected -or (Get-FileHash -Algorithm $algorithm $path).Hash -ne $expected) {
        Remove-Item $path -Force -ErrorAction SilentlyContinue
        throw "$what doesn't match its published $algorithm checksum: nothing was used."
    }
}

# Keeps a file from being changed, renamed or deleted until the answer is disposed of. Any program can write into this
# folder, and what's started as administrator must be the file that was built or checked.
function Lock-File([string]$path) { [IO.File]::Open($path, 'Open', 'Read', 'Read') }

# The latest release's file matching $pattern on GitHub, with the SHA-256 GitHub lists for it.
function Get-GitHubAsset([string]$repo, [string]$pattern) {
    $release = Invoke-RestMethod -UseBasicParsing -Headers @{ 'User-Agent' = 'GearTray-build' } "https://api.github.com/repos/$repo/releases/latest"
    $asset = $release.assets | Where-Object { $_.name -like $pattern } | Select-Object -First 1
    if (-not $asset) { throw "There's no $pattern in $repo's latest release ($($release.tag_name))." }
    if ("$($asset.digest)" -notlike 'sha256:?*') { throw "GitHub lists no SHA-256 for $($asset.name) in $repo's latest release, so it can't be checked: not downloaded." }
    $sha = $asset.digest.Substring(7)
    [pscustomobject]@{ Tag = $release.tag_name; Url = $asset.browser_download_url; Sha256 = $sha }
}

# .dotnet\ inside this folder, if it has a .NET 10 SDK (global.json holds the build to one).
function Find-LocalSdk {
    $exe = Join-Path $DotnetDir 'dotnet.exe'
    if ((Test-Path $exe) -and (Get-ChildItem (Join-Path $DotnetDir 'sdk') -Directory -Filter '10.*' -ErrorAction SilentlyContinue)) { return $exe }
    return $null
}

# A .NET 10 SDK installed on this PC, used as it is (nothing to download).
function Find-SystemSdk {
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($cmd -and ((& $cmd.Source --list-sdks) -match '^10\.')) { return $cmd.Source }
    return $null
}

# The newest .NET 10 SDK a dotnet.exe has: its version, and the version of the .NET it puts into the exe.
function Get-SdkInfo([string]$dotnet) {
    $newest = & $dotnet --list-sdks | Where-Object { $_ -match '^(10\.\S+) \[(.+)\]' } |
        ForEach-Object { [pscustomobject]@{ Version = $Matches[1]; Folder = Join-Path $Matches[2] $Matches[1] } } |
        Sort-Object { [version]($_.Version -replace '-.*$', '') } | Select-Object -Last 1
    if (-not $newest) { return $null }
    $props = Join-Path $newest.Folder 'Microsoft.NETCoreSdk.BundledVersions.props'
    $runtime = $null
    if ((Test-Path $props) -and ((Get-Content $props -Raw) -match '<BundledNETCoreAppPackageVersion>([^<]+)<')) { $runtime = $Matches[1] }
    [pscustomobject]@{ Version = $newest.Version; Runtime = $runtime }
}

# Microsoft's list of .NET 10 releases, read once; $null when it can't be read now.
function Get-Releases {
    if (-not $script:Releases) {
        try { $script:Releases = Invoke-RestMethod -UseBasicParsing -TimeoutSec 30 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json' }
        catch { return $null }
    }
    return $script:Releases
}

# GearTray.exe carries .NET inside it, so Windows Update doesn't keep that .NET up to date: only building with a newer SDK
# does. Says so when Microsoft has a newer one than this; $true when it should be fetched.
function Test-NewerSdk($sdk) {
    $meta = Get-Releases
    if (-not $meta -and $Update) { throw "Microsoft's list of .NET releases can't be read now, so there's no telling whether this has the newest. Check the internet connection and try again." }
    if (-not $meta) { Say "Couldn't ask Microsoft for the latest .NET version: building with SDK $($sdk.Version) (.NET $($sdk.Runtime))."; return $false }
    if ([version]($sdk.Version -replace '-.*$', '') -ge [version]$meta.'latest-sdk') { Say "It's the latest: SDK $($sdk.Version), .NET $($sdk.Runtime)."; return $false }
    $missed = @($meta.releases | Where-Object { $sdk.Runtime -and $_.'release-version' -match '^[\d.]+$' -and [version]$_.'release-version' -gt [version]($sdk.Runtime -replace '-.*$', '') })
    $fixes = @($missed | ForEach-Object { $_.'cve-list' } | Where-Object { $_ } | ForEach-Object { $_.'cve-id' } | Sort-Object -Unique).Count
    Say "Microsoft has a newer one: SDK $($meta.'latest-sdk') with .NET $($meta.'latest-runtime') (this is SDK $($sdk.Version) with .NET $($sdk.Runtime))."
    if ($fixes -gt 0) { Say "It fixes $fixes known security holes. GearTray.exe carries .NET inside it, so it only gets those fixes by being built with it." }
    if (Ask 'Download the newer SDK into .dotnet\ (290 MB) and use it?' $false $true) { return $true }
    Write-Host "Building with the older .NET $($sdk.Runtime)." -ForegroundColor Yellow
    return $false
}

# The SDK's and NuGet's deepest files are about 160 characters below this folder, and Windows stops at 260.
function Test-PathRoom {
    $longPaths = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -ErrorAction SilentlyContinue).LongPathsEnabled -eq 1
    if (-not $longPaths -and $Root.Length -gt 90) {
        throw "This folder's path is $($Root.Length) characters long, so the .NET SDK's deepest files would pass Windows' " +
              "260-character limit. Move the folder somewhere shorter (like C:\GearTray or Downloads\GearTray) and run build.bat again."
    }
}

# The official SDK zip from Microsoft's release list, checked against the SHA-512 listed there, unpacked into .dotnet\.
function Install-Sdk {
    Test-PathRoom
    if ((Test-Path $DotnetDir) -and -not (Find-LocalSdk)) { throw "There's a .dotnet folder without a .NET 10 SDK in it. Delete or rename it, then run build.bat again." }
    $meta = Get-Releases
    if (-not $meta) { throw "Microsoft's list of .NET releases can't be read now. Check the internet connection, then run build.bat again." }
    $version = $meta.'latest-sdk'
    $file = $meta.releases | ForEach-Object { $_.sdks } | Where-Object { $_.version -eq $version } | Select-Object -First 1 |
        ForEach-Object { $_.files } | Where-Object { $_.rid -eq 'win-x64' -and $_.name -like '*.zip' } | Select-Object -First 1
    if (-not $file) { throw "Microsoft's release list has no win-x64 zip for .NET SDK $version." }
    $new = Join-Path $Root '.dotnet.new' # renamed to .dotnet only once it's all there
    if (Test-Path $new) { Remove-Item $new -Recurse -Force }
    New-Item -ItemType Directory $new | Out-Null
    $zip = Join-Path $new 'sdk.zip'
    Get-File $file.url $zip ".NET SDK $version from Microsoft (about 290 MB)"
    Assert-Hash $zip 'SHA512' $file.hash ".NET SDK $version"
    Say 'Unpacking it into .dotnet\ ...'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $new)
    Remove-Item $zip -Force
    # An older SDK goes only once the new one is all there.
    $old = Join-Path $Root '.dotnet.old'
    if (Test-Path $old) { Remove-Item $old -Recurse -Force }
    if (Test-Path $DotnetDir) { Rename-Item $DotnetDir '.dotnet.old' }
    Rename-Item $new '.dotnet'
    if (Test-Path $old) {
        try { Remove-Item $old -Recurse -Force }
        catch { Say "The older SDK couldn't be deleted completely: .dotnet.old\ can go." }
    }
}

# dotnet publish with everything NuGet and the SDK write kept inside this folder (as build.bat always did).
function Invoke-Build([string]$dotnet) {
    $local = $dotnet -eq (Join-Path $DotnetDir 'dotnet.exe')
    $vars = [ordered]@{
        NUGET_PACKAGES = Join-Path $NugetDir 'packages'
        NUGET_HTTP_CACHE_PATH = Join-Path $NugetDir 'http-cache'
        NUGET_PLUGINS_CACHE_PATH = Join-Path $NugetDir 'plugins-cache'
        NUGET_SCRATCH = Join-Path $NugetDir 'scratch'
        # NuGet writes a default NuGet.Config to %APPDATA%\NuGet whatever config it's given. The one thing it still
        # writes outside this folder is an empty marker file, %LOCALAPPDATA%\NuGet\Migrations\1.
        APPDATA = Join-Path $NugetDir 'appdata'
        DOTNET_CLI_HOME = if ($local) { Join-Path $DotnetDir 'home' } else { Join-Path $NugetDir 'cli-home' }
        DOTNET_ROOT = Split-Path $dotnet
        DOTNET_NOLOGO = '1'
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    }
    $saved = @{}
    foreach ($name in $vars.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $vars[$name], 'Process')
    }
    # What an earlier build left behind is read by the next one: an update starts without it.
    if ($Update) { foreach ($left in 'bin', 'obj') { $dir = Join-Path $Root "GearTray\$left"; if (Test-Path $dir) { Remove-Item $dir -Recurse -Force } } }
    Push-Location $Root # dotnet looks for global.json from the current folder up, and that holds the build to a .NET 10 SDK
    try {
        & $dotnet publish (Join-Path $Root 'GearTray\GearTray.csproj') -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:DebugType=none -o $Publish -nologo --disable-build-servers `
            -noAutoResponse -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false -p:ImportDirectoryPackagesProps=false `
            "-p:RestoreConfigFile=$(Join-Path $Root 'nuget.config')" | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'The build failed (see above).' }
    }
    finally {
        Pop-Location
        foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    }
    if (-not (Test-Path $Exe)) { throw 'The build ended without publish\GearTray.exe.' }
}

# CPU temperature (AMD Ryzen): PawnIO's signed AMD module next to the exe, and the PawnIO driver (system-wide).
function Set-CpuTemperature {
    $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
    $cpuName = "$($cpu.Name)".Trim()
    if ($cpu.Manufacturer -ne 'AuthenticAMD') { Say "GearTray reads the CPU temperature of AMD Ryzen CPUs only ($cpuName): nothing to set up."; return }
    $module = Join-Path $Publish 'AMDFamily17.bin'
    $needModule = -not (Test-Path $module)
    $needDriver = -not (Test-Path $PawnIOKey)
    if (-not $needModule -and -not $needDriver) { Say 'Ready: PawnIO is installed and AMDFamily17.bin is next to GearTray.exe.'; return }
    Say "GearTray can show the temperature of your $cpuName through the PawnIO driver. That takes:"
    if ($needModule) { Say '  - AMDFamily17.bin (10 KB, PawnIO''s signed AMD module from github.com/namazso/PawnIO.Modules), next to GearTray.exe in publish\ (inside this folder)' }
    if ($needDriver) { Say '  - the PawnIO driver (a 3 MB installer from github.com/namazso/PawnIO.Setup), installed SYSTEM-WIDE in C:\Program Files\PawnIO: an admin prompt, then PawnIO''s own installer' }
    if (-not (Ask 'Set this up?' $false (-not $needDriver))) { Say 'Skipped: GearTray leaves the CPU temperature out.'; return }

    if ($needModule) {
        $asset = Get-GitHubAsset 'namazso/PawnIO.Modules' '*.zip'
        $zip = Join-Path $Publish 'pawnio-modules.zip'
        Get-File $asset.Url $zip "PawnIO's modules $($asset.Tag)"
        Assert-Hash $zip 'SHA256' $asset.Sha256 "PawnIO's modules"
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            $entry = $archive.Entries | Where-Object { $_.Name -eq 'AMDFamily17.bin' } | Select-Object -First 1
            if (-not $entry) { throw "AMDFamily17.bin isn't in PawnIO's modules $($asset.Tag)." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $module, $true)
        }
        finally { $archive.Dispose(); Remove-Item $zip -Force }
        Say 'AMDFamily17.bin is next to GearTray.exe (PawnIO checks its signature when it loads it).'
    }

    if ($needDriver) {
        $asset = Get-GitHubAsset 'namazso/PawnIO.Setup' 'PawnIO_setup.exe'
        $setup = Join-Path $Publish 'PawnIO_setup.exe'
        Get-File $asset.Url $setup "PawnIO's installer $($asset.Tag)"
        $held = $null
        try {
            $held = Lock-File $setup
            Assert-Hash $setup 'SHA256' $asset.Sha256 "PawnIO's installer"
            $signature = Get-AuthenticodeSignature $setup
            if ($signature.Status -ne 'Valid' -or "$($signature.SignerCertificate.Subject)" -notmatch 'CN=namazso\.eu') {
                throw "PawnIO's installer isn't validly signed by namazso.eu, so it wasn't run."
            }
            Say 'Starting PawnIO''s installer: approve the Windows prompt, then click through it.'
            try { $process = Start-Process -FilePath $setup -Verb RunAs -Wait -PassThru }
            catch { Say "PawnIO wasn't installed: $($_.Exception.Message)"; return }
        }
        finally {
            if ($held) { $held.Dispose() }
            Remove-Item $setup -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path $PawnIOKey) { Say "PawnIO $((Get-ItemProperty $PawnIOKey).DisplayVersion) is installed." }
        else { Say "PawnIO doesn't show as installed (its installer ended with $($process.ExitCode)): GearTray leaves the CPU temperature out." }
    }
}

# --install-startup: copies the exe (and AMDFamily17.bin) to Program Files and (re)creates the logon task.
function Install-GearTray {
    $installed = Test-Path (Join-Path $ProgramFiles 'GearTray\GearTray.exe')
    $what = if ($installed) { 'Update the installed GearTray' } else { 'Install GearTray' }
    Say 'GearTray runs from C:\Program Files\GearTray, started with admin rights at sign-in by a logon task (one admin prompt now).'
    if ($installed) { Say 'The running GearTray is closed, replaced and started again; its settings stay.' }
    if (-not (Ask "$what now?" $false $true)) { Say 'Not installed. Later: publish\GearTray.exe --install-startup, as administrator.'; return }
    $out = Join-Path $Publish 'install-output.txt'
    Remove-Item $out -ErrorAction SilentlyContinue
    # An update is started by the installer itself, which puts the GearTray from before back if the new one doesn't come up.
    $how = if ($Update) { 'update' } else { 'later' }
    try { $process = Start-Process -FilePath $Exe -ArgumentList '--install-startup', $how, '--out', "`"$out`"" -Verb RunAs -Wait -PassThru }
    catch { Say "Not installed: $($_.Exception.Message)"; $script:Undone = 'installing'; return }
    if (Test-Path $out) { Get-Content $out -Encoding UTF8 | Where-Object { $_ -notmatch '^>>>' } | ForEach-Object { Say "  $_" }; Remove-Item $out -Force }
    if ($process.ExitCode -ne 0) { throw "Installing didn't work (exit code $($process.ExitCode))." }
    if ($Update) { return }
    # Started without admin rights, the way the Start menu does it, so that way is known to work.
    $process = Start-Process -FilePath $Exe -ArgumentList '--start-installed', '--out', "`"$out`"" -Wait -PassThru
    if (Test-Path $out) { Get-Content $out -Encoding UTF8 | Where-Object { $_ -notmatch '^>>>' } | ForEach-Object { Say "  $_" }; Remove-Item $out -Force }
    if ($process.ExitCode -ne 0) { $script:Undone = 'starting GearTray (it is installed, and starts at your next sign-in)' }
}

function Test-StartedFromExplorer {
    try {
        $cmd = Get-CimInstance Win32_Process -Filter "ProcessId = $((Get-CimInstance Win32_Process -Filter "ProcessId = $PID").ParentProcessId)"
        return (Get-CimInstance Win32_Process -Filter "ProcessId = $($cmd.ParentProcessId)").Name -in 'explorer.exe', 'GearTray.exe' # GearTray's Update button, without admin rights
    }
    catch { return $false }
}

function Main {
    Say 'GearTray build: publish\GearTray.exe, one file with .NET included.'

    if ($Update) {
        Step 'Source'
        if (-not (Test-Source)) { Say 'Nothing was built, and the installed GearTray stays as it is.'; return 1 }
    }

    Step '.NET SDK and packages'
    $dotnet = Find-LocalSdk
    if (-not $dotnet) {
        $dotnet = Find-SystemSdk
        if ($dotnet) { Say "Using the .NET 10 SDK installed on this PC ($dotnet)." }
    }
    $sdk = if ($dotnet) { Get-SdkInfo $dotnet } else { $null }
    $newer = $sdk -and (Test-NewerSdk $sdk)
    $needSdk = -not $dotnet
    # Each .NET version has packages of its own; the ones a newer SDK needs come with it (they're part of that answer).
    $needPackages = -not $newer -and -not ($sdk -and $sdk.Runtime -and (Test-Path (Join-Path $NugetDir "packages\microsoft.windowsdesktop.app.runtime.win-x64\$($sdk.Runtime)")))
    if ($needSdk -or $needPackages) {
        Say 'To build GearTray, this needs (it all stays inside this folder; nothing is installed on the PC):'
        if ($needSdk) { Say '  - the .NET 10 SDK from Microsoft: a 290 MB download, 780 MB unpacked, into .dotnet\' }
        if ($needPackages) { Say '  - .NET''s runtime packages from nuget.org, which go inside GearTray.exe: about 90 MB, 270 MB unpacked, into .nuget\' }
        if (-not (Ask 'Download them?' $true $true)) { Say 'Nothing was downloaded, so nothing was built.'; return 1 }
    }
    else { Say "Ready: $dotnet, packages in .nuget\." }
    if ($needSdk -or $newer) {
        Install-Sdk
        $dotnet = Find-LocalSdk
        if (-not $dotnet) { throw "The SDK was unpacked, but .dotnet\ has no dotnet.exe with a 10.x SDK." }
        $sdk = Get-SdkInfo $dotnet
    }

    Step 'Build'
    Invoke-Build $dotnet
    $held = Lock-File $Exe # from here on it's the exe that was built, until it's installed
    $file = Get-Item $Exe
    Say "Built publish\GearTray.exe: $($file.VersionInfo.ProductVersion), $([math]::Round($file.Length / 1MB)) MB, with .NET $($sdk.Runtime) inside."

    if ($Check) {
        Step 'Checks'
        $out = Join-Path $Publish 'self-test.txt'
        $process = Start-Process -FilePath $Exe -ArgumentList '--self-test', '--out', "`"$out`"" -Wait -PassThru
        if (Test-Path $out) { Get-Content $out -Encoding UTF8 | Where-Object { $_ -notmatch '^>>>' } | ForEach-Object { Say $_ }; Remove-Item $out -Force }
        if ($process.ExitCode -ne 0) { throw 'A check failed (see above), so nothing more was done.' }
    }

    if ($Update) {
        Step 'Virus scan'
        Test-WithDefender $Exe
        Step 'Install'
    }
    else {
        Step 'CPU temperature (optional)'
        # Optional: a download that fails here mustn't keep GearTray from being installed.
        try { Set-CpuTemperature }
        catch { Say "Not set up: $($_.Exception.Message) GearTray leaves the CPU temperature out until it is."; $script:Undone = 'the CPU temperature' }

        Step 'Install (optional)'
    }
    Install-GearTray
    $held.Dispose()

    Say ''
    if ($script:Undone) { Say "Done, except for $($script:Undone) (see above)."; return 1 }
    Say 'Done. Your settings: GearTray''s settings window, General tab, Backup.'
    return 0
}

$script:Undone = $null
$code = 1
try { $code = Main | Select-Object -Last 1 }
catch { Write-Host ''; Write-Host "Build stopped: $($_.Exception.Message)" -ForegroundColor Red; $code = 1 }
if (Test-StartedFromExplorer) { Read-Host 'Press Enter to close' | Out-Null }
exit $code
