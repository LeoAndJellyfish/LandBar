# 安装与使用

## 系统要求

| 项目 | 要求 |
| --- | --- |
| Windows | Windows 10 2004（build 19041）及以上，或 Windows 11 |
| 架构 | x64 |
| 运行时 | 发布包已包含 .NET 运行时和字体 |
| 首次安装 | 当前未签名开发包需要 Windows 开发者模式 |
| 通知内容 | 来源应用需向 Windows 通知中心提交消息，并授予 LandBar 通知访问权限 |

## 首次安装

### 方式一：安装器（推荐）

1. 打开 [最新 Release](https://github.com/LeoAndJellyfish/LandBar/releases/latest)，下载 `LandBar-Setup-vX.Y.Z.exe` 并运行。默认安装至 `%LOCALAPPDATA%\Programs\LandBar`，无需管理员权限，并创建开始菜单快捷方式和卸载项。
2. 也可在 WinGet 清单合入后通过命令行安装：

```powershell
winget install LeoAndJellyfish.LandBar
```

3. 若已开启 Windows 开发者模式，安装器会自动完成应用身份注册；未开启时安装器会干净跳过身份注册（不会报错或弹窗），启用开发者模式后可在安装目录运行 `安装并启动.cmd` 补全注册，以获取通知访问权限。
4. 右键胶囊或单击托盘中的 **LandBar**，进入“控制中心 → 设置”，授予通知访问权限。

### 方式二：便携 ZIP

1. 打开 [最新 Release](https://github.com/LeoAndJellyfish/LandBar/releases/latest)，下载 Windows x64 ZIP。
2. 完整解压至长期保留的目录，例如 `D:\Apps\LandBar`。保留 `app`、`identity` 和启动／安装脚本之间的目录关系。
3. 在 Windows 设置中搜索“开发者模式”，按系统提示手动开启。安装脚本会检查该状态。
4. 双击 `安装并启动.cmd`。脚本为 LandBar 注册应用身份，然后启动悬浮栏。
5. 右键胶囊或单击托盘中的 **LandBar**，进入“控制中心 → 设置”，授予通知访问权限。

双击 `启动.cmd` 可再次运行。设置页可开启“登录 Windows 时启动”。媒体展示使用系统媒体会话，播放器提供会话后即可显示。

应用身份关联解压目录。移动目录后，在新位置重新运行 `安装并启动.cmd`。

## 更新

### 检查版本

自 v0.9.0 起，右键胶囊，进入 **控制中心 → 版本更新**。托盘菜单、设置页和插件管理页也有更新入口。默认在启动约 12 秒后检查一次，此后每 24 小时检查一次。可关闭自动检查，保留手动“检查更新”。

检查通过 HTTPS 匿名读取 GitHub 正式发布信息，跳过草稿及预发布版。版本比较在本机完成，插件列表和窗口信息留在本机。检查失败时，更新页显示网络或校验提示，可稍后重试。

### 主程序

1. 有新版时，点击“下载新版”。校验通过后点击“打开目录”查看 ZIP，默认保存在 `%LOCALAPPDATA%\LandBar\Updates`。旧版用户可从 [Releases](https://github.com/LeoAndJellyfish/LandBar/releases/latest) 下载 `LandBar-vX.Y.Z-win-x64.zip`。
2. 从托盘菜单退出 LandBar，完整解压至固定目录。
3. 运行新目录中的 `安装并启动.cmd`，更新身份注册与运行路径。

显示设置位于 `%LOCALAPPDATA%\LandBar\settings.json`。通知历史保存在进程内存中，退出时清空。若已开启登录启动且更换了解压目录，在设置中关闭后重新开启该选项，更新启动路径。

### 插件资源包

“更新资源包”会下载 `LandBar-plugins-vX.Y.Z.zip`，核对大小、SHA-256、文件清单和启动参数。校验通过后，新安装的官方插件使用该资源包。重启时会重新校验缓存，缓存缺失或损坏时回退至随附资源。新版主程序带有同版或更高版本的资源包时优先使用随附资源。

更新时，LandBar 同步升级已安装的旧版官方插件。若本地资源中已有更高版本，直接点击“更新 N 项”。运行中的相关插件会重启，计时和排布撤销记录等进程内状态会清空。界面绑定及启用选择保留。自定义插件、修改过的源码以及带有额外配置文件的目录保留原状。

更新前的目录保存至 `%LOCALAPPDATA%\LandBar\PluginBackups`。若插件启动握手失败，LandBar 尝试恢复旧文件并重新启动。手动恢复时请先退出 LandBar，备份当前插件目录，再将对应备份放回 `Plugins\<插件 ID>`。

## 验证下载文件

Release 同时提供安装器、ZIP 和 `SHA256SUMS.txt`。在 PowerShell 中计算文件哈希，与同次 Release 的校验记录比较：

```powershell
Get-FileHash .\LandBar-Setup-v0.9.5.exe -Algorithm SHA256
Get-FileHash .\LandBar-v0.9.5-win-x64.zip -Algorithm SHA256
Get-FileHash .\LandBar-plugins-v0.9.5.zip -Algorithm SHA256
```

文件名应对应实际下载的版本。

## 通知与媒体

### Windows 通知权限

设置中的“Windows 通知”显示当前授权状态。未授权时点击“授权”；已关闭时可点击“打开设置”，在 Windows 设置中管理访问。成功状态显示“已授权”。

LandBar 读取应用实际提交到 Windows 通知中心的消息，从程序启动后新到达或更新的通知开始展示。“隐藏消息内容”控制岛内正文展示；“暂停弹出提示”暂停新提示。

### 微信、QQ 等应用

当前版本尚无微信正文的独立接入。应用自绘浮窗、任务栏红点、闪烁和声音使用其他渠道；应用若以这些方式提醒，相关正文需进一步适配。QQ 等应用的展示范围也取决于其实际系统通知输出。

### 媒体来源

播放器或浏览器需接入 Windows 系统媒体控制。LandBar 展示该会话提供的曲目、作者、封面与可用控制按钮。同一应用的多个会话分别保留，暂停某一来源后，其他来源保持原有状态。

### 无操作自动收起

在“控制中心 → 设置”选择 1、2、3、4、5 秒或“永不”。选择后即时生效并保存。鼠标位于灵动岛实际可见范围内时暂停倒计时，离开后重新计算完整时长。点击、滚动、键盘输入与新提示重新计时；媒体状态更新继续保持当前展开或收起状态。“永不”会保留展开状态，多条自动提示继续轮换。

### 示例插件

“控制中心 → 插件管理”可安装屏幕分布、专注计时、像素伙伴和额度示例。安装后手动启用，并为收起态组件选择左侧或右侧。额度示例需要 Python 3.10+ 及对应 CLI 的账号登录。Gemini 额度示例自 LandBar 0.8.0 起随包提供。 [Codex 安装说明](https://github.com/LeoAndJellyfish/LandBar/blob/main/samples/codex-balance/README.md) · [Gemini 安装说明](https://github.com/LeoAndJellyfish/LandBar/blob/main/samples/gemini-balance/README.md)

v0.6.0 的侧边插件必须声明支持位置。已安装的旧版像素伙伴等示例按 [迁移说明](plugins.md#旧版侧边插件迁移)更新，用户自行修改的源码应先保留副本。

### 清空消息与预览

“通知”页右上方的“清空消息”清理岛内已接收的通知历史和待展示通知，媒体继续保留。Windows 通知中心维持原有内容。新收到的通知仍可正常进入。

控制中心的预览使用标注“示例”的通知与媒体。预览队列独立，结束预览后恢复真实通知与媒体；在预览中清空消息仅清理示例。

## 卸载

使用安装器安装时，可在 Windows“设置 → 应用 → 已安装的应用”或运行安装目录的 `unins000.exe` 卸载；卸载会自动移除应用身份和登录启动项，并保留 `%LOCALAPPDATA%\LandBar` 中的个人设置。

使用便携 ZIP 时，从托盘菜单退出程序，然后运行解压目录的 `卸载.cmd`。脚本移除 LandBar 应用身份和登录启动项，保留程序文件与显示设置。卸载完成后可自行删除解压目录；清理个人设置时再处理 `%LOCALAPPDATA%\LandBar`。

## 签名分发

公开 Release 当前采用未签名的开发身份包。具备可信代码签名证书的构建者可按 [开发文档](development.md#签名构建)生成签名包，并使用 `Install.ps1 -SignedPackagePath <包路径>` 安装。证书信任与 Windows 安全设置由使用者管理。
