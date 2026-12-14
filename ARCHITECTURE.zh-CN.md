# WinMemoryCleaner 二次开发版综合架构说明

## 1. 项目概览

本仓库是基于上游 WinMemoryCleaner 3.0.8 的本地二次开发版本。它使用 C# 4、.NET Framework 4.0、WPF 和 Windows 原生 API；运行时自动更新已移除，并加入轻度、标准、深度三级优化和可保存的自定义内存区域。具体本地行为以本文件、[本地版本说明](LOCAL_BUILD.md) 和 `src/` 实现为准。README 中的上游下载地址不代表本地构建产物。

同一个 `WinMemoryCleaner.exe` 根据启动参数运行桌面界面、一次性静默优化、Windows 服务安装/卸载、服务本体或配置重置。

```mermaid
flowchart LR
    A[App.xaml.cs 启动入口] --> B[StartupOptions 参数分流]
    B -->|桌面| C[WPF View 与 MainViewModel]
    B -->|单次优化| D[OptimizationPolicy]
    B -->|Windows 服务| E[WinService]
    C --> D
    E --> D
    D --> F[ComputerService]
    F --> G[WindowsMemoryApi]
    G --> H[Windows API / NT API / 卷 I/O]
    C --> I[Settings 与桌面集成]
    E --> I
    I --> J[注册表 / 任务计划程序 / SCM]
```

## 2. 目录职责

| 路径 | 职责 |
|---|---|
| `src/App.xaml`、`src/App.xaml.cs` | WPF 应用、单实例协调、启动模式分流、托盘图标生命周期、异常入口。 |
| `src/View/` | WPF 窗口、对话框和托盘菜单控件；XAML 定义布局，代码后置处理窗口事件。 |
| `src/ViewModel/` | UI 状态、命令、自动优化监控、异步执行门控、完成状态及设置交互。 |
| `src/Core/` | 启动参数、优化策略、配置和注册表存储、任务计划程序、桌面快捷方式、重置迁移、日志、本地化及依赖容器。 |
| `src/Service/` | 内存操作编排、托盘通知、全局热键等应用服务。 |
| `src/Interop/` | Windows 原生函数声明、结构体和内存 API 适配器。 |
| `src/Model/`、`src/Interfaces/` | 配置/内存/日志/本地化模型及可替换的服务边界。 |
| `src/WindowsService/` | SCM 生命周期、定时检查、服务安装卸载及受保护的服务 EXE 部署。 |
| `src/Resources/` | 内嵌多语言 JSON、图标、主题和其他 WPF 资源。 |
| `src/Test/` | NUnit 测试；通过内存设置存储、替身服务和假任务存储覆盖逻辑边界。 |
| `docs/` | 独立的项目网站及图片、CSS 构建资源，不参与桌面程序的主要执行链。 |
| `.github/workflows/` | Windows CI 构建、测试和 UI 场景工作流。 |

## 3. 启动与运行模式

`App.OnStartup` 通过 `StartupOptions.Parse` 解析参数，并在桌面、静默操作、安装、卸载、服务、重置之间分流：

- 不带参数：创建 WPF 主窗口、ViewModel、托盘图标和系统监控。
- `/Light`、`/Standard`、`/Deep` 或 `/Level:<等级>`：按指定预设执行一次静默优化，不改写 GUI 保存的默认等级。
- `/WorkingSet` 等显式内存区域参数：按参数指定区域执行一次优化。
- `/Install`、`/Uninstall`：通过 .NET 安装器和 SCM 安装或移除服务。
- `/Service`：作为服务进程运行。
- `/Reset`：在桌面程序已关闭的情况下重置配置并同步桌面集成状态。

桌面模式由 `ViewModelLocator` 组合 `MainViewModel`、`ComputerService`、`NotificationService` 和热键服务。依赖容器很轻量，负责创建和保存单例；接口用于将 Windows API、配置存储、通知和任务操作替换为测试对象。

## 4. 内存优化执行链

### 4.1 策略选择

`OptimizationPolicy.Capture` 在配置锁内读取等级、自定义标记和内存区域，得到一次不可变的 `OptimizationSelection`。策略将区域限制在当前操作系统支持的能力中，并确保完整待机列表与低优先级待机列表互斥。

手动按钮、热键、托盘菜单/中键、自动优化、服务调度和静默等级命令共享策略实现。静默等级命令显式要求的等级不会被 GUI 的自定义区域覆盖。

| 等级 | 默认操作范围 | 运行影响 |
|---|---|---|
| 轻度 | 低优先级待机页、重复页合并 | 范围较小；旧系统按支持能力回退。 |
| 标准 | 轻度范围、进程工作集、系统文件缓存 | 进程可能重新载入被移出的页面。 |
| 深度 | 完整待机列表、工作集、系统文件缓存、重复页合并、修改页写回、固定卷缓存写回、注册表缓存 | 可能带来更多页面载入和磁盘 I/O；应根据实际负载手动选择或明确配置自动运行。 |

自定义范围可逐项保存。进程排除列表仅影响工作集逐进程清理，不会屏蔽共享系统缓存操作。

### 4.2 服务执行

`ComputerService.Optimize` 按固定操作顺序逐区域执行。每个区域独立捕获异常并写入 `OptimizationAreaResult`，所以某一区域失败不会阻止后续区域继续尝试。最终结果和耗时写入日志；全部选择为空时不执行清理。

`WindowsMemoryApi` 是原生边界：读取内存状态、启用所需特权、调用系统信息 API、刷新系统文件缓存、枚举固定卷并刷新卷缓存、获取进程并清理工作集。该边界可能触发页面重新载入或较高 I/O，测试替身通过接口避免在单元测试中执行真实全局清理。

### 4.3 自动调度

桌面 `MainViewModel` 在后台监控循环中检查定时和低内存条件，并通过互斥门控避免重叠优化。低内存触发使用当前成功读取的内存采样；读取失败不会沿用旧样本。

`WinService` 使用一分钟计时器，每次检查先重载注册表设置；同一时刻最多一个回调执行。定时优化和低内存优化按配置触发。服务停止时先阻止新回调，再等待进行中的操作，最多等待 30 秒，超时会恢复此前调度状态。

服务安装会关闭桌面自启动、设置低进程优先级并关闭托盘优化通知。**定时和低内存触发值为 0 表示禁用；安装服务会保留 0，不再静默把它们改成每日一次和 10%。**非零值和所选优化范围仍按配置使用。

## 5. 配置和系统集成

### 5.1 设置存储

`Settings` 是静态配置门面，启动时从 `RegistrySettingsStore` 读取设置，默认写入 `HKLM\Software\WinMemoryCleaner`。存储通过全局命名互斥锁协调不同进程的读取和写入；设置层跟踪基线，只写增量变化。进程排除项和普通值分开处理，以避免并发保存覆盖其他进程新增的排除项。

关键配置保存失败会记录并通过现有通知渠道报告；重置、服务配置和桌面集成设置使用显式错误传播及补偿恢复。运行程序需要清理操作所需的管理员权限，清单位于 `src/app.manifest`。

### 5.2 自启动任务

现代 Windows 使用当前用户 SID 派生的任务名，登录时以交互令牌启动当前程序路径。`DesktopIntegration` 负责 COM Task Scheduler 边界，`StartupTasks` 负责任务 XML 的身份校验、注册后验证、旧任务迁移和失败补偿；Windows XP 分支使用当前用户 Run 注册表项。

当前版本的任务同步具备以下特性：

- 已启用且路径、身份、触发器和运行级别均匹配时不重复改写任务。
- 注册失败且错误明确表示任务文件缺失时，保留原任务快照后尝试删除并重建；任何后续失败仍进入补偿恢复。
- 任务读取、注册、重建、验证、删除及连接阶段在错误链中带有阶段信息。
- 桌面启动时会同步已保存的自启动偏好；失败时向用户显示通知并保留错误日志。保存的开关代表用户期望状态，通知说明当前 Windows 任务未同步成功。
- 托盘菜单新增“设置”入口，可恢复已经隐藏的主窗口。

任务计划程序与程序设置是两个独立状态。只看到配置开关开启，不能证明系统任务实际可运行；应结合应用通知/日志与任务动作路径核对。

### 5.3 Windows 服务部署

服务以 `WinMemoryCleaner /Service` 参数运行。`ServiceDeployment` 将 EXE 放到受保护的 Program Files 子目录，使用临时文件、哈希校验和有限重试替换，避免覆盖仍映射中的旧映像。安装、服务启动和 SCM 的完整生命周期应在目标 Windows 环境验证；逻辑单元测试使用替身，不会模拟所有真实服务控制管理器行为。

## 6. 关键数据与控制流

一次桌面或服务优化可概括为：

1. 入口确定触发原因和策略来源。
2. `OptimizationPolicy` 读取配置并过滤操作系统不支持的区域。
3. `ComputerService` 建立逐区域结果，报告进度并执行相应动作。
4. `WindowsMemoryApi` 调用原生 API 或固定卷 I/O。
5. `ComputerService` 汇总成功/失败、耗时并记录日志。
6. 桌面 ViewModel 更新统计、完成事件、窗口和通知；服务仅记录后台运行结果。

## 7. 维护约定

1. `src/WinMemoryCleaner.csproj` 使用**显式 Compile 清单**。新增 `.cs` 文件必须加入主项目清单；测试项目使用通配符。
2. 新增内存区域时同步更新 `Enums.Memory.Areas`、`OptimizationPolicy` 支持/预设过滤、`ComputerService` 操作、`WindowsMemoryApi` 或原生声明、UI 显示/选择和回归覆盖。
3. 新增本地化字段时更新 `Localization` 数据模型和所有语言 JSON。加载器会拒绝缺少值的语言文件；若要对旧自定义语言文件兼容，必须提供明确的默认值/迁移策略。
4. 维持 C# 4 和 .NET Framework 4.0 目标；新增语法、API 或依赖前先确认目标框架支持。
5. 对任务计划程序、SCM、管理员权限和全局内存操作，区分可注入边界测试与真实 Windows 集成验证；不得把替身测试描述为真实系统操作验证。
6. 保持自动行为可见且可恢复。深度清理和服务调度涉及真实页面回收及磁盘活动，任何默认值变更都应审视对用户现有配置的影响。

## 8. 构建与验证

在 Windows、已安装 Visual Studio Build Tools/MSBuild 和 NuGet 的环境中，从仓库根目录执行：

```powershell
nuget restore src\WinMemoryCleaner.sln
msbuild src\WinMemoryCleaner.sln /m /p:Configuration=Release /p:Platform="Any CPU"
```

项目将警告视为错误，目标框架为 .NET Framework 4.0，使用强名称签名。CI 还运行 NUnit 测试和 WPF UI 场景（见 `.github/workflows/ci.yml`）；本地完整测试命令与工具位置以该工作流为准。非 CI 的某些 MSBuild 路径会检查管理员权限并可能安装 .NET 4.0 参考程序集，构建前应阅读 `src/WinMemoryCleaner.csproj` 中相应目标。

逻辑测试不执行真实工作集清理、全局缓存清理、卷写回、任务注册或 SCM 安装。真实系统集成验证应在明确的 Windows 测试环境进行，并分别记录系统版本、权限、操作结果和回滚方式。
