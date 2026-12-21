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
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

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

        static SafeFileHandle OpenEnergyDrv() {
            return CreateFile(@"\\.\EnergyDrv", 3, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        }

        public static int TryOpenEnergyDrv() {
            using (var h = OpenEnergyDrv()) {
                return h.IsInvalid ? Marshal.GetLastWin32Error() : 0;
            }
        }

        public static uint SendEnergyIoctl(uint ioctlCode, uint inputValue) {
            using (var h = OpenEnergyDrv()) {
                if (h.IsInvalid) {
                    throw new Exception("无法打开 \\\\.\\EnergyDrv (Win32 Error " + Marshal.GetLastWin32Error() + ")");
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

    class ChargeState {
        public bool Available;
        public string Mode; // Normal, Conservation, RapidCharge, Unavailable
        public bool RapidSupported;
        public uint Raw;
        public string Error;
    }

    class PowerState {
        public bool Available;
        public string Mode; // Cool, Auto, Performance, Unknown(n), Unavailable
        public bool CapCool;
        public bool CapAuto;
        public bool CapPerformance;
    }

    class ActionResult {
        public bool Ok;
        public string Message;
    }

    static class Hardware {
        const uint IOCTL_CHARGE_MODE = 0x831020F8u;
        const string VantageRegSubKey = @"Software\Lenovo\VantageService\AddinData\IdeaNotebookAddin";
        const string PowerRegSubKey = @"SYSTEM\CurrentControlSet\Services\LITSSVC\LNBITS\IC\MMC";

        public static ChargeState GetChargeState() {
            int err = Native.TryOpenEnergyDrv();
            if (err != 0) {
                return new ChargeState { Available = false, Mode = "Unavailable", Error = "EnergyDrv 不可用 (错误码 " + err + ")" };
            }
            try {
                uint raw = Native.SendEnergyIoctl(IOCTL_CHARGE_MODE, 0xFFu);
                string mode = "Normal";
                if ((raw & 0x20u) != 0) mode = "Conservation";
                else if ((raw & 0x04u) != 0) mode = "RapidCharge";
                return new ChargeState {
                    Available = true,
                    Mode = mode,
                    RapidSupported = (raw & 0x20000u) != 0,
                    Raw = raw
                };
            } catch (Exception ex) {
                return new ChargeState { Available = false, Mode = "Unavailable", Error = ex.Message };
            }
        }

        static void SyncVantageMirror(string target) {
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(VantageRegSubKey, true)) {
                    if (key != null) {
                        string val = "Normal";
                        if (target == "Conservation") val = "Storage";
                        else if (target == "RapidCharge") val = "Quick";
                        key.SetValue("BatteryChargeMode", val, RegistryValueKind.String);
                    }
                }
            } catch { }
        }

        public static ActionResult SetChargeMode(string target) {
            var st = GetChargeState();
            if (!st.Available) return new ActionResult { Ok = false, Message = st.Error };
            if (target == "RapidCharge" && !st.RapidSupported) return new ActionResult { Ok = false, Message = "当前硬件不支持快充模式" };
            if (st.Mode == target) {
                SyncVantageMirror(target);
                return new ActionResult { Ok = true, Message = "当前已是该充电模式（已回读确认）" };
            }

            uint[] codes;
            if (target == "Conservation") {
                codes = (st.Mode == "RapidCharge") ? new uint[] { 0x8u, 0x3u } : new uint[] { 0x3u };
            } else if (target == "Normal") {
                codes = (st.Mode == "Conservation") ? new uint[] { 0x5u } : new uint[] { 0x8u };
            } else {
                codes = (st.Mode == "Conservation") ? new uint[] { 0x5u, 0x7u } : new uint[] { 0x7u };
            }

            try {
                for (int i = 0; i < codes.Length; i++) {
                    Native.SendEnergyIoctl(IOCTL_CHARGE_MODE, codes[i]);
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
                return new ActionResult { Ok = false, Message = "指令已发送，但固件回读仍为" + ChargeDisplayName(after.Mode) };
            } catch (Exception ex) {
                return new ActionResult { Ok = false, Message = "切换失败：" + ex.Message };
            }
        }

        public static PowerState GetPowerState() {
            try {
                using (var key = Registry.LocalMachine.OpenSubKey(PowerRegSubKey, false)) {
                    if (key == null) return new PowerState { Available = false, Mode = "Unavailable" };
                    object curObj = key.GetValue("CurrentSetting");
                    object autoObj = key.GetValue("AutomaticModeSetting");
                    object capObj = key.GetValue("Capability");
                    if (curObj == null || autoObj == null || capObj == null) {
                        return new PowerState { Available = false, Mode = "Unavailable" };
                    }
                    int cur = Convert.ToInt32(curObj);
                    int auto = Convert.ToInt32(autoObj);
                    int cap = Convert.ToInt32(capObj);

                    string mode;
                    if (auto == 2) mode = "Auto";
                    else if (auto == 1 && cur == 1) mode = "Cool";
                    else if (auto == 1 && cur == 3) mode = "Performance";
                    else mode = "Unknown(" + cur + ")";

                    return new PowerState {
                        Available = true,
                        Mode = mode,
                        CapAuto = (cap & 1) == 0,
                        CapCool = (cap & 2) != 0,
                        CapPerformance = (cap & 8) != 0
                    };
                }
            } catch {
                return new PowerState { Available = false, Mode = "Unavailable" };
            }
        }

        public static ActionResult SetPowerMode(string target) {
            var st = GetPowerState();
            if (!st.Available) return new ActionResult { Ok = false, Message = "未检测到 LITSSVC 性能模式接口" };
            if ((target == "Cool" && !st.CapCool) || (target == "Auto" && !st.CapAuto) || (target == "Performance" && !st.CapPerformance)) {
                return new ActionResult { Ok = false, Message = "本机不支持该性能档位" };
            }
            if (st.Mode == target) {
                return new ActionResult { Ok = true, Message = "当前已是" + PowerDisplayName(target) + "（已回读确认）" };
            }

            int code = 135;
            if (target == "Cool") code = 146;
            else if (target == "Performance") code = 148;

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
                return new ActionResult { Ok = false, Message = "控制码已发送，但回读仍为" + PowerDisplayName(after.Mode) };
            } catch (Exception ex) {
                return new ActionResult { Ok = false, Message = "切换失败：" + ex.Message };
            }
        }

        public static string ChargeDisplayName(string mode) {
            if (mode == "Normal") return "普通模式";
            if (mode == "Conservation") return "养护模式";
            if (mode == "RapidCharge") return "快充模式";
            return "不可用";
        }

        public static string PowerDisplayName(string mode) {
            if (mode == "Cool") return "节能模式";
            if (mode == "Auto") return "智能模式";
            if (mode == "Performance") return "野兽模式";
            if (mode != null && mode.StartsWith("Unknown")) return "未知 (" + mode + ")";
            return "不可用";
        }

        public static string BatteryPercentText() {
            try {
                var ps = SystemInformation.PowerStatus;
                int pct = (int)Math.Round(ps.BatteryLifePercent * 100.0);
                string ac = (ps.PowerLineStatus == PowerLineStatus.Online) ? "接通电源" : "电池供电";
                return pct + "% · " + ac;
            } catch {
                return "";
            }
        }
    }

    class MainForm : Form {
        readonly bool isDark;
        readonly double scale;
        readonly Color cBg, cCard, cBorder, cText, cMuted, cBtnBg, cBtnBorder, cAccent, cAccentFg, cGreen, cAmber, cRed;
        readonly Font fontTitle, fontVal, fontBtn, fontBtnAct, fontSmall;

        readonly Label lblChargeVal, lblBatSub, lblPowerVal, lblStatus;
        readonly Button btnChargeNormal, btnChargeCons, btnChargeRapid;
        readonly Button btnPowerCool, btnPowerAuto, btnPowerPerf;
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
            ClientSize = new Size(Sc(420), Sc(336));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = cBg;
            ForeColor = cText;

            HandleCreated += (s, e) => {
                if (isDark) {
                    int v = 1;
                    Native.DwmSetWindowAttribute(Handle, 20, ref v, 4);
                }
            };

            // 顶部状态卡片
            var card = new Panel {
                Location = new Point(Sc(16), Sc(14)),
                Size = new Size(Sc(388), Sc(84)),
                BackColor = cCard
            };
            card.Paint += (s, e) => {
                using (var pen = new Pen(cBorder, 1f)) {
                    e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                    e.Graphics.DrawLine(pen, card.Width / 2, Sc(14), card.Width / 2, card.Height - Sc(14));
                }
            };
            Controls.Add(card);

            card.Controls.Add(new Label { Text = "当前充电模式", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(16), Sc(12)), Size = new Size(Sc(164), Sc(18)) });
            lblChargeVal = new Label { Text = "读取中...", Font = fontVal, ForeColor = cText, Location = new Point(Sc(16), Sc(32)), Size = new Size(Sc(164), Sc(26)) };
            card.Controls.Add(lblChargeVal);
            lblBatSub = new Label { Text = "", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(16), Sc(60)), Size = new Size(Sc(168), Sc(18)) };
            card.Controls.Add(lblBatSub);

            card.Controls.Add(new Label { Text = "当前性能模式 (Fn+Q)", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(210), Sc(12)), Size = new Size(Sc(164), Sc(18)) });
            lblPowerVal = new Label { Text = "读取中...", Font = fontVal, ForeColor = cText, Location = new Point(Sc(210), Sc(32)), Size = new Size(Sc(164), Sc(26)) };
            card.Controls.Add(lblPowerVal);
            card.Controls.Add(new Label { Text = "LITSSVC 实时状态", Font = fontSmall, ForeColor = cMuted, Location = new Point(Sc(210), Sc(60)), Size = new Size(Sc(164), Sc(18)) });

            // 区块 1：电池充电模式
            Controls.Add(new Label { Text = "电池充电模式", Font = fontTitle, ForeColor = cText, Location = new Point(Sc(18), Sc(112)), Size = new Size(Sc(200), Sc(22)) });
            int btnW = Sc(122), btnH = Sc(40), gap = Sc(11);
            btnChargeNormal = MakeButton("普通模式", Sc(16), Sc(138), btnW, btnH);
            btnChargeCons   = MakeButton("养护模式", Sc(16) + btnW + gap, Sc(138), btnW, btnH);
            btnChargeRapid  = MakeButton("快充模式", Sc(16) + (btnW + gap) * 2, Sc(138), btnW, btnH);
            Controls.AddRange(new Control[] { btnChargeNormal, btnChargeCons, btnChargeRapid });

            // 区块 2：性能模式 (Fn+Q)
            Controls.Add(new Label { Text = "性能模式 (Fn+Q)", Font = fontTitle, ForeColor = cText, Location = new Point(Sc(18), Sc(196)), Size = new Size(Sc(200), Sc(22)) });
            btnPowerCool = MakeButton("节能模式", Sc(16), Sc(222), btnW, btnH);
            btnPowerAuto = MakeButton("智能模式", Sc(16) + btnW + gap, Sc(222), btnW, btnH);
            btnPowerPerf = MakeButton("野兽模式", Sc(16) + (btnW + gap) * 2, Sc(222), btnW, btnH);
            Controls.AddRange(new Control[] { btnPowerCool, btnPowerAuto, btnPowerPerf });

            // 底部状态栏 + 刷新
            lblStatus = new Label {
                Text = "就绪 · 关闭窗口即彻底退出",
                Font = fontSmall,
                ForeColor = cMuted,
                Location = new Point(Sc(18), Sc(286)),
                Size = new Size(Sc(294), Sc(32)),
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(lblStatus);

            btnRefresh = MakeButton("刷新", Sc(320), Sc(284), Sc(84), Sc(34));
            Controls.Add(btnRefresh);

            btnChargeNormal.Click += (s, e) => RunAction(() => Hardware.SetChargeMode("Normal"), "正在切换至普通模式并回读验证...");
            btnChargeCons.Click   += (s, e) => RunAction(() => Hardware.SetChargeMode("Conservation"), "正在切换至养护模式并回读验证...");
            btnChargeRapid.Click  += (s, e) => RunAction(() => Hardware.SetChargeMode("RapidCharge"), "正在切换至快充模式并回读验证...");

            btnPowerCool.Click += (s, e) => RunAction(() => Hardware.SetPowerMode("Cool"), "正在切换至节能模式并回读验证...");
            btnPowerAuto.Click += (s, e) => RunAction(() => Hardware.SetPowerMode("Auto"), "正在切换至智能模式并回读验证...");
            btnPowerPerf.Click += (s, e) => RunAction(() => Hardware.SetPowerMode("Performance"), "正在切换至野兽模式并回读验证...");

            btnRefresh.Click += (s, e) => RefreshAll(null, cMuted);
            Shown += (s, e) => RefreshAll(null, cMuted);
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

        void RunAction(Func<ActionResult> action, string pendingText) {
            UseWaitCursor = true;
            lblStatus.Text = pendingText;
            lblStatus.ForeColor = cMuted;
            Application.DoEvents();
            try {
                var res = action();
                RefreshAll(res.Message, res.Ok ? cGreen : cRed);
            } finally {
                UseWaitCursor = false;
            }
        }

        void RefreshAll(string customMsg, Color customColor) {
            var cs = Hardware.GetChargeState();
            var ps = Hardware.GetPowerState();

            if (cs.Available) {
                lblChargeVal.Text = Hardware.ChargeDisplayName(cs.Mode);
                if (cs.Mode == "Conservation") lblChargeVal.ForeColor = cGreen;
                else if (cs.Mode == "RapidCharge") lblChargeVal.ForeColor = cAmber;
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
            lblBatSub.Text = Hardware.BatteryPercentText();

            StyleButton(btnChargeNormal, cs.Available && cs.Mode == "Normal", cAccent);
            StyleButton(btnChargeCons,   cs.Available && cs.Mode == "Conservation", cGreen);
            StyleButton(btnChargeRapid,  cs.Available && cs.Mode == "RapidCharge", cAmber);

            if (ps.Available) {
                lblPowerVal.Text = Hardware.PowerDisplayName(ps.Mode);
                if (ps.Mode == "Cool") lblPowerVal.ForeColor = cGreen;
                else if (ps.Mode == "Performance") lblPowerVal.ForeColor = cRed;
                else lblPowerVal.ForeColor = cAccent;

                btnPowerCool.Enabled = ps.CapCool;
                btnPowerAuto.Enabled = ps.CapAuto;
                btnPowerPerf.Enabled = ps.CapPerformance;
            } else {
                lblPowerVal.Text = "不可用";
                lblPowerVal.ForeColor = cRed;
                btnPowerCool.Enabled = false;
                btnPowerAuto.Enabled = false;
                btnPowerPerf.Enabled = false;
            }

            StyleButton(btnPowerCool, ps.Available && ps.Mode == "Cool", cGreen);
            StyleButton(btnPowerAuto, ps.Available && ps.Mode == "Auto", cAccent);
            StyleButton(btnPowerPerf, ps.Available && ps.Mode == "Performance", cRed);

            if (!string.IsNullOrEmpty(customMsg)) {
                lblStatus.Text = customMsg;
                lblStatus.ForeColor = customColor;
            } else {
                lblStatus.Text = "已刷新 (" + DateTime.Now.ToString("HH:mm:ss") + ") · 关闭窗口即彻底退出";
                lblStatus.ForeColor = cMuted;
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
