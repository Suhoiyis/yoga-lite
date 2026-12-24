using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace YogaLite {
    static class Native {
        const uint GENERIC_READ = 0x80000000u;
        const uint GENERIC_WRITE = 0x40000000u;
        const uint FILE_SHARE_READ = 1u;
        const uint FILE_SHARE_WRITE = 2u;
        const uint OPEN_EXISTING = 3u;
        const uint FILE_ATTRIBUTE_NORMAL = 0x80u;

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        public static void ApplyDarkTitleBar(IntPtr hwnd) {
            int v = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref v, 4) != 0) {
                DwmSetWindowAttribute(hwnd, 19, ref v, 4);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(
            SafeFileHandle hDevice, uint dwIoControlCode,
            ref uint lpInBuffer, uint nInBufferSize,
            out uint lpOutBuffer, uint nOutBufferSize,
            out uint lpBytesReturned, IntPtr lpOverlapped);

        static SafeFileHandle OpenEnergyDrv(bool writeAccess) {
            uint access = writeAccess ? (GENERIC_READ | GENERIC_WRITE) : GENERIC_READ;
            return CreateFile(@"\\.\EnergyDrv", access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
        }

        public static uint SendEnergyIoctl(uint ioctlCode, uint inputValue, bool writeAccess) {
            using (var h = OpenEnergyDrv(writeAccess)) {
                if (h.IsInvalid) {
                    throw new Exception("EnergyDrv 不可用 (Win32 Error " + Marshal.GetLastWin32Error() + ")");
                }
                uint outVal;
                uint bytesRet;
                if (!DeviceIoControl(h, ioctlCode, ref inputValue, 4, out outVal, 4, out bytesRet, IntPtr.Zero)) {
                    throw new Exception("DeviceIoControl 调用失败 (Win32 Error " + Marshal.GetLastWin32Error() + ")");
                }
                return outVal;
            }
        }
    }

    enum ChargeMode {
        Unavailable,
        Normal,
        Conservation,
        RapidCharge
    }

    enum PowerMode {
        Unavailable,
        Cool,
        Auto,
        Performance,
        Unknown
    }

    enum BacklightMode {
        Unavailable,
        Off,
        Low,
        High,
        Auto,
        Unknown
    }

    class ChargeState {
        public bool Available;
        public ChargeMode Mode;
        public bool RapidSupported;
        public uint Raw;
        public string Error;
    }

    class PowerState {
        public bool Available;
        public PowerMode Mode;
        public bool CapCool;
        public bool CapAuto;
        public bool CapPerformance;
        public int RawAuto;
        public int RawCurrent;
        public string Error;
    }

    class BacklightState {
        public bool Available;
        public BacklightMode Mode;
        public bool AutoSupported;
        public uint CapRaw;
        public uint Raw;
        public string Error;
    }

    class ActionResult {
        public bool Ok;
        public string Message;
    }

    static class Hardware {
        const uint IOCTL_CHARGE_MODE = 0x831020F8u;
        const uint IOCTL_BACKLIGHT = 0x83102144u;
        const uint BL_CMD_CAP = 0x01u;
        const uint BL_CMD_STATUS = 0x32u;
        const uint BL_CMD_OFF = 0x00033u;
        const uint BL_CMD_LOW = 0x10033u;
        const uint BL_CMD_HIGH = 0x20033u;
        const uint BL_CMD_AUTO = 0x30033u;
        const string VantageRegSubKey = @"Software\Lenovo\VantageService\AddinData\IdeaNotebookAddin";
        const string PowerRegSubKey = @"SYSTEM\CurrentControlSet\Services\LITSSVC\LNBITS\IC\MMC";

        public static string FormatExceptionMessage(Exception ex) {
            if (ex == null) return "";
            string msg = ex.Message ?? "";
            if (ex.InnerException != null && !string.IsNullOrEmpty(ex.InnerException.Message)) {
                if (msg.IndexOf(ex.InnerException.Message, StringComparison.OrdinalIgnoreCase) < 0) {
                    msg = msg + " (" + ex.InnerException.Message + ")";
                }
            }
            return msg;
        }

        public static ChargeState GetChargeState() {
            try {
                uint raw = Native.SendEnergyIoctl(IOCTL_CHARGE_MODE, 0xFFu, false);
                ChargeMode mode;
                if ((raw & 0x20u) != 0) mode = ChargeMode.Conservation;
                else if ((raw & 0x04u) != 0) mode = ChargeMode.RapidCharge;
                else mode = ChargeMode.Normal;
                return new ChargeState {
                    Available = true,
                    Mode = mode,
                    RapidSupported = (raw & 0x20000u) != 0,
                    Raw = raw
                };
            } catch (Exception ex) {
                return new ChargeState { Available = false, Mode = ChargeMode.Unavailable, Error = ex.Message };
            }
        }

        static void SyncVantageMirror(ChargeMode target) {
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(VantageRegSubKey, true)) {
                    if (key != null) {
                        string val = "Normal";
                        if (target == ChargeMode.Conservation) val = "Storage";
                        else if (target == ChargeMode.RapidCharge) val = "Quick";
                        key.SetValue("BatteryChargeMode", val, RegistryValueKind.String);
                    }
                }
            } catch { }
        }

        public static ActionResult SetChargeMode(ChargeMode target) {
            if (target == ChargeMode.Unavailable) {
                return new ActionResult { Ok = false, Message = "无效的目标充电模式" };
            }
            var st = GetChargeState();
            if (!st.Available) return new ActionResult { Ok = false, Message = st.Error };
            if (target == ChargeMode.RapidCharge && !st.RapidSupported) return new ActionResult { Ok = false, Message = "当前硬件不支持快充模式" };
            if (st.Mode == target) {
                SyncVantageMirror(target);
                return new ActionResult { Ok = true, Message = "当前已是该充电模式（已回读确认）" };
            }

            uint[] codes;
            if (target == ChargeMode.Conservation) {
                codes = (st.Mode == ChargeMode.RapidCharge) ? new uint[] { 0x8u, 0x3u } : new uint[] { 0x3u };
            } else if (target == ChargeMode.Normal) {
                codes = (st.Mode == ChargeMode.Conservation) ? new uint[] { 0x5u } : new uint[] { 0x8u };
            } else {
                codes = (st.Mode == ChargeMode.Conservation) ? new uint[] { 0x5u, 0x7u } : new uint[] { 0x7u };
            }

            try {
                Native.SendEnergyIoctl(IOCTL_CHARGE_MODE, codes[0], true);
                if (codes.Length == 2) {
                    for (int i = 0; i < 6; i++) {
                        Thread.Sleep(50);
                        var mid = GetChargeState();
                        if (mid.Available && mid.Mode == ChargeMode.Normal) break;
                    }
                    Native.SendEnergyIoctl(IOCTL_CHARGE_MODE, codes[1], true);
                }
                for (int i = 0; i < 12; i++) {
                    Thread.Sleep(50);
                    var check = GetChargeState();
                    if (check.Available && check.Mode == target) {
                        SyncVantageMirror(target);
                        return new ActionResult { Ok = true, Message = "已切换至" + ChargeDisplayName(target) + "（回读验证生效）" };
                    }
                }
                var after = GetChargeState();
                if (!after.Available && !string.IsNullOrEmpty(after.Error)) {
                    return new ActionResult { Ok = false, Message = "指令已发送，但回读失败：" + after.Error };
                }
                return new ActionResult { Ok = false, Message = "指令已发送，但固件回读仍为" + ChargeDisplayName(after.Mode) };
            } catch (Exception ex) {
                return new ActionResult { Ok = false, Message = "切换失败：" + FormatExceptionMessage(ex) };
            }
        }

        static bool TryCheckLitsServiceRunning(out string error) {
            try {
                using (var svc = new ServiceController("LITSSVC")) {
                    if (svc.Status == ServiceControllerStatus.Running) {
                        error = null;
                        return true;
                    }
                    error = "LITSSVC 服务未运行 (当前状态: " + svc.Status + ")";
                    return false;
                }
            } catch (Exception ex) {
                error = "无法访问 LITSSVC 服务：" + FormatExceptionMessage(ex);
                return false;
            }
        }

        public static PowerState GetPowerState() {
            try {
                using (var key = Registry.LocalMachine.OpenSubKey(PowerRegSubKey, false)) {
                    if (key == null) {
                        return new PowerState { Available = false, Mode = PowerMode.Unavailable, Error = "未检测到 LITSSVC 性能模式接口" };
                    }
                    object curObj = key.GetValue("CurrentSetting");
                    object autoObj = key.GetValue("AutomaticModeSetting");
                    object capObj = key.GetValue("Capability");
                    if (curObj == null || autoObj == null || capObj == null) {
                        return new PowerState { Available = false, Mode = PowerMode.Unavailable, Error = "未检测到 LITSSVC 性能模式接口" };
                    }
                    string svcErr;
                    if (!TryCheckLitsServiceRunning(out svcErr)) {
                        return new PowerState { Available = false, Mode = PowerMode.Unavailable, Error = svcErr };
                    }
                    int cur = Convert.ToInt32(curObj);
                    int auto = Convert.ToInt32(autoObj);
                    int cap = Convert.ToInt32(capObj);

                    PowerMode mode;
                    if (auto == 2) mode = PowerMode.Auto;
                    else if (auto == 1 && cur == 1) mode = PowerMode.Cool;
                    else if (auto == 1 && cur == 3) mode = PowerMode.Performance;
                    else mode = PowerMode.Unknown;

                    return new PowerState {
                        Available = true,
                        Mode = mode,
                        CapAuto = (cap & 1) == 0,
                        CapCool = (cap & 2) != 0,
                        CapPerformance = (cap & 8) != 0,
                        RawAuto = auto,
                        RawCurrent = cur
                    };
                }
            } catch (Exception ex) {
                return new PowerState { Available = false, Mode = PowerMode.Unavailable, Error = "读取性能模式失败：" + FormatExceptionMessage(ex) };
            }
        }

        public static ActionResult SetPowerMode(PowerMode target) {
            if (target != PowerMode.Cool && target != PowerMode.Auto && target != PowerMode.Performance) {
                return new ActionResult { Ok = false, Message = "无效的目标性能模式" };
            }
            var st = GetPowerState();
            if (!st.Available) return new ActionResult { Ok = false, Message = st.Error ?? "未检测到 LITSSVC 性能模式接口" };
            if ((target == PowerMode.Cool && !st.CapCool) || (target == PowerMode.Auto && !st.CapAuto) || (target == PowerMode.Performance && !st.CapPerformance)) {
                return new ActionResult { Ok = false, Message = "本机不支持该性能档位" };
            }
            if (st.Mode == target) {
                return new ActionResult { Ok = true, Message = "当前已是" + PowerDisplayName(target) + "（已回读确认）" };
            }

            int code = 135;
            if (target == PowerMode.Cool) code = 146;
            else if (target == PowerMode.Performance) code = 148;

            try {
                using (var svc = new ServiceController("LITSSVC")) {
                    if (svc.Status != ServiceControllerStatus.Running) {
                        return new ActionResult { Ok = false, Message = "LITSSVC 服务未运行，无法切换性能模式" };
                    }
                    svc.ExecuteCommand(code);
                }
                for (int i = 0; i < 20; i++) {
                    Thread.Sleep(100);
                    var check = GetPowerState();
                    if (check.Available && check.Mode == target) {
                        return new ActionResult { Ok = true, Message = "已切换至" + PowerDisplayName(target) + "（回读验证生效）" };
                    }
                }
                var after = GetPowerState();
                if (!after.Available && !string.IsNullOrEmpty(after.Error)) {
                    return new ActionResult { Ok = false, Message = "控制码已发送，但回读失败：" + after.Error };
                }
                return new ActionResult { Ok = false, Message = "控制码已发送，但回读仍为" + PowerDisplayName(after) };
            } catch (Exception ex) {
                return new ActionResult { Ok = false, Message = "切换失败：" + FormatExceptionMessage(ex) };
            }
        }

        public static BacklightState GetBacklightState() {
            try {
                uint capRaw = Native.SendEnergyIoctl(IOCTL_BACKLIGHT, BL_CMD_CAP, false);
                if ((capRaw & 0x01u) == 0) {
                    return new BacklightState {
                        Available = false,
                        Mode = BacklightMode.Unavailable,
                        CapRaw = capRaw,
                        Error = "当前硬件不支持键盘背光接口"
                    };
                }
                uint raw = Native.SendEnergyIoctl(IOCTL_BACKLIGHT, BL_CMD_STATUS, false);
                if ((raw & 0x01u) == 0) {
                    return new BacklightState {
                        Available = false,
                        Mode = BacklightMode.Unavailable,
                        CapRaw = capRaw,
                        Raw = raw,
                        Error = "键盘背光状态不可用"
                    };
                }
                uint lvl = (raw >> 1) & 0x03u;
                BacklightMode mode;
                switch (lvl) {
                    case 0: mode = BacklightMode.Off; break;
                    case 1: mode = BacklightMode.Low; break;
                    case 2: mode = BacklightMode.High; break;
                    case 3: mode = BacklightMode.Auto; break;
                    default: mode = BacklightMode.Unknown; break;
                }
                return new BacklightState {
                    Available = true,
                    Mode = mode,
                    AutoSupported = (capRaw & 0x04u) != 0,
                    CapRaw = capRaw,
                    Raw = raw
                };
            } catch (Exception ex) {
                return new BacklightState {
                    Available = false,
                    Mode = BacklightMode.Unavailable,
                    Error = FormatExceptionMessage(ex)
                };
            }
        }

        public static ActionResult SetBacklightMode(BacklightMode target) {
            if (target != BacklightMode.Off && target != BacklightMode.Low && target != BacklightMode.High && target != BacklightMode.Auto) {
                return new ActionResult { Ok = false, Message = "无效的目标键盘背光模式" };
            }
            var st = GetBacklightState();
            if (!st.Available) return new ActionResult { Ok = false, Message = st.Error ?? "键盘背光接口不可用" };
            if (target == BacklightMode.Auto && !st.AutoSupported) {
                return new ActionResult { Ok = false, Message = "当前硬件不支持键盘背光自动模式" };
            }
            if (st.Mode == target) {
                return new ActionResult { Ok = true, Message = "当前已是键盘背光" + BacklightDisplayName(target) + "（已回读确认）" };
            }

            uint cmd;
            if (target == BacklightMode.Off) cmd = BL_CMD_OFF;
            else if (target == BacklightMode.Low) cmd = BL_CMD_LOW;
            else if (target == BacklightMode.High) cmd = BL_CMD_HIGH;
            else cmd = BL_CMD_AUTO;

            try {
                Native.SendEnergyIoctl(IOCTL_BACKLIGHT, cmd, true);
                for (int i = 0; i < 12; i++) {
                    Thread.Sleep(50);
                    var check = GetBacklightState();
                    if (check.Available && check.Mode == target) {
                        return new ActionResult { Ok = true, Message = "已切换键盘背光至" + BacklightDisplayName(target) + "（回读验证生效）" };
                    }
                }
                var after = GetBacklightState();
                if (!after.Available && !string.IsNullOrEmpty(after.Error)) {
                    return new ActionResult { Ok = false, Message = "指令已发送，但回读失败：" + after.Error };
                }
                return new ActionResult { Ok = false, Message = "指令已发送，但固件回读仍为" + BacklightDisplayName(after.Mode) };
            } catch (Exception ex) {
                return new ActionResult { Ok = false, Message = "切换失败：" + FormatExceptionMessage(ex) };
            }
        }

        public static string ChargeDisplayName(ChargeMode mode) {
            if (mode == ChargeMode.Normal) return "普通模式";
            if (mode == ChargeMode.Conservation) return "养护模式";
            if (mode == ChargeMode.RapidCharge) return "快充模式";
            return "不可用";
        }

        public static string BacklightDisplayName(BacklightMode mode) {
            if (mode == BacklightMode.Off) return "关闭";
            if (mode == BacklightMode.Low) return "低亮";
            if (mode == BacklightMode.High) return "高亮";
            if (mode == BacklightMode.Auto) return "自动";
            if (mode == BacklightMode.Unknown) return "未知";
            return "不可用";
        }

        public static string PowerDisplayName(PowerMode mode) {
            if (mode == PowerMode.Cool) return "节能模式";
            if (mode == PowerMode.Auto) return "智能模式";
            if (mode == PowerMode.Performance) return "野兽模式";
            if (mode == PowerMode.Unknown) return "未知";
            return "不可用";
        }

        public static string PowerDisplayName(PowerState st) {
            if (st == null || !st.Available) return "不可用";
            if (st.Mode == PowerMode.Unknown) {
                return "未知 (" + st.RawAuto + "/" + st.RawCurrent + ")";
            }
            return PowerDisplayName(st.Mode);
        }

        internal static string FormatBatteryPercentText(BatteryChargeStatus status, PowerLineStatus line, float lifePercent) {
            string ac;
            switch (line) {
                case PowerLineStatus.Online:
                    ac = "接通电源";
                    break;
                case PowerLineStatus.Offline:
                    ac = "电池供电";
                    break;
                default:
                    ac = "电源状态未知";
                    break;
            }
            if (status == BatteryChargeStatus.Unknown) {
                return "电量未知 · " + ac;
            }
            if ((status & BatteryChargeStatus.NoSystemBattery) != 0) {
                return "无电池";
            }
            if (float.IsNaN(lifePercent) || lifePercent < 0f || lifePercent > 1f) {
                return "电量未知 · " + ac;
            }
            int pct = Math.Max(0, Math.Min(100, (int)Math.Round(lifePercent * 100.0)));
            return pct + "% · " + ac;
        }

        public static string BatteryPercentText() {
            try {
                var ps = SystemInformation.PowerStatus;
                return FormatBatteryPercentText(ps.BatteryChargeStatus, ps.PowerLineStatus, ps.BatteryLifePercent);
            } catch {
                return "";
            }
        }
    }

    class MainForm : Form {
        bool isBusy;
        readonly bool isDark;
        readonly double scale;
        readonly Color cBg, cCard, cBorder, cText, cMuted, cBtnBg, cBtnBorder, cAccent, cAccentFg, cGreen, cAmber, cRed;
        readonly Font fontTitle, fontVal, fontBtn, fontBtnAct, fontSmall;

        readonly Label lblChargeVal, lblBatSub, lblPowerVal, lblPowerSub, lblBacklightVal, lblBacklightSub, lblStatus;
        readonly ToolTip statusTip;
        readonly Button btnChargeNormal, btnChargeCons, btnChargeRapid;
        readonly Button btnPowerCool, btnPowerAuto, btnPowerPerf;
        readonly Button btnBlOff, btnBlLow, btnBlHigh, btnBlAuto;
        readonly Button btnRefresh;

        int Sc(int px) { return (int)Math.Round(px * scale); }

        static bool DetectDarkTheme() {
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false)) {
                    if (key != null) {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v != null && Convert.ToInt32(v) == 0) return true;
                    }
                }
            } catch { }
            return false;
        }

        public MainForm() {
            isDark = DetectDarkTheme();
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) {
                scale = g.DpiX / 96.0;
            }

            if (isDark) {
                cBg        = Color.FromArgb(32, 32, 32);
                cCard      = Color.FromArgb(43, 43, 43);
                cBorder    = Color.FromArgb(62, 62, 62);
                cText      = Color.FromArgb(245, 245, 245);
                cMuted     = Color.FromArgb(168, 168, 168);
                cBtnBg     = Color.FromArgb(52, 52, 52);
                cBtnBorder = Color.FromArgb(75, 75, 75);
                cAccent    = Color.FromArgb(76, 194, 255);
                cAccentFg  = Color.FromArgb(16, 20, 24);
                cGreen     = Color.FromArgb(108, 203, 95);
                cAmber     = Color.FromArgb(252, 210, 68);
                cRed       = Color.FromArgb(255, 118, 118);
            } else {
                cBg        = Color.FromArgb(243, 244, 246);
                cCard      = Color.FromArgb(255, 255, 255);
                cBorder    = Color.FromArgb(224, 226, 230);
                cText      = Color.FromArgb(24, 26, 30);
                cMuted     = Color.FromArgb(102, 108, 118);
                cBtnBg     = Color.FromArgb(248, 249, 251);
                cBtnBorder = Color.FromArgb(208, 212, 220);
                cAccent    = Color.FromArgb(0, 103, 192);
                cAccentFg  = Color.White;
                cGreen     = Color.FromArgb(16, 124, 16);
                cAmber     = Color.FromArgb(193, 120, 0);
                cRed       = Color.FromArgb(196, 43, 28);
            }

            fontTitle  = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            fontVal    = new Font("Microsoft YaHei UI", 12.0f, FontStyle.Bold);
            fontBtn    = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            fontBtnAct = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            fontSmall  = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);

            Text = "yoga-lite";
            ClientSize = new Size(Sc(478), Sc(412));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = cBg;
            ForeColor = cText;

            HandleCreated += (s, e) => {
                if (isDark) {
                    Native.ApplyDarkTitleBar(Handle);
                }
            };

            // 顶部状态卡片（3 列）
            var card = new Panel {
                Location = new Point(Sc(16), Sc(14)),
                Size = new Size(Sc(446), Sc(84)),
                BackColor = cCard
            };
            card.Paint += (s, e) => {
                using (var pen = new Pen(cBorder, 1f)) {
                    e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                    e.Graphics.DrawLine(pen, card.Width / 3, Sc(14), card.Width / 3, card.Height - Sc(14));
                    e.Graphics.DrawLine(pen, (card.Width * 2) / 3, Sc(14), (card.Width * 2) / 3, card.Height - Sc(14));
                }
            };
            Controls.Add(card);

            card.Controls.Add(new Label { Text = "充电模式", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(12), Sc(12)), Size = new Size(Sc(130), Sc(18)) });
            lblChargeVal = new Label { Text = "读取中...", Font = fontVal, ForeColor = cText, Location = new Point(Sc(12), Sc(32)), Size = new Size(Sc(130), Sc(26)) };
            card.Controls.Add(lblChargeVal);
            lblBatSub = new Label { Text = "", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(12), Sc(60)), Size = new Size(Sc(130), Sc(18)) };
            card.Controls.Add(lblBatSub);

            card.Controls.Add(new Label { Text = "性能模式 (Fn+Q)", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(160), Sc(12)), Size = new Size(Sc(130), Sc(18)) });
            lblPowerVal = new Label { Text = "读取中...", Font = fontVal, ForeColor = cText, Location = new Point(Sc(160), Sc(32)), Size = new Size(Sc(130), Sc(26)) };
            card.Controls.Add(lblPowerVal);
            lblPowerSub = new Label { Text = "LITSSVC 实时状态", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(160), Sc(60)), Size = new Size(Sc(130), Sc(18)) };
            card.Controls.Add(lblPowerSub);

            card.Controls.Add(new Label { Text = "键盘背光 (Fn+空格)", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(308), Sc(12)), Size = new Size(Sc(130), Sc(18)) });
            lblBacklightVal = new Label { Text = "读取中...", Font = fontVal, ForeColor = cText, Location = new Point(Sc(308), Sc(32)), Size = new Size(Sc(130), Sc(26)) };
            card.Controls.Add(lblBacklightVal);
            lblBacklightSub = new Label { Text = "EnergyDrv 实时状态", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(308), Sc(60)), Size = new Size(Sc(130), Sc(18)) };
            card.Controls.Add(lblBacklightSub);

            // 区块 1：电池充电模式
            Controls.Add(new Label { Text = "电池充电模式", Font = fontTitle, ForeColor = cText, Location = new Point(Sc(18), Sc(112)), Size = new Size(Sc(220), Sc(22)) });
            int btnW3 = Sc(142), btnH = Sc(40), gap = Sc(10);
            btnChargeNormal = MakeButton("普通模式", Sc(16), Sc(138), btnW3, btnH);
            btnChargeCons   = MakeButton("养护模式", Sc(16) + btnW3 + gap, Sc(138), btnW3, btnH);
            btnChargeRapid  = MakeButton("快充模式", Sc(16) + (btnW3 + gap) * 2, Sc(138), btnW3, btnH);
            Controls.AddRange(new Control[] { btnChargeNormal, btnChargeCons, btnChargeRapid });

            // 区块 2：性能模式 (Fn+Q)
            Controls.Add(new Label { Text = "性能模式 (Fn+Q)", Font = fontTitle, ForeColor = cText, Location = new Point(Sc(18), Sc(194)), Size = new Size(Sc(220), Sc(22)) });
            btnPowerCool = MakeButton("节能模式", Sc(16), Sc(220), btnW3, btnH);
            btnPowerAuto = MakeButton("智能模式", Sc(16) + btnW3 + gap, Sc(220), btnW3, btnH);
            btnPowerPerf = MakeButton("野兽模式", Sc(16) + (btnW3 + gap) * 2, Sc(220), btnW3, btnH);
            Controls.AddRange(new Control[] { btnPowerCool, btnPowerAuto, btnPowerPerf });

            // 区块 3：键盘背光 (Fn+空格)
            Controls.Add(new Label { Text = "键盘背光 (Fn+空格)", Font = fontTitle, ForeColor = cText, Location = new Point(Sc(18), Sc(276)), Size = new Size(Sc(220), Sc(22)) });
            int btnW4 = Sc(104);
            btnBlOff  = MakeButton("关闭", Sc(16), Sc(302), btnW4, btnH);
            btnBlLow  = MakeButton("低亮", Sc(16) + btnW4 + gap, Sc(302), btnW4, btnH);
            btnBlHigh = MakeButton("高亮", Sc(16) + (btnW4 + gap) * 2, Sc(302), btnW4, btnH);
            btnBlAuto = MakeButton("自动", Sc(16) + (btnW4 + gap) * 3, Sc(302), btnW4, btnH);
            Controls.AddRange(new Control[] { btnBlOff, btnBlLow, btnBlHigh, btnBlAuto });

            // 底部状态栏 + 刷新
            statusTip = new ToolTip();
            lblStatus = new Label {
                Text = "就绪 · 关闭窗口即彻底退出",
                Font = fontSmall,
                ForeColor = cMuted,
                Location = new Point(Sc(18), Sc(362)),
                Size = new Size(Sc(350), Sc(32)),
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(lblStatus);

            btnRefresh = MakeButton("刷新", Sc(378), Sc(360), Sc(84), Sc(34));
            Controls.Add(btnRefresh);

            SetAllButtonsEnabled(false);

            btnChargeNormal.Click += (s, e) => RunAction(() => Hardware.SetChargeMode(ChargeMode.Normal), "正在切换至普通模式并回读验证...");
            btnChargeCons.Click   += (s, e) => RunAction(() => Hardware.SetChargeMode(ChargeMode.Conservation), "正在切换至养护模式并回读验证...");
            btnChargeRapid.Click  += (s, e) => RunAction(() => Hardware.SetChargeMode(ChargeMode.RapidCharge), "正在切换至快充模式并回读验证...");

            btnPowerCool.Click += (s, e) => RunAction(() => Hardware.SetPowerMode(PowerMode.Cool), "正在切换至节能模式并回读验证...");
            btnPowerAuto.Click += (s, e) => RunAction(() => Hardware.SetPowerMode(PowerMode.Auto), "正在切换至智能模式并回读验证...");
            btnPowerPerf.Click += (s, e) => RunAction(() => Hardware.SetPowerMode(PowerMode.Performance), "正在切换至野兽模式并回读验证...");

            btnBlOff.Click  += (s, e) => RunAction(() => Hardware.SetBacklightMode(BacklightMode.Off),  "正在关闭键盘背光并回读验证...");
            btnBlLow.Click  += (s, e) => RunAction(() => Hardware.SetBacklightMode(BacklightMode.Low),  "正在切换键盘背光至低亮并回读验证...");
            btnBlHigh.Click += (s, e) => RunAction(() => Hardware.SetBacklightMode(BacklightMode.High), "正在切换键盘背光至高亮并回读验证...");
            btnBlAuto.Click += (s, e) => RunAction(() => Hardware.SetBacklightMode(BacklightMode.Auto), "正在切换键盘背光至自动并回读验证...");

            btnRefresh.Click += (s, e) => TriggerRefresh();
            Shown += (s, e) => TriggerRefresh();
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                if (fontTitle != null) fontTitle.Dispose();
                if (fontVal != null) fontVal.Dispose();
                if (fontBtn != null) fontBtn.Dispose();
                if (fontBtnAct != null) fontBtnAct.Dispose();
                if (fontSmall != null) fontSmall.Dispose();
                if (statusTip != null) statusTip.Dispose();
            }
            base.Dispose(disposing);
        }

        void SetStatus(string text, Color color) {
            lblStatus.Text = text;
            lblStatus.ForeColor = color;
            statusTip.SetToolTip(lblStatus, text);
        }

        void SetAllButtonsEnabled(bool enabled) {
            btnChargeNormal.Enabled = enabled;
            btnChargeCons.Enabled = enabled;
            btnChargeRapid.Enabled = enabled;
            btnPowerCool.Enabled = enabled;
            btnPowerAuto.Enabled = enabled;
            btnPowerPerf.Enabled = enabled;
            btnBlOff.Enabled = enabled;
            btnBlLow.Enabled = enabled;
            btnBlHigh.Enabled = enabled;
            btnBlAuto.Enabled = enabled;
            btnRefresh.Enabled = enabled;
        }

        Button MakeButton(string text, int x, int y, int w, int h) {
            var b = new Button {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = cBtnBg,
                ForeColor = cText,
                Font = fontBtn,
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = cBtnBorder;
            return b;
        }

        void StyleButton(Button b, bool active, Color activeColor) {
            if (active) {
                b.BackColor = activeColor;
                b.ForeColor = cAccentFg;
                b.FlatAppearance.BorderColor = activeColor;
                b.Font = fontBtnAct;
            } else {
                b.BackColor = cBtnBg;
                b.ForeColor = b.Enabled ? cText : cMuted;
                b.FlatAppearance.BorderColor = cBtnBorder;
                b.Font = fontBtn;
            }
        }

        void PostToUi(Action callback) {
            if (IsDisposed || !IsHandleCreated) return;
            try {
                BeginInvoke((MethodInvoker)delegate {
                    if (IsDisposed) return;
                    callback();
                });
            } catch (ObjectDisposedException) {
            } catch (InvalidOperationException) {
            }
        }

        void RunAction(Func<ActionResult> action, string pendingText) {
            if (isBusy) return;
            isBusy = true;
            UseWaitCursor = true;
            SetAllButtonsEnabled(false);
            SetStatus(pendingText, cMuted);

            ThreadPool.QueueUserWorkItem(delegate {
                ActionResult res;
                try {
                    res = action();
                } catch (Exception ex) {
                    res = new ActionResult { Ok = false, Message = "操作异常：" + Hardware.FormatExceptionMessage(ex) };
                }
                var cs = Hardware.GetChargeState();
                var ps = Hardware.GetPowerState();
                var bl = Hardware.GetBacklightState();
                var batText = Hardware.BatteryPercentText();
                PostToUi(delegate {
                    isBusy = false;
                    UseWaitCursor = false;
                    ApplyState(cs, ps, bl, batText, res.Message, res.Ok ? cGreen : cRed);
                });
            });
        }

        void TriggerRefresh() {
            if (isBusy) return;
            isBusy = true;
            UseWaitCursor = true;
            SetAllButtonsEnabled(false);
            SetStatus("正在读取硬件状态...", cMuted);

            ThreadPool.QueueUserWorkItem(delegate {
                var cs = Hardware.GetChargeState();
                var ps = Hardware.GetPowerState();
                var bl = Hardware.GetBacklightState();
                var batText = Hardware.BatteryPercentText();
                PostToUi(delegate {
                    isBusy = false;
                    UseWaitCursor = false;
                    ApplyState(cs, ps, bl, batText, null, cMuted);
                });
            });
        }

        void ApplyState(ChargeState cs, PowerState ps, BacklightState bl, string batText, string customMsg, Color customColor) {
            btnRefresh.Enabled = true;

            if (cs.Available) {
                lblChargeVal.Text = Hardware.ChargeDisplayName(cs.Mode);
                if (cs.Mode == ChargeMode.Conservation) lblChargeVal.ForeColor = cGreen;
                else if (cs.Mode == ChargeMode.RapidCharge) lblChargeVal.ForeColor = cAmber;
                else lblChargeVal.ForeColor = cText;

                btnChargeNormal.Enabled = true;
                btnChargeCons.Enabled = true;
                btnChargeRapid.Enabled = cs.RapidSupported;
            } else {
                lblChargeVal.Text = "读取失败";
                lblChargeVal.ForeColor = cRed;
                btnChargeNormal.Enabled = false;
                btnChargeCons.Enabled = false;
                btnChargeRapid.Enabled = false;
            }
            lblBatSub.Text = batText;

            StyleButton(btnChargeNormal, cs.Available && cs.Mode == ChargeMode.Normal, cAccent);
            StyleButton(btnChargeCons,   cs.Available && cs.Mode == ChargeMode.Conservation, cGreen);
            StyleButton(btnChargeRapid,  cs.Available && cs.Mode == ChargeMode.RapidCharge, cAmber);

            if (ps.Available) {
                lblPowerVal.Text = Hardware.PowerDisplayName(ps);
                if (ps.Mode == PowerMode.Cool) lblPowerVal.ForeColor = cGreen;
                else if (ps.Mode == PowerMode.Performance) lblPowerVal.ForeColor = cRed;
                else if (ps.Mode == PowerMode.Unknown) lblPowerVal.ForeColor = cAmber;
                else lblPowerVal.ForeColor = cAccent;
                lblPowerSub.Text = "LITSSVC 实时状态";

                btnPowerCool.Enabled = ps.CapCool;
                btnPowerAuto.Enabled = ps.CapAuto;
                btnPowerPerf.Enabled = ps.CapPerformance;
            } else {
                lblPowerVal.Text = "不可用";
                lblPowerVal.ForeColor = cRed;
                lblPowerSub.Text = "LITSSVC 不可用";
                btnPowerCool.Enabled = false;
                btnPowerAuto.Enabled = false;
                btnPowerPerf.Enabled = false;
            }

            StyleButton(btnPowerCool, ps.Available && ps.Mode == PowerMode.Cool, cGreen);
            StyleButton(btnPowerAuto, ps.Available && ps.Mode == PowerMode.Auto, cAccent);
            StyleButton(btnPowerPerf, ps.Available && ps.Mode == PowerMode.Performance, cRed);

            if (bl.Available) {
                lblBacklightVal.Text = Hardware.BacklightDisplayName(bl.Mode);
                if (bl.Mode == BacklightMode.Auto) lblBacklightVal.ForeColor = cGreen;
                else if (bl.Mode == BacklightMode.Low || bl.Mode == BacklightMode.High || bl.Mode == BacklightMode.Unknown) lblBacklightVal.ForeColor = cAmber;
                else lblBacklightVal.ForeColor = cText;
                lblBacklightSub.Text = "EnergyDrv 实时状态";

                btnBlOff.Enabled = true;
                btnBlLow.Enabled = true;
                btnBlHigh.Enabled = true;
                btnBlAuto.Enabled = bl.AutoSupported;
            } else {
                lblBacklightVal.Text = "不可用";
                lblBacklightVal.ForeColor = cRed;
                lblBacklightSub.Text = "背光接口不可用";
                btnBlOff.Enabled = false;
                btnBlLow.Enabled = false;
                btnBlHigh.Enabled = false;
                btnBlAuto.Enabled = false;
            }

            StyleButton(btnBlOff,  bl.Available && bl.Mode == BacklightMode.Off,  cAccent);
            StyleButton(btnBlLow,  bl.Available && bl.Mode == BacklightMode.Low,  cAmber);
            StyleButton(btnBlHigh, bl.Available && bl.Mode == BacklightMode.High, cAmber);
            StyleButton(btnBlAuto, bl.Available && bl.Mode == BacklightMode.Auto, cGreen);

            if (!string.IsNullOrEmpty(customMsg)) {
                SetStatus(customMsg, customColor);
            } else if (!cs.Available && !string.IsNullOrEmpty(cs.Error)) {
                SetStatus(cs.Error, cRed);
            } else if (!ps.Available && !string.IsNullOrEmpty(ps.Error)) {
                SetStatus(ps.Error, cAmber);
            } else if (!bl.Available && !string.IsNullOrEmpty(bl.Error)) {
                SetStatus(bl.Error, cAmber);
            } else {
                SetStatus("已刷新 (" + DateTime.Now.ToString("HH:mm:ss") + ") · 关闭窗口即彻底退出", cMuted);
            }
        }
    }

    static class Program {
        [STAThread]
        static void Main() {
            try {
                Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            } catch (Exception ex) {
                MessageBox.Show(ex.ToString(), "yoga-lite 启动异常", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
