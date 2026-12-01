# DesktopDock boot-time warmup (run at boot as SYSTEM, before logon).
#
# Why: the FIRST .NET/WPF process after a boot pays 8-13 s before our code runs
# (measured 2026-12-01: 12:58:50.843 created -> 12:59:01.141 first log line).
# A warm start is 111-245 ms. The cost is cold file reads + first-open scanning
# of ~230 modules (321 MB mapped, 107 MB of it .NET shared framework).
#
# This script must NOT use .NET Core (that is the thing we are warming):
# Windows PowerShell 5.1 runs on .NET Framework, which Windows itself has
# already loaded by this point, so it starts in a few hundred ms.
#
# Order matters: the task fires at boot+10 s and logon is at about boot+12.5 s,
# so we only get ~2.5 s of head start. Read the app's own directory first,
# then the framework DLLs largest-first (the biggest ones are the ones the app
# actually loads: CoreLib, PresentationFramework, Windows.Forms, PresentationCore).

$ErrorActionPreference = 'SilentlyContinue'

$dir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$log = Join-Path $dir 'warmup.log'
$exe = Join-Path $dir 'DesktopDock.exe'

function Say($msg) {
    $line = "[{0}] PS-warmup: {1}" -f (Get-Date).ToString('HH:mm:ss.fff'), $msg
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8
}

$created = (Get-Process -Id $PID).StartTime
Say ("script start, process-create -> script = {0} ms" -f [int]((Get-Date) - $created).TotalMilliseconds)

# ---- build the file list -------------------------------------------------
$targets = New-Object System.Collections.ArrayList

Get-ChildItem -LiteralPath $dir -File |
    Where-Object { $_.Extension -eq '.dll' -or $_.Extension -eq '.exe' -or $_.Extension -eq '.json' } |
    ForEach-Object { [void]$targets.Add($_.FullName) }

$appCount = $targets.Count

function NewestVersionDir($root) {
    if (-not (Test-Path -LiteralPath $root)) { return $null }
    return Get-ChildItem -LiteralPath $root -Directory |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } |
        Sort-Object { [version]$_.Name } -Descending |
        Select-Object -First 1
}

$fwDirs = @()
foreach ($root in @("$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App",
                   "$env:ProgramFiles\dotnet\shared\Microsoft.NETCore.App")) {
    $v = NewestVersionDir $root
    if ($v) { $fwDirs += $v.FullName }
}

foreach ($d in $fwDirs) {
    Get-ChildItem -LiteralPath $d -File -Filter *.dll |
        Sort-Object Length -Descending |
        ForEach-Object { [void]$targets.Add($_.FullName) }
}

Say ("targets: {0} app files + {1} framework files from {2}" -f $appCount, ($targets.Count - $appCount), ($fwDirs -join ' ; '))

# ---- read them -----------------------------------------------------------
$sw = [Diagnostics.Stopwatch]::StartNew()
$buf = New-Object byte[] (1MB)
$bytes = [long]0
$fail = 0
$i = 0
$markApp = -1

foreach ($f in $targets) {
    try {
        $fs = [IO.File]::Open($f, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                              ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
        try {
            while (($n = $fs.Read($buf, 0, $buf.Length)) -gt 0) { $bytes += $n }
        } finally { $fs.Dispose() }
    } catch { $fail++ }

    $i++
    if ($i -eq $appCount -and $markApp -lt 0) {
        $markApp = $sw.ElapsedMilliseconds
        Say ("app dir done: {0:N1} MB / {1} ms" -f ($bytes / 1MB), $markApp)
    }
}

$sw.Stop()
Say ("read {0} files / {1:N1} MB / {2} ms / failed {3}" -f $targets.Count, ($bytes / 1MB), $sw.ElapsedMilliseconds, $fail)

# ---- probe: measure a real cold start right now ---------------------------
if (Test-Path -LiteralPath $exe) {
    $sw2 = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $exe -ArgumentList '--probe' -PassThru -WindowStyle Hidden
    $p.WaitForExit()
    $sw2.Stop()
    Say ("probe DesktopDock --probe: wall {0} ms, exit {1}" -f $sw2.ElapsedMilliseconds, $p.ExitCode)
}
