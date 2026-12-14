# GG FaderDeck

基于项目[steelseries-assist](https://github.com/AminoBatlog/steelseries-assist)二改，增加 streamer mode 设置功能。

项目作者提供想法和提示词。至 1.0.4，开发由 DeepSeek V4.1 Flash 协助完成；自 1.0.5 起，改由 GPT-Astra 参与开发和维护。

Windows 托盘混音面板，为 SteelSeries GG / Sonar 提供更快的通道音量、设备绑定、EQ 与应用路由操作。

> **非官方项目。** 本项目由第三方开发，与 SteelSeries 没有任何关联，未获其授权或背书。
> 程序通过 GG / Sonar 在本机 loopback 上暴露的 HTTP 接口和事件连接进行混音控制，不包含、不修改、不重新分发其任何代码或资源。
> "SteelSeries"、"Sonar"、"GG" 等名称与商标归其各自所有者。详见 [免责声明](docs/notice.md)。

> 名称中的 "GG" 仅用于说明本工具配合 SteelSeries GG 使用，不表示任何官方关系。

**[下载 GG FaderDeck 2.0](https://github.com/980231410/GG-FaderDeck/releases/tag/v2.0)** · [选择版本](#选择版本) · [从源码构建](#从源码构建) · [更新日志](CHANGELOG.md)

2.0 提供按当前用户安装的安装版和自包含便携版。登录时可单独启动 FD，或由 FD 等待耳机连接稳定后再启动 GG。

## 功能

**经典模式**（对应 Sonar 的 classic 混音）

- 主音量、游戏、聊天、媒体、辅助、麦克风 六条通道的音量、静音、输出/输入设备绑定
- 经典和主播模式的 EQ 下拉栏将当前通道的 Custom 固定在首位，其余只列出 GG 收藏的预设，按收藏顺序排列
- 主音量按各通道原有比例缩放。例如主音量从 100% 降到 50%，游戏 80% 和媒体 60% 分别变成 40% 和 30%。主音量降到 0 后再提高，各通道从 0 按 1:1 跟随。
- 单独调整某一通道只写入该通道。主音量和分通道的喇叭按钮只切换静音，保留滑块和百分比。主播模式的这两项操作只作用于当前混音。

**主播模式**（对应 Sonar 的 Streamer mode）

- 右上角一键切换经典 / 主播，切换即写入 `/mode`
- 直播混音（streaming）与监听混音（monitoring）两套音量与静音，互不覆盖
- 用胶囊开关选择哪些通道进入当前混音
- 「个人合成器」「麦克风输入」两个重定向设备的快捷切换（下拉只列物理设备，隐藏 Sonar 虚拟声卡）
- 「监听」开关决定当前调节的是个人合成器还是流式处理器

**应用路由**

- 按 游戏 / 聊天 / 媒体 / 辅助 四张声卡卡片列出当前连接的应用
- 把应用拖到另一张卡片即可切换该进程的输出，OBS 这类多会话应用不会被错误折叠

**实时同步**

- 通过 Sonar 的 WebSocket 事件同步音量；键盘媒体键或 GG 内的改动会自动反映到面板
- 混音音量和静音通过 Sonar 的独立接口写入，主播模式下的物理设备音量通过 Windows 音频端点读写
- 连接异常自动重连，并降级为低频 HTTP 轮询

**蓝牙耳机与启动故障排查（2.0）**

右键托盘图标，选择「登录启动与蓝牙检测…」。便携版请先放到固定目录，移动后重新保存启动设置。

| 登录时启动 FD | 由 FD 延迟启动 GG | 保存后的行为 |
| --- | --- | --- |
| 关 | 关 | 取消当前副本的启动项，记住已选设备 |
| 开 | 关 | 只启动 FD，无需连接耳机 |
| 开 | 开 | 选择要等待的耳机或扬声器，并自行关闭 GG 原生开机启动 |

两项设置共用当前用户 Run 下的 `GG FaderDeck - delayed GG`。其他副本占用此值时，转移前会询问。请检查 `shell:startup` 中是否还有手动放入的 FD 程序、快捷方式或其他重复任务。旧版抢先运行可能收不到新版转发的延迟启动请求。FD 不会删除这些文件。

启用延迟启动后，FD 通常每 2 秒检查一次所选播放设备。下表中的时间从 FD 开始检测算起。

| 设备状态 | 何时启动 GG |
| --- | --- |
| 一直可读（`Ready`） | 连续两次读到音量后再等 15 秒，期间持续检测，到时复检通过才启动，合计约 19 秒 |
| 一直未连接或未激活（`Offline`） | 连续四次离线后启动，合计约 8 秒 |
| 读取异常（`Pending`）或连接反复变化 | 中断倒计时并重新判断。读取异常不计入离线次数，总等待上限 45 秒 |

超时后可从托盘选择「打开 SteelSeries GG」。如果 GG 已运行，FD 会跳过自动启动。稍后接入耳机不会触发重启或切换输出。

**查看启动日志**　在「登录启动与蓝牙检测…」中点击「启动日志」，可按时间查看端点 ID 尾号、每次检测的状态和耗时、倒计时重置及 GG 启动结果。安装版和便携版共用 `%LOCALAPPDATA%\GG FaderDeck\Logs\startup.log`。文件达到 512 KiB 时轮换，保留一份 `startup.previous.log`。如果 Sonar 仍在转圈，日志可用来核对 GG 启动时机，但无法据此确认 Sonar 已就绪。

- 登录延迟启动、托盘打开和音频修复后重启都使用 GG 安装根目录下的 `SteelSeriesGGEZ.exe`。FD 依次检查 `%ProgramFiles%\SteelSeries\GG` 和 `%ProgramFiles(x86)%\SteelSeries\GG`。自定义安装位置可能需要手动启动。
- 设置页通过 Windows PowerShell 查询音频端点，按名称提示可能存在的蓝牙免提（HFP）设备。驱动可能隐藏或合并端点，未检测到标记不能证明 HFP 已禁用。FD 不修改蓝牙服务、设备优先级或默认输出。
- 如果系统音视频播放也卡住，先结束通话、直播和录音，从 GG 托盘退出 GG，待 Sonar 退出后，右键 FD 托盘 →「修复音频服务…」。确认并通过管理员授权后，FD 会重启 Windows Audio（Audiosrv），服务运行后尝试启动 GG 并重连 Sonar。此操作会中断所有应用的音频，FD 不会因接口超时自动重启服务。
- 这些操作用于错开启动和恢复播放，未确定 GG、Windows 音频服务或蓝牙驱动中的具体故障点。

## 截图

经典模式：

![经典模式](docs/screenshots/panel-classic.png)

主播模式：

![主播模式](docs/screenshots/panel-streamer.png)

应用路由：

![应用路由](docs/screenshots/panel-routing.png)

## 系统要求

- Windows 10 / 11 x64
- 已安装并启动 SteelSeries GG，Sonar 已启用
- 安装版需要 .NET 8 Desktop Runtime x64，便携版自带运行时。

## 选择版本

Windows 10 / 11 x64 用户可从下表选择一个版本。两份 EXE 均未数字签名。[2.0 发布说明](docs/releases/2.0.md) · [历史版本](https://github.com/980231410/GG-FaderDeck/releases)

| 文件 | 使用方式 |
| --- | --- |
| [FaderDeck-2.0-Setup.exe](https://github.com/980231410/GG-FaderDeck/releases/download/v2.0/FaderDeck-2.0-Setup.exe) | 推荐。以普通用户身份运行，默认安装到 `%LOCALAPPDATA%\Programs\GG FaderDeck` |
| [FaderDeck-2.0-Portable.exe](https://github.com/980231410/GG-FaderDeck/releases/download/v2.0/FaderDeck-2.0-Portable.exe) | 自包含单文件，直接运行，无需安装 .NET |

首次安装默认只创建开始菜单快捷方式。桌面快捷方式、登录启动和安装后运行均需手动勾选。升级前请从托盘退出 FD。安装程序沿用原目录和快捷方式选择，并读取实际登录设置。要从已有便携版转移延迟设置，请勾选登录启动并确认转移。卸载时保留其他副本、用户文件、手动启动项、共享运行时和 GG。

已安装正式版 .NET 8 桌面运行时 x64 时，安装程序无需联网。缺失时可选择下载，安装器会核验 SHA-512 和微软签名，只有运行时安装需要管理员授权。离线时可另行下载 [Windows 桌面运行时 8 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0) 并安装，再重试。若系统提示需要重启，请自行重启后重试。静默安装需预先满足依赖。

便携版首次运行会将 WPF 原生库解压到 `%TEMP%\.net` 下。临时目录不可写时，可在 PowerShell 中指定自己的可写目录。

```powershell
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = "$env:LOCALAPPDATA\FaderDeckBundle"
.\FaderDeck-2.0-Portable.exe
```

## 从源码构建

在 Windows x64 上使用 PowerShell 7.2 或更高版本，进入含有 `FaderDeck.sln` 的仓库根目录，运行以下命令。

```powershell
.\tools\Build-Release.ps1 -FetchTools
```

`-FetchTools` 按需把 .NET SDK 8.0.423 和 Inno Setup 6.7.3 编译工具下载并校验后解压到 `out/tools`，不安装系统组件。若已有符合 `global.json` 的 SDK 和 Inno Setup 6.7.3，可省略该参数，或通过 `-Iscc` 指定编译器完整路径。构建需要联网读取微软 .NET 8 发布元数据，并按需从 NuGet 还原依赖。

脚本编译 Release、运行核心与 WPF 测试，再调用 [Publish-Inputs.ps1](tools/Publish-Inputs.ps1) 将安装版和便携版分别暂存到 `out/staging`。安装器逻辑测试使用内存模拟注册表和临时快捷方式。ISCC 编译完成后，脚本以 `--verify-package` 加载两个版本的 WPF 窗口资源和图标并退出，不连接 GG。最终两个 EXE 与 `SHA256SUMS.txt` 位于 `dist`。可用 `-OutputRoot` 指定存放 `out` 和 `dist` 的根目录。

安装器使用 Inno Setup 6.7.3 的[简体中文语言文件](https://github.com/jrsoftware/issrc/blob/is-6_7_3/Files/Languages/Unofficial/ChineseSimplified.isl)，保留原署名和 [Inno Setup 许可证](installer/Inno-LICENSE.txt)。

使用已配置的 .NET 8 SDK 时，也可在仓库根目录分别编译和测试。下面的 `--timing` 选项会额外用真实计时器测试模拟耳机的两条启动路径，耗时约 19 秒，不会拉起 GG。

```powershell
dotnet build FaderDeck.sln -c Release -m:1 -p:RestoreSources=https://api.nuget.org/v3/index.json
dotnet run --project tests/FaderDeck.Tests -c Release --no-build -- --timing
dotnet run --project tests/FaderDeck.UiTests -c Release --no-build
```

手动查看 Sonar 状态或启动托盘程序时，可分别运行以下命令。

```powershell
dotnet run --project src/FaderDeck.Probe
dotnet run --project src/FaderDeck.App
```

探针的写接口回环验证（不会改变现有配置）：

```powershell
dotnet run --project src/FaderDeck.Probe -- --verify-current-writes
dotnet run --project src/FaderDeck.Probe -- --verify-streamer-writes
```

## 支持范围

- 开发与实测环境：**SteelSeries GG 116.x / Sonar 1.104**（Windows 11 x64）
- 依赖的都是 Sonar 的内部 HTTP 接口，GG 升级后可能变化。若某次更新后功能异常，运行探针可以看清是哪一步失败：

```powershell
dotnet run --project src/FaderDeck.Probe -- --verify-current-writes
```

- 版本变化见 [CHANGELOG](CHANGELOG.md)。

## 反馈

- 发现 bug 或有功能建议，欢迎开 issue，请附上 GG 版本、面板截图与探针输出。
- 面板文案为中文；如需其它语言，翻译集中在 `MainWindow.xaml.cs` 的 `ChannelNames` 与各 `Text=` 字符串。
## 已知限制

- **GG 只在启动时读取一次 `/mode`**：在 FaderDeck 里切换经典 / 主播后，GG 已打开的页面不会自动重绘。
  把 GG 窗口关到托盘再打开（或重启 GG）即可让它重新读取。
- **EQ 显示同理**：切换生效但 GG 的 EQ 下拉可能仍显示旧预设，重新打开 GG 页面后一致。
- **Sonar 端口每次启动都会变化**：程序通过 TCP 监听表 + `/mode` 探测自动发现，不需要手动配置。
- 调整主播混音前，请在面板右上角选择「主播」。自 1.0.5 起，音量和监听操作只作用于当前模式，模式切换由用户控制。
- 托盘图标依赖 `Shell_NotifyIcon`。若资源管理器以管理员身份运行，普通权限进程会被 UIPI 拒绝注册，
  表现为「进程在跑但托盘没有图标」；此时以相同权限运行 FaderDeck 即可。

## 图标

`Assets/faderdeck.ico` 由 `Assets/app-icon.png` 生成（八种尺寸）。替换图标时把新的方形原图交给脚本即可，它会自动抠掉浅色背景、圆角化并按尺寸重绘：

```powershell
powershell -ExecutionPolicy Bypass -File tools/Import-AppIcon.ps1 `
  -SourcePath .\path\to\square-artwork.png `
  -OutputPath .\src\FaderDeck.App\Assets\faderdeck.ico `
  -PreviewPath .\src\FaderDeck.App\Assets\app-icon.png
```

16/20/24 像素帧由脚本用矢量重绘，直接缩小原图会糊成一团；托盘图标读取的就是这个 ico。

## 目录结构

```
src/FaderDeck.App          WPF 托盘面板
src/FaderDeck.Application  状态服务与写入调度
src/FaderDeck.Domain       领域模型
src/FaderDeck.Sonar        Sonar 发现、HTTP 客户端、事件客户端
src/FaderDeck.Probe        命令行探针
tests/FaderDeck.Tests      无依赖的测试运行器
tests/FaderDeck.UiTests    WPF 与启动日志回归测试
tests/InstallerTests.iss   安装器逻辑测试
installer/                 中文安装向导、运行时检测与登录设置
tools/                     版本构建、发布输入与图标脚本
docs/                      接口观测、发布说明、截图、免责声明
```

## 免责声明

使用前请阅读 [docs/notice.md](docs/notice.md)。摘要：

- 非官方项目，与 SteelSeries 无关联、无授权、无背书
- 不含厂商代码或资源，混音控制使用 GG / Sonar 本地接口及 Windows 音频端点
- 按「现状」提供，不附带任何担保；使用风险由使用者自行承担
- 商标与产品名称归其各自所有者

## 许可证

[MIT](LICENSE)
