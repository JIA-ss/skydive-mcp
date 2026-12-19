# Skydive Windows MCP

让 Codex 在 Windows 上遇到需要实际点击、输入、切换对话框的任务时，优先调用 Skydive。比如在本地测试程序里打开菜单、填完几个字段、进入复核对话框再返回，这些操作可以交给 Skydive 一次完成。

**[下载 Windows x64 单文件安装器](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.3.0/Skydive-Codex-Setup-1.3.0.exe)**　·　[ZIP 压缩包](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.3.0/Skydive-Codex-Windows-x64-1.3.0.zip)　·　[全部版本与校验文件](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/latest)

> 这是第三方开源桥接工具。你需要有可用的 Windows 版 Codex 和 Skydive，并使用自己的账号。工具不包含账号、API Key 或 Skydive 服务，也不会解锁账号未开放的功能。实际操作可能使用账号额度或点数。

## 三步接入

1. 在 **Windows x64** 上打开 Codex，确认你的账号可以正常启动并使用 Skydive。保存手头的工作，退出 Codex，避免安装期间其他进程改写配置。
2. 从上方下载 **Skydive-Codex-Setup-1.3.0.exe**，用普通用户双击。看清目标目录，确认同意使用桌面和本人的已有额度后，点击 **安装并启用**。只需保留这一个 EXE，后续移除也用它。
3. 重启 Codex，**新开对话**，粘贴下方检查指令。安装器上的“复制检查指令”也可以直接使用。

> 只用 skydive_status 检查 Skydive 桌面桥接状态，告诉我版本和可用性。不要操作桌面，也不要执行自测。

如果能返回 `bridge_version=1.3.0`，说明当前对话可以调用桥接程序。出现 `uac_on_demand` 且 `can_request=true` 时，表示可以在需要时请求系统确认。查询状态不会代替真实操作测试。

<details>
<summary>查看安装界面</summary>

![安装器预览，使用示例用户路径](docs/setup.png)

</details>

### 下载哪个文件

| 文件 | 适用情况 |
| --- | --- |
| [Skydive-Codex-Setup-1.3.0.exe](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.3.0/Skydive-Codex-Setup-1.3.0.exe) | 推荐。双击即可配置，无需另外安装开发工具 |
| [Skydive-Codex-Windows-x64-1.3.0.zip](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.3.0/Skydive-Codex-Windows-x64-1.3.0.zip) | 压缩包，包含同一安装器、快速指南和许可文件 |
| [SkydiveMCP.exe](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.3.0/SkydiveMCP.exe) | 给熟悉 MCP 的用户手动配置，双击不会显示安装界面 |
| [SHA256SUMS.txt](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.3.0/SHA256SUMS.txt) | 核对下载文件 |

安装器未使用商业代码签名证书。请核对仓库、版本和校验值。公司设备如有软件管控，请按组织要求安装。需要核对文件时，在下载目录运行以下 PowerShell 命令。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\Skydive-Codex-Setup-1.3.0.exe
```

v1.3.0 安装器的 SHA-256 为 `4b2ccd62f41f3bbb9c8854b5f23feee33c2044ea293c494af1a523dcb09fbdab`。

## 平时怎么用

接入后可以直接描述窗口、操作、必须满足的条件和停止位置。常规任务无需每次点名工具。命令、专用接口或浏览器工具可以直接处理的工作继续使用对应工具。

**第一次想实测**，可以使用内置临时窗口。执行前请确认有可用额度并收起含敏感信息的窗口。

> 我同意本次使用 Skydive 和已有额度。请运行一次 skydive_self_test，在临时窗口验证随机码和单次点击。保留系统 UAC，结束后报告验证结果，不要重试。

**日常场景示例**，下面的窗口和数据是假设的本地测试环境，请替换成自己已打开的测试程序。不要对真实业务系统套用示例。

> 在“样品工作台”里打开业务菜单，进入样品登记。确认是空表后填写样品编号 315018、批号 260718、数量 24。打开库位复核，输入 607，勾选信息一致并返回。仅在显示“库位已复核”后点一次完成核对。看到“本地核对通过”就停，保存操作回执。遇到意外弹窗或结果不明立即停止。

- **连续操作**　明确完整标题及最终新增文字时，`skydive_run` 可先检查状态和唯一窗口，再在一次请求中完成同一应用的连续步骤。需要中途判断、分段取证或重新授权时仍会停下。
- **权限确认**　保留 Windows UAC。Skydive 权限较高时，可由你确认一次本轮辅助程序。在支持任务识别和结束监测的环境下，同一轮多次操作可复用。最后一个成功步骤可直接释放助手。新任务重新授权。
- **结果核验**　`verified=true` 和 `proof=true` 表示目标界面出现了预期的新文字。实际业务结果仍需独立核对。结果不明时先检查当前状态，避免重复提交。
- **回执**　明确要求保留时才会保存到 `%LOCALAPPDATA%\SkydiveWindowsMCP\receipts`。回执包含任务状态、计时、进程号和本机路径等信息。公开反馈前请先脱敏。

## 安装会改什么

默认用户目录为 `%USERPROFILE%\.codex`。如果已定义 `CODEX_HOME`，安装器采用该本机目录。安装前会备份已有的配置和全局规则，遇到已存在的同名注册、技能或程序会停止。

| 相对路径 | 作用 |
| --- | --- |
| `config.toml` | 添加 `mcp_servers.skydive`，使用标准输入输出通信 |
| `AGENTS.md` | 添加一段有起止标记的桌面操作规则 |
| `skills/skydive-windows/SKILL.md` | 分步操作、版本兼容和异常处理说明 |
| `tools/skydive-windows/1.3.0/` | 桥接程序、许可和安装记录 |
| `backups/` | 本地配置备份，可能含私人设置，请勿上传 |

**移除接入**　退出 Codex，用同一 Windows 账号和同一 Codex 目录再次打开安装器，点击“移除接入”，确认后重启 Codex。保留后续添加的其他配置、备份和回执。若受管理的内容被手工改过，安装器会停止并提示核对。

## 常见问题

| 现象 | 怎么处理 |
| --- | --- |
| 找不到 Skydive 或提示 `not_installed` | 先在 Windows 版 Codex 中确认账号有该功能并且能打开它。只有 CLI 或没有该功能的账号无法使用 |
| 旧对话找不到工具 | 完全退出并重启 Codex，另开对话。确认安装器显示的目录和 Codex 所用目录一致 |
| 提示重复配置 | 保留原设置，按[手动配置说明](docs/manual.md)比对已有的 MCP、技能和桌面规则 |
| `target_not_unique_or_hidden` | 打开目标窗口并取消最小化，确保完整标题唯一 |
| 出现权限确认 | 确认任务由自己发起，并核对程序路径。拒绝后应停止。不要为此关闭 UAC |
| 同任务多次确认 | 查看 `turn_identified` 和 `task_monitor_available`。宿主未提供可识别的任务边界时按次确认 |
| 结果未验证或有草稿 | 先看目标界面和 Skydive 面板，确认是否仍在执行，不要盲目重试 |

## 安全、开发与许可

桌面操作会涉及屏幕内容、鼠标、键盘和账号额度。仅在自己授权的低风险环境使用。不要用于密码、令牌、患者信息、敏感客户资料、付款、删除、外发、权限更改或真实业务提交。窗口匹配和提示词不能构成系统级隔离。详见 [安全边界](SECURITY.md)。

[手动配置和 MCP 参数](docs/manual.md) · [构建、测试与验证记录](docs/development.md) · [提交问题](https://github.com/kxbinger-tech/skydive-windows-mcp/issues)

项目采用 [MIT 许可](LICENSE)。实现参考了 [Skydive Bridge for Codex](https://github.com/1510207073/skydive-bridge) 的工作流程和测试设计，保留[原作者许可和来源](THIRD-PARTY.txt)。本项目由社区独立维护，与 OpenAI 及参考项目维护者没有官方隶属关系。
