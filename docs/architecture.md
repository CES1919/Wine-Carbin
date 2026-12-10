# Architecture

Wine Cabinet 是基于 `net10.0-windows` 的零第三方依赖 WinForms 应用，使用 `System.Drawing` / `ImageAnimator` 解码与绘制图像，通过 P/Invoke 与 COM 互操作直接调用 `shell32.dll`、`user32.dll`、`gdi32.dll` 和 `dwmapi.dll`。代码按 `Core`（规则与持久化，不创建窗口）、`Platform`（Windows 集成）与 `UI`（分层窗口、动效与菜单）三层组织。

## 组件清单

| 模块 | 文件 | 职责 |
| :--- | :--- | :--- |
| **入口** | `src/WineCabinet/Program.cs` | 单实例互斥、DPI 与视觉样式降级、全局异常处理、启动项核对与启动入口 |
| **Core** | `Core/AppStorage.cs` | `%LOCALAPPDATA%\WineCabinet` 路径解析与临时文件落盘原子写入 |
| | `Core/ShortcutLibrary.cs` | 清单持久化、收纳/恢复、跨卷目录移动、去重、排序与启动计数提升 |
| | `Core/GridLayoutRules.cs` | 3×3 / 4×4 每页容量、中央格与槽位顺序映射 |
| | `Core/FlyoutLayout.cs` | `DpiScale`、正方形面板尺寸、格位命中测试、页码胶囊与 `FlyoutAnimation` 径向动画 |
| | `Core/GridLayoutSettings.cs` | `settings.json` 布局维度读写与默认回退 |
| | `Core/LauncherPlacement.cs` | `position.json` 坐标范围校验、读写与回退 |
| | `Core/LauncherPlacementRules.cs` | 默认位置公式、多屏工作区可见性判断与位置钳制 |
| | `Core/DragNavigation.cs` | 拖拽越界决策（上一页 / 下一页 / 移出） |
| | `Core/InputRules.cs` | 左键启动判定规则 |
| **Platform** | `Platform/ShellDropHelper.cs` | `Shell IDList Array`（CIDA / PIDL）边界校验解析与基础 Shell 图标获取 |
| | `Platform/ShellIconProvider.cs` | `IShellItemImageFactory` 透明图标提取与后台 STA 异步缓存 `ShellIconCache` |
| | `Platform/DwmHelper.cs` | Win11 DWM 圆角/暗色模式/边框色、`AppsUseLightTheme` 查询与 `UpdateLayeredWindow` 提交 |
| | `Platform/ShellDesktopIconManager.cs` | 顶层桌面 `::{GUID}` 注册表隐藏开关按需写入与通知广播 |
| | `Platform/ShellContextMenu.cs` | `IContextMenu` / `IContextMenu2/3` 宿主菜单、命令执行与文件系统/虚拟项重命名 |
| | `Platform/LibraryFileWatcher.cs` | 受管目录监控、UI 线程调度、错误自愈与删除防抖 |
| | `Platform/ShellActions.cs` | 降级菜单“属性”对话框调用 |
| | `Platform/StartupManager.cs` | 当前用户 `Run` 键只读核对与按需更新 |
| **UI** | `UI/LauncherForm.cs` | 分层悬浮入口、Per-Monitor DPI 缩放、拖放接收、托盘图标与主题监听 |
| | `UI/FlyoutForm.cs` | 固定尺寸分层面板、1:1 径向卡片动画、GDI+ 文本渲染、菜单与内部拖放 |
| | `UI/AppTheme.cs` | 浅色 / 深色双套 Fluent 调色板 |
| | `UI/AppMenu.cs` | 动态主题自绘圆角菜单（Win11 DWM 小圆角 / Win10 区域裁切回退） |
| | `UI/RenameItemDialog.cs` | DPI 自适应与深浅色适配的重命名宿主对话框 |
| | `UI/ArtworkRenderer.cs` | contain 等比布局计算与高质量双三次插值绘制 |
| | `UI/TrayIconFactory.cs` | 按通知区尺寸生成托盘图标及克隆后 HICON 释放 |
| | `UI/EmbeddedImage.cs` | 加载程序集内嵌图像资源并维持底层 `MemoryStream` 存活 |
| **脚本与 CI** | `scripts/*.ps1` / `Start Wine Cabinet.bat` | 自包含发布、同会话安装校验、CIM 注册表双视图对比与一键引导 |
| | `.github/workflows/build.yml`, `release.yml` | Windows 构建测试与 `v*` 标签双架构打包发布 |

## 窗口渲染、布局与交互

### 分层入口与面板动画
- **入口窗口（`LauncherForm`）**：逻辑尺寸 `96×96`（随 `DeviceDpi / 96` 缩放），通过 `SetBoundsCore` 锁定大小并启用 `WS_EX_LAYERED | WS_EX_TOOLWINDOW`。使用 `UpdateLayeredWindow` 提交 32 位预乘 Alpha 离屏位图，绘制 4 层柔和投影、抗锯齿圆角卡片、高光内边与悬停/按下反馈；拦截 `WM_SETTINGCHANGE` 同步切换主题与 `DpiChanged`。
- **面板窗口（`FlyoutForm`）**：采用固定最终尺寸的 `WS_EX_LAYERED | WS_EX_TOOLWINDOW` 分层表面（外围附加 12px 逻辑阴影边距），消除缩放期间窗口重排与 `Form.Opacity` 冲突：
  - **1:1 径向扇形动画**：由高精度 `Stopwatch` + 10ms 定时器驱动（展开 240ms，收起 190ms）。动画开始前按最终像素尺寸一次性预渲染各卡片快照；展开时正交内圈先发、斜向与 4×4 外圈按 `0.06` / `0.12` 错峰使用 `EaseOutQuart` 从中央图标背后滑出，背景矩形同步展开；收起时外圈先行使用 `EaseInOutCubic` 沿原路退回中央图标下方并渐隐。
  - **文字与格位渲染**：所有文本在 32 位预乘 Alpha 表面上统一使用 GDI+ `Graphics.DrawString`（`TextRenderingHint.AntiAliasGridFit`）与字符省略号截断，避免 GDI `TextRenderer` 破坏 Alpha 通道。

### 布局与位置规则
- **正方形面板几何**：逻辑外框为九宫格 `354×354`、16 宫格 `464×464`（`24 + 维度 × 110`，随 `DpiScale` 缩放），`FlyoutLayout.SlotBounds` 采用 14px 逻辑外边距与 5px 格内边距，底部预留 19px 净空以居中放置 `46×15` 半透明页码胶囊（距底边 2px，与最下行格位零重叠；多页时支持悬停与点击左右半区翻页）。
- **槽位顺序（`GridLayoutRules`）**：`3×3` 中央格为 `4`、项目槽位为 `0, 1, 2, 3, 5, 6, 7, 8`（每页 8 项）；`4×4` 中央格为 `5`、项目槽位为 `0, 1, 2, 4, 6, 8, 9, 10, 3, 7, 11, 12, 13, 14, 15`（每页 15 项），两种布局下应用图标处于相同的 `(1,1)` 物理位置，所有未占用格位均以边框空格绘制。总页数为 `max(0, (项目数 - 1) / 每页容量) + 1`。
- **锚点与位置持久化**：面板锚点 `AnchorOffset = 177` 逻辑像素使 (1,1) 格中心对齐入口中心，九宫格围绕入口对称展开、16 宫格向右下扩展，`ExpandedBounds` 按当前屏工作区留 8 逻辑像素钳制。无保存记录时默认置于主屏右侧居中（`workingArea.Right - rightExtent - window.Width / 2 - 18`）；启动时若 `position.json` 在任一连接屏工作区内可见宽高均不少于窗口一半，则钳制后恢复。未手动移动过入口时不落盘默认位置。
- **交互细节**：入口与托盘左键均按 `SystemInformation.DragSize` 区分单击切换与拖动移动；离开入口与面板 420ms 后延迟收起；两窗口均为非置顶窗口，面板以入口为所有者保持在其上方。

### 主题、菜单与重命名
- **系统主题（`AppTheme`）**：读取 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme` 切换浅色 / 深色两套调色板。
- **应用菜单与对话框**：`AppMenu` 在 `Opening` 时刷新调色板，Windows 11 上开启 DWM 暗色属性、边框色与小圆角，Windows 10 回退到 `Region` 圆角；`RenameItemDialog` 随 `AutoScaleMode.Dpi` 伸缩并适配暗色主题。

## 数据与持久化

数据统一存放在 `%LOCALAPPDATA%\WineCabinet`：

| 文件 / 目录 | 说明 |
| :--- | :--- |
| `library.json` | `ShortcutItem` 数组（含 `Name`、`Path`、`OriginalPath`、`IsShellItem`、`LaunchCount`、`LastLaunchedAt`、`AddedAt`）；测试通过 `InternalsVisibleTo("WineCabinet.Tests")` 与 `CreateForTesting` 访问 |
| `Items\` | 从当前用户桌面移入的文件与文件夹 |
| `settings.json` | `{ "GridDimension": 3 \| 4 }` |
| `position.json` | `{ "X": <int>, "Y": <int> }`（有效坐标范围 `±100,000`） |
| `startup-error.log` | 启动阶段未处理异常及时间戳记录 |

- **原子写盘与容错**：所有 JSON 配置通过 `AppStorage.WriteAllTextAtomic`（写临时文件 + `FileOptions.WriteThrough` + 覆盖移动）持久化。`library.json` 加载时跳过 `null` 项并过滤失效普通路径；若 JSON 损坏则备份为 `library.json.corrupt` 后以空清单继续运行。
- **收纳、恢复与排序规则**：
  - 仅当前用户桌面文件/文件夹被移入 `Items\` 并记录 `OriginalPath`（若桌面重定向到其他磁盘卷，`MoveDirectory` 自动执行递归复制校验后删除原目录，并拒绝符号链接）；公共桌面无写权限时及其他路径仅原地登记。
  - 跳过 `.tmp`/`.ini`/`.db` 与盘符根路径；`AddFiles` 逐项容错并在 `finally` 中持久化已成功项目；`UniquePath` 为含点号目录追加 ` (2)` 时不截断版本号后缀。
  - 按 `Path` 与 `OriginalPath` 双重去重；托管文件若已外部消失，恢复时自动清理失效条目。
  - `Reorder`、`MoveBefore`、`Swap` 清零全部点击计数；第一页外项目成功启动满 3 次移至第一页末位并清零自身计数。

## 拖放、Shell 集成与自启动

- **桌面拖放与 CIDA 安全校验**：`LauncherForm` 同时接收 `FileDrop` 与 `Shell IDList Array`。`ShellDropHelper` 在调用 `ILCombine` 前先验证 `parentOffset`、`childOffset` 与每个 `SHITEMID.cb` 链均在缓冲区边界内以 `0x0000` 终止（最多 256 项）。
- **面板内拖放**：使用自定义格式 `WineCabinet.ShortcutItem` 交换两项；每 80ms 由 `DragNavigation.Decide` 判定边缘翻页或移出，`QueryContinueDrag` 检测 `Esc` 取消，且翻页后必须先回到面板内部（`_edgePageArmed`）才允许触发边界移出。
- **桌面系统图标**：`ShellDesktopIconManager` 仅接受顶层 `::{GUID}` 解析名并按需写入 `HideDesktopIcons\NewStartPanel` 与 `ClassicStartMenu`，随后广播 `SHCNE_ASSOCCHANGED` 与 `WM_SETTINGCHANGE`。
- **原生菜单、重命名与文件监控**：
  - `ShellContextMenu` 绑定 `IShellFolder` / `IContextMenu` 并转发 `IContextMenu2/3` 消息，校验命令 ID 范围与 `GetCommandString` 缓冲区终止符；`Wine Cabinet` 子菜单 ID（`0x7000–0x7002`）独立于 Shell 命令范围。
  - 重命名拒绝空白、非法字符、末尾句点/空格及 Windows 保留设备名；文件系统项目改用 `File.Move`/`Directory.Move`（支持目录仅改大小写两步移动），虚拟 Shell 项调用 `IShellFolder.SetNameOf` 并校验返回 PIDL 非空。
  - `LibraryFileWatcher` 随入口窗口 `Shown` 启动，使用 `volatile` 状态、`Error` 事件重建自愈及 `Deleted` 150ms 防抖（兼容外部编辑器安全保存）。
- **启动项目与单实例**：启动文件使用 `UseShellExecute` 或 `%WINDIR%\explorer.exe` 绝对路径 + `ArgumentList`（防止参数注入，取消 UAC `1223` 不报错且不计入启动次数）。`StartupManager` 在 `--startup` 模式下不触碰注册表，手动启动先只读核对再按需写入，优先使用固定安装路径。进程通过 `Local\WineCabinet.SingleInstance` 保证单实例。

## 图标与资源管线

- **应用图标**：`WineCabinet.csproj` 将 `$(WineCabinetArtwork)` 原样嵌入为 `WineCabinet.Assets.launcher`（构建前 `ValidateLauncherArtwork` 校验存在性）。`EmbeddedImage` 保留底层 `MemoryStream` 供 `ImageAnimator` 推进 GIF 多帧，绘制共用 `ArtworkRenderer.DrawContained`。
- **项目图标与异步缓存**：`ShellIconProvider` 优先调用 `IShellItemImageFactory::GetImage`（通过 `GetDIBits` 提取 32 位位图以保留 Alpha，无 Alpha 时回退到 `ShellDropHelper.GetIcon`、`Icon.ExtractAssociatedIcon` 与渐变圆占位图）。`ShellIconCache`（上限 256 项 LRU）采用无磁盘 I/O 键查表，并由后台 STA 线程 `WineCabinet.IconLoader` 异步预热与局部刷新。

## 构建、发布与 CI

- `Directory.Build.props` 与 `.editorconfig` 统一 UTF-8、CRLF、文件作用域命名空间、可空引用与确定性构建；`app.manifest` 声明 `asInvoker` 与 `longPathAware`。
- 发布配置（`win-x64.pubxml` / `win-arm64.pubxml`）启用自包含、单文件压缩与本机库自解压（关闭 trimming，嵌入调试符号）。
- `scripts/install.ps1` 仅检测当前 `SessionId` 进程后覆盖安装、校验 SHA256 并通过 `scripts/startup-registry.ps1`（CIM `StdRegProv`）交叉核对注册表视图；`Start Wine Cabinet.bat` 使用绝对系统路径并在随机临时目录校验微软签名后引导安装 .NET 10 SDK。
- `.github/workflows/build.yml` 与 `release.yml` 通过环境变量传递标签与版本号以防脚本注入，验证构建、测试与双架构单文件打包并生成 `SHA256SUMS.txt`。

## 失败处理与降级

| 场景 | 降级行为 |
| :--- | :--- |
| `library.json` 损坏 | 备份为 `.corrupt` 并以空清单启动 |
| `settings.json` / `position.json` 异常 | 使用九宫格 / 右侧默认位置；写盘失败仅本次会话有效 |
| 视觉样式激活失败 | 记录原因并以无主题外观继续启动 |
| 托盘图标 / 注册表写入失败 | 跳过托盘图标或提示原因，核心窗口照常可用 |
| 原生 Shell 菜单加载失败 | 显示标明原因的基本操作降级菜单 |
| 托管文件已外部消失 | 恢复操作时直接移除失效条目 |
| 启动异常 / UI 线程未处理异常 | 启动失败写 `startup-error.log` 弹窗后返回退出码 `1`；UI 异常弹窗提示不退出 |

## 测试策略与仓库卫生

- **自动化回归（`tests/WineCabinet.Tests`）**：无第三方依赖的可执行程序（成功返回 `0`，失败返回 `1`），覆盖排序交换与点击提升、3×3 / 4×4 槽位规则、配置文件读写与损坏备份、多屏坐标恢复与未移动不写盘、拖拽决策与左键规则、内嵌多帧 GIF 与托盘/contain 绘制、`DpiScale` / `FlyoutLayout` 零重叠 / `FlyoutAnimation` 径向插值、`AppTheme` 对比度、`ShellIconProvider` / `ShellIconCache` 异步预热与淘汰、CIDA/PIDL 边界校验、`ExtractClsid` 校验、保留设备名与大小写重命名、文件恢复与目录监控，以及真实系统 Shell 菜单查询（不清空回收站或删除系统项）。
- **真实桌面冒烟项**：分层圆角阴影渲染、径向展开/收起流畅度、右键菜单动态扩展与提权、OLE 跨页拖放、真实多显示器 DPI 切换、开机自启动与单实例互斥。
- **仓库卫生**：`.gitignore` 排除 `bin`、`obj`、`artifacts`、`.dotnet-home`、`.nuget` 与各类局部产物；图标源文件仅放 `assets/source`；文档只保留当前行为与仓库相对/环境变量路径。
