# 开发路线图：屏幕分布智能升级（screen-layout v1.1.0）

本路线图记录 LandBar 官方插件 `screen-layout` 从无语义矩形网格平铺（`v1.0.0`）升级为智能工作台排布（`v1.1.0`）的已确认设计、依赖关系、并行分支边界与验收条件。

本轮目标是在**不引入云端或本地大模型**的前提下，让插件纯本地（单次排布 `< 15 ms`）感知当前工作场景、自动收纳后台杂项、按需执行多屏溢出分流并从用户 30 秒内的手动微调中渐进学习偏好，最终通过 `plugins-v0.9.1` 独立插件资源包向已安装的 `LandBar v0.9.0` 提供零重装热更新。

## 阶段路线图

```mermaid
flowchart TD
    P0["阶段 0 [已完成]：v0.9.0 基线发布与需求对齐 — 交付 v0.9.0 正式版与 6 项设计决策"]:::done
    G0{"决策点 G0 [已完成]：用户确认开发路线草案"}:::done
    P1_0["阶段 1.0 [已完成]：共享契约对齐 — 冻结角色、任务剧本、多屏输入与偏好数据结构"]:::done
    P1A["阶段 1A [已完成]：角色剧本与多屏几何引擎 — Layout.cs (63.5 KB) 与 Test-Layout.ps1"]:::done
    P1B["阶段 1B [已完成]：窗口画像、切换追踪、收纳还原与 30 秒习惯记忆 — Windows.cs (80.0 KB) 与 Test-Windows.ps1"]:::done
    P2["阶段 2 [已完成]：面板交互与协议集成 — plugin.ps1、plugin.json (v1.1.0)、README.md 与更新测试"]:::done
    G1{"验收点 G1 [已完成]：PowerShell 5.1 单测 + 桌面烟测 + Verify-Release 打包校验全绿"}:::done
    P3["阶段 3 [已完成]：发布 plugins-v0.9.1 资源包并完成本机 LandBar v0.9.0 无重装热更新验收"]:::done

    P0 --> G0
    G0 -->|"确认通过"| P1_0
    G0 -->|"调整范围或参数"| P0
    P1_0 --> P1A
    P1_0 --> P1B
    P1A --> P2
    P1B --> P2
    P2 --> G1
    G1 -->|"全部通过"| P3
    G1 -->|"几何或比例断言失败"| P1A
    G1 -->|"窗口句柄、撤销或习惯读写失败"| P1B
    G1 -->|"面板布局或清单校验失败"| P2

    classDef done fill:#E6F4EA,stroke:#1E8E3E,color:#134E27
    classDef active fill:#FEF7E0,stroke:#F29900,color:#5C3C00
    classDef todo fill:#F1F3F4,stroke:#5F6368,color:#3C4043
    classDef blocked fill:#FCE8E6,stroke:#D93025,color:#7A1B14
```

### 当前状态摘要

- **已完成证据**：
  - `LandBar v0.9.0`（提交 `3f13718`）已通过 Windows CI（[Run #51379413363](https://github.com/LeoAndJellyfish/LandBar/actions/runs/51379413363)）、Release（[Run #51380143707](https://github.com/LeoAndJellyfish/LandBar/actions/runs/51380143707)）与 Verify Release（[Run #51380824188](https://github.com/LeoAndJellyfish/LandBar/actions/runs/51380824188)），并完成本机 `0.9.0.0` 安装注册。
  - `screen-layout v1.1.0` 保持 5 文件热更新结构（`Layout.cs` `63,506` 字节、`Windows.cs` `80,022` 字节、`plugin.ps1` `5,956` 字节、`plugin.json` `394` 字节、`README.md` `2,249` 字节），全部 `.ps1` 文件已校验 UTF-8 BOM（`EF BB BF`）。
  - 几何引擎单测 `Test-Layout.ps1` 通过（热态平均 **`0.04 ms`**，远低于 `15 ms` 上限）；窗口夹具测试 `Test-Windows.ps1` 修复一处异步移动竞态后连续 2 次通过。
  - 完整回归 `./scripts/Test.ps1 -IncludeDesktop` 全绿：`LandBar.Core.Tests` 29/29、`LandBar.Plugins.Tests` 47/47、`LandBar.Updates.Tests`（含 `1.1.0 → 1.2.0` 升级与 `1.3.0` 损坏回滚及 4 成员兼容桩）通过、`LandBar.Plugins.Smoke` 通过（视觉复核 `artifacts/tests/LandBar.Plugins.Smoke/screen-layout.png` 无截断/无滚动条）、`LandBar.Interaction.Smoke` 31/31、`LandBar.AutoCollapse.Smoke` 36/36、`LandBar.Transition.Smoke` 1001/1001、`LandBar.Fonts.Smoke` 10/10、活动标签 75/75。
  - 候选与正式独立插件包 `LandBar-plugins-v0.9.1.zip`（规范化 `.ps1` CRLF 后重建于 `releases/plugins/`）：`60,241` 字节，`sha256:16c7f6216a872e1dc1a21412fb979321d22fec513e60c03fb93127845003192e`（`SHA256SUMS.txt` `93` 字节）。
  - 正式提交与发布：提交 `d324e46ec7d3c64747b52c0edb83f5dd87afd1ee` 通过 [Windows CI #51500801532](https://github.com/LeoAndJellyfish/LandBar/actions/runs/51500801532)（2m52s）；带注释标签 `plugins-v0.9.1` 已发布为非 Latest 正式版 [Release plugins-v0.9.1](https://github.com/LeoAndJellyfish/LandBar/releases/tag/plugins-v0.9.1)（`v0.9.0` 仍保持 `Latest`）；远程 [Verify Release #51501378672](https://github.com/LeoAndJellyfish/LandBar/actions/runs/51501378672)（7s）与本地 `Verify-Release.py`（API 元数据令牌 + 匿名 `curl` 下载）均通过。注：本机匿名运行 `LandBar.Updates.Tests -- --live` 触发 GitHub IP 匿名限流（`403`）。
  - 本机零重装热更新验收：已安装的 `LandBar.exe`（`0.9.0.0`，重启后 `PID 11716`）与 Appx `LandBar.Desktop_0.9.0.0_neutral__yem28m41aq9aj` 保持原样未改动；通过已安装的 `LandBar.Plugins.dll` 完成 `screen-layout` `1.0.0 → 1.1.0` 原位升级（`modified=False`，备份位于 `PluginBackups/screen-layout-1.0.0-ae94c692f52143eebbb1a8a4868874ba`，收据 `5189ACB2135A50D3A4269C5E7D8C830B43AF57B72454D504C7F762540886427C`），验证界面包含 `模式：聚焦` 与 `智能排布`，`settings.json` 写入 `PluginPackVersion=0.9.1`，重启后子进程 `powershell.exe`（`PID 5932`）运行正常且 `diagnostics.log` 无新增错误。
- **当前工作**：`阶段 3 [已完成]` —— 本轮 `screen-layout v1.1.0` / `plugins-v0.9.1` 开发、发布与本机热更新验收已全部闭环。
- **下一步**：可在日常桌面场景实测四大剧本、多屏分流与 30 秒习惯记忆效果；后续下一版主程序发布时将自动携带本轮改动并使用高于 `0.9.1` 的版本号。
- **明确排除项**：暂不引入快速大模型窗口标题意图识别；全部判断仅基于本地进程名、窗口类名、标题特征、前台切换序列与用户微调习惯，不截屏、不上传窗口信息。

## 已确认的关键设计与技术取舍

| 编号 | 决策项 | 已确认方案 | 设计理由与兼容性影响 |
| --- | --- | --- | --- |
| 1 | 聚焦与收纳交互 | 默认**「智能聚焦（自动最小化杂项）」**，面板提供模式切换（`智能聚焦` / `全部平铺`）；`撤销排布` 一次性还原核心窗口原位置/最大化状态及被自动最小化窗口的原展示状态与 Z 序 | 解决窗口过多挤成邮票的问题，同时保留随时切回全铺与完整撤销的安全网 |
| 2 | 动态活跃集筛选 | 非当前焦点的音乐/代理/监控工具直接收纳；业务窗通过 `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 追踪近 **5–10 分钟**激活时间与切换共现频次（插件刚启动无历史时回退至 Win32 Z 序前排），每屏保留最多 **4** 个高相关窗口 | 仅用本地轻量事件钩子即可区分正在处理的任务集与闲置窗口，启动冷态也有合理兜底 |
| 3 | 窗口角色与剧本版式 | 五类角色（`Primary` / `Reference` / `Console` / `SidecarIM` / `AmbientUtility`）与四大场景剧本（`开发联调`、`AI 结对`、`文献对照写作`、`边聊边改`）；未命中特定剧本时回退至带角色权重与最小尺寸约束的最优分栏求解。方位顺应原相对左右位置；若原窗全屏或中心重叠，默认**左主创作、右预览/终端/IM**，后续可被微调习惯覆盖 | 消除“色盲 + 脸盲”均分问题，兼顾直觉（顺应原位置）与首次全屏开局的工学秩序 |
| 4 | 多屏智能溢出分流 | 多屏连接时面板显示「跨屏协同」开关（默认开启）。平时各屏独立聚焦不跨屏抢窗口；仅当焦点屏核心窗拥挤（`≥ 3` 个且含副角色窗，或 `≥ 4` 个）且存在空闲副屏（`0` 个活跃核心窗或仅 `1` 个 IM/杂项）时，才将 `Reference` / `Console` / `SidecarIM` 分流至副屏，`撤销排布` 支持跨屏原路归位 | 避免简单多屏场景误搬运窗口，在单屏过载时自动利用闲置副屏 |
| 5 | 30 秒微调习惯记忆 | 每次排布后开启 **30 秒无感观察窗**（新一轮排布、撤销或超 30 秒后结束），检测手动左右对调、分割比例调整及手动捞回被收纳窗口；以**渐进平滑权重**更新并存至 `%LOCALAPPDATA%\LandBar\PluginData\screen-layout\preferences.json`，有记录时面板显示「重置习惯」按钮 | 渐进权重可避免单次临时拖拽污染长期偏好；目录外持久化不破坏插件 SHA-256 指纹 |
| 6 | 热更新与白名单兼容 | 严格保持 `samples/screen-layout/` 下 **5 文件结构**（`plugin.json`、`plugin.ps1`、`Layout.cs`、`Windows.cs`、`README.md`）、C# 5 语法（兼容 Windows PowerShell 5.1 `Add-Type`）与 `.ps1` UTF-8 BOM | 已发布 `LandBar v0.9.0` 的 `PluginResources` 校验固定 5 文件清单，保持结构即可通过几十 KB 的 `plugins-v0.9.1` 直接热更新，无需重装主程序 |

### 角色与场景剧本参数

- **窗口角色画像**
  - `Primary`（主创作区：IDE / 编辑器 / Word / Obsidian / Figma 等）：保底 `55%–65%` 宽度。
  - `Reference`（对照/预览区：浏览器 / PDF / Zotero 等）：识别标题中 `localhost` / `127.0.0.1` / `DevTools` 作为开发预览，`.pdf` / `arXiv` 作为文献阅读。
  - `Console`（终端/运行器：Windows Terminal / PowerShell / CMD）：偏好副栏下置 `35%–40%` 高度。
  - `SidecarIM`（通讯/侧边栏：微信 / QQ / Telegram / Slack / Discord）：原窗口即便最大化也收回边缘 `360–420 DIP` 窄侧栏。
  - `AmbientUtility`（常驻杂项：音乐 / 代理 / 系统监控等）：聚焦模式下非焦点直接自动最小化收纳。
- **场景剧本模板**
  - `开发联调`：`Primary` 主列 `60%` + 侧列上预览 `65%` / 下终端 `35%`。
  - `AI 结对`：编辑器 `58%` + AI 桌面端侧列（有终端则压在侧列底部）。
  - `文献对照写作`：资料 `48%` + 写作 `52%`（舒适双栏阅读行宽）。
  - `边聊边改`：`Primary` `75%+` + `SidecarIM` 边缘窄侧栏。

## 并行分支边界与阶段验收条件

| 阶段 | 前置依赖 | 独占写入范围 | 预期交付物 | 可观察验收方式与通过标准 |
| --- | --- | --- | --- | --- |
| 阶段 1.0：共享契约对齐 | `G0` 确认 | 仅接口注释与草案记录（若变更需同步 `Layout.cs` 头部类型） | 明确 `WindowRole`、`SceneTemplate`、活跃权重、跨屏分流输入与偏好 JSON schema | 确认 `Layout.cs` 与 `Windows.cs` 编译零耦合冲突且兼容 C# 5 |
| 阶段 1A：几何引擎（并行） | 阶段 1.0 | `samples/screen-layout/Layout.cs`、`tests/LandBar.ScreenLayout.Tests/Test-Layout.ps1` | 角色权重、四大剧本版式、左右顺应、偏好覆盖与多屏溢出分流纯算法 | Windows PowerShell 5.1 运行 `Test-Layout.ps1` 全绿；覆盖 4 大剧本、IM 窄栏、全屏开局方位、偏好覆盖、最小尺寸冲突与多屏溢出分流；重复点击不漂移，单次计算 `< 15 ms` |
| 阶段 1B：系统画像与记忆（并行） | 阶段 1.0 | `samples/screen-layout/Windows.cs`、`tests/LandBar.ScreenLayout.Tests/Test-Windows.ps1` | 进程/类名/标题分类、`WinEventHook` 切换共现追踪、聚焦最小化收纳与完整撤销、30 秒观察窗平滑学习与外部 JSON 持久化 | 仅操作透明夹具窗口运行 `Test-Windows.ps1` 全绿；验证聚焦收纳与一键还原（含最小化与跨屏归位）、钩子卸载无泄漏、30 秒观察窗平滑更新与重置习惯、异常/只读文件容错 |
| 阶段 2：面板与协议集成 | 阶段 1A、1B | `samples/screen-layout/plugin.ps1`、`samples/screen-layout/plugin.json`、`samples/screen-layout/README.md` | 视图含聚焦/全部平铺切换、跨屏协同开关（多屏显示）、场景状态提示、撤销排布与重置习惯（有记录时）；清单升至 `1.1.0` | `plugin.ps1` 保持 UTF-8 BOM；声明式节点满足 `<= 128` 节点、深度 `<= 8` 与 `16 KiB` 单行限制；`./scripts/Test.ps1` 与 `./scripts/Test.ps1 -IncludeDesktop` 全绿 |
| 阶段 3：资源包发布与验收 | `G1` 通过 | Git 标签 `plugins-v0.9.1` 与独立 GitHub Release | `LandBar-plugins-v0.9.1.zip`、`SHA256SUMS.txt`（`--latest=false`） | `./scripts/Package.ps1 -PluginsOnly -Version 0.9.1` 与 `Verify Release`（输入 `plugins-v0.9.1`）通过；本机 `LandBar v0.9.0` 通过「控制中心 → 版本更新 → 更新资源包」完成无重装热更新与实机复核 |

## 风险与后续接续

- **窗口标题与最小尺寸边界**：部分 Electron / UWP 应用在无响应或高权限下无法获取 `MINMAXINFO`，继续沿用 `SendMessageTimeout` 限时探测并跳过受阻窗口；偏好记录损坏或目录不可写时回退默认规则，不阻塞排布。
- **插件大小上限**：`PluginResources` 限制 `Layout.cs` 与 `Windows.cs` 各自 `<= 256 KiB`（当前均不足 `20 KiB`），打包前由 `Verify-Release.py` 自动核验。
- **恢复与接续入口**：确认 `决策点 G0` 后，直接从 `阶段 1.0` 契约定义启动，再并行分派 `samples/screen-layout/Layout.cs`（`1A`）与 `samples/screen-layout/Windows.cs`（`1B`）。
