# 内存助手

内存助手是一款面向 Windows 的轻量内存优化工具，使用 C#、WPF 与原生 Windows API 开发，项目以 .NET Framework 4.0 为兼容目标构建，运行时需要 .NET Framework 4.5 或更高版本。它提供分等级内存清理、自动优化、进程排除、全局热键和系统托盘百分比读数。

> 底层 Windows 内存管理逻辑遵循 GPL-3.0，许可与来源说明见 [LICENSE](LICENSE) 及文末致谢。

## 界面

主界面采用与紧凑模式同宽的 372 DIP 窄版布局：各分组自上而下排列，设置与内存区域的复选框采用两列平铺，过长标签在单元格内省略并可悬停查看全文；排除进程的选择与添加同排。默认尺寸下全部控件直接列出，不使用页面滚动；当屏幕可用高度不足以容纳全部内容时，中间内容区按需显示滚动条，底部内存统计和优化操作始终固定可见。行距经过压缩。切换紧凑模式时，窗口高度以缓动动画平滑展开或收起。

![主界面暗色](assets/screenshots/main-window-dark.png)

![显示虚拟内存](assets/screenshots/main-window-virtual-memory.png)

浅色主题与紧凑模式：

![浅色主题](assets/screenshots/main-window-light.png)

![紧凑模式](assets/screenshots/compact-mode.png)

## 特色

- iOS 风格视觉：圆角分组卡片、圆形勾选、蓝色滑块、胶囊主操作按钮和拨动开关。
- 默认尺寸无页面滚动的精简 WPF 界面，屏幕高度不足时中间内容区按需滚动；完整界面与紧凑模式同为 372 DIP 宽；设置和内存区域采用两列选项平铺以压缩高度。
- 物理内存、虚拟内存使用圆弧进度显示，保留使用量与可用量摘要。
- 应用图标为蓝色玻璃底板、RAM 内存条与清扫刷组合图案。
- 托盘图标独立显示为深蓝圆角底板、青蓝进度环和放大的内存占用数字，针对 16px 托盘尺寸优化；优化过程中高亮圆弧旋转。
- 支持轻度、标准和深度优化等级，也可手动勾选内存区域。
- 支持进程排除、自动优化、全局热键、开机启动、低优先级运行、托盘菜单和通知。
- 多语言界面、轻/暗主题、字号调节，以及带高度缓动动画的紧凑模式。
- 保留 `WinMemoryCleaner.exe` 文件名，以兼容已有服务、计划任务、注册表与单实例配置。

托盘实际尺寸与主图标：

![托盘百分比](assets/screenshots/tray-percent-readability.png)

![应用图标](assets/screenshots/app-icon.png)

## 下载与运行

推荐从 [Releases](https://github.com/L-Z-M-Happy/memory-assistant/releases/latest) 下载：

- `MemoryAssistant-3.0.8.zip`：解压后运行。
- `WinMemoryCleaner.exe`：单文件可执行程序，也可从仓库 `dist/` 中获取。

程序需要 **管理员权限** 才能清理系统内存，启动时会出现 UAC 提示。运行时需要 **.NET Framework 4.5 或更高版本**（Windows 10/11 通常已自带 4.8；WPF 静态属性绑定依赖 4.5+ 运行时）。

> 本构建没有使用上游官方 Authenticode 签名，Windows SmartScreen 可能提示未知发布者。仓库同时提供源码，可自行检查或编译。

内存清理会改变系统缓存和工作集状态，请根据实际需要选择优化等级。深度清理可能带来短暂的磁盘活动和页面重新加载。

## 从源码构建

项目位于 `src/`：

```text
src/
  Core/          设置、优化策略、启动任务与系统集成
  Interop/       Windows/NT API 与系统 P/Invoke
  Service/       内存、通知与热键服务
  View/          WPF 窗口、控件与主题入口
  ViewModel/     主界面状态、命令和自动优化逻辑
  Resources/     语言、主题与图标资源
  Test/          NUnit 2.6.4 回归测试
```

构建入口为 `src/WinMemoryCleaner.sln`，项目以 .NET Framework 4.0 兼容目标构建，运行时要求 .NET Framework 4.5 或更高版本。先还原 NuGet 包，再使用 Visual Studio 或 MSBuild 构建 `Release | AnyCPU`。

当前工作区的构建、验证和已知限制记录在 [LOCAL_BUILD.md](LOCAL_BUILD.md)；架构说明见 [ARCHITECTURE.zh-CN.md](ARCHITECTURE.zh-CN.md)。

## 验证

- Release 构建成功，0 错误。
- NUnit 回归集 **546 项全部通过**，包含 30 种语言资源完整性、托盘图标生命周期、优化锁回收、受保护路径和设置防抖持久化回归。
- WPF 窗口探针覆盖暗色、浅色、显示虚拟内存、大字号、低高度滚动、多语言标签省略和紧凑模式伸缩动画。
- 当前构建未执行真实全局内存清理、服务安装或计划任务写入；严格静态分析仍需在具备完整规则集的构建环境中验证。

本仓库的 `dist/` 目录保留了可运行构建产物，便于直接试用。

## 致谢与许可

- 底层 Windows 内存管理实现致谢开源项目 [IgorMundstein/WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner)。
- 许可证：[GNU General Public License v3.0](LICENSE)。

界面布局、iOS 风格控件、图标、托盘百分比显示和构建验证流程为本项目的独立设计。
