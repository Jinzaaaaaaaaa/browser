param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$OutputDir = "",
    [int]$Runs = 5
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $RepoRoot "outputs\benchmarks"
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# Ensure no stray SearchBrowser instance intercepts single-instance named pipe launches
Get-Process -Name "SearchBrowser" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class BenchWin32 {
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool QueryWorkingSet(IntPtr hProcess, IntPtr pv, uint cb);

    public static long GetPrivateWorkingSetBytes(int pid) {
        IntPtr handle = OpenProcess(0x0400 | 0x0010, false, pid);
        if (handle == IntPtr.Zero) return 0;
        try {
            int ptrSize = IntPtr.Size;
            long capacity = 4096;
            for (int attempt = 0; attempt < 6; attempt++) {
                uint bytes = (uint)(ptrSize + capacity * ptrSize);
                IntPtr buf = Marshal.AllocHGlobal((int)bytes);
                try {
                    if (QueryWorkingSet(handle, buf, bytes)) {
                        long count = Marshal.ReadIntPtr(buf).ToInt64();
                        long priv = 0;
                        for (long i = 0; i < count; i++) {
                            long entry = Marshal.ReadIntPtr(buf, ptrSize + (int)(i * ptrSize)).ToInt64();
                            if ((entry & 0x100L) == 0) priv++;
                        }
                        return priv * Environment.SystemPageSize;
                    }
                    int err = Marshal.GetLastWin32Error();
                    if (err == 24 || err == 122) {
                        long needed = Marshal.ReadIntPtr(buf).ToInt64();
                        capacity = Math.Max(capacity * 2, needed + 1024);
                        continue;
                    }
                    return 0;
                } finally {
                    Marshal.FreeHGlobal(buf);
                }
            }
            return 0;
        } finally {
            CloseHandle(handle);
        }
    }
}
"@ | Out-Null

function Get-SummaryStats([double[]]$Values) {
    if (-not $Values -or $Values.Count -eq 0) {
        return [ordered]@{ median = $null; mean = $null; min = $null; max = $null; stdev = $null; iqr = $null; raw = @() }
    }
    $sorted = @($Values | Sort-Object)
    $n = $sorted.Count
    $median = if ($n % 2 -eq 1) { $sorted[[int]($n / 2)] } else { ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2.0 }
    $mean = ($sorted | Measure-Object -Average).Average
    $sumSq = 0.0
    foreach ($v in $sorted) { $sumSq += [Math]::Pow(($v - $mean), 2) }
    $stdev = if ($n -gt 1) { [Math]::Sqrt($sumSq / ($n - 1)) } else { 0.0 }
    $q1 = $sorted[[int][Math]::Floor(($n - 1) * 0.25)]
    $q3 = $sorted[[int][Math]::Ceiling(($n - 1) * 0.75)]
    return [ordered]@{
        median = [Math]::Round($median, 2)
        mean   = [Math]::Round($mean, 2)
        min    = [Math]::Round($sorted[0], 2)
        max    = [Math]::Round($sorted[-1], 2)
        stdev  = [Math]::Round($stdev, 2)
        iqr    = [Math]::Round(($q3 - $q1), 2)
        raw    = @($Values | ForEach-Object { [Math]::Round($_, 2) })
    }
}

# Environment & Hardware Inventory
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$cs = Get-CimInstance Win32_ComputerSystem
$os = Get-CimInstance Win32_OperatingSystem
$gpu = Get-CimInstance Win32_VideoController | Select-Object -First 1
$powerScheme = (powercfg /getactivescheme 2>&1 | Out-String).Trim()
$logicalCores = [Environment]::ProcessorCount

# Check browser binaries
$edgeExe = "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
$chromeCandidates = @(
    "C:\Program Files\Google\Chrome\Application\chrome.exe",
    "C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    (Join-Path $env:LOCALAPPDATA "Google\Chrome\Application\chrome.exe")
)
$braveCandidates = @(
    "C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe",
    "C:\Program Files (x86)\BraveSoftware\Brave-Browser\Application\brave.exe",
    (Join-Path $env:LOCALAPPDATA "BraveSoftware\Brave-Browser\Application\brave.exe")
)
$firefoxCandidates = @(
    "C:\Program Files\Mozilla Firefox\firefox.exe",
    "C:\Program Files (x86)\Mozilla Firefox\firefox.exe"
)

$edgeVer = if (Test-Path $edgeExe) { (Get-Item $edgeExe).VersionInfo.ProductVersion } else { $null }
$chromeInstalled = ($chromeCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1)
$braveInstalled = ($braveCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1)
$firefoxInstalled = ($firefoxCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1)

$sbDistExe = Join-Path $RepoRoot "dist\Xer.exe"
$sbVer = if (Test-Path $sbDistExe) { (Get-Item $sbDistExe).VersionInfo.ProductVersion } else { "Unknown" }

$easylistPath = Join-Path $RepoRoot "Data\FilterLists\easylist.txt"
$easylistVersion = "Unknown"
if (Test-Path $easylistPath) {
    foreach ($line in (Get-Content $easylistPath -TotalCount 20)) {
        if ($line -match "^!\s*Version:\s*(.+)$") { $easylistVersion = $Matches[1].Trim(); break }
    }
}

# Stage packaged Search Browser into isolated temp directory so repo Data\ and user AppData\ stay untouched
$benchRoot = Join-Path ([IO.Path]::GetTempPath()) ("SearchBrowserCompBench_" + [guid]::NewGuid().ToString("N"))
$sbAppDir = Join-Path $benchRoot "SBApp"
$sbDataDir = Join-Path $sbAppDir "Data"
$sbZip = Join-Path $RepoRoot "dist\release\SearchBrowser-win-x64.zip"
New-Item -ItemType Directory -Force -Path $sbAppDir | Out-Null
if (Test-Path $sbZip) {
    Expand-Archive -Path $sbZip -DestinationPath $sbAppDir -Force
} else {
    Copy-Item (Join-Path $RepoRoot "dist\*") -Destination $sbAppDir -Recurse -Force
}
$sbExe = Join-Path $sbAppDir "Xer.exe"

# Local HTTP fixture server in background runspace / PowerShell HttpListener?
# Wait: easier and race-free is a tiny background PowerShell/C# local HTTP server or python http server!
# Actually python 3.12 with a custom handler writes metrics JSON lines to a temp file deterministically!
$python = "C:\Users\jin08\AppData\Local\Programs\Python\Python312\python.exe"
$serverLog = Join-Path $benchRoot "metrics.jsonl"
$serverScript = Join-Path $benchRoot "server.py"
@'
import http.server, json, os, sys, threading, time, urllib.parse

LOG_PATH = sys.argv[1]
PORT_FILE = sys.argv[2]
LOCK = threading.Lock()

BIG_JS = "window.__benchPayloadSize = 150000;\n" + ("// padding\n" * 12000)

# Build deterministic 1.5s WAV audio/video payload
import struct
sr = 8000
n_samples = int(sr * 1.5)
data_size = n_samples * 2
WAV_BYTES = (
    b"RIFF" + struct.pack("<I", 36 + data_size) + b"WAVEfmt " +
    struct.pack("<IHHIIHH", 16, 1, 1, sr, sr * 2, 2, 16) +
    b"data" + struct.pack("<I", data_size) + (b"\x00" * data_size)
)

class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(self, format, *args):
        return
    def do_GET(self):
        parsed = urllib.parse.urlparse(self.path)
        qs = urllib.parse.parse_qs(parsed.query)
        path = parsed.path
        if path == "/asset.js":
            body = BIG_JS.encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/javascript")
            self.send_header("Cache-Control", "public, max-age=3600")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        elif path == "/sample.wav":
            self.send_response(200)
            self.send_header("Content-Type", "audio/wav")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(WAV_BYTES)))
            self.end_headers()
            self.wfile.write(WAV_BYTES)
        elif path == "/beacon":
            run_id = qs.get("run", ["unknown"])[0]
            rec = {
                "ts": time.perf_counter(),
                "run": run_id,
                "kind": qs.get("kind", ["beacon"])[0],
                "loadMs": float(qs.get("loadMs", ["0"])[0]),
                "domMs": float(qs.get("domMs", ["0"])[0]),
                "computeMs": float(qs.get("computeMs", ["0"])[0]),
                "canvasMs": float(qs.get("canvasMs", ["0"])[0]),
            }
            with LOCK:
                with open(LOG_PATH, "a", encoding="utf-8") as f:
                    f.write(json.dumps(rec) + "\n")
            self.send_response(200)
            self.send_header("Content-Type", "text/plain")
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(b"ok")
        elif path == "/workload":
            run_id = qs.get("run", ["r0"])[0]
            with LOCK:
                with open(LOG_PATH, "a", encoding="utf-8") as f:
                    f.write(json.dumps({"ts": time.perf_counter(), "run": run_id, "kind": "first_hit"}) + "\n")
            html = f"""<!doctype html><html><head><meta charset="utf-8"><title>Bench {run_id}</title>
<style>body{{font-family:sans-serif;background:#111;color:#eee}} .row{{padding:2px}}</style>
<script src="/asset.js"></script>
</head><body>
<div id="grid"></div>
<canvas id="c" width="240" height="120"></canvas>
<video id="v" src="/sample.wav" loop muted playsinline autoplay></video>
<script>
window.addEventListener('load', () => {{
  const nav = performance.getEntriesByType('navigation')[0];
  const loadMs = nav ? (nav.loadEventEnd || nav.domComplete || performance.now()) : performance.now();
  const t0 = performance.now();
  const grid = document.getElementById('grid');
  for (let i = 0; i < 600; i++) {{
    const el = document.createElement('div');
    el.className = 'row';
    el.textContent = 'item-' + i + '-' + (i * 17 % 97);
    grid.appendChild(el);
  }}
  const domMs = performance.now() - t0;
  const t1 = performance.now();
  let acc = 0;
  for (let i = 0; i < 2000000; i++) acc = (acc + (i * 31) % 997) | 0;
  const computeMs = performance.now() - t1;
  const t2 = performance.now();
  const ctx = document.getElementById('c').getContext('2d');
  for (let f = 0; f < 40; f++) {{
    ctx.fillStyle = f % 2 ? '#2563eb' : '#10b981';
    ctx.fillRect(0, 0, 240, 120);
    ctx.fillStyle = '#fff';
    ctx.fillRect((f * 5) % 200, 20, 30, 30);
  }}
  const canvasMs = performance.now() - t2;
  fetch('/beacon?kind=complete&run={run_id}&loadMs=' + loadMs.toFixed(2) + '&domMs=' + domMs.toFixed(2) + '&computeMs=' + computeMs.toFixed(2) + '&canvasMs=' + canvasMs.toFixed(2));
}});
</script></body></html>"""
            body = html.encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        else:
            body = f"<!doctype html><html><body>tab:{path}</body></html>".encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "text/html")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

srv = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
with open(PORT_FILE, "w") as pf:
    pf.write(str(srv.server_address[1]))
srv.serve_forever()
'@ | Set-Content -Path $serverScript -Encoding UTF8

$portFile = Join-Path $benchRoot "port.txt"
$srvProc = Start-Process -FilePath $python -ArgumentList "`"$serverScript`" `"$serverLog`" `"$portFile`"" -WindowStyle Hidden -PassThru
try {
    for ($w = 0; $w -lt 50 -and -not (Test-Path $portFile); $w++) { Start-Sleep -Milliseconds 100 }
    $port = [int](Get-Content $portFile -Raw).Trim()
    $baseUrl = "http://127.0.0.1:$port"

    function Get-TargetTreeProcesses([string]$Browser, [int]$MainPid, [string]$ProfileMarker) {
        $all = Get-CimInstance Win32_Process | Where-Object {
            if ($Browser -eq "SearchBrowser") {
                $_.ProcessId -eq $MainPid -or
                $_.ParentProcessId -eq $MainPid -or
                ($_.CommandLine -and $_.CommandLine.Contains($ProfileMarker))
            } else {
                $_.CommandLine -and $_.CommandLine.Contains($ProfileMarker)
            }
        }
        $pids = @($all | ForEach-Object { [int]$_.ProcessId } | Select-Object -Unique)
        return $pids
    }

    function Sample-ProcessTree([int[]]$Pids) {
        $totalPriv = 0L; $totalPrivWs = 0L; $totalWs = 0L; $handles = 0; $threads = 0; $cpuSec = 0.0; $gpuPriv = 0L; $cnt = 0
        foreach ($procId in $Pids) {
            try {
                $p = Get-Process -Id $procId -ErrorAction Stop
                $cnt++
                $totalPriv += $p.PrivateMemorySize64
                $totalWs += $p.WorkingSet64
                $totalPrivWs += [BenchWin32]::GetPrivateWorkingSetBytes($procId)
                $handles += $p.HandleCount
                $threads += $p.Threads.Count
                $cpuSec += $p.TotalProcessorTime.TotalSeconds
                $cmd = (Get-CimInstance Win32_Process -Filter "ProcessId=$procId" -ErrorAction SilentlyContinue).CommandLine
                if ($cmd -and $cmd -match "--type=gpu-process") {
                    $gpuPriv += $p.PrivateMemorySize64
                }
            } catch {}
        }
        return [ordered]@{
            processCount = $cnt
            privateMB    = [Math]::Round($totalPriv / 1MB, 2)
            privateWsMB  = [Math]::Round($totalPrivWs / 1MB, 2)
            workingSetMB = [Math]::Round($totalWs / 1MB, 2)
            gpuPrivateMB = [Math]::Round($gpuPriv / 1MB, 2)
            handles      = $handles
            threads      = $threads
            cpuSec       = $cpuSec
        }
    }

    function Run-BrowserTrial(
        [string]$Browser,
        [string]$ExePath,
        [string]$CacheState,
        [int]$RunIndex,
        [int]$TabCount,
        [string]$ProfileDir) {
        if ($CacheState -eq "Cold" -and (Test-Path $ProfileDir)) {
            Remove-Item $ProfileDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        New-Item -ItemType Directory -Force -Path $ProfileDir | Out-Null

        if ($Browser -eq "SearchBrowser") {
            # Pre-seed FilterLists from repo + deterministic settings (disable network filter update / update check during benchmark)
            $flDir = Join-Path $ProfileDir "FilterLists"
            New-Item -ItemType Directory -Force -Path $flDir | Out-Null
            if (-not (Test-Path (Join-Path $flDir "easylist.txt")) -and (Test-Path (Join-Path $RepoRoot "Data\FilterLists"))) {
                Copy-Item (Join-Path $RepoRoot "Data\FilterLists\*") -Destination $flDir -Force
            }
            $settingsObj = @{
                DefaultShieldMode = 1
                AutoUpdateFilterLists = $false
                RestoreSessionOnStart = ($TabCount -gt 1)
                AdBlockEnabled = $true
                TrackerBlockEnabled = $true
            } | ConvertTo-Json
            Set-Content -Path (Join-Path $ProfileDir "settings.json") -Value $settingsObj -Encoding UTF8

            if ($TabCount -gt 1) {
                $tabs = @()
                for ($t = 0; $t -lt $TabCount; $t++) {
                    $tabs += @{
                        SpaceId = "personal"
                        Url = if ($t -eq 0) { "$baseUrl/workload?run=$Browser-$CacheState-$TabCount-$RunIndex" } else { "$baseUrl/tab/$t" }
                        Title = "Tab $t"
                    }
                }
                $sessObj = @{
                    ActiveSpaceId = "personal"
                    Spaces = @(@{
                        Id = "personal"
                        Name = "Personal"
                        ProfileFolderName = "space_personal"
                        Tabs = $tabs
                    })
                } | ConvertTo-Json -Depth 5
                Set-Content -Path (Join-Path $ProfileDir "session.json") -Value $sessObj -Encoding UTF8
            }
        }

        $runTag = "$Browser-$CacheState-$TabCount-$RunIndex"
        $marker = if ($Browser -eq "SearchBrowser") { $ProfileDir } else { $ProfileDir }
        $argsList = if ($Browser -eq "SearchBrowser") {
            if ($TabCount -eq 1) { "`"$baseUrl/workload?run=$runTag`"" } else { "" }
        } else {
            $urls = @("`"$baseUrl/workload?run=$runTag`"")
            for ($t = 1; $t -lt $TabCount; $t++) { $urls += "`"$baseUrl/tab/$t`"" }
            "--user-data-dir=`"$ProfileDir`" --no-first-run --no-default-browser-check --new-window " + ($urls -join " ")
        }

        $linesBefore = if (Test-Path $serverLog) { @(Get-Content $serverLog -ErrorAction SilentlyContinue).Count } else { 0 }
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $proc = if ([string]::IsNullOrWhiteSpace($argsList)) {
            Start-Process -FilePath $ExePath -PassThru
        } else {
            Start-Process -FilePath $ExePath -ArgumentList $argsList -PassThru
        }

        $firstHitMs = $null
        $completeRec = $null
        $timeoutAt = (Get-Date).AddSeconds(25)
        while ((Get-Date) -lt $timeoutAt) {
            if (Test-Path $serverLog) {
                $lines = @(Get-Content $serverLog -ErrorAction SilentlyContinue)
                for ($i = $linesBefore; $i -lt $lines.Count; $i++) {
                    $rawLine = $lines[$i]
                    if ([string]::IsNullOrWhiteSpace($rawLine)) { continue }
                    try { $obj = $rawLine | ConvertFrom-Json } catch { continue }
                    if ($obj.run -eq $runTag) {
                        if ($obj.kind -eq "first_hit" -and $null -eq $firstHitMs) {
                            $firstHitMs = $sw.Elapsed.TotalMilliseconds
                        }
                        if ($obj.kind -eq "complete") {
                            $completeRec = $obj
                        }
                    }
                }
                if ($null -ne $completeRec) { break }
            }
            Start-Sleep -Milliseconds 40
        }
        $startupTotalMs = $sw.Elapsed.TotalMilliseconds

        # Allow page media + GPU/renderer settling, then sample idle CPU & memory cleanly over 3 seconds
        Start-Sleep -Seconds 2
        $pids1 = Get-TargetTreeProcesses $Browser $proc.Id $marker
        $s1 = Sample-ProcessTree $pids1
        $tWall1 = Get-Date
        Start-Sleep -Seconds 3
        $pids2 = Get-TargetTreeProcesses $Browser $proc.Id $marker
        $s2 = Sample-ProcessTree $pids2
        $wallSec = ((Get-Date) - $tWall1).TotalSeconds
        $idleCpuPct = if ($wallSec -gt 0 -and $logicalCores -gt 0) {
            [Math]::Max(0.0, [Math]::Round((($s2.cpuSec - $s1.cpuSec) / ($wallSec * $logicalCores)) * 100.0, 2))
        } else { 0.0 }

        # Teardown browser tree cleanly
        foreach ($procId in $pids2) {
            Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue
        }
        try { $proc.WaitForExit(3000) | Out-Null } catch {}
        Start-Sleep -Milliseconds 300

        return [ordered]@{
            browser        = $Browser
            cacheState     = $CacheState
            tabCount       = $TabCount
            runIndex       = $RunIndex
            startupWallMs  = [Math]::Round($startupTotalMs, 2)
            firstHitMs     = if ($firstHitMs) { [Math]::Round($firstHitMs, 2) } else { $null }
            pageLoadMs     = if ($completeRec) { [Math]::Round($completeRec.loadMs, 2) } else { $null }
            domWorkloadMs  = if ($completeRec) { [Math]::Round($completeRec.domMs, 2) } else { $null }
            jsComputeMs    = if ($completeRec) { [Math]::Round($completeRec.computeMs, 2) } else { $null }
            canvasDrawMs   = if ($completeRec) { [Math]::Round($completeRec.canvasMs, 2) } else { $null }
            processCount   = $s2.processCount
            privateMB      = $s2.privateMB
            privateWsMB    = $s2.privateWsMB
            workingSetMB   = $s2.workingSetMB
            gpuPrivateMB   = $s2.gpuPrivateMB
            handles        = $s2.handles
            threads        = $s2.threads
            mediaIdleCpuPct = $idleCpuPct
        }
    }

    $sbWarmData = $sbDataDir
    $edgeWarmProfile = Join-Path $benchRoot "EdgeWarmProfile"
    $rawRuns = @()

    # 1. Single-Tab Cold (5 runs) & Warm (5 runs) for SearchBrowser and Edge
    foreach ($cache in @("Cold", "Warm")) {
        for ($r = 1; $r -le $Runs; $r++) {
            $sbProf = if ($cache -eq "Cold") { $sbDataDir } else { $sbWarmData }
            $rawRuns += (Run-BrowserTrial "SearchBrowser" $sbExe $cache $r 1 $sbProf)

            if ($edgeVer) {
                $eProf = if ($cache -eq "Cold") { Join-Path $benchRoot "EdgeCold_$r" } else { $edgeWarmProfile }
                $rawRuns += (Run-BrowserTrial "MicrosoftEdge" $edgeExe $cache $r 1 $eProf)
            }
        }
    }

    # 2. Multi-Tab (5 tabs) Warm comparison (5 runs each)
    for ($r = 1; $r -le $Runs; $r++) {
        $rawRuns += (Run-BrowserTrial "SearchBrowser" $sbExe "Warm" $r 5 $sbWarmData)
        if ($edgeVer) {
            $rawRuns += (Run-BrowserTrial "MicrosoftEdge" $edgeExe "Warm" $r 5 $edgeWarmProfile)
        }
    }

    # Summarize per (browser, cacheState, tabCount)
    $summaries = @()
    $groups = $rawRuns | Group-Object { "$($_.browser)|$($_.cacheState)|$($_.tabCount)" }
    foreach ($g in $groups) {
        $parts = $g.Name -split "\|"
        $items = $g.Group
        $summaries += [ordered]@{
            browser         = $parts[0]
            cacheState      = $parts[1]
            tabCount        = [int]$parts[2]
            runs            = $items.Count
            startupWallMs   = Get-SummaryStats @($items | ForEach-Object { [double]$_.startupWallMs })
            pageLoadMs      = Get-SummaryStats @($items | Where-Object { $null -ne $_.pageLoadMs } | ForEach-Object { [double]$_.pageLoadMs })
            domWorkloadMs   = Get-SummaryStats @($items | Where-Object { $null -ne $_.domWorkloadMs } | ForEach-Object { [double]$_.domWorkloadMs })
            jsComputeMs     = Get-SummaryStats @($items | Where-Object { $null -ne $_.jsComputeMs } | ForEach-Object { [double]$_.jsComputeMs })
            canvasDrawMs    = Get-SummaryStats @($items | Where-Object { $null -ne $_.canvasDrawMs } | ForEach-Object { [double]$_.canvasDrawMs })
            privateMB       = Get-SummaryStats @($items | ForEach-Object { [double]$_.privateMB })
            privateWsMB     = Get-SummaryStats @($items | ForEach-Object { [double]$_.privateWsMB })
            workingSetMB    = Get-SummaryStats @($items | ForEach-Object { [double]$_.workingSetMB })
            gpuPrivateMB    = Get-SummaryStats @($items | ForEach-Object { [double]$_.gpuPrivateMB })
            handles         = Get-SummaryStats @($items | ForEach-Object { [double]$_.handles })
            processCount    = Get-SummaryStats @($items | ForEach-Object { [double]$_.processCount })
            mediaIdleCpuPct = Get-SummaryStats @($items | ForEach-Object { [double]$_.mediaIdleCpuPct })
        }
    }

    $report = [ordered]@{
        capturedUtc = (Get-Date).ToUniversalTime().ToString("O")
        environment = [ordered]@{
            osName             = $os.Caption.Trim()
            osVersion          = $os.Version
            cpuName            = $cpu.Name.Trim()
            logicalCores       = $logicalCores
            ramGB              = [Math]::Round($cs.TotalPhysicalMemory / 1GB, 2)
            gpuName            = $gpu.Name
            displayResolution  = "$($gpu.CurrentHorizontalResolution)x$($gpu.CurrentVerticalResolution)"
            refreshRateHz      = $gpu.CurrentRefreshRate
            powerPlan          = $powerScheme
            searchBrowserVer   = $sbVer
            edgeVersion        = $edgeVer
            webView2RuntimeVer = $edgeVer
            easylistVersion    = $easylistVersion
        }
        unavailableCompetitors = @(
            $(if (-not $chromeInstalled) { "Google Chrome: NOT installed on this system." }),
            $(if (-not $braveInstalled) { "Brave Browser: NOT installed on this system." }),
            $(if (-not $firefoxInstalled) { "Mozilla Firefox: NOT installed on this system." })
        ) | Where-Object { $_ }
        benchmarkScopeDisclosure = "Speedometer 3.1, MotionMark, and JetStream require external/local BrowserBench harnesses not bundled in this offline workspace and were not fabricated. Startup, local page-load, DOM/JS/Canvas workloads, multi-tab memory, GPU private bytes, and media/idle CPU% were executed across $Runs cold and $Runs warm controlled runs on packaged SearchBrowser.exe vs installed Microsoft Edge."
        summaries = $summaries
        rawRuns = $rawRuns
    }

    $report | ConvertTo-Json -Depth 7 | Set-Content -Path (Join-Path $OutputDir "phase6-competitive.json") -Encoding UTF8

    $csv = New-Object System.Text.StringBuilder
    [void]$csv.AppendLine("Browser,CacheState,TabCount,RunIndex,StartupWallMs,PageLoadMs,DomWorkloadMs,JsComputeMs,CanvasDrawMs,ProcessCount,PrivateMB,PrivateWorkingSetMB,WorkingSetMB,GpuPrivateMB,Handles,Threads,MediaIdleCpuPct")
    foreach ($r in $rawRuns) {
        [void]$csv.AppendLine("$($r.browser),$($r.cacheState),$($r.tabCount),$($r.runIndex),$($r.startupWallMs),$($r.pageLoadMs),$($r.domWorkloadMs),$($r.jsComputeMs),$($r.canvasDrawMs),$($r.processCount),$($r.privateMB),$($r.privateWsMB),$($r.workingSetMB),$($r.gpuPrivateMB),$($r.handles),$($r.threads),$($r.mediaIdleCpuPct)")
    }
    $csv.ToString() | Set-Content -Path (Join-Path $OutputDir "phase6-competitive.csv") -Encoding UTF8

    $md = New-Object System.Text.StringBuilder
    [void]$md.AppendLine("# Phase 6 — Reproducible Competitive Benchmarking Report")
    [void]$md.AppendLine()
    [void]$md.AppendLine("- Captured UTC: ``$($report.capturedUtc)``")
    [void]$md.AppendLine("- OS & Power Plan: ``$($report.environment.osName) ($($report.environment.osVersion))`` | ``$($report.environment.powerPlan)``")
    [void]$md.AppendLine("- Hardware: ``$($report.environment.cpuName)`` (``$($report.environment.logicalCores)`` logical cores), ``$($report.environment.ramGB) GB RAM``, GPU ``$($report.environment.gpuName)`` (``$($report.environment.displayResolution) @ $($report.environment.refreshRateHz)Hz``)")
    [void]$md.AppendLine("- Browsers: Search Browser ``v$sbVer`` (EasyList ``$easylistVersion``, WebView2 ``$edgeVer``) vs Microsoft Edge ``$edgeVer``")
    [void]$md.AppendLine()
    [void]$md.AppendLine("## Unavailable Browsers & Benchmark Scope Disclosure")
    foreach ($u in $report.unavailableCompetitors) { [void]$md.AppendLine("- $u") }
    [void]$md.AppendLine("- $($report.benchmarkScopeDisclosure)")
    [void]$md.AppendLine()
    [void]$md.AppendLine("## Median Results ($Runs Runs per Condition, Cold vs Warm Kept Separate)")
    [void]$md.AppendLine("| Browser | Cache | Tabs | Startup Median (ms) [IQR] | PageLoad (ms) | DOM (ms) | JS Compute (ms) | Private MB [IQR] | Priv WS MB | GPU Priv MB | Procs | Idle/Media CPU % |")
    [void]$md.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
    foreach ($s in $summaries) {
        [void]$md.AppendLine("| $($s.browser) | $($s.cacheState) | $($s.tabCount) | $($s.startupWallMs.median) [$($s.startupWallMs.iqr)] | $($s.pageLoadMs.median) | $($s.domWorkloadMs.median) | $($s.jsComputeMs.median) | $($s.privateMB.median) [$($s.privateMB.iqr)] | $($s.privateWsMB.median) | $($s.gpuPrivateMB.median) | $($s.processCount.median) | $($s.mediaIdleCpuPct.median)% |")
    }

    # Compute % diff vs Edge for each (cacheState, tabCount) pair
    [void]$md.AppendLine()
    [void]$md.AppendLine("## Search Browser vs Microsoft Edge (Median Percentage Difference)")
    [void]$md.AppendLine("| Condition | Startup Δ% | Private MB Δ% | Private WS MB Δ% | PageLoad Δ% | CPU% Δ% |")
    [void]$md.AppendLine("|---|---:|---:|---:|---:|---:|")
    foreach ($cond in @(@("Cold",1), @("Warm",1), @("Warm",5))) {
        $sb = $summaries | Where-Object { $_.browser -eq "SearchBrowser" -and $_.cacheState -eq $cond[0] -and $_.tabCount -eq $cond[1] } | Select-Object -First 1
        $ed = $summaries | Where-Object { $_.browser -eq "MicrosoftEdge" -and $_.cacheState -eq $cond[0] -and $_.tabCount -eq $cond[1] } | Select-Object -First 1
        if ($sb -and $ed) {
            function Pct([double]$a, [double]$b) { if ($b -eq 0) { return "N/A" }; $p = (($a - $b) / $b) * 100.0; return ($p.ToString("+0.0;-0.0;0.0") + "%") }
            [void]$md.AppendLine("| $($cond[0]) ($($cond[1]) tab) | $(Pct $sb.startupWallMs.median $ed.startupWallMs.median) | $(Pct $sb.privateMB.median $ed.privateMB.median) | $(Pct $sb.privateWsMB.median $ed.privateWsMB.median) | $(Pct $sb.pageLoadMs.median $ed.pageLoadMs.median) | $(Pct $sb.mediaIdleCpuPct.median $ed.mediaIdleCpuPct.median) |")
        }
    }

    $md.ToString() | Set-Content -Path (Join-Path $OutputDir "phase6-competitive.md") -Encoding UTF8
    Write-Output "Phase 6 competitive benchmark completed: $($rawRuns.Count) runs recorded."
}
finally {
    try { Stop-Process -Id $srvProc.Id -Force -ErrorAction SilentlyContinue } catch {}
    try { Remove-Item $benchRoot -Recurse -Force -ErrorAction SilentlyContinue } catch {}
}
