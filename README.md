# Wine Cabinet

Wine Cabinet 是一个轻量的 Windows 桌面收纳工具，基于 `net10.0-windows` WinForms 构建，不依赖任何第三方 NuGet 包。将桌面快捷方式、文件、文件夹或“此电脑”“回收站”等系统图标拖到桌面悬浮图标上即可收纳，支持随时启动、排序与原样恢复。

## 特性

- **分层圆角与径向动效**：入口与面板均采用 `WS_EX_LAYERED` 分层绘制与柔和投影；点击入口后卡片从中央图标背后向四周 1:1 顺滑展开，收起时沿原路退回并渐隐。
- **双布局与高 DPI 自适应**：提供九宫格（3×3，每页 8 项）与 16 宫格（4×4，每页 15 项）正方形面板，随显示器 DPI（Per-Monitor V2）等比缩放。
- **高清原生图标与主题跟随**：通过 Windows Shell 按当前 DPI 提取透明图标并异步缓存，界面与菜单自动跟随系统浅色 / 深色模式。
- **原生右键菜单**：收纳项目直接调用 Windows Shell 经典右键菜单（支持管理员运行、属性、系统图标管理等），面板排序与恢复收纳在末尾的 `Wine Cabinet` 子菜单中。
- **轻量便携**：单实例运行、常驻系统托盘、记住入口位置，并以当前用户身份开机自启动（无需管理员权限）。

## 系统要求与快速开始

- **运行环境**：Windows 10 / Windows 11（x64 / ARM64），使用自包含发布版时无需预装 .NET。
- **构建环境**：Git 与 .NET 10 SDK（`global.json` 指定 `10.0.100`）。

```powershell
dotnet restore WineCabinet.sln
dotnet build WineCabinet.sln -c Release --no-restore
dotnet run --project src/WineCabinet/WineCabinet.csproj -c Release --no-build
```

也可以直接运行 `Start Wine Cabinet.bat`，自动检查或安装 .NET 10 SDK、发布自包含单文件程序、安装到 `%LOCALAPPDATA%\Programs\WineCabinet` 并启动。

## 使用说明

### 收纳与恢复
- **拖入收纳**：将文件、文件夹或桌面项拖到桌面入口图标上，松手后自动展开面板（同路径与同原始路径自动去重）。
- **存储差异**：当前用户桌面的文件与文件夹会移入收纳目录并记录原始路径；公共桌面无写权限时及其他路径的文件/文件夹仅原地登记，原文件保持不动。
- **过滤与去重**：目录始终支持；`.tmp`、`.ini`、`.db` 文件会被跳过并在拖放后汇总提示。移入与恢复遇到重名时自动追加 `(2)`、`(3)` 后缀，不覆盖已有文件。
- **系统图标**：支持“此电脑”“回收站”等桌面 Shell 图标，收纳后自动隐藏桌面对应图标，恢复时重新显示。

### 展开、翻页与启动
- **开关面板**：左键单击桌面入口或系统托盘图标可展开 / 收起面板；按 `Esc` 键，或鼠标离开入口与面板约 420ms 后自动收起（菜单打开或拖拽期间不收起）。
- **翻页**：上下滚动滚轮，或存在多页时点击面板底部居中半透明页码胶囊的左 / 右半区切换上一页 / 下一页。
- **启动与常用提升**：左键单击项目图标打开（右键不启动）。第一页之外的项目累计打开 3 次后自动移至第一页末位并清零自身计数；手动排序或拖拽交换会清零全部项目的点击计数。

### 布局、拖拽与右键菜单
- **布局切换**：在入口、面板中央格或托盘右键菜单中切换九宫格 / 16 宫格，空白格始终以浅色边框格位显示，切换后回到第一页。
- **拖拽交换与移出**：按住图标拖到另一项目图标上即可交换位置；拖到面板上/下边界可跨页交换，拖出左/右边界或首尾页边界释放可将项目恢复到桌面（或移除原地登记项），按 `Esc` 可取消拖拽。放到空白格不改变顺序。
- **菜单**：入口、面板中央格与托盘共用应用菜单；收纳项目显示 Windows Shell 菜单（按住 `Shift` 右键显示扩展操作），面板文件夹/文件重命名与系统删除/剪切操作会实时同步到清单，Shell 菜单不可用时自动提供基本操作降级菜单。

### 位置记忆与托盘
- **位置记忆**：按住入口图标或展开后按住面板中央图标即可拖动（限当前屏幕工作区内）；首次未移动时默认位于主屏右侧居中，仅在移动后持久化坐标，若下次屏幕断开导致不可见则自动回退到默认位置。
- **系统托盘与退出**：左键点击托盘图标开关面板，右键打开应用菜单，选择 `Exit Wine Cabinet` 退出程序。

## 数据存储与自定义图标

- **数据目录**：`%LOCALAPPDATA%\WineCabinet`（与安装目录独立，更新程序不会丢失数据），包含 `library.json`（清单）、`Items\`（托管桌面项目）、`settings.json`（布局维度）、`position.json`（入口位置）和 `startup-error.log`（启动故障日志）。关闭程序后备份该目录即可完整备份。
- **自定义图标**：替换 `assets/source/launcher.gif` 后重新构建，或在构建时指定图像路径（支持 GIF 动画与 `System.Drawing` 支持的常见格式，运行时按 contain 比例居中缩放）：

```powershell
dotnet build WineCabinet.sln -c Release -p:WineCabinetArtwork="assets\source\my-icon.gif"
```

## 构建、测试、发布与安装

### 构建与回归测试

```powershell
dotnet restore WineCabinet.sln
dotnet build WineCabinet.sln -c Release --no-restore
dotnet run --project tests/WineCabinet.Tests/WineCabinet.Tests.csproj -c Release --no-build
```

回归测试全部通过返回 `0`，失败向标准错误输出异常并返回 `1`（技术细节与覆盖项见 [`docs/architecture.md`](docs/architecture.md)）。

### 自包含单文件发布

```powershell
.\scripts\publish.ps1 -RuntimeIdentifier win-x64
.\scripts\publish.ps1 -RuntimeIdentifier win-arm64
```

如遇执行策略拦截，可使用 `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -RuntimeIdentifier win-x64`。产出为包含运行时与内嵌资源的单个 `Wine Cabinet.exe`。

### 安装、更新与开机启动

安装或更新前先退出正在运行的 Wine Cabinet，再执行：

```powershell
.\scripts\install.ps1 -Executable '.\artifacts\publish\win-x64\Wine Cabinet.exe' -Launch
.\scripts\diagnose-startup.ps1
```

- 默认安装路径为 `%LOCALAPPDATA%\Programs\WineCabinet\Wine Cabinet.exe`（ARM64 对应 `win-arm64` 产物），`-Launch` 可选立即启动，`-WhatIf` 可预览操作。
- 开机启动项写入当前用户 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`（值名为 `Wine Cabinet`，命令为 `"程序完整路径" --startup`），优先保留已安装副本路径且不重置用户在 Windows 设置中手动禁用的状态。
- `scripts/diagnose-startup.ps1` 为只读诊断脚本，用于核对安装文件、Windows 注册表提供程序视图与进程视图一致性及运行实例信息。

## 项目结构

```text
src/WineCabinet/               WinForms 应用（Core / Platform / UI）
assets/source/                 内嵌应用图标源文件
tests/WineCabinet.Tests/       可执行回归测试
docs/architecture.md           架构与设计说明
scripts/                       发布、安装与启动诊断脚本
.github/workflows/             Windows CI 与标签发布工作流
Start Wine Cabinet.bat         SDK 检测、构建、安装与启动入口
```

## 贡献与许可证

提交修改前请保持无第三方依赖、遵守 `.editorconfig` 代码规范，并运行构建、回归测试及桌面冒烟验证。本项目基于 [MIT License](LICENSE) 开源。
