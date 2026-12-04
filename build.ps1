param(
    [switch]$SkipTests,
    [switch]$Slim,
    [switch]$FrameworkDependent,
    [switch]$SelfContained,
    [string]$OutputDirectory = "dist",
    [switch]$Clean,
    [switch]$CreateShortcuts,
    [switch]$RegisterAppPaths,
    [switch]$PackageRelease,
    [switch]$PackageMobile,
    [string]$GitHubRepo = "",
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"

if ($SelfContained -and ($Slim -or $FrameworkDependent)) {
    throw "-SelfContained cannot be combined with -Slim or -FrameworkDependent."
}

function Resolve-DotNet {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        "$env:ProgramFiles\dotnet\dotnet.exe",
        "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
    )
    foreach ($p in $candidates) {
        if (Test-Path $p) { return $p }
    }
    throw ".NET 10 SDK (dotnet.exe) was not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0"
}

$root = [System.IO.Path]::GetFullPath((Split-Path -Parent $MyInvocation.MyCommand.Path))
$sln = Join-Path $root "SearchBrowser.sln"
$csproj = Join-Path $root "src\SearchBrowser\SearchBrowser.csproj"
$distRoot = [System.IO.Path]::GetFullPath((Join-Path $root "dist"))
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    throw "OutputDirectory must name dist or a directory inside dist."
}
$candidateOutput = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { [System.IO.Path]::Combine($root, $OutputDirectory) }
$dist = [System.IO.Path]::GetFullPath($candidateOutput).TrimEnd([System.IO.Path]::DirectorySeparatorChar)
$distRootPrefix = $distRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
if (-not $dist.Equals($distRoot, [System.StringComparison]::OrdinalIgnoreCase) -and
    -not $dist.StartsWith($distRootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "OutputDirectory must be dist or a directory inside dist: $dist"
}
# Reject linked ancestors before publishing or cleaning through them.
$ancestor = $dist
while ($ancestor -and $ancestor.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
    if (Test-Path -LiteralPath $ancestor) {
        $item = Get-Item -LiteralPath $ancestor -Force
        if (-not $item.PSIsContainer -or ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            throw "OutputDirectory cannot pass through a file, symbolic link, or junction: $ancestor"
        }
    }
    if ($ancestor.Equals($root, [System.StringComparison]::OrdinalIgnoreCase)) { break }
    $ancestor = [System.IO.Path]::GetDirectoryName($ancestor)
}
$dotnet = Resolve-DotNet

Write-Host "Using dotnet: $dotnet" -ForegroundColor Cyan

$sdkLines = @(& $dotnet --list-sdks)
if ($LASTEXITCODE -ne 0) {
    throw "Could not query SDKs from '$dotnet'. Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0"
}
$sdkVersions = @($sdkLines | ForEach-Object { ($_ -split '\s+')[0] } | Where-Object { $_ })
$detectedSdks = if ($sdkVersions.Count -gt 0) { $sdkVersions -join ', ' } else { 'none' }
if (-not ($sdkVersions | Where-Object { $_ -match '^10\.0\.\d+$' })) {
    throw ".NET 10 SDK is required by this solution. SDK versions detected by '$dotnet': $detectedSdks. Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0"
}
$selectedSdkVersion = & $dotnet --version
$selectedSdkExitCode = $LASTEXITCODE
$selectedSdkSupportsNet10 = $selectedSdkVersion -match '^(\d+)\.' -and [int]$Matches[1] -ge 10
if ($selectedSdkExitCode -ne 0 -or -not $selectedSdkSupportsNet10) {
    throw "The selected SDK must support .NET 10. Selected SDK: $selectedSdkVersion. SDK versions detected by '$dotnet': $detectedSdks. Check any global.json SDK selection. Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0"
}

[string[]]$extraMsBuildArgs = @()
if ($NoRestore) {
    $extraMsBuildArgs += "--no-restore"
}
if (-not [string]::IsNullOrWhiteSpace($GitHubRepo)) {
    $trimmedRepo = $GitHubRepo.Trim()
    if ($trimmedRepo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
        throw "GitHubRepo must be in 'owner/repo' format: $GitHubRepo"
    }
    $extraMsBuildArgs += "-p:SearchBrowserReleaseRepo=$trimmedRepo"
}

Write-Host "Building solution (Release)..." -ForegroundColor Cyan
& $dotnet build $sln -c Release -m:1 @extraMsBuildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipTests) {
    Write-Host "Running unit tests..." -ForegroundColor Cyan
    & $dotnet test $sln -c Release --no-build
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$userDotnetRoot = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
$hasSystemDesktopRuntime = Test-Path "$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App\10.*"
$hasUserDesktopRuntime = Test-Path (Join-Path $userDotnetRoot "shared\Microsoft.WindowsDesktop.App\10.*")

if ($Slim -or $FrameworkDependent) {
    $selfContainedFlag = "false"
    if (-not $hasSystemDesktopRuntime -and $hasUserDesktopRuntime) {
        $env:DOTNET_ROOT = $userDotnetRoot
        Write-Warning "The .NET 10 Desktop Runtime is installed only for this user. DOTNET_ROOT is set for this process only; launching the slim app later requires a runtime discoverable by that process. Use -SelfContained for a portable launch."
    }
}
else {
    $selfContainedFlag = "true"
}

Write-Host "Publishing SearchBrowser to '$dist' (self-contained=$selfContainedFlag)..." -ForegroundColor Cyan
if (Test-Path -LiteralPath $dist) {
    $distItem = Get-Item -LiteralPath $dist
    if (-not $distItem.PSIsContainer -or ($distItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
        throw "The project dist path must be a directory, not a file, symbolic link, or junction: $dist"
    }
    if ($Clean) {
        $distFullPath = [System.IO.Path]::GetFullPath($distItem.FullName)
        $expectedDistPath = $dist
        $rootWithSeparator = $root.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
        if (-not $distFullPath.Equals($expectedDistPath, [System.StringComparison]::OrdinalIgnoreCase) -or
            -not $distFullPath.StartsWith($rootWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean a directory outside the project dist path: $distFullPath"
        }
        foreach ($cleanupPath in @($root, $distFullPath)) {
            $cleanupItem = Get-Item -LiteralPath $cleanupPath
            if (-not $cleanupItem.PSIsContainer -or ($cleanupItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
                throw "Refusing to clean dist through a file, symbolic link, or junction: $cleanupPath"
            }
        }
        $cleanupDirectories = [System.Collections.Generic.Stack[string]]::new()
        $cleanupDirectories.Push($distFullPath)
        while ($cleanupDirectories.Count -gt 0) {
            foreach ($cleanupEntry in [System.IO.Directory]::EnumerateFileSystemEntries($cleanupDirectories.Pop())) {
                $cleanupAttributes = [System.IO.File]::GetAttributes($cleanupEntry)
                if ($cleanupAttributes -band [System.IO.FileAttributes]::ReparsePoint) {
                    throw "Refusing to clean dist containing a symbolic link or junction: $cleanupEntry"
                }
                if ($cleanupAttributes -band [System.IO.FileAttributes]::Directory) {
                    $cleanupDirectories.Push($cleanupEntry)
                }
            }
        }
        Remove-Item -LiteralPath $distFullPath -Recurse -Force
    }
    else {
        Write-Warning "Publishing into the existing output folder. Old files may remain; use -Clean to remove that folder before publishing."
    }
}

foreach ($legacyFile in @("SearchBrowser.exe", "SearchBrowser.dll", "SearchBrowser.pdb", "SearchBrowser.deps.json", "SearchBrowser.runtimeconfig.json")) {
    $legacyPath = Join-Path $dist $legacyFile
    if (Test-Path $legacyPath) {
        Remove-Item $legacyPath -Force -ErrorAction SilentlyContinue
    }
}

& $dotnet publish $csproj -c Release -r win-x64 --self-contained $selfContainedFlag -o $dist @extraMsBuildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($PackageRelease) {
    $releaseDir = Join-Path $dist "release"
    if (Test-Path -LiteralPath $releaseDir) {
        Remove-Item -LiteralPath $releaseDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

    $zipPath = Join-Path $releaseDir "SearchBrowser-win-x64.zip"
    $shaPath = Join-Path $releaseDir "SearchBrowser-win-x64.zip.sha256"
    $stagingZipRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("SearchBrowserRelease_" + [Guid]::NewGuid().ToString("N"))

    try {
        New-Item -ItemType Directory -Path $stagingZipRoot -Force | Out-Null
        foreach ($entry in Get-ChildItem -LiteralPath $dist -Force) {
            if ($entry.Name -ieq "release") { continue }
            Copy-Item -LiteralPath $entry.FullName -Destination (Join-Path $stagingZipRoot $entry.Name) -Recurse -Force
        }

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $stagingZipRoot,
            $zipPath,
            [System.IO.Compression.CompressionLevel]::Optimal,
            $false)
    }
    finally {
        if (Test-Path -LiteralPath $stagingZipRoot) {
            Remove-Item -LiteralPath $stagingZipRoot -Recurse -Force
        }
    }

    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath $shaPath -Value "$hash  SearchBrowser-win-x64.zip" -Encoding Ascii

    $installerCsproj = Join-Path $root "src\SearchBrowser.Installer\SearchBrowser.Installer.csproj"
    Write-Host "Publishing SearchBrowserSetup.exe to '$releaseDir'..." -ForegroundColor Cyan
    & $dotnet publish $installerCsproj -c Release -r win-x64 --self-contained true -o $releaseDir @extraMsBuildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Get-ChildItem -LiteralPath $releaseDir -Filter "*.pdb" -File | Remove-Item -Force -ErrorAction SilentlyContinue
    $setupExePath = Join-Path $releaseDir "SearchBrowserSetup.exe"
    $setupMb = [Math]::Round(((Get-Item -LiteralPath $setupExePath).Length / 1MB), 2)
    $zipMb = [Math]::Round(((Get-Item -LiteralPath $zipPath).Length / 1MB), 2)
    Write-Host "Release artifacts ready in '$releaseDir':" -ForegroundColor Green
    Write-Host "  - SearchBrowserSetup.exe ($setupMb MB)" -ForegroundColor Gray
    Write-Host "  - SearchBrowser-win-x64.zip ($zipMb MB)" -ForegroundColor Gray
    Write-Host "  - SearchBrowser-win-x64.zip.sha256" -ForegroundColor Gray
}

if ($PackageMobile -or $PackageRelease) {
    $mobileCsproj = Join-Path $root "src\Xer.Mobile\Xer.Mobile.csproj"
    if (Test-Path -LiteralPath $mobileCsproj) {
        $sdkDir = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif (Test-Path "$env:LOCALAPPDATA\Android\Sdk") { "$env:LOCALAPPDATA\Android\Sdk" } else { "" }
        $workloadOutput = (& $dotnet workload list 2>$null) -join "`n"
        $hasMauiAndroid = $workloadOutput -match '\bmaui-android\b'

        if ($hasMauiAndroid -and -not [string]::IsNullOrWhiteSpace($sdkDir)) {
            $ndkRoot = Join-Path $sdkDir "ndk"
            if (Test-Path -LiteralPath $ndkRoot) {
                $latestNdk = Get-ChildItem -LiteralPath $ndkRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1
                if ($latestNdk) {
                    $ndkBin = Join-Path $latestNdk.FullName "toolchains\llvm\prebuilt\windows-x86_64\bin"
                    $armClang = Join-Path $ndkBin "aarch64-linux-android26-clang.cmd"
                    $x64Clang = Join-Path $ndkBin "x86_64-linux-android26-clang.cmd"
                    if ((Test-Path -LiteralPath $armClang) -and (Test-Path -LiteralPath $x64Clang)) {
                        $cargoToml = Join-Path $root "src\SearchBrowser.NativeAdBlock\Cargo.toml"
                        $env:CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER = $armClang
                        $env:CARGO_TARGET_X86_64_LINUX_ANDROID_LINKER = $x64Clang
                        $env:CC_aarch64_linux_android = $armClang
                        $env:CC_x86_64_linux_android = $x64Clang
                        $env:AR_aarch64_linux_android = Join-Path $ndkBin "llvm-ar.exe"
                        $env:AR_x86_64_linux_android = Join-Path $ndkBin "llvm-ar.exe"
                        Write-Host "Building Android Rust ad-block libraries..." -ForegroundColor Cyan
                        & cargo build --manifest-path $cargoToml --release --locked --target aarch64-linux-android
                        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                        & cargo build --manifest-path $cargoToml --release --locked --target x86_64-linux-android
                        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                    }
                }
            }

            Write-Host "Building Xer.Mobile Android APK (Release)..." -ForegroundColor Cyan
            [string[]]$mobileArgs = @("build", $mobileCsproj, "-c", "Release", "-m:1")
            if ($NoRestore) { $mobileArgs += "--no-restore" }
            & $dotnet @mobileArgs
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

            [xml]$mobileXml = Get-Content -LiteralPath $mobileCsproj
            $mobileVer = $mobileXml.Project.PropertyGroup.ApplicationDisplayVersion | Where-Object { $_ } | Select-Object -First 1
            if ([string]::IsNullOrWhiteSpace($mobileVer)) { $mobileVer = "1.4.7" }

            $signedApk = Join-Path $root "src\Xer.Mobile\bin\Release\net10.0-android\com.xer.browser-Signed.apk"
            if (Test-Path -LiteralPath $signedApk) {
                $releaseDir = Join-Path $dist "release"
                New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
                $apkName = "Xer-Android-$mobileVer.apk"
                $apkDest = Join-Path $releaseDir $apkName
                $apkShaDest = Join-Path $releaseDir "$apkName.sha256"
                Copy-Item -LiteralPath $signedApk -Destination $apkDest -Force
                $apkHash = (Get-FileHash -LiteralPath $apkDest -Algorithm SHA256).Hash.ToLowerInvariant()
                Set-Content -LiteralPath $apkShaDest -Value "$apkHash  $apkName" -Encoding Ascii
                $apkMb = [Math]::Round(((Get-Item -LiteralPath $apkDest).Length / 1MB), 2)
                Write-Host "  - $apkName ($apkMb MB)" -ForegroundColor Gray
                Write-Host "  - $apkName.sha256" -ForegroundColor Gray
            }
        }
        elseif ($PackageMobile) {
            throw "Android SDK or dotnet 'maui-android' workload was not found. Install 'maui-android' and Android SDK before running -PackageMobile."
        }
        else {
            Write-Warning "Skipping Android APK packaging: 'maui-android' workload or Android SDK not detected."
        }
    }
}

$distMb = [Math]::Round(((Get-ChildItem $dist -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 2)

# Refresh shortcuts
$exePath = Join-Path $dist "Xer.exe"
$xerIcoPath = Join-Path $root "src\SearchBrowser\Assets\xer.ico"
$appIcoPath = Join-Path $root "src\SearchBrowser\Assets\app.ico"
if ((Test-Path -LiteralPath $appIcoPath) -and (-not (Test-Path -LiteralPath $xerIcoPath) -or (Get-Item -LiteralPath $appIcoPath).LastWriteTimeUtc -gt (Get-Item -LiteralPath $xerIcoPath).LastWriteTimeUtc)) {
    Copy-Item -LiteralPath $appIcoPath -Destination $xerIcoPath -Force
}
$icoPath = if (Test-Path -LiteralPath $xerIcoPath) { $xerIcoPath } else { $appIcoPath }
$lnkPath = Join-Path $root "Xer.lnk"
$legacyLnkPath = Join-Path $root "Search Browser.lnk"
if ($CreateShortcuts) {
    if (Test-Path -LiteralPath $legacyLnkPath) {
        Remove-Item -LiteralPath $legacyLnkPath -Force -ErrorAction SilentlyContinue
    }
    $wsh = New-Object -ComObject WScript.Shell

    # 1. Project root shortcut
    $shortcut = $wsh.CreateShortcut($lnkPath)
    $shortcut.TargetPath = $exePath
    $shortcut.WorkingDirectory = $dist
    $shortcut.IconLocation = "$icoPath,0"
    $shortcut.Description = "Xer for Windows"
    $shortcut.Save()

    # 2. Windows Start Menu shortcut (enables searching in Windows Start menu like T3 Code)
    $startMenuDir = [System.IO.Path]::Combine($env:APPDATA, "Microsoft\Windows\Start Menu\Programs")
    if (Test-Path $startMenuDir) {
        $legacyStartMenuLnk = Join-Path $startMenuDir "Search Browser.lnk"
        if (Test-Path -LiteralPath $legacyStartMenuLnk) {
            Remove-Item -LiteralPath $legacyStartMenuLnk -Force -ErrorAction SilentlyContinue
        }
        $startMenuLnk = Join-Path $startMenuDir "Xer.lnk"
        $smShortcut = $wsh.CreateShortcut($startMenuLnk)
        $smShortcut.TargetPath = $exePath
        $smShortcut.WorkingDirectory = $dist
        $smShortcut.IconLocation = "$icoPath,0"
        $smShortcut.Description = "Xer for Windows"
        $smShortcut.Save()
        Write-Host "Start Menu shortcut created: $startMenuLnk" -ForegroundColor Yellow
    }

    # 3. User Desktop shortcuts
    $desktopDirs = @(
        [System.Environment]::GetFolderPath("Desktop"),
        [System.IO.Path]::Combine($env:USERPROFILE, "Desktop")
    ) | Select-Object -Unique

    foreach ($d in $desktopDirs) {
        if (Test-Path $d) {
            $legacyDesktopLnk = Join-Path $d "Search Browser.lnk"
            if (Test-Path -LiteralPath $legacyDesktopLnk) {
                Remove-Item -LiteralPath $legacyDesktopLnk -Force -ErrorAction SilentlyContinue
            }
            $desktopLnk = Join-Path $d "Xer.lnk"
            $dtShortcut = $wsh.CreateShortcut($desktopLnk)
            $dtShortcut.TargetPath = $exePath
            $dtShortcut.WorkingDirectory = $dist
            $dtShortcut.IconLocation = "$icoPath,0"
            $dtShortcut.Description = "Xer for Windows"
            $dtShortcut.Save()
        }
    }

    # Refresh existing pinned taskbar shortcut if present
    $taskbarPin = [System.IO.Path]::Combine($env:APPDATA, "Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Xer.lnk")
    if (Test-Path -LiteralPath $taskbarPin) {
        $tbShortcut = $wsh.CreateShortcut($taskbarPin)
        $tbShortcut.TargetPath = $exePath
        $tbShortcut.WorkingDirectory = $dist
        $tbShortcut.IconLocation = "$icoPath,0"
        $tbShortcut.Description = "Xer for Windows"
        $tbShortcut.Save()
    }

    # Notify Windows Shell to refresh cached shortcut icons
    try {
        Add-Type -Namespace Win32 -Name ShellNotify -MemberDefinition '[System.Runtime.InteropServices.DllImport("shell32.dll")] public static extern void SHChangeNotify(int wEventId, int uFlags, System.IntPtr dwItem1, System.IntPtr dwItem2);' -ErrorAction SilentlyContinue
        [Win32.ShellNotify]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
        if (Get-Command ie4uinit.exe -ErrorAction SilentlyContinue) {
            & ie4uinit.exe -show | Out-Null
        }
    } catch { }
}

# 4. Register HKCU App Paths for Win+R and Windows Search
if ($RegisterAppPaths) {
    try {
        $appPaths = "HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths"
        foreach ($cmdName in @("Xer.exe", "xer.exe", "search.exe", "SearchBrowser.exe")) {
            $keyPath = Join-Path $appPaths $cmdName
            if (-not (Test-Path $keyPath)) {
                New-Item -Path $keyPath -Force | Out-Null
            }
            Set-ItemProperty -Path $keyPath -Name "(Default)" -Value $exePath
            Set-ItemProperty -Path $keyPath -Name "Path" -Value $dist
        }
        Write-Host "Registered Windows App Paths for Xer.exe, xer.exe, search.exe, and SearchBrowser.exe" -ForegroundColor Yellow
    } catch {
        Write-Host "Warning: Failed to register App Paths: $_" -ForegroundColor DarkYellow
    }
}

Write-Host "Published size: $distMb MB ($dist)" -ForegroundColor Cyan
Write-Host "Build complete! Launch via '$exePath'" -ForegroundColor Green
