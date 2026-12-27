# 使用参考

[English](reference.md) · **简体中文** · [返回首页](../README.zh-CN.md)

## 派发任务

- **指定目标**：先用 `skydive_status(window_title=完整标题)` 核对窗口，再把返回的 `target_pid` 传给 `skydive_send`。目标窗口已经满足预期时，不会派发。
- **异步跟进**：持续任务使用 `wait_ms=0` 派发，再用 `skydive_result(wait_ms=30000)` 跟进。传入 `include_timeline=true` 可查看最近 48 条进度。
- **填写草稿**：`skydive_run` 支持只填写不保存的草稿、按标题选择窗口和导出回执。
- **继续提问**：任务以普通问题结束且 `can_continue_question=true` 时，用 `answer_to` 回答。
- **传递备注**：前一步已核验并带有 `task_note` 时，可在 5 分钟内通过 `context_job_id` 交给下一个任务。
- **串联窗口**：`skydive_chain` 依次处理 2 至 4 步。每步都要给出标题、PID 和核验条件，通过后才进入下一步。不要整组重试。

### 执行中补充

派发时传 `session_mode=live`。看到 `steer_ready=true` 后，在同一连接调用 `skydive_steer`，并传入原任务编号、窗口标题、PID、最新的 `steer_revision`（参数名为 `revision`）和一行补充内容。回答任务中的提问时，还要传 `question_id`。只补充普通信息，授权和敏感操作应由你亲自处理。

`session_mode=warmup` 会立即开始共享屏幕并消耗额度，最多等待约 10 秒，首次补充时才发送任务内容。默认不启用。

### 核验条件

三种条件只能选一种：

- `expected_text`：一条文字
- `expected_texts`：2 至 5 条不同的文字，必须全部出现
- `expected_control`：一个具名控件

### 长度上限

按 UTF-16 单元计算。

| 内容 | 上限 |
| --- | ---: |
| 单条预期文字 | 100 |
| `instruction` | 800 |
| `constraints`、`done_when` | 各 160 |
| 完整消息 | 1024 |

## 读懂回执

| 字段 | 含义 |
| --- | --- |
| `state=accepted` | 桥接已受理，尚不能确认 Skydive 已开始执行。 |
| `request_matched` | 在原生任务库找到了本次请求对应的记录。 |
| `finished` | 观察已结束，不代表任务成功。 |
| `verified` | 目标窗口出现了预期的文字或控件。 |
| `reply_text` | Skydive 的文字回复，不应视为可信依据。 |
| `ok` | 本次工具调用是否正常完成，不代表任务结果。 |

按 `next_action` 决定下一步：

| 值 | 做什么 |
| --- | --- |
| `wait_for_event` | 继续调用 `skydive_result` 等待变化。 |
| `ask_user` | 把问题转告用户。 |
| `verify` | 检查窗口或业务记录中的实际结果。 |
| `inspect` | 先查看现场和原任务状态。 |
| `stop` | 停止操作，由用户接管。 |
| `done` | 窗口核验已通过。 |

`skydive_stop` 只请求停止当前连接派发的任务。继续查询原任务，直到出现 `confirmed_stopped=true`。需要立刻中止时，直接点击 Skydive 的 **Stop**。

在 macOS 上，状态、核验、补充或设置读取卡住时，仍会立即受理 `skydive_stop`。

### macOS 耗时字段

单位为毫秒，从桥接创建任务时算起。没有观测到的字段会省略。

| 字段 | 含义 |
| --- | --- |
| `dispatch_ms` | 按下回车提交任务。 |
| `matched_ms` | 首次找到原生任务记录。 |
| `first_input_ms`、`first_click_ms` | 自测窗口的首次输入和首次点击。 |
| `wall_ms` | 任务结束。 |

## 平台差异

| | macOS | Windows |
| --- | --- | --- |
| 桌面 | 与你共用同一桌面，目标窗口须在前台。 | 与你共用同一桌面，提交后会短暂尝试恢复目标窗口的焦点。 |
| 权限 | 运行 MCP 的应用需要辅助功能权限。 | 操作面板时按需请求 UAC。 |
| 签名 | 临时签名，未经 Apple 公证。 | 主程序以普通权限运行。 |
| 核验依据 | 辅助功能树中的文字和控件。 | UI Automation 中的文字和控件。 |

自绘界面可能不会暴露文字，因此无法核验。Skydive 更新后，私有任务库或标题格式也可能变化。

### 启动参数

| 参数 | 平台 | 作用 |
| --- | --- | --- |
| `--stdio` | 全部 | 作为 MCP 服务运行。 |
| `--warm-once` | 全部 | 启动时预先检查一次状态。 |
| `--notify` | 全部 | 任务结束时发送本机通知。 |
| `--allow-panel-uac` | Windows | 需要时允许弹出 UAC 确认。 |
| `--no-panel-uac` | Windows | 禁止弹出 UAC 确认。 |
| `--session-panel` | Windows | 在同一连接中复用面板助手，空闲 5 分钟后退出。仅适合单用户客户端。 |

更多 Windows 细节见 [Windows 使用说明](../RESIDENT.md)。

### T3 Code 唤醒

先确认 `wake_t3_available`。在原线程的终端运行 `dist/skydive-mcp --prepare-t3`，并在 60 秒内把输出作为 `wake_ticket`，随 `wake_t3=true` 和 `wait_ms=0` 提交。任务已经运行时，改用 `dist/skydive-mcp --arm-t3 JOB_ID`。不要为了补通知而重发任务。

## Claude Code

- 使用独立 `CLAUDE_CONFIG_DIR` 时，技能也要链接到该目录。
- 在 Windows 上注册时，把命令中的程序换成 `SkydiveMCP.exe` 的完整路径，参数换成 `--stdio --allow-panel-uac`。
- 超过两分钟的单次调用默认会转入后台，`claude -p` 会丢失结果。请使用异步跟进。
- 在权限设置中允许 `mcp__skydive__*` 可免去逐次确认，但也会放行桌面操作。只想放行只读检查时，请只允许 `mcp__skydive__skydive_status` 等工具。

## 本地数据

| 平台 | 位置 | 保护方式 |
| --- | --- | --- |
| macOS | `~/Library/Application Support/SkydiveMCP/jobs` | 仅当前用户可读写 |
| Windows | 应用数据目录下的 `SkydiveWindowsMCP/jobs-v1` | 当前用户的 DPAPI |

这里保存窗口标题、进程编号、预期文字和任务状态。`skydive_inbox` 默认列出最近 7 天内的 10 条，最多 50 条，不会自动删除旧文件。请勿把这些文件提交到版本库。更多说明见[安全说明](../SECURITY.md)。

卸载时，先结束进行中的任务，再从客户端移除 `skydive` 服务，并删除技能链接和程序目录。

## 从源码构建

macOS：

```sh
make && make doctor
make test
```

Windows PowerShell：

```powershell
./build.ps1 -Tests
./dist/Tests.exe
python -B -m unittest discover -s qa -p 'test_*.py'
```

这些测试不连接真实 Skydive，也不消耗额度。`make test-window` 会打开本地测试窗口，`make package` 会生成安装包和校验文件。

### 真实桌面测试

以下脚本会占用桌面，并消耗 Skydive 额度。它们只在源码仓库中提供。

| 命令 | 用途 |
| --- | --- |
| `python3 -B qa/mac_live.py --live` | macOS 单次练习任务 |
| `python3 -B qa/mac_flows.py --live --case self` | macOS 分场景测试，每次只运行一个场景 |
| `python3 -B qa/claude_host.py --live` | 由 Claude Code 完成一次练习任务，同时消耗 Claude 用量 |
| `python qa/codex_host.py --live` | Windows 上由 Codex 完成一次任务。先用 `--verify-local` 检查 |

`qa/claude_host.py` 不加 `--live` 时只检查工具发现和状态，不操作桌面。

### 同步上游

```sh
git remote add upstream https://github.com/kxbinger-tech/skydive-windows-mcp.git
git remote add --no-tags cli-upstream https://github.com/Wangnov/skydive-cli.git
git config remote.pushDefault origin

git fetch upstream
git merge upstream/main
git subtree pull --prefix=vendor/skydive-cli cli-upstream main
```

请在工作区干净时执行，合并后检查差异和许可，再重新构建。
