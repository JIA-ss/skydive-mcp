# 构建、测试与验证记录

## 准备环境

项目使用 C# 和 Windows .NET Framework 4.x，目标为 x64。构建脚本从 Windows 自带的 Framework64 目录调用 C# 编译器，并引用 WinForms、UI Automation、WPF 和 System.Web.Extensions。使用对应组件齐备的 Windows 环境。在项目根目录的 PowerShell 会话中运行以下命令。

```powershell
.\build-setup.ps1 -Tests
.\dist\Tests.exe
.\dist\SetupTests.exe
```

`dist\Skydive-Codex-Setup-1.4.0.exe` 是图形安装器，`dist\SkydiveMCP.exe` 是标准输入输出服务。只构建服务可运行 `.\build.ps1`。安装器内嵌服务、规则、技能和许可文件。`-PackageOnly` 仅封装哈希与构建脚本中记录一致的服务文件。自行构建通常无需此参数。不同构建生成的 PE 文件哈希可能不同。

## 测试入口

| 命令 | 覆盖内容 |
| --- | --- |
| `.\dist\Tests.exe` | 工作流状态、取消、超时、既有草稿、任务边界 |
| `.\dist\SetupTests.exe` | 临时目录安装、只读检查、备份、冲突拒绝、失败回退和卸载 |
| `python qa\lifetime.py` | 隔离的本地替身进程与管道测试，不请求实际提权 |
| `python qa\window_checks.py` | 临时窗体、同名、最小化、输入合法性和拒绝路径 |
| `python qa\codex_turn.py` | 临时 Codex 目录和本机固定响应测试，默认只查询状态 |
| `python qa\codex_host.py` | 检查当前用户已注册的服务器、技能和状态 |

Python 脚本使用标准库，建议 Python 3.11 或更高。Codex 宿主测试需要 `codex` 在 PATH 中。部分检查依赖于本机已安装且可用的 Skydive，检查数量会随环境变化。运行带 `--live` 的脚本或主动执行 `skydive_self_test` 会操作真实桌面并可能消耗账号点数，须先获得使用者同意。勿在有敏感数据的屏幕上测试。

## 代码索引

- [Server.cs](../src/Server.cs) 处理 MCP 标准输入输出协议和工具定义。
- [QuickRun.cs](../src/QuickRun.cs) 处理前置检查、唯一目标定位和可选回执。
- [Runner.cs](../src/Runner.cs) 与 [Workflow.cs](../src/Workflow.cs) 负责执行、停止、前置条件和结果验证。
- [TaskHelper.cs](../src/TaskHelper.cs) 与 [TurnScope.cs](../src/TurnScope.cs) 管理助手生命周期。
- [Installation.cs](../installer/Installation.cs) 和 [Setup.cs](../installer/Setup.cs) 是安装器逻辑与界面。桌面操作规则和技能源文件位于 [installer/content](../installer/content)。

## 1.4.0 本机验证

本次构建通过 43 项工作流检查、29 项安装检查、33 项窗口检查和 41 项助手生命周期检查。Codex 临时宿主及本机已注册的服务都发现了五个工具，`skydive_run` 提供 `draft_only`。模拟测试覆盖了忙碌期间的短暂停顿、接管和送达后需要复核的情况。

使用两版发布安装器内的实际安装逻辑，在隔离目录中验证了 1.3.0 移除接入、1.4.0 安装和再次移除。直接覆盖 1.3.0 会被拒绝。按升级步骤执行后，原有其他 MCP 配置和中文规则按字节恢复。新版安装器内嵌的桥接程序与独立下载的 `SkydiveMCP.exe` 完全相同。

在同一台电脑和同一新对话中，使用 Windows 开发版 ERP 实测一张未保存的测试入库单。表内耗时是 MCP 的 `wall_ms`，不包含两次调用之间的确认、对话或事后检查时间。

| 起点 | 面板唤起 | 用时 | 前台类别变化 | 其中进入 ChatGPT | 实际结果 |
| --- | --- | ---: | ---: | ---: | --- |
| 已审核的历史单，面板关闭 | 是 | 14.905 秒 | 4 | 2 | 打开了旧单的批次明细，未完成填单 |
| 已确认可用的空白新单，面板已开 | 否 | 60.367 秒 | 2 | 0 | 一次调用填入单头和一行商品，结束时 ERP 在前台 |

两次分别在两个回合中执行，均使用 `focused` 输入并释放了助手。约每 100 毫秒抽样一次，无法反映更短的窗口切换。两次均返回 `review_required`。第二次操作后只读复核商品、货位、批号、生产日期、有效期、数量、进价及金额，单号为空，开发库未查到保存记录。该测试只证实本机从空白单开始可单次填完。首次唤起仍有焦点变化，后台 UI Automation 输入路径未在本次实机中触发。

## v1.3.0 单机验证

在一台 Windows x64 电脑的本地练习窗口进行登记、四字段输入、切换复核对话框、返回和核对。独立对话只调用一次 `skydive_run`，窗口日志记录一次有效的最终点击。助手在操作完成后退出，系统确认一次。该次操作回执为 22.986 秒，完整对话回合为 34.432 秒。数值仅描述这一次样本，账号、网络、模型、窗口和确认等待都会影响用时。

本次发布前在同一台电脑使用隔离的 Codex 用户目录测试安装器。Codex 宿主识别了 5 个工具和配套技能，能返回桥接版本和状态，移除后原有配置按字节恢复。该测试未覆盖全部 Windows 版本、企业管控策略和账号类型。
