param(
    [string]$Exe = "F:\aaaaaVIBECODING\SmoothScroll\BrowserSmoothScroll\bin\Release\net8.0-windows\BrowserSmoothScroll.exe",
    [int]$StepSize = 100,
    [int]$AnimationTime = 400,
    [int]$AccelMax = 3,
    [int]$AccelDelta = 50,
    [int]$TailRatio = 4,
    [int]$Notches = 12,
    [int]$NotchGapMs = 60,
    [int]$TailMs = 12000,
    [string]$Label = "run",
    [int]$Quantum = 1
)

# Measures the injected wheel stream the service produces: per-event interval
# stability, per-tick step sizes, tick rate, gaps and the tail bleed.
$ErrorActionPreference = "Stop"

$appData = [Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)
$settingsDir = Join-Path $appData "BrowserSmoothScroll"
$settingsPath = Join-Path $settingsDir "settings.json"
$logsDir = Join-Path $settingsDir "logs"
if (-not (Test-Path $settingsDir)) { New-Item -ItemType Directory -Path $settingsDir -Force | Out-Null }
if (-not (Test-Path $logsDir)) { New-Item -ItemType Directory -Path $logsDir -Force | Out-Null }

# Keep a pristine copy of whatever the user had.
$hadSettings = Test-Path $settingsPath
if ($hadSettings) { Copy-Item $settingsPath "$settingsPath.benchbak" -Force }

$settings = [ordered]@{
    Enabled = $true
    AutoStartOnLogin = $false
    EnableForAllAppsByDefault = $true
    StepSize = $StepSize
    AnimationTimeMs = $AnimationTime
    AccelerationDeltaMs = $AccelDelta
    AccelerationMax = $AccelMax
    TailToHeadRatio = $TailRatio
    ScrollQuantum = $Quantum
    AnimationEasing = $true
    ShiftKeyHorizontalScrolling = $true
    HorizontalSmoothness = $true
    ReverseWheelDirection = $false
    DebugMode = $true
    ProcessAllowList = "chrome,msedge"
    ProcessBlockList = ""
}
($settings | ConvertTo-Json -Depth 6) | Set-Content -Path $settingsPath -Encoding UTF8

if ($null -eq ("WheelBench" -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class WheelBench2
{
    private const int INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private static readonly UIntPtr BenchmarkTag = unchecked((UIntPtr)0x42535454u);
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public int type; public INPUTUNION U; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public UIntPtr dwExtraInfo; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    public static void SendWheel(int delta)
    {
        var input = new INPUT[] { new INPUT { type = INPUT_MOUSE, U = new INPUTUNION { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL, dwExtraInfo = BenchmarkTag } } } };
        SendInput(1, input, Marshal.SizeOf<INPUT>());
    }
}
"@ | Out-Null
}

$before = @()
if (Test-Path $logsDir) { $before = Get-ChildItem -Path $logsDir -Filter "scroll_debug_*.log" | Select-Object -ExpandProperty FullName }

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $Exe
$psi.WorkingDirectory = Split-Path -Parent $Exe
$psi.UseShellExecute = $false
$psi.EnvironmentVariables["BSS_ALLOW_TEST_INJECTED"] = "1"
$proc = [System.Diagnostics.Process]::Start($psi)
Start-Sleep -Milliseconds 1800

try {
    for ($i = 0; $i -lt $Notches; $i++) {
        [WheelBench2]::SendWheel(-120)
        Start-Sleep -Milliseconds ($NotchGapMs - 5)
    }
    Start-Sleep -Milliseconds $TailMs
}
finally {
    Start-Sleep -Milliseconds 250
    if (-not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit(2000) | Out-Null }
    if ($hadSettings) { Move-Item "$settingsPath.benchbak" $settingsPath -Force } else { Remove-Item $settingsPath -Force -ErrorAction SilentlyContinue }
}

$after = Get-ChildItem -Path $logsDir -Filter "scroll_debug_*.log" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($null -eq $after -or $before -contains $after.FullName) { throw "No new log produced." }
$logPath = $after.FullName

$lines = Get-Content -Path $logPath
$events = New-Object System.Collections.ArrayList
$ticks = New-Object System.Collections.ArrayList

foreach ($line in $lines) {
    if ($line -match '^(?<ts>\S+) HOOK action=recv dir=V raw=(?<raw>-?\d+) source=(?<src>[a-z\-]+)') {
        $events.Add([pscustomobject]@{ Ts = [datetimeoffset]::Parse($matches.ts, [Globalization.CultureInfo]::InvariantCulture); Raw = [int]$matches.raw; Src = $matches.src }) | Out-Null
    }
    if ($line -match '^(?<ts>\S+) TICK outV=(?<v>-?\d+) outH=(?<h>-?\d+) resV=(?<rv>[\d\.\-]+) resH=(?<rh>[\d\.\-]+) activeV=(?<av>\d+)') {
        $ticks.Add([pscustomobject]@{ Ts = [datetimeoffset]::Parse($matches.ts, [Globalization.CultureInfo]::InvariantCulture); V = [int]$matches.v; H = [int]$matches.h; ResV = [double]$matches.rv; Active = [int]$matches.av }) | Out-Null
    }
}

$inj = @($events | Where-Object { $_.Src -ne 'raw' })
$raw = @($events | Where-Object { $_.Src -eq 'raw' })

function Stats([double[]]$vals) {
    if ($vals.Count -eq 0) { return [pscustomobject]@{ N = 0; Mean = 0; Sd = 0; Min = 0; Max = 0; P95 = 0 } }
    $m = ($vals | Measure-Object -Average).Average
    $v = ($vals | ForEach-Object { ($_ - $m) * ($_ - $m) } | Measure-Object -Average).Average
    $sorted = $vals | Sort-Object
    $p95 = $sorted[[Math]::Min($sorted.Count - 1, [int][Math]::Floor($sorted.Count * 0.95))]
    [pscustomobject]@{ N = $vals.Count; Mean = [Math]::Round($m, 2); Sd = [Math]::Round([Math]::Sqrt($v), 2); Min = [Math]::Round($sorted[0], 1); Max = [Math]::Round($sorted[-1], 1); P95 = [Math]::Round($p95, 1) }
}

$intervals = New-Object System.Collections.Generic.List[double]
for ($i = 1; $i -lt $inj.Count; $i++) { $intervals.Add((($inj[$i].Ts - $inj[$i - 1].Ts).TotalMilliseconds)) }

$mags = @($inj | ForEach-Object { [Math]::Abs($_.Raw) } | ForEach-Object { [double]$_ })
$tickV = @($ticks | Where-Object { $_.V -ne 0 } | ForEach-Object { [Math]::Abs($_.V) } | ForEach-Object { [double]$_ })
$tickInt = New-Object System.Collections.Generic.List[double]
for ($i = 1; $i -lt $ticks.Count; $i++) { $tickInt.Add((($ticks[$i].Ts - $ticks[$i - 1].Ts).TotalMilliseconds)) }

# Consecutive-magnitude jumps: how rough the velocity ramp is between emits.
$jumps = New-Object System.Collections.Generic.List[double]
for ($i = 1; $i -lt $mags.Count; $i++) { $jumps.Add([Math]::Abs($mags[$i] - $mags[$i - 1])) }

$span = if ($inj.Count -gt 1) { ($inj[-1].Ts - $inj[0].Ts).TotalSeconds } else { 0 }
$hz = if ($span -gt 0) { $inj.Count / $span } else { 0 }

# Tail: events after the last real input (the bleed Joe sees as a judder).
$lastRaw = if ($raw.Count -gt 0) { $raw[-1].Ts } else { $inj[-1].Ts }
$tailEvents = @($inj | Where-Object { $_.Ts -gt $lastRaw })
$tailSpan = if ($tailEvents.Count -gt 1) { ($tailEvents[-1].Ts - $tailEvents[0].Ts).TotalSeconds } else { 0 }
$tailSum = ($tailEvents | ForEach-Object { [Math]::Abs($_.Raw) } | Measure-Object -Sum).Sum

$report = [ordered]@{
    Label = $Label
    Log = $logPath
    RawNotches = $raw.Count
    InjectedEvents = $inj.Count
    EventHz = [Math]::Round($hz, 1)
    SumInjected = $mags | Measure-Object -Sum | Select-Object -ExpandProperty Sum
    IntervalMs = (Stats $intervals.ToArray())
    TickCount = $ticks.Count
    TickIntervalMs = (Stats $tickInt.ToArray())
    TickStepPx = (Stats $tickV)
    EventMagPx = (Stats $mags)
    ConsecutiveJumpPx = (Stats $jumps.ToArray())
    TailEvents = $tailEvents.Count
    TailSeconds = [Math]::Round($tailSpan, 2)
    TailPixels = $tailSum
}
$report | ConvertTo-Json -Depth 5
