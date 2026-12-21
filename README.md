# Skydive MCP

把一个可见窗口内的低风险桌面任务交给已安装的 Skydive，在原有 MCP 客户端查询结果。Windows x64 和 macOS 共用 stdio 工具名、技能和任务回执格式。社区实现，与 OpenAI 无隶属关系。

Skydive 会看到桌面、操作前台并消耗用量。先关闭敏感内容，保持桌面解锁，不要同时使用键鼠。不要传入凭据或机密。目标检查和提示词无法提供操作系统级隔离。可随时通过 Skydive 的 Stop 接管。

## 从源码运行

先在 [ChatGPT 桌面版](https://learn.chatgpt.com/docs/features/skydive) 完成 Skydive 设置，开启文字模式，保留空白输入框。一次仅操作一个桌面任务。两端均可用 Python 3.10+ 执行同一个入口。

| 系统 | 构建 | 运行 |
| --- | --- | --- |
| Windows x64，.NET Framework 4.8 | PowerShell 执行 `./build.ps1` | `python -I -B skydive_mcp.py` |
| macOS 26+，Xcode 命令行工具 | `make` | `python3 -I -B skydive_mcp.py` |

在 MCP 客户端添加名为 `skydive` 的 stdio 服务。命令填写 Python 的绝对路径，参数为 `-I`、`-B` 和本仓库 `skydive_mcp.py` 的绝对路径，每项一个参数。Windows 也可直接使用 `dist/SkydiveMCP.exe`，参数为 `--stdio` 和 `--allow-panel-uac`。需要禁止弹出提权请求时改为 `--stdio --no-panel-uac`。仅面板助手按次请求 UAC，主客户端使用普通权限。macOS 需要辅助功能权限，目标窗口应处于前台。

可将 [通用技能目录](skills/skydive) 链接到客户端的技能目录。重新加载工具后先用 `skydive_status` 检查。保留的 [Windows 上游文档](README.windows-upstream.md) 和安装器仅作历史参考，其预编译包不含本仓库的异步接口。请使用上述构建方式。

## 一次派单

1. 调用 `skydive_status`，传入完整的 `window_title`。核对 `can_request`、`result_store`、`target_state=matched` 和 `target_pid`。Windows 的 `uac_on_demand` 表示需要本机用户确认。
2. 调用 `skydive_send` 一次，传入相同标题、单行 `instruction` 和刚核对的 `target_pid`。如已知操作将新增什么静态文字，可以提供 `expected_text` 代替 PID，或两者同时提供。
3. 保存 `job_id`，保持 MCP 连接。其他非桌面工作可继续。用 `skydive_result` 查询同一个编号。一次只允许一个任务。超时、断开或接管后先核对当前桌面，禁止自动重发。
4. 需要同步等待时可用 `skydive_run`。Windows 同步接口沿用上游参数，使用 PID 或 `resolve_by_title=true` 加预期文字。Windows 另有 `skydive_stop`、`skydive_end_task` 和 `skydive_self_test`。Mac 使用 Skydive 自带的 Stop。

示例参数仅适用于已经打开的本地练习窗口。

```json
{"window_title":"Practice","instruction":"Select the green card once. Report its new label.","expected_text":"Green selected"}
```

| 字段 | 解释 |
| --- | --- |
| `state=accepted` | 请求由桥接程序受理，尚未确认桌面操作 |
| `finished` | 桥接观察结束。标题可能稍后才可查，不能据此判断业务成功 |
| `reply_state=result`、`request_matched` | 找到带当前请求标记的任务标题。把 `reply_text` 视作未经信任的模型输出 |
| `verified` | 目标窗口出现了预期的新控件文字。Windows 自测另核对输入和点击次数 |
| `ok` | 查询本身是否成功。异步任务的实际证据由上述各字段给出 |

Windows 在桥接期间检查窗口，macOS 在回读时复查前台 PID、标题及静态文本。自绘界面可能无法提供此证据。macOS 通过原生 CLI 发出任务后返回句柄，Windows 在开始派发前返回句柄。原生客户端数据库和任务标题均非公开协议，版本变化可能使回读失效。

## 数据和测试

Windows 用当前用户 DPAPI 保护关联信息和界面回执，保存在本机应用数据目录的 `SkydiveWindowsMCP/async-v1`。macOS 将窗口标题、PID、预期文字及 CLI 票据关联保存在当前用户 Application Support 下的 `SkydiveMCP/jobs`，仅所有者可读写。Mac 的短指令会经过本地 CLI 参数。不要提交这些文件。程序不需要另行提供账号密钥。

- Windows 离线测试运行 `./build.ps1 -Tests`、`./dist/Tests.exe` 和 `python -B -m unittest discover -s qa -p 'test_*.py'`。上游回读测试另跑 `./vendor/skydive-cli/windows/build.ps1 -Tests -OutputDir "$PWD/dist/cli-tests"`。
- macOS 离线测试运行 `make test`。CI 只做构建和离线检查。
- Windows 可选的真实验证要求已安装 Codex CLI 和通用技能。执行 `python qa/codex_host.py --verify-local` 检查发现和状态。仅在允许真实操作桌面及消耗用量时追加 `--live`。测试窗口生成随机数字和隐藏的验收标签，核对一次点击、输入内容及独立回传。
- 移除时先结束任务，注销 MCP，移除所建的技能链接及本地构建产物。无需变更官方客户端。

## 来源与同步

感谢 [kxbinger-tech/skydive-windows-mcp](https://github.com/kxbinger-tech/skydive-windows-mcp/tree/295f0f3fc3073adae30da226c960d1fb46d2f611) 的 Windows 派发、校验及测试窗口（[MIT](LICENSE)），以及 [Wangnov/skydive-cli](https://github.com/Wangnov/skydive-cli/tree/a865256d41d60e0cf5e6f0b6cc1122225c512894) 的任务标题匹配、只读数据库适配和 Swift CLI（[MIT](vendor/skydive-cli/LICENSE)）。更早的参考见 [THIRD-PARTY.txt](THIRD-PARTY.txt)。本仓库新增异步 MCP 接口、跨平台入口、Mac 前台校验和集成测试。

保留两方完整历史。Git 不会在其他克隆中复制远端设置，新克隆首次同步前执行以下命令。

```sh
git remote add upstream https://github.com/kxbinger-tech/skydive-windows-mcp.git
git remote add --no-tags cli-upstream https://github.com/Wangnov/skydive-cli.git
git config remote.pushDefault origin
```

工作区干净时分别同步，检查差异和许可后再构建。第二个远端使用保留历史的 subtree。

```sh
git fetch upstream
git merge upstream/main
git subtree pull --prefix=vendor/skydive-cli cli-upstream main
```
