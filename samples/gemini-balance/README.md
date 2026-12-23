# Gemini 额度

显示本机 Antigravity 登录账号的 Gemini 套餐剩余额度、重置时间和额外 AI 积分。点击岛上的圆环进入 **Gemini** 标签。

## 安装

1. 安装 Python 3.10 或更高版本，确认 `py -3 --version` 可用。
2. 安装 Antigravity CLI **1.5.28 或更高版本**（兼容 `1.1.11+`），用 Google 账号登录。同一 Windows 用户下已有 Antigravity 桌面端或 IDE 登录可由官方 CLI 通过 Windows Credential Manager 统一认证层静默复用。 [安装与登录](https://antigravity.google/docs/cli/getting-started/)
3. 在 LandBar 0.8.0 或更新版本的 **控制中心 → 插件管理** 中安装 **Gemini 额度示例**，启用插件。使用已有插件协议的版本时，也可将本目录三个文件复制到 `%LOCALAPPDATA%\LandBar\Plugins\gemini-balance`，再刷新列表并启用。
4. 为圆环选择左侧或右侧。在 **设置 → 收缩模式** 中可单独保留 **Gemini 额度**。

插件依次检查 `LANDBAR_AGY_PATH`、`%LOCALAPPDATA%\agy\bin\agy.exe` 和 PATH 中的 `agy.exe`。自定义路径需为原生可执行文件的完整路径。修改环境变量后重启 LandBar。

LandBar 0.9.0 及以上版本可通过 **控制中心 → 版本更新** 或 **插件管理 → 资源包更新** 升级未改动的官方插件。自行修改过的脚本可参考本目录示例更新，并在传给 `agy` 的子进程环境中保持 `AGY_CLI_DISABLE_AUTO_UPDATE=true`。

## 额度与积分

- 圆环表示 Gemini 已知额度窗口中最低的剩余比例。详情仅列出 CLI 提供的窗口和重置时间，时间使用本机时区。
- 每 2 分钟查询一次，并在 10 分钟内复用最近成功的积分余额。也可在标签页点击 **刷新额度**（立即同时刷新额度和积分），两次查询至少间隔 5 秒。更新额度时保持岛当前形态。
- 查询前会按代理设置检查 Google 接口的 TLS 连通性；断网、代理断开或休眠刚恢复网络未通时跳过启动 `agy`，保留上次额度、将圆环置灰并按指数退避重试（15 秒起，最长 5 分钟）。
- 登录失效后，插件暂停自动查询并在标签页提示；若 CLI 在输出中进入交互登录等待，也会立即中止子进程避免长时间挂起。需要时在终端完成 Antigravity 登录，再点击 **刷新额度**。
- 积分余额与套餐分别显示。返回 `0` 时显示 `0`，缺少数值时显示 **未知**。查询暂时失败时保留上次额度，并将圆环置灰、标注已过期。明确登出时清除旧快照。
- 数据范围是 Antigravity 编程套餐中的 Gemini 模型组。 [额度说明](https://antigravity.google/docs/cli/commands/usage/) · [AI 积分说明](https://antigravity.google/docs/cli/commands/credits/)

## 数据来源

插件在 Antigravity CLI `1.5.28+` 上先运行 `agy --log-file <nul> login --status` 无浏览器预检登录状态；在 `1.5.22+` 上通过独立子命令 `agy --log-file <nul> usage --output-format json` 查询套餐额度（`1.1.11`–`1.5.21` 回退至 `agy --print /usage --output-format json`）；额外 AI 积分通过 `agy --print /credits --output-format json` 读取零轮次响应。认证由官方 CLI 管理。插件仅在内存保存显示数据，发送给 LandBar 的内容限于额度视图。 [只读命令的版本说明](https://antigravity.google/docs/changelog?tab=cli#v1111)

查询进程沿用终端代理变量。未设置这些变量时，使用 Windows 中配置的代理。该设置的作用范围是查询进程。

插件启动 `agy` 时跳过 CLI 自更新，避免后台更新器弹出终端窗口。 [Antigravity CLI 文档](https://antigravity.google/docs/cli/troubleshooting#resolve-self-updater-locks-and-failures)
