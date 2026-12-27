# Reference

**English** · [简体中文](reference.zh-CN.md) · [Back to home](../README.md)

## Starting tasks

- **Choose the target**: check the window with `skydive_status(window_title=<full title>)`, then pass the returned `target_pid` to `skydive_send`. If the window already meets the expected result, nothing is sent.
- **Follow asynchronously**: start longer tasks with `wait_ms=0`, then follow them with `skydive_result(wait_ms=30000)`. Pass `include_timeline=true` to see the last 48 progress entries.
- **Fill in drafts**: `skydive_run` can fill in a form without saving it, select a window by title and export a receipt.
- **Continue after a question**: if a task ends with an ordinary question and `can_continue_question=true`, reply with `answer_to`.
- **Pass on a note**: if the previous step was verified and has a `task_note`, hand it to the next task with `context_job_id` within 5 minutes.
- **Chain windows**: `skydive_chain` runs 2 to 4 steps in order. Each step needs a title, a PID and an expected result, and must pass before the next one starts. Don't retry the whole chain.

### Adding information during a task

Start the task with `session_mode=live`. Once `steer_ready=true`, call `skydive_steer` on the same connection with the original job ID, window title, PID, the latest `steer_revision` (passed as `revision`) and one line of new information. To answer a question from the task, also pass `question_id`. Add ordinary information only. Handle approvals and sensitive actions yourself.

`session_mode=warmup` starts sharing the screen and consuming usage right away. It waits up to about 10 seconds and sends the task only with your first addition. It is off by default.

### Expected results

Use only one of these:

- `expected_text`: one piece of text
- `expected_texts`: 2 to 5 different pieces of text, all of which must appear
- `expected_control`: one named control

### Length limits

Counted in UTF-16 units.

| Content | Limit |
| --- | ---: |
| Each expected text | 100 |
| `instruction` | 800 |
| `constraints`, `done_when` | 160 each |
| Complete message | 1024 |

## Reading results

| Field | Meaning |
| --- | --- |
| `state=accepted` | The bridge accepted the request. Skydive may not have started yet. |
| `request_matched` | The native task store has a record for this request. |
| `finished` | Observation has ended. This doesn't mean the task succeeded. |
| `verified` | The expected text or control appeared in the target window. |
| `reply_text` | Skydive's text reply. Don't treat it as proof. |
| `ok` | Whether this tool call completed normally, not whether the task succeeded. |

Use `next_action` to decide what to do next:

| Value | What to do |
| --- | --- |
| `wait_for_event` | Keep calling `skydive_result` to wait for changes. |
| `ask_user` | Pass the question on to the user. |
| `verify` | Check the actual result in the window or the business record. |
| `inspect` | Look at the screen and the original task's status first. |
| `stop` | Stop and let the user take over. |
| `done` | The window check passed. |

`skydive_stop` only requests cancellation of a task started on the current connection. Keep checking the original task until you see `confirmed_stopped=true`. To stop immediately, click **Stop** in Skydive.

On macOS, `skydive_stop` is accepted immediately even if a status, verify, steer or preferences call is stuck.

### Timing fields on macOS

Times are in milliseconds from when the bridge created the task. A field is left out if it wasn't observed.

| Field | Meaning |
| --- | --- |
| `dispatch_ms` | Return was pressed to submit the task. |
| `matched_ms` | The native task record was first found. |
| `first_input_ms`, `first_click_ms` | First input and click in the self-test window. |
| `wall_ms` | The task finished. |

## Platform differences

| | macOS | Windows |
| --- | --- | --- |
| Desktop | Shares your desktop. The target window must be in front. | Shares your desktop. Briefly tries to return focus to the target window after submitting. |
| Permissions | The app that runs the MCP server needs Accessibility access. | Requests UAC when the panel needs it. |
| Signing | Ad hoc signature, not notarized by Apple. | The main program runs with standard permissions. |
| Verification source | Text and controls in the accessibility tree. | Text and controls in UI Automation. |

Custom-drawn interfaces may not expose their text, so they can't be verified. Skydive updates may also change its private task store or title format.

### Startup options

| Option | Platform | Effect |
| --- | --- | --- |
| `--stdio` | All | Runs as an MCP server. |
| `--warm-once` | All | Checks status once at startup. |
| `--notify` | All | Sends a local notification when a task ends. |
| `--allow-panel-uac` | Windows | Allows a UAC prompt when needed. |
| `--no-panel-uac` | Windows | Never shows a UAC prompt. |
| `--session-panel` | Windows | Reuses the panel helper within one connection and exits after 5 idle minutes. For single-user clients only. |

See the [Windows guide](../RESIDENT.md) (in Chinese) for more detail.

### T3 Code wake-up

Check `wake_t3_available` first. In the original thread's terminal, run `dist/skydive-mcp --prepare-t3`. Within 60 seconds, submit its output as `wake_ticket` together with `wake_t3=true` and `wait_ms=0`. If the task is already running, use `dist/skydive-mcp --arm-t3 JOB_ID` instead. Don't send a task again just to add a notification.

## Claude Code

- If you use a separate `CLAUDE_CONFIG_DIR`, link the skill into that directory too.
- To register on Windows, use the full path to `SkydiveMCP.exe` as the program and `--stdio --allow-panel-uac` as its arguments.
- Calls longer than two minutes move to the background by default, and `claude -p` loses their result. Follow tasks asynchronously instead.
- Allowing `mcp__skydive__*` in your permission settings removes the prompt for each call, but it also allows desktop actions. To allow only read-only checks, list tools such as `mcp__skydive__skydive_status` individually.

## Local data

| Platform | Location | Protection |
| --- | --- | --- |
| macOS | `~/Library/Application Support/SkydiveMCP/jobs` | Readable and writable only by the current user |
| Windows | `SkydiveWindowsMCP/jobs-v1` in the app data folder | DPAPI for the current user |

These files hold window titles, process IDs, expected text and task status. `skydive_inbox` lists 10 tasks from the last 7 days by default and up to 50. Old files are not deleted automatically. Don't commit these files to a repository. See [Security](../SECURITY.md) (in Chinese) for more.

To uninstall, finish any running task, remove the `skydive` server from your client, then delete the skill link and the program folder.

## Building from source

macOS:

```sh
make && make doctor
make test
```

Windows PowerShell:

```powershell
./build.ps1 -Tests
./dist/Tests.exe
python -B -m unittest discover -s qa -p 'test_*.py'
```

These tests don't connect to the real Skydive or consume usage. `make test-window` opens a local test window, and `make package` builds the download and its checksum.

### Tests on a real desktop

These scripts take over the desktop and consume Skydive usage. They are only available in the source repository.

| Command | Purpose |
| --- | --- |
| `python3 -B qa/mac_live.py --live` | One practice task on macOS |
| `python3 -B qa/mac_flows.py --live --case self` | macOS scenario tests, one scenario at a time |
| `python3 -B qa/claude_host.py --live` | One practice task run by Claude Code. Also consumes Claude usage |
| `python qa/codex_host.py --live` | One task run by Codex on Windows. Check with `--verify-local` first |

Without `--live`, `qa/claude_host.py` only checks tool discovery and status and doesn't touch the desktop.

### Syncing upstream

```sh
git remote add upstream https://github.com/kxbinger-tech/skydive-windows-mcp.git
git remote add --no-tags cli-upstream https://github.com/Wangnov/skydive-cli.git
git config remote.pushDefault origin

git fetch upstream
git merge upstream/main
git subtree pull --prefix=vendor/skydive-cli cli-upstream main
```

Run these with a clean working tree. After merging, review the changes and licenses, then rebuild.
