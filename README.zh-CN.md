<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/hero-dark.svg" />
  <img alt="Skydive MCP" src="docs/readme/hero-light.svg" width="100%" />
</picture>

<h3>主 AI 定目标，Skydive 操作桌面</h3>

[English](README.md) · **简体中文**

**[下载 macOS 版](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.9/skydive-mcp-1.13.9-macos-arm64.zip)** · **[下载 Windows 版](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.14.1/skydive-mcp-1.14.1-windows-x64.zip)** · [Windows v1.14.1 说明与校验文件](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.14.1) · [macOS v1.13.9 发布说明与校验文件](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.9)

</div>

Skydive MCP 让 Claude Code、Codex、Gemini 等 MCP 客户端把桌面任务交给本机的 [Skydive](https://learn.chatgpt.com/docs/features/skydive)。Skydive 观察并操作窗口，你可以跟进进度、中途补充信息，再核对窗口里的实际结果。

这是独立的社区项目，与 OpenAI 无隶属关系。

> [!WARNING]
> 真实任务会共享当前屏幕、使用键盘和鼠标，并消耗账号额度。请先隐藏敏感内容，执行时不要同时操作。需要接管时点击 Skydive 的 **Stop**。它不是隔离沙箱。

## 工作方式

| 步骤 | 执行者 | 做什么 |
| --- | --- | --- |
| 1. 定目标 | 主 AI | 指定一个窗口、一个目标，以及何时停止。 |
| 2. 检查并提交 | Skydive MCP | 核对窗口标题、进程和焦点，只提交一次。检查不通过就保留草稿，不会提交。 |
| 3. 操作 | Skydive | 在可见桌面上操作窗口，进度会传回主 AI。 |
| 4. 核验 | Skydive MCP | 匹配原生任务记录，再到窗口里查找预期的文字或控件。 |

例如，让它在练习窗口选中绿色卡片。只有窗口里真的出现新标签 `Green selected`，任务才算通过核验。仅有文字回复不算。

## 快速开始

**开始之前**，在 [ChatGPT 桌面版](https://learn.chatgpt.com/docs/features/skydive) 完成 Skydive 设置，切到文字模式，并确认输入框为空。

### macOS

需要 Apple Silicon、macOS 26 或更高版本，以及 Xcode 命令行工具。解压后保留整个目录，在目录中运行：

```sh
dist/skydive-mcp --doctor
```

看到 `"check": "ready"` 就可以继续。如果显示 `accessibility_required`，请在系统设置中为运行 MCP 的应用开启辅助功能权限。安装包使用临时签名，未经 Apple 公证。

### Windows

需要 64 位 Windows 和 .NET Framework 4.8。解压后在客户端配置中填写 `SkydiveMCP.exe` 的完整路径。操作 Skydive 面板时，Windows 可能会弹出 UAC 确认。

### 接入客户端

**Claude Code（macOS）**：在解压后的目录中运行以下命令，然后新开会话。

```sh
claude mcp add --scope user skydive -- "$PWD/dist/skydive-mcp" --stdio
mkdir -p "${CLAUDE_CONFIG_DIR:-$HOME/.claude}/skills"
ln -s "$PWD/skills/skydive" "${CLAUDE_CONFIG_DIR:-$HOME/.claude}/skills/skydive"
```

**其他客户端**：把服务加入 MCP 配置，并将路径换成你的实际路径。

macOS：

```json
{
  "mcpServers": {
    "skydive": {
      "command": "/path/to/skydive-mcp/dist/skydive-mcp",
      "args": ["--stdio"]
    }
  }
}
```

Windows：

```json
{
  "mcpServers": {
    "skydive": {
      "command": "C:\\path\\to\\skydive-mcp\\SkydiveMCP.exe",
      "args": ["--stdio", "--allow-panel-uac"]
    }
  }
}
```

如果客户端支持技能，也请链接 [`skills/skydive`](skills/skydive)，让主 AI 了解完整流程。

## 第一个任务

让主 AI 先调用 `skydive_status`，再运行 `skydive_self_test`。自测会打开一个临时练习窗口，核对输入的随机码和点击次数。它是真实任务，会占用桌面并消耗额度。

接入自己的窗口时，主 AI 会按这个流程操作：

```python
status = skydive_status(window_title="Practice")

job = skydive_send(
    window_title="Practice",
    target_pid=status.target_pid,
    instruction="Select the green card once. Report its new label.",
    expected_text="Green selected",
    wait_ms=0,
)

while job.next_action == "wait_for_event":
    job = skydive_result(
        job_id=job.job_id,
        after_progress=job.progress_seq,
        wait_ms=30000,
    )
```

结果中的 `verified=true` 表示预期标签已经出现在窗口里。它不能证明业务已经完成，重要结果请到对应的应用或记录中再核对一次。

## 工具

macOS 与 Windows 共用以下 14 个工具。

| 用途 | 工具 |
| --- | --- |
| 检查状态和结果 | `skydive_status` `skydive_verify` `skydive_self_test` |
| 派发和跟进任务 | `skydive_send` `skydive_run` `skydive_result` `skydive_inbox` |
| 中途补充、串联窗口 | `skydive_steer` `skydive_chain` |
| 标注、设置和备注 | `skydive_annotate` `skydive_preferences` `skydive_notes` |
| 停止和清理 | `skydive_stop` `skydive_end_task` |

参数、会话模式、长度上限和回执字段见[使用参考](docs/reference.zh-CN.md)。

## 常见问题

| 看到的状态 | 怎么处理 |
| --- | --- |
| `accessibility_required` | 在 macOS 系统设置中，为运行 MCP 的应用开启辅助功能权限。 |
| `closed` | 在 ChatGPT 桌面版打开 Skydive 的文字输入框。 |
| `draft_present` | 输入框里有未发送的内容。先查看并处理，再派发任务。 |
| `draft_unsubmitted` | 提交前的检查未通过，草稿已保留。查看 `submit_blocker`，不要重复派发。 |
| `result_store_unavailable` | 暂时读不到 Skydive 的任务记录。检查客户端是否正常、版本是否兼容。 |
| 断线或超时 | 用 `skydive_inbox` 找回原任务继续查询，不要重新派发。 |

## 更多文档

- [使用参考](docs/reference.zh-CN.md)：参数、回执、平台差异、本地数据、构建和测试
- [安全说明](SECURITY.md)：权限、数据和已知边界
- [Windows 使用说明](RESIDENT.md)：预热、通知和焦点交接
- [通用技能](skills/skydive/SKILL.md)：给主 AI 的操作说明（英文）

## 致谢与许可

采用 [MIT 许可](LICENSE)。本项目基于 [kxbinger-tech/skydive-windows-mcp](https://github.com/kxbinger-tech/skydive-windows-mcp) 和 [Wangnov/skydive-cli](https://github.com/Wangnov/skydive-cli)，两者均采用 MIT 许可，详见 [THIRD-PARTY.txt](THIRD-PARTY.txt)。
