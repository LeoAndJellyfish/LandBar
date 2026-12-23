# 开发与构建

## 环境

- Windows 10 2004（build 19041）及以上，或 Windows 11。
- [global.json](https://github.com/LeoAndJellyfish/LandBar/blob/main/global.json) 指定的 .NET 10 SDK（当前为 10.0.403）。
- Windows SDK，提供 `MakeAppx.exe`；签名构建还使用 `SignTool.exe`。
- PowerShell 7（`pwsh`），用于测试、构建和打包脚本。
- Python 3.10+，用于发布校验和额度示例的隔离测试。实际查询需要安装对应 CLI 并登录账号。

发布目标为 `win-x64`，应用项目使用 `net10.0-windows10.0.19041.0`。发布包自带 .NET 运行时。Python 与 Pillow 用于重新生成图标，常规编译使用仓库中已生成的资源。

## 编译与预览

```powershell
git clone https://github.com/LeoAndJellyfish/LandBar.git
cd LandBar
dotnet build src/LandBar/LandBar.csproj -c Release
dotnet run --project src/LandBar -c Release -- --demo --preview
```

`--demo` 使用内置通知与媒体示例，停用系统来源；`--preview` 提供任务栏入口，便于桌面调试。日常模式保持托盘入口和无焦点置顶。

## 测试

### CI 检查

```powershell
./scripts/Test.ps1
```

稳定检查覆盖核心调度、插件协议与真实子进程、智能排布几何、版本比较、下载校验、插件更新和失败恢复，以及媒体排序、封面内容缓存、动画数学、弹簧、配色、嵌入字体和额度示例。更新测试通过模拟 HTTP 响应和临时目录运行。CI 同时构建应用和发布包，验证版本、归档内容与校验记录。 [工作流配置](https://github.com/LeoAndJellyfish/LandBar/blob/main/.github/workflows/ci.yml)

执行 `dotnet run --project tests/LandBar.Updates.Tests -c Release -- --live` 可单独检查 GitHub 正式版本信息。交互测试中的 `Test-Windows.ps1` 仅向排布器传入夹具创建的透明窗口句柄，覆盖最大化还原、最小化与关闭后撤销。

### 交互桌面检查

```powershell
./scripts/Test.ps1 -IncludeDesktop
```

该选项额外运行空闲形态、媒体静默更新、悬停计时、插件交互与声明式视图、预览、输入、自动收起、过渡与置顶检查。检查会创建隔离测试窗口，需要可交互的 Windows 桌面会话。系统媒体检查单独运行：

```powershell
dotnet run --project tests/LandBar.Media.Tests -c Release
```

媒体检查在独立子进程中创建两个无音频的 Windows 媒体会话，覆盖同曲封面更新、延迟到达、移除、双会话隔离与独立播放控制。测试结束后检查会话与子进程均已释放。追加 `-- --cache-only` 可单独运行封面缓存检查。实际应用来信、播放器切歌、授权状态与不同桌面环境应分别复核。

## 构建发布目录

```powershell
./scripts/Build.ps1
./scripts/Package.ps1
```

`Build.ps1` 先请求当前 `dist/app` 中的 LandBar 正常退出，再发布自包含程序，构建稀疏身份包并整理安装脚本。普通本地构建产物位于 `dist`。

`Package.ps1` 从独立构建目录按白名单整理发布文件，保留正在运行的 `dist` 实例。默认在 `releases` 生成 `LandBar-v<Version>-win-x64.zip`、`LandBar-plugins-v<Version>.zip` 与 `SHA256SUMS.txt`。插件包与主包的 `app/PluginExamples` 文件逐字节一致。可使用 `-Version v0.9.0` 校验指定版本，或通过 `-OutputDirectory` 指定输出目录。

归档包含应用、身份文件、安装／启动／卸载脚本、使用文档、图片及第三方声明。本地通知、封面缓存、运行诊断和历史构建产物留在发布包之外。

在本机注册并运行普通构建：

```powershell
./dist/Install.ps1
```

未签名开发包的注册要求已启用 Windows 开发者模式。构建和安装脚本按现有状态执行检查。

## 签名构建

证书主题需与身份包发布者 `CN=LandBar` 一致，证书由目标电脑信任。

```powershell
./scripts/Build.ps1 -SigningCertificateThumbprint <证书指纹>
./dist/Install.ps1 -SignedPackagePath ./dist/LandBar.identity.msix
```

私钥与证书凭据留在构建环境中。公开工作流生成未签名开发包。

## 发布约定

1. 在 `src/LandBar/LandBar.csproj` 更新 `Version`，提交代码与相应说明。
2. 确认该提交的 Windows CI 通过。
3. 创建与版本一致的 `v<Version>` 标签，例如 `v0.9.0`，推送该标签。
4. [Release 工作流](https://github.com/LeoAndJellyfish/LandBar/blob/main/.github/workflows/release.yml)校验标签与项目版本，再构建并上传 ZIP 和校验记录。
5. [发布校验工作流](https://github.com/LeoAndJellyfish/LandBar/blob/main/.github/workflows/verify-release.yml)从公开地址下载 ZIP 与校验文件，检查版本、归档内容和 SHA-256；也可在 Actions 中指定标签手动运行。

发布阶段以 GitHub Actions 生成的文件为准。身份注册、首次授权弹窗和实际桌面行为在交互环境中复核。

### 独立发布插件资源包

1. 递增发生变化的插件清单 `version`，格式为 `X.Y.Z`。修改清单、脚本或随附资源时均须递增。宿主按插件版本判断是否替换已安装副本。
2. 选择高于既有资源包和主程序的版本号，运行 `./scripts/Package.ps1 -PluginsOnly -Version 0.9.1`。默认写入 `releases/plugins`。自定义输出目录应与主包分开，避免覆盖校验文件。
3. 独立发布使用 `plugins-v0.9.1` 形式的标签。手动创建 GitHub 正式 Release，上传 `LandBar-plugins-v0.9.1.zip` 与 `SHA256SUMS.txt`，设置 `--latest=false`。在 Verify Release 工作流中输入同一标签验收。下一版主程序应包含这些改动并使用更高版本号。

客户端匿名读取最近 100 条 Release，按三段数字比较正式版。主程序接受 `vX.Y.Z`，资源包同时接受 `vX.Y.Z` 和 `plugins-vX.Y.Z`，同号时优先主程序随附资源。下载时校验官方仓库的文件地址、大小和 SHA-256。增加插件或更改文件布局时同步修改 `LandBar.csproj`、`PluginResources.cs`、`Package.ps1` 和 `Verify-Release.py` 的白名单，并发布兼容的新宿主。

## 代码结构

| 路径 | 内容 |
| --- | --- |
| `src/LandBar.Core` | 有界提示队列、轮换、通知清理与无操作期限 |
| `src/LandBar.Plugins` | 插件清单、进程生命周期、JSON Lines 协议与资源限额 |
| `src/LandBar/Services` | Windows 通知、系统媒体、设置与缓存 |
| `src/LandBar/Presentation` | 弹簧、内容过渡、圆角裁切、配色和置顶维护 |
| `src/LandBar/MainWindow.xaml` | 胶囊、活动页、控制中心与设置界面 |
| `packaging` | 应用身份清单与 Windows 图标资源 |
| `tests` | 核心测试及 Windows 集成／桌面检查 |
| `scripts` | 构建、测试、打包、安装与资源生成 |

动画采用固定透明原生宿主，内部外壳围绕顶部中心变化。内容保持固定排版，旧内容退场、新内容在裁切范围内淡入。置顶恢复按窗口事件检查，排序调整保留焦点与几何尺寸。

## 资源与平台接口

- 图标源：`src/LandBar/Assets/Brand/`；生成脚本：`scripts/Generate-BrandAssets.py`。
- 字体：应用内置 Noto Sans SC，字重为 400／600，许可与静态化说明见 [字体资源](https://github.com/LeoAndJellyfish/LandBar/blob/main/src/LandBar/Assets/Fonts/README.md)。
- 第三方分发说明：[THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)。
- 通知接口：[Microsoft UserNotificationListener](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener)。
- 媒体接口：[Microsoft GSMTC](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager)。
- 身份包：[Microsoft 桌面应用包身份](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps)。

## 插件开发

插件通过独立进程接入，使用 stdin/stdout 交换 UTF-8 JSON Lines。插件可以发布和撤回卡片、创建独立命名标签，或通过声明式节点替换页面、添加收起态组件。侧边组件使用 `idle.widget`，必须声明 `placement.defaultSide` 和 `placement.allowedSides`，允许固定单侧或由用户选择左右侧。宿主负责布局与动画，插件负责数据和业务逻辑。

收缩模式通过统一组件选择显示内置时钟、播放器封面或插件的 `idle.*` 视图。插件视图默认可独立显示，可通过可选字段 `allowStandalone: false` 退出；宿主在握手中提供 `standaloneWidgets` 能力。收缩选择与普通左右侧绑定独立保存，所选来源不可用时回退到时钟，恢复后重新显示原选择。插件协议仍使用版本 1，已有组件无需迁移。

清单、协议、开发示例及限制见 [插件开发文档](plugins.md)。可运行的示例位于 `samples` 下的屏幕分布、专注计时、像素伙伴、Codex 额度和 Gemini 额度目录。

用户插件目录位于 `%LOCALAPPDATA%\LandBar\Plugins`。构建与打包按白名单收录公开示例源码。用户插件、视图绑定、账号凭据及额度快照留在本机。
