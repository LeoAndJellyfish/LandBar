# LandBar Privacy Policy

**Effective / Last Updated:** 2027-01-01  
**Publisher:** LeoAndJellyfish  
**Product:** LandBar (Windows desktop application, MIT License)  
**Repository:** https://github.com/LeoAndJellyfish/LandBar  
**Language:** English · [简体中文](#landbar-隐私政策)

---

## 1. Overview & No Publisher Telemetry

LandBar is an open-source, local-first Windows desktop floating bar for notifications, media controls, and optional plugins.

- **No publisher backend:** LeoAndJellyfish operates no backend servers, analytics services, telemetry pipelines, crash-reporting endpoints, or advertising networks for LandBar.
- **No publisher collection:** Your notification contents, media playback history, window titles/layouts, subscription quotas, credentials, and settings are never sent to LeoAndJellyfish.
- **Local by default:** All processing takes place on your device unless you enable automatic/manual GitHub update checks or opt in to optional quota plugins that invoke official third-party command-line tools (CLIs).

---

## 2. Host Application Data Practices

### Windows Notifications (Opt-In)
- LandBar reads notifications from Windows Notification Center via `UserNotificationListener` only after you explicitly grant Windows notification access (prompted in Settings or managed via `ms-settings:privacy-notifications`).
- **Data accessed:** Source app name, `AppUserModelId`, notification text elements, and creation timestamp.
- **Purpose & retention:** Displayed temporarily in the floating bar. Notification text is kept **in process memory only** and cleared when LandBar exits; it is never written to disk, logs, or external services.
- **User controls:** You can revoke notification access at any time in Windows Settings, hide text with **Hide Content** (`内容隐藏`), or pause incoming cards with **Pause Prompts** (`暂停提示`). Built-in preview mode uses synthetic sample data separated from real notifications.

### Windows Media Sessions
- LandBar integrates locally with `GlobalSystemMediaTransportControlsSessionManager` to display active media playback metadata (title, artist, playback state, source app ID, and thumbnail stream) and forward user-initiated play/pause/skip controls back to the originating player or browser.
- **Purpose & retention:** Playback text stays in process memory only. Album artwork thumbnails (up to 5 MB each) are cached locally under `%LOCALAPPDATA%\LandBar\Artwork\content-<sha256>.img` by SHA-256 content hash and automatically trimmed to at most the **48 most recent files**.

---

## 3. Optional Official & Custom Plugins

Plugins are stored under `%LOCALAPPDATA%\LandBar\Plugins`, are **disabled by default**, and run locally under your Windows user account only after you explicitly install and enable them in **Control Center → Plugin Management** (`控制中心 → 插件管理`). Plugins communicate with LandBar over local standard input/output (UTF-8 JSON Lines) and are managed inside a Windows Job object.

### Codex Balance (`codex-balance`) — Codex / ChatGPT Subscription & Quota
- **How it works:** Runs your locally installed official OpenAI Codex CLI (`codex app-server --stdio`) and invokes read-only JSON-RPC calls: `account/read` (with `refreshToken: false`) and `account/rateLimits/read`.
- **Data displayed:** Plan type, rate-limit window usage percentages, reset timestamps, extra credit balance, and available reset counts.
- **Credentials & transmission:** Neither LandBar nor this plugin reads, copies, stores, logs, or transmits OpenAI/ChatGPT credential files, tokens, email addresses, account identifiers, or raw RPC errors. It does not initiate logins, chats, model tasks, or credit redemptions. Authentication and network communication with OpenAI/ChatGPT are managed solely by your Codex CLI under OpenAI's privacy policy.
- **Retention:** Quota snapshots are kept **in memory only** while the plugin is running and are cleared when the account changes, the plugin stops, or LandBar exits.

### Gemini Balance (`gemini-balance`) — Gemini / Google Subscription & Quota
- **How it works:** Runs your locally installed official Google Antigravity CLI (`agy.exe`) in non-interactive headless mode (`AGY_CLI_NONINTERACTIVE_HEADLESS=1`, `AGY_CLI_DISABLE_AUTO_UPDATE=true`, clearing `GEMINI_API_KEY`, `GOOGLE_API_KEY`, `AGY_ADC_AUTH`, `GOOGLE_APPLICATION_CREDENTIALS`, and `AGY_CLI_INTERACTIVE_HEADLESS` from the child process environment). It uses read-only commands: `agy login --status` (CLI `1.5.28+`), `agy usage --output-format json` (`1.5.22+`, falling back to `agy --print /usage --output-format json` on `1.1.11`–`1.5.21`), and `agy --print /credits --output-format json`.
- **Connectivity pre-check & transmission:** Before invoking `agy.exe`, the plugin opens a brief TLS connectivity check (respecting configured terminal or Windows proxy settings) to `oauth2.googleapis.com:443` and `daily-cloudcode-pa.googleapis.com:443` so offline environments fail fast without triggering browser OAuth. Authenticated quota requests to Google are performed solely by `agy.exe` under Google's privacy policy.
- **Credentials & retention:** Neither LandBar nor this plugin reads, copies, stores, logs, or transmits Google credentials, tokens, or email addresses. Quota snapshots are kept **in memory only** while the plugin is running and are cleared when the plugin stops or exits.

### Screen Layout (`screen-layout`) — Window Metadata & Persistent Layout Habits
- **Data accessed locally:** Window handles, local process names, window class names, window titles, monitor work areas/DPI, and recent foreground window switch events (via `SetWinEventHook`, tracking roughly the last 10 minutes in memory) to classify window roles and compute tiling layouts.
- **No screenshots or uploads:** All analysis and arrangement run locally on your device. No screenshots or window metadata leave your machine. Undo history stays in memory only until the plugin exits or updates.
- **Persistent habits:** For 30 seconds after each arrangement, if you manually swap window sides, adjust split ratios, or restore minimized windows, learned layout preferences (app/process key or role pair, preferred side, split ratio, confidence score, and UTC timestamp) are saved locally to `%LOCALAPPDATA%\LandBar\PluginData\screen-layout\preferences.json`, capped at **64 entries** and **64 KB**.
- **User controls:** You can clear all saved preferences at any time using the in-app **Reset Habits** (`重置习惯`) button or by deleting `preferences.json`.

### Focus Timer (`focus-timer`) & Pixel Pet (`pixel-pet`)
- Both run entirely locally in memory with no disk persistence and no network requests.

### Custom Third-Party Plugins
- If you manually place third-party plugins in `%LOCALAPPDATA%\LandBar\Plugins`, those programs run under your Windows user permissions and are governed by their own authors' code and privacy policies. Only enable local plugins you trust.

---

## 4. Update Checks & Downloads (GitHub)

- **Automatic checks (on by default):** When `CheckForUpdates` is enabled, LandBar sends unauthenticated HTTPS `GET` requests (cookies disabled, `User-Agent: LandBar-Update`) 12 seconds after startup and every 24 hours (or when manually triggered) to:
  `https://api.github.com/repos/LeoAndJellyfish/LandBar/releases?per_page=100`
- **Explicit downloads:** Only when you click **Download Update** (`下载新版`) or **Update Plugin Pack** (`更新资源包`) does LandBar download release ZIP archives from `https://github.com/LeoAndJellyfish/LandBar/releases/download/...` into `%LOCALAPPDATA%\LandBar\Updates`, verifying exact file size and SHA-256 checksums.
- **What GitHub receives:** Standard HTTPS request metadata (your IP address, timestamp, requested URL, and `User-Agent`), processed under GitHub's Privacy Statement. No user notifications, media info, window layouts, or quota data are included.
- **User control:** Disable automatic update checks anytime in **Control Center → Version Updates** (`控制中心 → 版本更新`).

---

## 5. Local Storage, Diagnostics, Retention & Deletion

| Data / Path | Purpose & Contents | Retention & How to Remove |
| --- | --- | --- |
| `%LOCALAPPDATA%\LandBar\settings.json` | UI/display preferences, enabled plugin IDs, view/slot bindings, shrink mode selection, update-check toggle, and cached plugin-pack version/SHA-256 | Retained locally until edited or deleted |
| `%LOCALAPPDATA%\LandBar\Artwork\content-*.img` | SHA-256 hashed media album artwork cache (<= 5 MB per file) | Automatically trimmed to at most 48 most recent files; delete folder to clear |
| `%LOCALAPPDATA%\LandBar\Plugins\` | Installed official or custom plugin files and `.landbar-sha256` verification receipts | Retained until uninstalled or deleted |
| `%LOCALAPPDATA%\LandBar\PluginData\screen-layout\preferences.json` | Learned window-layout habits (app/role keys, preferred side, split ratio, confidence, UTC timestamp) | Capped at 64 entries / 64 KB; clear via **Reset Habits** (`重置习惯`) or delete file |
| `%LOCALAPPDATA%\LandBar\Updates\` | Downloaded release ZIP archives pending install or cached plugin pack | Retained until replaced or manually deleted |
| `%LOCALAPPDATA%\LandBar\diagnostics.log` | Local troubleshooting log containing UTC timestamps and .NET exception type names or short component tags only (never notification contents or credentials) | Local only, never uploaded; delete file anytime |
| `%LOCALAPPDATA%\LandBar\deployment.json` & Appx identity `LandBar.Desktop` | Local package-identity registration state required for Windows notification permission | Automatically removed on uninstall |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (`LandBar`) | Optional launch-at-sign-in entry (only set if enabled in Settings) | Toggle off in Settings; automatically removed on uninstall |

**Uninstalling LandBar** removes the `LandBar.Desktop` package identity, `deployment.json`, and the optional startup registry value, while preserving `%LOCALAPPDATA%\LandBar` user settings and plugin data. To delete all remaining local files, exit LandBar and delete `%LOCALAPPDATA%\LandBar`. Uninstalling LandBar does not modify or log out your external OpenAI Codex CLI or Google Antigravity CLI sessions.

---

## 6. Data Sharing, Changes & Contact

- **No sale or sharing:** LeoAndJellyfish does not sell, rent, or share personal data with third parties. External network access occurs only with GitHub (for public release checks/downloads) and with OpenAI or Google via their respective official CLIs when you explicitly install and enable the optional quota plugins.
- **Policy updates:** Revisions to this policy are published on this page with an updated date and tracked in the [commit history](https://github.com/LeoAndJellyfish/LandBar/commits/main/PRIVACY.md).
- **Contact:** For privacy questions or corrections, open an issue at [github.com/LeoAndJellyfish/LandBar/issues](https://github.com/LeoAndJellyfish/LandBar/issues). Because issues are public, **do not post personal information, notification text, tokens, or credentials**.

---

## LandBar 隐私政策

**生效 / 最近更新：** 2027-01-01  
**发布者：** LeoAndJellyfish  
**产品：** LandBar（Windows 桌面应用，MIT 许可证）  
**仓库：** https://github.com/LeoAndJellyfish/LandBar  

### 1. 概述与无遥测承诺

LandBar 是一款开源、本地优先的 Windows 顶部悬浮栏应用，提供系统通知、媒体控制及可选插件功能。

- **无自建后端：** 发布者未为 LandBar 运营任何后端服务器、分析统计、遥测采集、崩溃上报或广告服务。
- **不向发布者传输数据：** 你的通知正文、媒体播放记录、窗口标题与布局、订阅额度、凭据及设置不会发送给 LeoAndJellyfish。
- **默认本地运行：** 除默认开启的 GitHub 公开版本检查，以及你手动安装并启用的可选额度插件调用官方 CLI 外，所有处理均在本机完成。

### 2. 主程序数据处理

- **Windows 系统通知（需授权）：** 仅在你主动授予 Windows 通知访问权限（设置中引导或通过 `ms-settings:privacy-notifications` 管理）后，通过 `UserNotificationListener` 读取来源应用名称、`AppUserModelId`、通知文本与创建时间。通知正文仅保存在**进程内存**中，退出即清空，不写入磁盘、日志或上传。你可随时在系统设置中撤回权限，或使用“内容隐藏”“暂停提示”。内置预览模式仅使用合成示例数据。
- **Windows 系统媒体会话：** 通过 `GlobalSystemMediaTransportControlsSessionManager` 在本地读取当前播放元数据（标题、艺人、播放状态、来源应用 ID 与封面流）并回传你的播放/暂停/切歌操作。媒体文本仅保存在内存中；封面缩略图（单张上限 5 MB）按内容 SHA-256 缓存在 `%LOCALAPPDATA%\LandBar\Artwork\content-<sha256>.img`，自动保留**最近 48 个文件**。

### 3. 可选官方与自定义插件

插件位于 `%LOCALAPPDATA%\LandBar\Plugins`，**默认停用**，仅在你于“控制中心 → 插件管理”中主动安装并启用后，以当前 Windows 用户权限在本地运行，并通过标准输入/输出（UTF-8 JSON Lines）与主程序通信，由 Windows Job 对象统一托管进程生命周期。

- **Codex 额度（`codex-balance`）：** 调用本机已安装的官方 OpenAI Codex CLI（`codex app-server --stdio`），仅发起只读 RPC `account/read`（`refreshToken: false`）与 `account/rateLimits/read`，展示套餐类型、限额百分比、重置时间、额外积分与可用重置次数。插件和主程序不读取、复制、保存、记录或上传 OpenAI/ChatGPT 凭据文件、令牌、邮箱、账号标识或原始 RPC 错误，也不发起登录、对话或积分兑换。认证与网络请求完全由 Codex CLI 管理并适用 OpenAI 的隐私政策。额度快照仅保留在内存中，账号变化、停用插件或退出时清空。
- **Gemini 额度（`gemini-balance`）：** 以非交互无头模式调用本机已安装的官方 Google Antigravity CLI（`agy.exe`，设置 `AGY_CLI_NONINTERACTIVE_HEADLESS=1`、`AGY_CLI_DISABLE_AUTO_UPDATE=true`，并移除 `GEMINI_API_KEY`、`GOOGLE_API_KEY`、`AGY_ADC_AUTH`、`GOOGLE_APPLICATION_CREDENTIALS`、`AGY_CLI_INTERACTIVE_HEADLESS` 环境变量），执行只读命令（`agy login --status`、`agy usage --output-format json` 或 `agy --print /usage --output-format json`、`agy --print /credits --output-format json`）。启动 `agy.exe` 前，插件会按终端或 Windows 代理设置向 `oauth2.googleapis.com:443` 与 `daily-cloudcode-pa.googleapis.com:443` 发起简短 TLS 连通性检测，以便离线时快速失败而不弹出浏览器登录。已认证的额度请求由 `agy.exe` 直接向 Google 发起并适用 Google 的隐私政策。插件和主程序不读取、保存或记录 Google 凭据、令牌或邮箱，额度快照仅保存在内存中。
- **屏幕分布（`screen-layout`）：** 通过 Win32 API 在本地读取窗口句柄、进程名、窗口类名、窗口标题、显示器工作区/DPI，以及近 10 分钟内的前台窗口切换事件（`SetWinEventHook`，仅内存保留）以完成场景识别与平铺排布。不截屏、不上传任何窗口信息；撤销记录仅在本次插件运行期间保留于内存。排布后 30 秒内若你手动对调左右、调整分割比例或从最小化恢复窗口，习惯记录（应用/角色键名、偏好侧别、分割比例、置信度与 UTC 时间戳）会写入 `%LOCALAPPDATA%\LandBar\PluginData\screen-layout\preferences.json`（上限 **64 条 / 64 KB**）。你可随时点击面板内的“重置习惯”按钮或删除该文件清空记录。
- **专注计时（`focus-timer`）与像素伙伴（`pixel-pet`）：** 完全在本地内存中运行，无磁盘持久化、无网络访问。
- **自定义第三方插件：** 用户自行放入 `%LOCALAPPDATA%\LandBar\Plugins` 的程序以当前用户权限运行，其行为由对应作者的代码与隐私政策负责，请仅启用信任的本地插件。

### 4. 版本更新检查与下载（GitHub）

- **自动检查（默认开启）：** 启动后 12 秒及每 24 小时（或手动点击检查时），以无 Cookie 的匿名 HTTPS `GET` 请求（`User-Agent: LandBar-Update`）访问 `https://api.github.com/repos/LeoAndJellyfish/LandBar/releases?per_page=100`。
- **手动下载：** 仅在你点击“下载新版”或“更新资源包”时，从 `https://github.com/LeoAndJellyfish/LandBar/releases/download/...` 下载发行 ZIP 至 `%LOCALAPPDATA%\LandBar\Updates`，并严格校验文件大小与 SHA-256。
- **GitHub 接收信息：** 仅包含常规 HTTPS 请求元数据（IP 地址、时间、请求 URL 与 `User-Agent`），适用 GitHub 隐私声明，不包含任何通知、媒体、布局或额度数据。
- **用户控制：** 可在“控制中心 → 版本更新”中随时关闭自动检查。

### 5. 本地存储、诊断日志、保留与删除

| 路径 | 用途与内容 | 保留策略与清理方式 |
| --- | --- | --- |
| `%LOCALAPPDATA%\LandBar\settings.json` | 界面设置、已启用插件 ID、插槽绑定、收缩模式、自动更新开关及已缓存插件包版本与 SHA-256 | 本地保留至修改或删除 |
| `%LOCALAPPDATA%\LandBar\Artwork\content-*.img` | 按内容 SHA-256 命名的媒体封面缓存（单文件上限 5 MB） | 自动保留最近 48 个文件；删除目录即可清空 |
| `%LOCALAPPDATA%\LandBar\Plugins\` | 已安装的插件文件与 `.landbar-sha256` 校验回执 | 保留至卸载或手动删除 |
| `%LOCALAPPDATA%\LandBar\PluginData\screen-layout\preferences.json` | 屏幕分布习惯记录（应用/角色键、侧别、比例、置信度、UTC 时间） | 上限 64 条 / 64 KB；可在应用内点击“重置习惯”或删除文件 |
| `%LOCALAPPDATA%\LandBar\Updates\` | 下载的主程序或插件资源包 ZIP | 保留至被替换或手动删除 |
| `%LOCALAPPDATA%\LandBar\diagnostics.log` | 本地排障日志，仅含 UTC 时间戳与异常类型名/简短组件标签（不含通知正文或凭据） | 仅存本地、不上传；可随时删除 |
| `%LOCALAPPDATA%\LandBar\deployment.json` 与 `LandBar.Desktop` 身份包 | 用于申请 Windows 通知权限的本地包身份状态 | 卸载时自动移除 |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`（`LandBar`） | 可选的开机启动项（仅在设置中开启时写入） | 可在设置中关闭；卸载时自动移除 |

**卸载说明：** 卸载 LandBar 会自动移除 `LandBar.Desktop` 包身份、`deployment.json` 及开机启动注册表项，但会保留 `%LOCALAPPDATA%\LandBar` 下的用户设置与插件数据。退出 LandBar 后手动删除该目录即可清除全部残留数据。卸载不会影响外部 OpenAI Codex CLI 或 Google Antigravity CLI 的登录状态。

### 6. 数据共享、变更与联系

- **不出售或共享个人数据：** 发布者不出售、出租或向第三方共享任何个人数据。对外网络请求仅发生在向 GitHub 获取公开版本信息/安装包，以及你主动启用可选额度插件时由对应官方 CLI 访问 OpenAI 或 Google。
- **政策变更：** 本政策修订后将在本页更新日期，完整历史可在 [提交记录](https://github.com/LeoAndJellyfish/LandBar/commits/main/PRIVACY.md) 中查看。
- **联系方式：** 如有隐私相关问题或建议，请在 [github.com/LeoAndJellyfish/LandBar/issues](https://github.com/LeoAndJellyfish/LandBar/issues) 提交 Issue。Issue 为公开页面，**请勿发布个人信息、通知内容、令牌或凭据**。
