<div align="center">
  <img src="assets/banner.png" alt="内存助手 — 轻量、清晰、顺手的 Windows 内存优化体验" width="100%">
</div>

<div align="center">
  <img src="assets/badges/windows.png" height="28" alt="Windows 10 / 11">
  <img src="assets/badges/dotnet.png" height="28" alt=".NET Framework 4.5+">
  <img src="assets/badges/languages.png" height="28" alt="30 languages">
  <img src="assets/badges/tests.png" height="28" alt="548 tests passed">
  <img src="assets/badges/license.png" height="28" alt="GPL-3.0">
</div>

<br>

<p align="center">
  <strong>内存助手</strong> 是一款面向 Windows 的轻量内存优化工具。用 iOS 风格的清爽界面，把分等级内存清理、自动优化、进程排除、全局热键和托盘百分比读数，装进一个 372 DIP 宽的紧凑窗口里。
</p>

<p align="center">
  <a href="https://github.com/L-Z-M-Happy/memory-assistant/releases/latest"><img src="assets/badges/download.png" height="52" alt="下载最新版 v3.0.8"></a>
  &nbsp;&nbsp;
  <a href="https://github.com/L-Z-M-Happy/memory-assistant/tree/main/src"><img src="assets/badges/source.png" height="52" alt="浏览源码"></a>
</p>

## 为什么选择内存助手

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>🎛 372 DIP 窄版布局</h3>
      <p>完整界面与紧凑模式同宽。设置和内存区域两列平铺，默认尺寸列出全部控件、无需滚动；屏幕高度不足或字号放大时，中间内容区按需滚动，底部内存统计与优化按钮始终固定可见。</p>
    </td>
    <td width="50%" valign="top">
      <h3>⚡ 三种等级 + 手动控制</h3>
      <p>轻度、标准、深度预设一键切换，也可以逐项勾选内存区域。进程排除只影响工作集清理，自动优化、全局热键和低优先级运行均可按需开启。</p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🍃 iOS 风格界面</h3>
      <p>圆角卡片、圆形勾选、蓝色滑块、拨动开关与胶囊主按钮。支持暗色 / 浅色主题、字号调节、30 种语言，以及带缓动动画的紧凑模式。</p>
    </td>
    <td width="50%" valign="top">
      <h3>📊 圆弧内存统计</h3>
      <p>物理内存与虚拟内存使用圆弧进度展示，保留使用量与可用量摘要。一眼看清当前状态，再决定是否执行清理。</p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🔵 圆环百分比托盘</h3>
      <p>针对 16 px 托盘尺寸优化的圆环读数，小尺寸依旧清晰。优化过程中高亮圆弧旋转提示进度；托盘左键显示 / 隐藏窗口，右键菜单直接优化。</p>
    </td>
    <td width="50%" valign="top">
      <h3>🛡 安全与可靠</h3>
      <p>启动任务与服务安装仅允许在受保护的 Program Files 路径运行，并校验所有者、写入 ACL 与重解析点。设置防抖保存，548 项回归测试覆盖关键路径。</p>
    </td>
  </tr>
</table>

## 界面赏析

![内存助手界面：暗色主题、虚拟内存卡片与浅色主题](assets/showcase.png)

<table>
  <tr>
    <td width="38%" valign="top">
      <img src="assets/showcase-compact.png" alt="紧凑模式：372 × 201 DIP" width="100%">
    </td>
    <td width="62%" valign="top">
      <img src="assets/tray-showcase.png" alt="圆环百分比托盘图标" width="100%">
    </td>
  </tr>
</table>

<details>
<summary>查看单张界面原图</summary>

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="assets/screenshots/main-window-dark.png" alt="暗色主题主界面" width="100%">
      <p align="center"><sub>暗色主题 · 372 × 657 DIP</sub></p>
    </td>
    <td width="50%" valign="top">
      <img src="assets/screenshots/main-window-virtual-memory.png" alt="显示虚拟内存卡片" width="100%">
      <p align="center"><sub>显示虚拟内存 · 372 × 707 DIP</sub></p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="assets/screenshots/main-window-light.png" alt="浅色主题主界面" width="100%">
      <p align="center"><sub>浅色主题 · 372 × 657 DIP</sub></p>
    </td>
    <td width="50%" valign="top">
      <img src="assets/screenshots/compact-mode.png" alt="紧凑模式" width="100%">
      <p align="center"><sub>紧凑模式 · 372 × 201 DIP</sub></p>
    </td>
  </tr>
</table>

</details>

## 下载与运行

| 文件 | 说明 |
| --- | --- |
| [`MemoryAssistant-3.0.8.zip`](https://github.com/L-Z-M-Happy/memory-assistant/releases/latest) | 推荐下载：解压后运行，包含 EXE、README 与 LICENSE |
| [`WinMemoryCleaner.exe`](https://github.com/L-Z-M-Happy/memory-assistant/releases/latest) | 单文件可执行程序，也可从仓库 `dist/` 中获取 |

> [!NOTE]
> 程序需要 **管理员权限** 才能清理系统内存，启动时会出现 UAC 提示。运行时需要 **.NET Framework 4.5 或更高版本**；项目以 .NET Framework 4.0 为兼容目标构建，Windows 10/11 通常已自带 4.8。

> [!WARNING]
> 本构建没有使用上游官方 Authenticode 签名，Windows SmartScreen 可能提示未知发布者。仓库同时提供源码，可自行检查或编译。内存清理会改变系统缓存和工作集状态，深度清理可能带来短暂的磁盘活动和页面重新加载，请根据实际需要选择优化等级。

## 从源码构建

项目位于 `src/`，使用 C# 与 WPF 开发：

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

构建入口为 `src/WinMemoryCleaner.sln`。项目以 .NET Framework 4.0 兼容目标构建，运行时要求 .NET Framework 4.5 或更高版本。先还原 NuGet 包，再使用 Visual Studio 或 MSBuild 构建 `Release | AnyCPU`。

更多资料：[构建与验证记录](LOCAL_BUILD.md) · [架构说明](ARCHITECTURE.zh-CN.md)

## 验证与质量

| 项目 | 结果 |
| --- | --- |
| Release 构建 | 0 错误 |
| NUnit 回归测试 | **548 项全部通过** |
| 真实 WPF 探针 | 暗色 / 浅色 / 虚拟内存 / 紧凑 / 大字号 / 低高度滚动 / 多语言标签省略 / 伸缩动画 |
| 重点回归 | 30 种语言资源完整性、托盘图标生命周期、优化锁回收、受保护路径、设置防抖持久化 |

当前构建未执行真实全局内存清理、服务安装或计划任务写入；严格静态分析仍需在具备完整规则集的构建环境中验证。完整记录见 [LOCAL_BUILD.md](LOCAL_BUILD.md)。

## 致谢与许可

- 底层 Windows 内存管理实现致谢开源项目 [IgorMundstein/WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner)。
- 许可证：[GNU General Public License v3.0](LICENSE)。

界面布局、iOS 风格控件、图标、托盘百分比显示和构建验证流程为本项目的独立设计。

<div align="center">
  <sub>内存助手 · 让 Windows 内存管理更清爽</sub>
</div>
