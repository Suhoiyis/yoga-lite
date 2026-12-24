# yoga-lite

轻量、零后台驻留、免管理员权限的联想笔记本电池充电模式、性能模式（Fn+Q）与键盘背光（Fn+空格）控制小工具（个人自用开源项目）。

[![Build and Release](https://github.com/Suhoiyis/yoga-lite/actions/workflows/release.yml/badge.svg)](https://github.com/Suhoiyis/yoga-lite/actions/workflows/release.yml)
[![Latest Release](https://img.shields.io/github/v/release/Suhoiyis/yoga-lite)](https://github.com/Suhoiyis/yoga-lite/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)](#实测环境与兼容性)
[![License](https://img.shields.io/github/license/Suhoiyis/yoga-lite)](LICENSE)

> [!WARNING]
> 本项目**仅在作者个人的一台 Lenovo Yoga Pro 7 14IRH8（MTM: `82Y7`，BIOS `LWCN26WW`）上实测通过**，不保证适用于其他 Yoga、IdeaPad、小新或 ThinkBook 机型，也不保证兼容其他 BIOS / 驱动版本。在任何未验证机型上使用前，建议先运行纯只读的 `run-probe.bat`（`probe.ps1`）确认接口兼容性。

## 项目背景

卸载联想电脑管家或不想后台常驻 Lenovo Vantage 后，通常仍需要快速切换电池养护 / 快充、`Fn+Q` 性能档位以及 `Fn+空格` 键盘背光。`yoga-lite` 将这三项高频控制收敛为一个约 28 KB 的单文件原生 Windows 程序：随用随开、零第三方依赖、不驻留托盘、不安装后台服务、不写入开机自启，关闭窗口即彻底退出。

## 功能特性

- **电池充电模式**：支持 `普通` / `养护 (Conservation)` / `快充 (Rapid Charge)` 切换，自动读取快充硬件能力位；跨模式切换时遵循固件互斥顺序并等待中间态生效。
- **性能模式（Fn+Q）**：支持 `节能` / `智能` / `野兽` 切换，自动校验 `LITSSVC` 运行状态与机型能力位。
- **键盘背光（Fn+空格）**：支持 `关闭` / `低亮` / `高亮` / `自动` 切换，自动检测背光接口与自动档位能力位。
- **异步执行与回读验证**：所有底层读写在后台线程执行，操作期间禁用按钮以防重入；切换完成后自动轮询硬件或服务状态确认是否生效，并在状态栏反馈（鼠标悬停可查看完整信息）。
- **原生轻量体验**：基于 Windows 内置 `.NET Framework 4.x` 编译器（`csc.exe`）直接从单文件源码编译；支持高 DPI 缩放、跟随 Windows 亮/暗色主题与暗色标题栏。

## 实测环境与兼容性

目前**唯一完整实测**的环境如下：

| 项目 | 实测环境 |
| --- | --- |
| 机型 | Lenovo Yoga Pro 7 14IRH8（MTM: `82Y7`，i9-13900H） |
| BIOS | `LWCN26WW` |
| 操作系统 | Windows 11 Pro 26H2（Build 26300） |
| 依赖驱动与服务 | `ACPI\VPC2004`（`\\.\EnergyDrv`）与 `LITSSVC`（Lenovo Notebook ITS Service） |

**兼容性边界：**

- **已验证**：仅上表中的单台设备。
- **未验证**：其他 Yoga / IdeaPad / 小新 / ThinkBook 机型。理论上使用相同 `EnergyDrv` 与 `LITSSVC` 接口的机型可能可用，但尚未实测；欢迎通过 Issue 提交 `probe_result.txt` 反馈结果。
- **不适用**：ThinkPad 系列，以及使用 `LENOVO_GAMEZONE_DATA` WMI 接口的 Legion / LOQ 系列（Legion 用户建议使用 [Lenovo Legion Toolkit](https://github.com/BartoszCichecki/LenovoLegionToolkit)）。

## 快速开始

### 方式一：直接下载预编译版本

前往 [GitHub Releases](https://github.com/Suhoiyis/yoga-lite/releases) 下载最新的 `yoga-lite.exe` 与 `SHA256SUMS.txt`（由 GitHub Actions 在 `windows-latest` 上基于源码自动编译），双击即可运行。

如需校验文件完整性，可在 PowerShell 中执行：

```powershell
Get-FileHash .\yoga-lite.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

### 方式二：本地从源码编译

无需安装 Visual Studio 或 .NET SDK，直接利用 Windows 内置的 `csc.exe` 编译即可（源码仅一个文件，便于自行审阅）：

1. 克隆或下载本仓库。
2. 双击运行 `build-exe.bat`，脚本会自动调用 `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（若不存在则回退至 32 位 `Framework` 目录）编译生成 `yoga-lite.exe` 并立即启动。
3. 编译完成后，日常只需双击 `yoga-lite.exe`。

### 在其他机型上先做只读探测

双击运行 `run-probe.bat`（执行纯只读脚本 `probe.ps1`，不会向硬件、注册表或服务写入任何数据），查看同目录生成的 `probe_result.txt`：

- `\\.\EnergyDrv` 对 IOCTL `0x831020F8`（充电模式）与 `0x83102144`（键盘背光）的返回结果。
- `HKLM\SYSTEM\CurrentControlSet\Services\LITSSVC\LNBITS\IC\MMC` 注册表项与 `LITSSVC` 服务权限。

## 技术原理

| 模块 | 实现方式 | 协议 / 接口说明 |
| --- | --- | --- |
| 界面与运行时 | C#（.NET Framework 4.x）+ WinForms / GDI+ | `user32.dll` `SetProcessDPIAware`、`dwmapi.dll` `DwmSetWindowAttribute`（属性 `20`，旧版 Win10 回退属性 `19`） |
| 电池充电模式 | `\\.\EnergyDrv`（`CreateFile` / `DeviceIoControl`） | IOCTL `0x831020F8`：读 `0xFF`（`bit 5` = 养护、`bit 2` = 快充、`bit 17` = 快充能力位）；写 `0x03` / `0x05` / `0x07` / `0x08` |
| 键盘背光 | `\\.\EnergyDrv`（`CreateFile` / `DeviceIoControl`） | IOCTL `0x83102144`：能力 `0x01`（`bit 0` = 支持、`bit 2` = 支持自动）；状态 `0x32`（`(raw >> 1) & 0x03` → `0/1/2/3`）；写 `0x00033` / `0x10033` / `0x20033` / `0x30033` |
| 性能模式 | `LITSSVC` 注册表 + 服务控制码 | 读取 `HKLM\SYSTEM\CurrentControlSet\Services\LITSSVC\LNBITS\IC\MMC`；通过 `ServiceController("LITSSVC").ExecuteCommand(...)` 发送 `146`（节能）/ `135`（智能）/ `148`（野兽） |

> 补充说明：在切换或确认充电模式成功后，若 `HKCU\Software\Lenovo\VantageService\AddinData\IdeaNotebookAddin` 键**已存在**，程序会同步更新其 `BatteryChargeMode` 字符串值（`Normal` / `Storage` / `Quick`），以保持本地缓存状态一致；不会主动创建该键，也不修改任何开机自启项。

## 仓库结构

| 文件 | 说明 |
| --- | --- |
| `yoga-lite.cs` | 完整应用源码（单文件，含 Win32 互操作、状态机与 WinForms 界面） |
| `build-exe.bat` | 调用系统内置 `csc.exe` 一键编译并启动 `yoga-lite.exe` |
| `probe.ps1` | 严格只读的硬件/服务接口探测脚本 |
| `run-probe.bat` | 启动 `probe.ps1` 并保存 `probe_result.txt` |
| `.github/workflows/release.yml` | 推送 `v*` 标签时自动编译、语法检查、生成校验文件并发布 Release |
| `LICENSE` | MIT 开源协议 |

## 常见问题

- **Windows SmartScreen 或杀软拦截提示**：预编译的 `yoga-lite.exe` 为未签名的单文件原生程序，部分安全软件可能误报。若介意，可直接审阅 `yoga-lite.cs` 并使用 `build-exe.bat` 本地编译。
- **能否与 Lenovo Vantage 同时运行**：不建议。两者会操作相同的底层驱动与服务状态，建议退出 Vantage 后台后再使用。
- **性能模式显示「不可用」**：通常表示 `LITSSVC` 服务已停止/禁用，或当前机型未使用 `LITSSVC\LNBITS\IC\MMC` 接口，可先用 `run-probe.bat` 核查。

## 免责声明

- 本项目为个人独立开发的非官方开源工具，与联想（Lenovo）没有任何关联。
- 本工具会直接向底层 ACPI 驱动（`\\.\EnergyDrv`）与系统服务（`LITSSVC`）发送控制指令，且**仅在作者个人单台设备上完成实测**。
- 本软件按 [MIT License](LICENSE) 以「现状（AS-IS）」提供，不附带任何明示或暗示的担保。在未验证机型、不同 BIOS 或驱动版本上运行可能无效或导致不可预期行为，请自行评估并承担全部使用风险。

## 致谢与参考

底层协议常量与状态机逻辑参考了以下开源项目与资料：

- [sahidhh/lenovo-battery-tray](https://github.com/sahidhh/lenovo-battery-tray)（MIT）
- [dantmnf/OpenLenovoSettings](https://github.com/dantmnf/OpenLenovoSettings)（MIT）
- [wpresident/glim-lenovo-keyboard-backlight](https://github.com/wpresident/glim-lenovo-keyboard-backlight)（键盘背光 IOCTL `0x83102144` 参考）
- [BartoszCichecki/LenovoLegionToolkit](https://github.com/BartoszCichecki/LenovoLegionToolkit)（行为参考）
- Linux Kernel `drivers/platform/x86/lenovo/ideapad-laptop.c`

## License

[MIT](LICENSE)
