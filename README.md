# ZdtMotorGui

ZDT 闭环步进电机串口调试上位机，两个 Windows 版本：

- **WPF 版（v1.0.2，推荐）**：基于 [`Zdt.X42S`](src/Zdt.X42S) 库重写，调试工具 + 旋转轴/推动轴双轴卡片，系统状态实时刷新。
- **WinForms 版（v1.0.1）**：早期界面，功能完整，保留下载。

用于通过 USB 转 485 / TTL 调试 ZDT 步进驱动器：串口通信、回零、点动/定位、参数读写、系统状态实时刷新。

![C#](https://img.shields.io/badge/C%23-WPF%20%2F%20WinForms-512BD4)
![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4)
![Serial](https://img.shields.io/badge/Serial-115200%208N1-2f6db3)

## 下载运行（Windows）

| 版本 | 下载 | 说明 |
|---|---|---|
| **WPF 单文件 exe** | [ZdtMotorWpf-v1.0.2.exe](https://github.com/KarlDuncan/ZdtMotorGui/releases/download/v1.0.2/ZdtMotorWpf-v1.0.2.exe) | 直接双击运行，不用解压、不用带 dll |
| **WPF v1.0.2** | [ZdtMotorWpf-v1.0.2-win.zip](https://github.com/KarlDuncan/ZdtMotorGui/releases/download/v1.0.2/ZdtMotorWpf-v1.0.2-win.zip) | 推荐；调试工具 + 双轴卡片 |
| WPF 仓库镜像 | [dist/ZdtMotorWpf-v1.0.2-win.zip](dist/ZdtMotorWpf-v1.0.2-win.zip) | 同上 |
| WinForms v1.0.1 | [ZdtMotorGui-v1.0.1-win.zip](https://github.com/KarlDuncan/ZdtMotorGui/releases/download/v1.0.1/ZdtMotorGui-v1.0.1-win.zip) | 旧版界面；仓库镜像 [dist](dist/ZdtMotorGui-v1.0.1-win.zip) |

使用说明：[WPF 版](dist/WPF使用说明.txt) · [WinForms 版](dist/使用说明.txt) · [GitHub Releases](https://github.com/KarlDuncan/ZdtMotorGui/releases)

只想快速试一下：直接下载上面的 **单文件 exe**，双击运行即可（`Zdt.X42S.dll` 已嵌进 exe）。

1. 解压到桌面/文档等有写权限的目录（程序会在同目录生成 `config.ini`，不要放 `C:\Program Files`）；
2. 双击 `ZdtMotorWpf.exe` 或 `ZdtMotorGui.exe`；
3. Windows 10/11 自带 .NET Framework 4.8；Windows 7 SP1/8.1 如提示缺失，安装 [.NET Framework 4.8 Runtime](https://dotnet.microsoft.com/download/dotnet-framework/net48)；
4. 选择串口、波特率 115200、电机地址、校验字节 `0x6B`，点“打开串口”。

> 程序未签名，Windows SmartScreen 可能提示“未知发布者”；点“更多信息 → 仍要运行”。

## 界面（WPF 版）

调试工具：系统状态实时刷新、回零参数/命令、运动控制、驱动参数、PID、版本/通信、通信帧日志。

![WPF 调试工具](docs/images/wpf-debug.png)

双轴卡片：旋转轴 / 推动轴共用同一条 485 总线，每轴独立参数、软限位、定位、点动、回零。

![WPF 双轴](docs/images/wpf-axes.png)

> 截图为离屏渲染（未接实物），数值显示 `--`；实机连接后自动刷新。WinForms 版界面见 [docs/images/ui.png](docs/images/ui.png)。

## 功能

**WPF 版（v1.0.2）**

- **串口设置**：端口、波特率、地址、固件（Emm / X）、校验（0x6B / XOR / CRC-8）、“等待应答”开关；调试工具与双轴共用串口。
- **系统状态**：`0x43` 一次读取母线电压、相电流、编码器、目标/实时位置、转速、位置误差、回零/电机状态；兼容 Emm 31 字节与 X 37 字节布局；500ms 实时刷新，连续 3 次无应答自动暂停。
- **回零**：`0x22` 读取 / `0x4C 0xAE` 写入参数；`0x9A` 触发；`0x9C 0x48` 中止；`0x93 0x88` 设置单圈零点。
- **运动控制**：`0xF3` 使能/失能、`0xF6` 速度、`0xFD` 位置（Emm 脉冲 / X 0.1°）、`0xFE` 停止、`0xFF 0x66` 同步启动、`0x0E 0x52` 解除堵转/过流保护。
- **驱动参数**：`0x42 0x6C` 读取原始参数、`0x48 0xD1` 写入；按 24 项 32 字节布局解析，不匹配时只读显示，避免误写；`0xAE 0x4B` 修改 ID。
- **PID**：`0x21` 读取、`0x4A 0xC3` 写入，按实际返回长度显示 4 个 32 位参数。
- **版本 / 通信**：`0x1F` 版本、`0x1A` 选项、`0x3D` IO 逐项容错；通信测试与地址 1~16 扫描。
- **双轴卡片**：每轴地址、固件、细分、步距角、每圈角度/行程、速度、加速度、方向反转、软限位；绝对/相对定位、按住点动、步进、回零、设零/清零/解除堵转；软件位置按指令累计。
- **日志**：带时间戳；可勾选“显示通信帧”查看 TX/RX 十六进制；`config.ini` 保存端口与两轴参数。
- **单文件发布**：`Zdt.X42S.dll` 已嵌入 `ZdtMotorWpf.exe`，可以直接分发一个 exe（仍需 .NET Framework 4.8）。

**WinForms 版（v1.0.1）**

- 双轴主界面 + 独立调试工具窗口，功能与协议命令和 WPF 版一致；系统状态 500ms 实时刷新；`0x43` 31/37 字节兼容；默认下拉项兜底。

## 其他系统

两个版本都是 **Windows + .NET Framework 4.8**，不是跨平台 GUI。

| 系统 | 能否直接运行 | 方式 |
|---|---|---|
| Windows 10 / 11 x64 | 可以 | 下载 zip，解压后双击 exe；.NET Framework 4.8 已内置 |
| Windows 7 SP1 / 8.1 | 可以（需运行时） | 先安装 .NET Framework 4.8 Runtime，再运行 |
| Windows 11 ARM64 | 可以（x64 模拟） | 需安装 USB-485 驱动；未实测 |
| Linux / macOS | 不可以 | 用 Windows 虚拟机（USB 直通），或按手册自行实现串口命令 |
| Wine / Mono | 不推荐 | WPF / WinForms / 串口支持不完整，未验证 |

其他系统自己实现时，串口参数是 **115200、8N1、校验字节 0x6B**，命令见 [手册](docs/Zdt.X42S使用手册.pdf)。仓库里的 [`src/Zdt.X42S`](src/Zdt.X42S) 库同时目标 netstandard2.0 / net9.0，可用来写跨平台命令行或界面。

## 从源码构建（开发者）

环境：Visual Studio 2022 + .NET Framework 4.8（或 .NET SDK）。

```
ZdtMotorGui.sln
├─ ZdtMotorWpf/           WPF 版（v1.0.2，主推）
├─ ZdtMotorGui/           WinForms 版（v1.0.1）
└─ src/Zdt.X42S/          串口协议库（net48 / netstandard2.0 / net9.0）
```

```powershell
dotnet build ZdtMotorGui.sln -c Release
# WPF:     ZdtMotorWpf/bin/Release/net48/ZdtMotorWpf.exe
# WinForms: ZdtMotorGui/bin/Release/net48/ZdtMotorGui.exe
```

也可以直接用 VS 打开 `ZdtMotorGui.sln`，把 `ZdtMotorWpf` 设为启动项目后 F5。

> 第一次接实物建议顺序：通信测试/扫描 → 读状态 → 使能 → 低速小角度 → 回零；先空载、低速、低电流测试。

## 设备与协议

本仓库按 ZDT X42S 串口自由协议实现，默认 **115200、8 数据位、无校验、1 停止位**，校验字节默认 **0x6B**。

- 实测驱动器能力、`0x43` 的 31/37 字节布局、支持/不支持的命令：[设备实测与协议说明](docs/设备实测与协议说明.md)
- 完整串口协议、命令表、参数和接线说明：
  - [ZDT X42S 串口协议 / 上位机库使用手册（PDF）](docs/Zdt.X42S使用手册.pdf)
  - [ZDT X42S 串口协议 / 上位机库使用手册（HTML）](docs/Zdt.X42S使用手册.html)

## 目录结构

```
ZdtMotorGui.sln
ZdtMotorWpf/                 WPF 版（v1.0.2）
  MainWindow.xaml(.cs)       串口栏 / 调试工具 / 双轴页 / 日志
  AxisCard.xaml(.cs)         单轴卡片：定位/点动/步进/回零/软限位
  AxisSettings.cs            单轴参数
  ZdtTraceLink.cs            收发帧日志装饰器
ZdtMotorGui/                 WinForms 版（v1.0.1）
  MainForm.cs                双轴主界面
  AxisPanel.cs               单轴面板
  ZdtToolForm.cs             调试工具窗口
  Zdt.cs / ZdtLink.cs        串口协议实现
src/Zdt.X42S/                串口协议库（供 WPF 版和跨平台复用）
docs/
  Zdt.X42S使用手册.pdf/.html
  设备实测与协议说明.md
  images/
    wpf-debug.png
    wpf-axes.png
    ui.png
    system-status.png
dist/
  ZdtMotorWpf-v1.0.2.exe
  ZdtMotorWpf-v1.0.2-win.zip
  ZdtMotorGui-v1.0.1-win.zip
  WPF使用说明.txt
  使用说明.txt
```

## 注意事项

- 接线、拔插电机线/通讯线前先断电；RS485 注意 A/B、共地和终端电阻，长距离/高波特率建议加 120Ω 终端电阻。
- 调试先空载、低速、小电流；确认急停/断电方式，云台俯仰轴失能前确认不会因重力下坠。
- 本工具是个人调试上位机，未做工业级异常恢复；请勿直接用于无人值守设备。
- 实测这台驱动器不支持 `0x3C/0x1A/0x3D/0x26/0x39/0x41`，相关界面显示“-- / 不支持”属正常；双轴轮询会自动退回 `0x3B + 0x3A`。
- 这台驱动器的 `0x43` 是 31 字节 Emm 布局；`0x42` 驱动参数是 21 项布局，工具按 24 项解析不匹配时只读显示，避免误写。
- 手册版权归 ZDT 所有，仓库内仅作学习/调试参考。

## License

MIT License，见 [LICENSE.txt](LICENSE.txt)。
