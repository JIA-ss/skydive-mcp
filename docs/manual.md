# 手动配置和工具参数

通常直接使用 [安装器](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/latest)。只有要自己管理配置、已有同名设置或需要审查改动时，才按下面步骤操作。手动安装的文件需手动移除。

## 接入

1. 退出 Codex。在当前用户的 Codex 目录先备份 `config.toml` 和 `AGENTS.md`。默认目录为 `%USERPROFILE%\.codex`，如设置了 `CODEX_HOME`，请使用其实际路径。
2. 从 [v1.4.0 发布页](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/tag/v1.4.0) 下载 `SkydiveMCP.exe`，用同页的 `SHA256SUMS.txt` 校验后存到 `tools\skydive-windows\1.4.0\`。保留项目根目录的 `LICENSE` 和 `THIRD-PARTY.txt`。
3. 在 `config.toml` 追加下面的表。将示例路径替换为本机的**实际绝对路径**，不要照抄 Example。已有同名表时只调整已有项，避免重复注册。

```toml
[mcp_servers.skydive]
command = 'C:\Users\Example\.codex\tools\skydive-windows\1.4.0\SkydiveMCP.exe'
args = ["--stdio", "--allow-panel-uac", "--task-uac"]
enabled = true
startup_timeout_sec = 12
tool_timeout_sec = 180
```

4. 阅读 [桌面操作规则](../installer/content/skydive-policy.md)，确认接受其操作范围和额度安排后将内容合并到当前用户的全局 `AGENTS.md`。如使用覆盖文件，按实际生效位置合并。将 [技能文件](../installer/content/SKILL.md) 复制到 `skills\skydive-windows\SKILL.md`。只添加桌面规则，不要替换原有个人或团队约定。
5. 重启 Codex，新建对话，请求只调用 `skydive_status`，检查可用状态和版本。安装了 Codex CLI 的用户还可运行 `codex mcp get skydive --json` 查看注册项。

希望桥接程序完全不请求系统权限时，把启动参数替换为 `["--stdio", "--no-panel-uac"]`。当 Skydive 与桥接程序权限不一致时，该模式可能无法操作面板。不要关闭 Windows UAC。

## 升级已有接入

原来使用图形安装器的用户请先按[升级与回退](../README.md#升级与回退)操作。手动安装的用户请备份原有配置、规则和技能，保留旧版文件夹。把新版服务放入新的版本目录，只改现有 `[mcp_servers.skydive]` 中的 `command`，再对照同一版本的技能文件与桌面规则合并变化。重启并在新对话检查 `bridge_version=1.4.0`，确认工具中有 `draft_only` 参数。

若有自行编辑的托管段或安装器拒绝移除，请先比较备份并保留自定义内容。不要删除整个 `AGENTS.md` 或 `config.toml`。手动回退时恢复旧版路径及配套规则、技能，再重启检查。

## 五个工具

| 名称 | 用途 |
| --- | --- |
| `skydive_status` | 只读，检查环境、任务助手和可选的窗口标题 |
| `skydive_run` | 给 Skydive 发送一次低风险桌面指令，可包含同一应用的多步操作 |
| `skydive_self_test` | 打开临时测试窗并执行真实验证，需本人同意，可能消耗点数 |
| `skydive_stop` | 请求停止本轮正在运行的操作，检查原调用的 `confirmed_stopped` |
| `skydive_end_task` | 显式释放本轮空闲助手。确认已自动退出后不用重复调用 |

### 一次完成的示例

以下是 `skydive_run` 的参数示例，假设本地有对应的练习窗口。此操作会交给真实 Skydive 执行。

```json
{
  "window_title": "登记练习",
  "resolve_by_title": true,
  "instruction": "仅在空白练习表的编号栏填 1234，点一次本地核对。出现核对完成后停下。条件不符、意外弹窗或不确定时停止，不重试。",
  "expected_text": "核对完成",
  "finish_on_success": true,
  "save_receipt": true
}
```

- `resolve_by_title=true` 需要准确、无敏感信息的标题。普通操作需要可验证的最终新增文字。MCP 先做状态、可见性、唯一性和进程权限检查。禁止同时提供 `target_pid`。
- 已核实目标进程时可改传 `target_pid`，仍然要传标题。用 `skydive_status` 查询时，返回的 `pid` 指 Skydive，`target_pid` 才是目标程序。
- `instruction` 是单行，最长 400 个 UTF-16 代码单元。标题最多 160，`expected_text` 最多 100。超时参数 `timeout_sec` 默认 48 秒，可设 10 至 90 秒。
- `expected_text` 使用目标窗口新出现的单个控件的完整可见文字。已存在该文字时拒绝提交。控件无法被 Windows UI 自动化读取时可能无法验证。使用 PID 模式省略该参数时要独立核验。
- `finish_on_success=true` 表示核验成功后即释放本轮助手。仍有下一段操作时省略。`allow_uac=false` 表示本次不请求提权。
- `save_receipt` 默认关闭。开启后读取 `receipt_saved` 和 `receipt_path`。保存失败时请保留调用返回值，不能因此重做操作。

## 一次填表并保留草稿

只填写可逆的练习草稿时，可把表头、明细和检查要求放在一次调用中。下例仅在本地练习窗口使用。

```json
{
  "draft_only": true,
  "resolve_by_title": true,
  "window_title": "物料登记练习",
  "instruction": "确认是空白练习页。选择练习库，在第一行选择 A12，数量填 1，单价填 5.00，核对金额 5.00，保持在编辑页。"
}
```

该模式默认等待 115 秒，最多 120 秒。它向 Skydive 明确要求禁止保存和重复新增，无法从操作系统层面禁止应用自动保存。仅用于经授权、可逆、不会自动提交的窗口。

若无可靠的单控件验收文本，可以省略 `expected_text`。收到 `review_required` 表示面板恢复空闲，工具调用已送达，`ok` 和 `verified` 仍为 false。请只读核对当前表单，切勿自动重发。助手仍在且不再需要后续操作时调用 `skydive_end_task`。

`panel_input` 记录面板输入方式，`panel_launch` 表示是否发起唤起，`focus_trace` 记录前台类别变更次数，区分目标、Skydive、ChatGPT 和其他窗口。每约 100 毫秒抽样，首个窗口不计入切换，可能漏掉短时变化。不会记录窗口标题或表单值。

## 结果不明时

先查看 `submitted`、`draft_possible`、`verified`、`proof` 和 `requires_check`。如果可能已发送，先查目标程序和当前面板状态。不要自动重试，也不要切换工具再做一遍。用户取消或接管时立即停止。若无法确认已停止，检查 Skydive 面板并使用其停止按钮。

桌面桥接只验证界面条件，不确认后端业务结果。不可用于真实支付、提交、删除或敏感数据处理。
