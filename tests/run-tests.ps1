param(
    [string]$ExePath = ""
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$tempExe = $null

try {
    if ([string]::IsNullOrWhiteSpace($ExePath)) {
        $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
        if (-not (Test-Path $csc)) {
            $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
        }
        if (-not (Test-Path $csc)) {
            throw "csc.exe not found under $env:SystemRoot\Microsoft.NET"
        }
        $tempExe = Join-Path $env:TEMP ("yoga-lite-test-" + [Guid]::NewGuid().ToString("N") + ".exe")
        & $csc /nologo /warn:4 /warnaserror /codepage:65001 /target:winexe /optimize+ `
            /reference:System.Windows.Forms.dll `
            /reference:System.Drawing.dll `
            /reference:System.ServiceProcess.dll `
            /out:$tempExe (Join-Path $repoRoot 'yoga-lite.cs')
        if ($LASTEXITCODE -ne 0) {
            throw "csc.exe failed with exit code $LASTEXITCODE"
        }
        $ExePath = $tempExe
    }

    if (-not (Test-Path $ExePath)) {
        throw "Executable not found: $ExePath"
    }

    Add-Type -AssemblyName System.Windows.Forms
    $asm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($ExePath))
    $hwType = $asm.GetType('YogaLite.Hardware', $true)
    $flags = [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Static
    $fmtMethod = $hwType.GetMethod('FormatBatteryPercentText', $flags)
    if ($null -eq $fmtMethod) {
        throw "FormatBatteryPercentText method not found on YogaLite.Hardware"
    }

    $passed = 0
    $failed = 0

    function Assert-Equal([string]$name, $actual, $expected) {
        if ($actual -ceq $expected) {
            Write-Host "[PASS] $name -> '$actual'"
            $script:passed++
        } else {
            Write-Host "[FAIL] $name -> expected '$expected', got '$actual'" -ForegroundColor Red
            $script:failed++
        }
    }

    $bcs = [System.Windows.Forms.BatteryChargeStatus]
    $pls = [System.Windows.Forms.PowerLineStatus]

    $cases = @(
        @{ Name = 'High + Online 79%';             Status = $bcs::High;                               Line = $pls::Online;  Pct = [float]0.79;         Expected = '79% · 接通电源' },
        @{ Name = 'Low + Offline 15%';             Status = $bcs::Low;                                Line = $pls::Offline; Pct = [float]0.15;         Expected = '15% · 电池供电' },
        @{ Name = 'Critical|Charging + Online 5%'; Status = ($bcs::Critical -bor $bcs::Charging);     Line = $pls::Online;  Pct = [float]0.05;         Expected = '5% · 接通电源' },
        @{ Name = 'High|Charging + Online 100%';   Status = ($bcs::High -bor $bcs::Charging);         Line = $pls::Online;  Pct = [float]1.0;          Expected = '100% · 接通电源' },
        @{ Name = 'Unknown + Online 79%';          Status = $bcs::Unknown;                            Line = $pls::Online;  Pct = [float]0.79;         Expected = '电量未知 · 接通电源' },
        @{ Name = 'NoSystemBattery + Online 255%'; Status = $bcs::NoSystemBattery;                    Line = $pls::Online;  Pct = [float]2.55;         Expected = '无电池' },
        @{ Name = 'High + Offline out-of-range';   Status = $bcs::High;                               Line = $pls::Offline; Pct = [float]2.55;         Expected = '电量未知 · 电池供电' },
        @{ Name = 'High + Unknown line 50%';       Status = $bcs::High;                               Line = $pls::Unknown; Pct = [float]0.50;         Expected = '50% · 电源状态未知' },
        @{ Name = 'High + Online NaN';             Status = $bcs::High;                               Line = $pls::Online;  Pct = [float]::NaN;        Expected = '电量未知 · 接通电源' }
    )

    foreach ($c in $cases) {
        $actual = $fmtMethod.Invoke($null, @($c.Status, $c.Line, $c.Pct))
        Assert-Equal $c.Name $actual $c.Expected
    }

    # Check probe.ps1 AST syntax
    $probePath = Join-Path $repoRoot 'probe.ps1'
    $tokens = $null
    $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($probePath, [ref]$tokens, [ref]$errors) | Out-Null
    Assert-Equal 'probe.ps1 AST parse errors' $errors.Count 0

    # Check yoga-lite.cs preserves UTF-8 BOM
    $csBytes = [System.IO.File]::ReadAllBytes((Join-Path $repoRoot 'yoga-lite.cs'))
    $hasBom = ($csBytes.Length -ge 3 -and $csBytes[0] -eq 0xEF -and $csBytes[1] -eq 0xBB -and $csBytes[2] -eq 0xBF)
    Assert-Equal 'yoga-lite.cs UTF-8 BOM' $hasBom $true

    $total = $passed + $failed
    Write-Host ""
    Write-Host "PASS: $passed/$total tests"
    if ($failed -gt 0) {
        exit 1
    }
    exit 0
} finally {
    if ($tempExe -and (Test-Path $tempExe)) {
        Remove-Item $tempExe -Force -ErrorAction SilentlyContinue
    }
}
