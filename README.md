# yoga-lite

极简、零后台驻留、免管理员权限的 Lenovo Yoga / IdeaPad 电池充电模式、性能模式（Fn+Q）与键盘背光（Fn+空格）控制小工具。

专为卸载联想电脑管家、不想后台常驻 Lenovo Vantage，但仍需随时切换**电池养护 / 快充**、**性能档位**与**键盘背光**的 Windows 用户打造。使用 Windows 系统自带的 .NET Framework 4.x 编译器直接编译为单个轻量原生 `.exe`（约 28 KB），零第三方依赖，随用随开，关闭窗口即彻底退出。

## 核心功能

- **电池充电模式切换**：支持 `普通模式` / `养护模式 (Conservation)` / `快充模式 (Rapid Charge)`，自动识别硬件快充能力位，跨模式切换时自动遵循固件互斥状态机。
- **性能模式切换（Fn+Q）**：支持 `节能模式` / `智能模式` / `野兽模式`，实时读取当前 `Fn+Q` 档位与机型能力位。
- **键盘背光切换（Fn+空格）**：支持 `关闭` / `低亮` / `高亮` / `自动`，自动识别硬件自动背光能力位并实时回读状态。
- **自动回读验证**：每次点击切换后自动轮询底层硬件/服务状态，并在底部状态栏反馈是否真正生效。
- **原生轻量体验**：
  - 高 DPI 缩放适配 + 自动跟随 Windows 亮/暗色主题与暗色标题栏
  - 双击即开、无黑框、免管理员权限
  - 零后台服务、零托盘常驻、零开机自启、零遥测、不改注册表自启项

## 实测机型与前置条件

| 项目 | 实测环境 |
| --- | --- |
| 机型 | Lenovo Yoga Pro 7 14IRH8（MTM: `82Y7`，i9-13900H） |
| BIOS | `LWCN26WW` |
| 系统 | Windows 11 Pro 26H2（Build 26300） |
| 所需系统驱动/服务 | 联想底层驱动 `ACPI\VPC2004`（`\\.\EnergyDrv`）与 `LITSSVC`（Lenovo Notebook ITS Service） |

> 提示：使用前请确保 Lenovo Vantage 未在后台运行，以免与底层状态产生冲突。ThinkPad 与 Legion/LOQ（走 `LENOVO_GAMEZONE_DATA` WMI）不适用本工具，Legion 用户请使用 Lenovo Legion Toolkit。

## 快速使用与编译

### 方式一：直接下载预编译版本（推荐）

前往 GitHub [Releases](https://github.com/Suhoiyis/yoga-lite/releases) 下载最新 `yoga-lite.exe`（由 GitHub Actions 在 `windows-latest` 上基于源码自动编译并附带 `SHA256SUMS.txt` 校验文件），双击即用，无需安装任何运行库。

### 方式二：本地一键编译

无需安装 Visual Studio 或 .NET SDK，直接利用 Windows 内置的 `csc.exe` 即可一键构建：

1. 克隆或下载本仓库。
2. 双击运行 `build-exe.bat`，脚本会自动调用 `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（若不存在则回退至 32 位 `Framework` 目录）编译生成原生单文件 `yoga-lite.exe` 并立即启动。
3. 编译完成后，日常只需双击 `yoga-lite.exe`（可右键固定到任务栏或发送到桌面快捷方式）。

### 其他机型只读探测

如果你想在另一台 Yoga / IdeaPad 机型上确认接口兼容性，可以先双击 `run-probe.bat`（执行纯只读脚本 `probe.ps1`，不会向硬件写入任何数据），查看生成的 `probe_result.txt` 中 `\\.\EnergyDrv`（充电模式 `0x831020F8` 与键盘背光 `0x83102144`）以及 `LITSSVC\LNBITS\IC\MMC` 的输出。

## 技术原理

- **语言与界面**：C#（.NET Framework 4.x）+ Windows Forms（WinForms / GDI+）+ `user32.dll` DPI 感知 + `dwmapi.dll` Win11 暗色标题栏。
- **电池充电模式（`\\.\EnergyDrv`）**：通过 `CreateFile` / `DeviceIoControl` 发送 IOCTL `0x831020F8`。
  - 读取：输入 `0xFF`，`bit 5 (0x20)` = 养护模式，`bit 2 (0x04)` = 快充模式，`bit 17 (0x20000)` = 快充硬件能力位。
  - 写入：`0x03`（进入养护）、`0x05`（退出养护）、`0x07`（开启快充）、`0x08`（关闭快充）。
  - 状态镜像：切换或确认成功后，若 `HKCU\Software\Lenovo\VantageService\AddinData\IdeaNotebookAddin` 键已存在，会顺带更新其 `BatteryChargeMode` 值（`Normal` / `Storage` / `Quick`），以与 Vantage 本地缓存状态保持一致（不会创建该键，也不涉及开机自启项）。
- **键盘背光（`\\.\EnergyDrv`）**：通过 `CreateFile` / `DeviceIoControl` 发送 IOCTL `0x83102144`。
  - 能力查询：输入 `0x01`，`bit 0 (0x01)` = 支持键盘背光，`bit 2 (0x04)` = 支持自动背光档位。
  - 状态查询：输入 `0x32`，`(raw >> 1) & 0x03` 分别对应 `0`（关闭）、`1`（低亮）、`2`（高亮）、`3`（自动）。
  - 写入控制码：`0x00033`（关闭）、`0x10033`（低亮）、`0x20033`（高亮）、`0x30033`（自动）。
- **性能模式（`LITSSVC`）**：
  - 读取：只读注册表 `HKLM\SYSTEM\CurrentControlSet\Services\LITSSVC\LNBITS\IC\MMC`（`AutomaticModeSetting`、`CurrentSetting`、`Capability`）。
  - 写入：由于 `LITSSVC` 默认 SDDL 向普通用户开放 `SERVICE_USER_DEFINED_CONTROL (DC)` 权限，通过 `ServiceController("LITSSVC").ExecuteCommand(...)` 免提权发送控制码：`146`（节能）、`135`（智能）、`148`（野兽）。

## 致谢与参考

底层协议常量与状态机逻辑参考了以下开源项目：

- [sahidhh/lenovo-battery-tray](https://github.com/sahidhh/lenovo-battery-tray)（MIT）
- [dantmnf/OpenLenovoSettings](https://github.com/dantmnf/OpenLenovoSettings)（MIT）
- [wpresident/glim-lenovo-keyboard-backlight](https://github.com/wpresident/glim-lenovo-keyboard-backlight)（键盘背光 IOCTL `0x83102144` 参考）
- [BartoszCichecki/LenovoLegionToolkit](https://github.com/BartoszCichecki/LenovoLegionToolkit)（行为参考）
- Linux Kernel `drivers/platform/x86/lenovo/ideapad-laptop.c`

## License

[MIT](LICENSE)
