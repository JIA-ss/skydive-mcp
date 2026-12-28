<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/hero-dark.svg" />
  <img alt="Skydive MCP" src="docs/readme/hero-light.svg" width="100%" />
</picture>

<h3>Your AI sets the goal. Skydive works the desktop.</h3>

**English** · [简体中文](README.zh-CN.md)

**[Download for macOS](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.9/skydive-mcp-1.13.9-macos-arm64.zip)** · **[Download for Windows](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.14.3/skydive-mcp-1.14.3-windows-x64.zip)** · [Windows v1.14.3 notes and checksums](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.14.3) · [macOS v1.13.9 release notes and checksums](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.9)

</div>

Skydive MCP lets Claude Code, Codex, Gemini and other MCP clients hand desktop tasks to [Skydive](https://learn.chatgpt.com/docs/features/skydive) on your own computer. Skydive looks at the window and operates it. You can follow progress, add information along the way, and check the actual result in the window.

This is an independent community project. It is not affiliated with OpenAI.

> [!WARNING]
> Real tasks share your screen, use your keyboard and mouse, and consume your plan's usage. Hide sensitive content first, and don't use the computer while a task runs. To take over, click **Stop** in Skydive. This is not a sandbox.

## How it works

| Step | Who | What happens |
| --- | --- | --- |
| 1. Set the goal | Your AI | Names one window, one goal and when to stop. |
| 2. Check and submit | Skydive MCP | Checks the window title, process and focus, then submits once. If a check fails, it keeps the draft and submits nothing. |
| 3. Do the work | Skydive | Operates the window on your visible desktop. Progress goes back to your AI. |
| 4. Verify | Skydive MCP | Matches the native task record, then looks in the window for the text or control you expected. |

For example, ask it to select the green card in a practice window. The task is verified only if the new label `Green selected` actually appears in that window. A text reply alone doesn't count.

## Quick start

**Before you start**, set up Skydive in the [ChatGPT desktop app](https://learn.chatgpt.com/docs/features/skydive), switch it to text mode, and make sure the input box is empty.

### macOS

You need Apple silicon, macOS 26 or later, and the Xcode command line tools. Unzip the download, keep the folder intact, and run this inside it:

```sh
dist/skydive-mcp --doctor
```

Continue when you see `"check": "ready"`. If it says `accessibility_required`, open System Settings and give Accessibility access to the app that runs the MCP server. The package has an ad hoc signature and is not notarized by Apple.

### Windows

You need 64-bit Windows and .NET Framework 4.8. Unzip the download and use the full path to `SkydiveMCP.exe` in your client's configuration. Windows may show a UAC prompt when the Skydive panel is used.

### Connect your client

**Claude Code (macOS)**: run these commands in the unzipped folder, then start a new session.

```sh
claude mcp add --scope user skydive -- "$PWD/dist/skydive-mcp" --stdio
mkdir -p "${CLAUDE_CONFIG_DIR:-$HOME/.claude}/skills"
ln -s "$PWD/skills/skydive" "${CLAUDE_CONFIG_DIR:-$HOME/.claude}/skills/skydive"
```

**Other clients**: add the server to your MCP configuration and replace the path with your own.

macOS:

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

Windows:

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

If your client supports skills, link [`skills/skydive`](skills/skydive) too, so your AI knows the full workflow.

## Your first task

Ask your AI to call `skydive_status`, then `skydive_self_test`. The self-test opens a temporary practice window and checks the random code that was typed and the number of clicks. It is a real task, so it uses your desktop and your plan's usage.

For your own window, your AI follows this pattern:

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

`verified=true` means the expected label appeared in the window. It doesn't prove that the underlying work is done, so check important results in the app or record itself.

## Tools

macOS and Windows share the same 14 tools.

| Purpose | Tools |
| --- | --- |
| Check status and results | `skydive_status` `skydive_verify` `skydive_self_test` |
| Start and follow tasks | `skydive_send` `skydive_run` `skydive_result` `skydive_inbox` |
| Add information, chain windows | `skydive_steer` `skydive_chain` |
| Annotations, settings and notes | `skydive_annotate` `skydive_preferences` `skydive_notes` |
| Stop and clean up | `skydive_stop` `skydive_end_task` |

The [reference](docs/reference.md) covers options, session modes, length limits and result fields.

## Troubleshooting

| What you see | What to do |
| --- | --- |
| `accessibility_required` | In macOS System Settings, give Accessibility access to the app that runs the MCP server. |
| `closed` | Open Skydive's text input in the ChatGPT desktop app. |
| `draft_present` | The input box has unsent text. Review and clear it before starting a task. |
| `draft_unsubmitted` | A check failed before submission and the draft was kept. Read `submit_blocker`. Don't send the task again. |
| `result_store_unavailable` | Skydive's task records can't be read right now. Check that the app is running normally and its version is compatible. |
| Disconnected or timed out | Use `skydive_inbox` to find the original task and keep following it. Don't send it again. |

## More documentation

- [Reference](docs/reference.md): options, results, platform differences, local data, building and testing
- [Security](SECURITY.md): permissions, data and known limits (in Chinese)
- [Windows guide](RESIDENT.md): warm-up, notifications and focus handoff (in Chinese)
- [Agent skill](skills/skydive/SKILL.md): instructions for your AI

## Credits and license

Released under the [MIT License](LICENSE). Built on [kxbinger-tech/skydive-windows-mcp](https://github.com/kxbinger-tech/skydive-windows-mcp) and [Wangnov/skydive-cli](https://github.com/Wangnov/skydive-cli), both MIT licensed. See [THIRD-PARTY.txt](THIRD-PARTY.txt).
