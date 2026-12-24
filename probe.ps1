# yoga-lite read-only hardware interface probe (Lenovo Yoga / IdeaPad)
# Strictly READ-ONLY: does not write to EnergyDrv, WMI, Registry, or Services.

$ErrorActionPreference = 'Continue'
$outFile = Join-Path $PSScriptRoot 'probe_result.txt'

$lines = New-Object System.Collections.Generic.List[string]
function Log([string]$text) {
    $lines.Add($text)
    Write-Output $text
}

Log "=== 1. SYSTEM & PRIVILEGE ==="
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Log ("IsAdmin: " + $isAdmin)
Log ("PSVersion: " + $PSVersionTable.PSVersion.ToString())
$cs = Get-CimInstance Win32_ComputerSystem
$bios = Get-CimInstance Win32_BIOS
$os = Get-CimInstance Win32_OperatingSystem
Log ("Model: " + $cs.Model + " | SystemFamily: " + $cs.SystemFamily)
Log ("BIOS: " + $bios.SMBIOSBIOSVersion + " | OS: " + $os.Caption + " Build " + $os.BuildNumber)

Log ""
Log "=== 2. LENOVO SERVICES & PROCESSES (Vantage conflict & driver check) ==="
$svcs = Get-Service | Where-Object { $_.Name -match 'Lenovo|Vantage|LITS|ImController|FnAnd|LPlat|Energy|VPC|SystemInterface' -or $_.DisplayName -match 'Lenovo|Vantage|Intelligent Thermal|Energy' } |
    Select-Object Name, Status, StartType, DisplayName | Format-Table -AutoSize | Out-String
Log $svcs.TrimEnd()

Log ""
Log "Running Lenovo/Vantage processes:"
$procs = Get-Process | Where-Object { $_.Name -match 'Lenovo|Vantage|LITS|ImController|Legion|FnAnd|LPlat|Energy' } | Select-Object Name, Id, Path
if ($procs) {
    Log (($procs | Format-Table -AutoSize | Out-String).TrimEnd())
} else {
    Log "(none)"
}

Log ""
Log "PnP Devices (VPC2004 / LEN / ITS):"
$pnp = Get-PnpDevice | Where-Object { $_.InstanceId -match 'VPC2004|LEN0|LNV|ITS' -or $_.FriendlyName -match 'Lenovo.*(Power|Thermal|ACPI|Energy|Intelligent|Fn)' } |
    Select-Object Status, Class, FriendlyName, InstanceId | Format-Table -AutoSize | Out-String
Log $pnp.TrimEnd()

Log ""
Log "=== 3. ENERGYDRV READ-ONLY IOCTL PROBE (0x831020F8, input=0xFF) ==="
$csCode = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class EnergyDrvProbe {
    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 1;
    const uint FILE_SHARE_WRITE = 2;
    const uint OPEN_EXISTING = 3;
    static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(
        IntPtr hDevice, uint dwIoControlCode,
        ref uint lpInBuffer, uint nInBufferSize,
        out uint lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    public static string ProbeReadOnly(bool requestWriteAccess) {
        uint access = requestWriteAccess ? (GENERIC_READ | GENERIC_WRITE) : GENERIC_READ;
        IntPtr h = CreateFile(@"\\.\EnergyDrv", access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == INVALID_HANDLE_VALUE) {
            int err = Marshal.GetLastWin32Error();
            return "CreateFile(write=" + requestWriteAccess + ") FAILED, Win32Error=" + err;
        }
        try {
            uint inBuf = 0xFF;
            uint outBuf = 0;
            uint bytesRet = 0;
            bool ok = DeviceIoControl(h, 0x831020F8, ref inBuf, 4, out outBuf, 4, out bytesRet, IntPtr.Zero);
            if (!ok) {
                int err = Marshal.GetLastWin32Error();
                return "CreateFile(write=" + requestWriteAccess + ") OK, DeviceIoControl(0x831020F8, 0xFF) FAILED, Win32Error=" + err;
            }
            var setBits = new List<int>();
            for (int i = 0; i < 32; i++) {
                if (((outBuf >> i) & 1u) != 0) setBits.Add(i);
            }
            bool rapid = ((outBuf >> 2) & 1u) != 0;
            bool cons  = ((outBuf >> 5) & 1u) != 0;
            bool rapidCap = ((outBuf >> 17) & 1u) != 0;
            string decoded = cons ? "Conservation" : (rapid ? "RapidCharge" : "Normal");
            return String.Format("CreateFile(write={0}) OK | BytesRet={1} | Raw=0x{2:X8} | SetBits=[{3}] | Decoded(bit5=Cons,bit2=Rapid)={4} | RapidCap(bit17)={5}",
                requestWriteAccess, bytesRet, outBuf, string.Join(",", setBits), decoded, rapidCap);
        } finally {
            CloseHandle(h);
        }
    }
    public static string ProbeIoctlReadOnly(uint ioctlCode, uint inputVal, bool requestWriteAccess) {
        uint access = requestWriteAccess ? (GENERIC_READ | GENERIC_WRITE) : GENERIC_READ;
        IntPtr h = CreateFile(@"\\.\EnergyDrv", access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == INVALID_HANDLE_VALUE) {
            int err = Marshal.GetLastWin32Error();
            return "CreateFile(write=" + requestWriteAccess + ") FAILED, Win32Error=" + err;
        }
        try {
            uint inBuf = inputVal;
            uint outBuf = 0;
            uint bytesRet = 0;
            bool ok = DeviceIoControl(h, ioctlCode, ref inBuf, 4, out outBuf, 4, out bytesRet, IntPtr.Zero);
            if (!ok) {
                int err = Marshal.GetLastWin32Error();
                return String.Format("CreateFile(write={0}) OK | IOCTL=0x{1:X8} In=0x{2:X2} FAILED, Win32Error={3}",
                    requestWriteAccess, ioctlCode, inputVal, err);
            }
            var setBits = new List<int>();
            for (int i = 0; i < 32; i++) {
                if (((outBuf >> i) & 1u) != 0) setBits.Add(i);
            }
            string extra = "";
            if (ioctlCode == 0x83102144u && inputVal == 0x01u) {
                extra = String.Format(" | Supported(bit0)={0} AutoSupported(bit2)={1}",
                    (outBuf & 0x01u) != 0, (outBuf & 0x04u) != 0);
            } else if (ioctlCode == 0x83102144u && inputVal == 0x32u) {
                string mode = "Unavailable";
                if ((outBuf & 0x01u) != 0) {
                    uint lvl = (outBuf >> 1) & 0x03u;
                    mode = (lvl == 0) ? "Off" : (lvl == 1) ? "Low" : (lvl == 2) ? "High" : "Auto";
                }
                extra = " | Decoded=" + mode;
            }
            return String.Format("CreateFile(write={0}) OK | IOCTL=0x{1:X8} In=0x{2:X2} | BytesRet={3} | Raw=0x{4:X8} | SetBits=[{5}]{6}",
                requestWriteAccess, ioctlCode, inputVal, bytesRet, outBuf, string.Join(",", setBits), extra);
        } finally {
            CloseHandle(h);
        }
    }
}
"@
if (-not ('EnergyDrvProbe' -as [type])) {
    Add-Type -TypeDefinition $csCode -Language CSharp
}
Log ("ReadOnly handle : " + [EnergyDrvProbe]::ProbeReadOnly($false))
Log ("ReadWrite handle: " + [EnergyDrvProbe]::ProbeReadOnly($true))

$bat = Get-CimInstance Win32_Battery
if ($bat) {
    Log ("Win32_Battery: Charge=" + $bat.EstimatedChargeRemaining + "% | BatteryStatus=" + $bat.BatteryStatus)
}

Log ""
Log "=== 3B. ENERGYDRV KEYBOARD BACKLIGHT READ-ONLY PROBE (0x83102144: 0x01 cap, 0x32 status) ==="
$blIoctl = [Convert]::ToUInt32('83102144', 16)
Log ("Backlight Cap(0x01) RO    : " + [EnergyDrvProbe]::ProbeIoctlReadOnly($blIoctl, [uint32]0x01, $false))
Log ("Backlight Cap(0x01) RW    : " + [EnergyDrvProbe]::ProbeIoctlReadOnly($blIoctl, [uint32]0x01, $true))
Log ("Backlight Status(0x32) RO : " + [EnergyDrvProbe]::ProbeIoctlReadOnly($blIoctl, [uint32]0x32, $false))
Log ("Backlight Status(0x32) RW : " + [EnergyDrvProbe]::ProbeIoctlReadOnly($blIoctl, [uint32]0x32, $true))

Log ""
Log "=== 4. WMI CLASSES IN root\WMI ==="
try {
    $wmiClasses = Get-CimClass -Namespace root\WMI -ErrorAction Stop | Where-Object { $_.CimClassName -match 'Lenovo|VPC|ITS|Thermal|GameZone|SmartFan|DYTC|Fn|PowerMode' } | Sort-Object CimClassName
    foreach ($c in $wmiClasses) {
        $methods = ($c.CimClassMethods | ForEach-Object { $_.Name }) -join ', '
        $props = ($c.CimClassProperties | Where-Object { $_.Name -notin @('Active','InstanceName') } | ForEach-Object { $_.Name }) -join ', '
        Log ("Class: " + $c.CimClassName)
        if ($methods) { Log ("  Methods: " + $methods) }
        if ($props)   { Log ("  Props  : " + $props) }
    }
} catch {
    Log ("Get-CimClass(root\WMI) FAILED: " + $_.Exception.Message)
}

Log ""
Log "--- Probing key WMI classes (read-only) ---"
$probeClasses = @('LENOVO_GAMEZONE_DATA', 'LENOVO_ITS_DATA', 'LENOVO_UTILITY_DATA', 'LENOVO_OTHER_METHOD', 'LENOVO_FAN_METHOD', 'LENOVO_CAPABILITY_DATA_00', 'LENOVO_CAPABILITY_DATA_01')
foreach ($cn in $probeClasses) {
    $inst = Get-CimInstance -Namespace root\WMI -ClassName $cn -ErrorAction SilentlyContinue
    if ($inst) {
        Log ("Instance found for " + $cn + ": " + $inst.InstanceName)
        if ($cn -eq 'LENOVO_GAMEZONE_DATA') {
            foreach ($m in @('IsSupportSmartFan', 'GetSmartFanMode', 'GetSmartFanSetting', 'GetThermalMode')) {
                try {
                    $res = Invoke-CimMethod -InputObject $inst -MethodName $m -ErrorAction Stop
                    Log ("  " + $m + " => " + ($res | Out-String).Trim())
                } catch {
                    Log ("  " + $m + " => ERR: " + $_.Exception.Message)
                }
            }
        }
    }
}

Log ""
Log "=== 5. LITSSVC REGISTRY & SERVICE ACL (READ-ONLY) ==="
$litsReg = 'HKLM:\SYSTEM\CurrentControlSet\Services\LITSSVC'
if (Test-Path $litsReg) {
    Log ("Found registry: " + $litsReg)
    Get-ChildItem -Path $litsReg -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
        Log ("Key: " + $_.Name)
        $props = Get-ItemProperty -Path $_.PSPath -ErrorAction SilentlyContinue
        $props.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' } | ForEach-Object {
            Log ("  " + $_.Name + " = " + $_.Value)
        }
    }
    $sddl = (sc.exe sdshow LITSSVC 2>&1) -join ' '
    Log ("LITSSVC SDDL: " + $sddl.Trim())
} else {
    Log "Registry HKLM:\SYSTEM\CurrentControlSet\Services\LITSSVC NOT FOUND"
}

Log ""
Log "=== 6. WINDOWS POWER SCHEME & OVERLAY ==="
(powercfg /getactivescheme) | ForEach-Object { Log $_ }
(powercfg /list) | ForEach-Object { Log $_ }
$pwrReg = 'HKLM:\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes'
if (Test-Path $pwrReg) {
    $p = Get-ItemProperty -Path $pwrReg -ErrorAction SilentlyContinue
    Log ("ActiveOverlayAcPowerScheme: " + $p.ActiveOverlayAcPowerScheme)
    Log ("ActiveOverlayDcPowerScheme: " + $p.ActiveOverlayDcPowerScheme)
}

[System.IO.File]::WriteAllLines($outFile, $lines, [System.Text.UTF8Encoding]::new($true))
Write-Output ""
Write-Output ("Saved read-only probe result to: " + $outFile)
