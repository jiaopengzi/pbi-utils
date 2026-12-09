/**
 * FilePath    : pbi-utils\web\src\i18n\mcpMessages.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地 MCP 配置、权限与数据边界的双语说明.
 */
export const mcpMessages = {
    "zh-cn": {
        "mcp.connectionsTitle": "已连接的 MCP",
        "mcp.connectionsRefresh": "刷新连接",
        "mcp.connectionsDescription":
            "仅管理当前用户、当前安装的 MCP 连接。名称和版本由客户端自报，未提供时显示 -。断开会等待在途操作排空；暂停接入会持久阻止新连接并排空全部连接，恢复接入后，本应用不会主动重连，AI 客户端可能自动重连。更新文件前仍需正常关闭桌面；桌面和后台自身仍会占用文件。",
        "mcp.connectionsWorking": "正在更新 MCP 连接管理状态…",
        "mcp.connectionsRefreshed": "连接状态已刷新。",
        "mcp.connectionsFailed": "无法读取 MCP 连接状态。",
        "mcp.disconnectAccepted": "已受理断开请求，正在等待操作排空及进程退出。",
        "mcp.connectionGone": "目标连接已离开或已过期，正在刷新列表。",
        "mcp.admissionUpdated": "接入状态已更新，连接退出进度以列表为准。",
        "mcp.pauseAdmission": "暂停接入并断开全部",
        "mcp.resumeAdmission": "恢复接入",
        "mcp.acceptingStatus": "允许接入 · {count} 个连接",
        "mcp.pausedStatus": "已暂停接入 · {count} 个连接",
        "mcp.connectionsStale": "连接状态尚未核验，管理操作已禁用，请刷新。",
        "mcp.connectionsEmpty": "当前没有 MCP 连接。",
        "mcp.disconnect": "断开",
        "mcp.connectionPid": "进程 PID",
        "mcp.processStarted": "进程启动时间",
        "mcp.connectedAt": "连接时间",
        "mcp.connectionPermission": "权限",
        "mcp.canWrite": "允许修改",
        "mcp.readOnly": "只读",
        "mcp.connectionState": "状态",
        "mcp.activeRequests": "在途请求",
        "mcp.state.connected": "已连接",
        "mcp.state.draining": "正在排空",
        "mcp.state.exiting": "等待进程退出",

        "mcp.title": "本地 MCP",
        "mcp.searchDescription": "让第三方 AI 使用 pbi-utils",
        "mcp.description": "服务已随本应用安装。复制提示词到支持本地 MCP 的 AI 客户端，完成配置并核验接入结果。",
        "mcp.desktop": "桌面应用与多个 MCP 客户端可以同时运行，各自的连接和权限相互独立。共享业务后台按需启动，写入冲突会明确反馈。",
        "mcp.boundary": "Power BI Service / SSAS 模型始终只读。",
        "mcp.privacy": "第三方 AI 可能把工具输入和返回的模型信息发送给其服务提供方，请先确认其隐私设置。",
        "mcp.simulation": "浏览器模拟路径，仅用于预览。请在桌面应用中复制真实接入提示词。",
        "mcp.loadFailed": "无法读取本地 MCP 配置。",
        "mcp.reload": "重新读取",
        "mcp.copyPrompt": "复制 AI 接入提示词",
        "mcp.showPrompt": "查看完整提示词",
        "mcp.hidePrompt": "收起提示词",
        "mcp.permission": "MCP 默认只读。此提示词使用 --allow-write 启动参数，允许连接和修改本地模型、生成文件及修改设置；复制本身不会授权。",
        "mcp.setupPrompt": `请帮我在当前 AI 客户端配置 pbi-utils 本地 MCP。
1. 确认当前客户端及其运行环境支持本机 stdio MCP，且下方 command 程序在该环境中存在。按该客户端实际读取的配置比对 command 和完整有序 args。匹配即复用，缺失才新增，差异仅修正必要项，保留其他服务。在回复开头单独展示实际回读的 command 和完整有序 args，未能回读则写「未读回」。表格中的 match 填 true/false/unknown。
2. 首次新增或修正配置后，确认客户端已加载本次保存的配置。需要重新加载时，优先使用该客户端提供的重载 MCP 配置或连接器重连功能。若当前会话仍未加载工具，在支持本地 MCP 的新会话复验。只有客户端明确要求重启，或可用的重载、重连和新会话均无法使配置生效时，才提示重启 AI 客户端。
3. 若还需要用户确认信任、重载配置、切换会话或重启，在结果表上方用加粗的「接入还需操作」列出本次实际需要的步骤。客户端若提示信任或授权，由用户本人确认 pbi-utils MCP。缺少运行证据且无明确错误时，结论填「待完成」，未执行项填「未验证」。配置已生效且三个工具可用时，直接验证。
4. 若客户端报告启动失败、握手关闭或超时，查看本次 pbi-utils 子进程的 stderr 和退出码。也可按下方 command/args 单独启动并关闭 stdin 获取启动诊断，结果只用于定位启动原因。若得到 MCP_CONNECTIONS_PAUSED，请用户在 pbi-utils「设置 → 本地 MCP」选择「恢复接入」，再重试客户端。
5. 工具可用后，在当前客户端依次调用 server_info {} → desktop_sessions {} → desktop_app_info {"parameters":{},"sessionId":"本次 sessions[0].id"}。上下文须恰好一个且 id 非空。用本次真实结果核验版本、传输和启动写权限。仅做接入诊断，禁止连接模型、执行业务写入或自动恢复已暂停的接入。
6. 按下方顺序回复，保留 3 列、6 个数据行，填实际值或原因，未知写“-”。六项都通过时结论填「通过」。有本次明确错误时填「失败」，记录错误码及原因。其余填「待完成」。仅在有后续操作时展示加粗提示及对应步骤。

### pbi-utils 配置回读

\`\`\`json
<实际回读的 command 和完整有序 args>
\`\`\`

**接入还需操作**

<按当前客户端的流程列出仍需用户完成的步骤。信任确认适用时单列。优先给出重载或重连入口，必要时提示在新会话复验。仅在确有需要时列出重启 AI 客户端的操作。>

结论：<通过/待完成/失败>

| 检查项 | 状态 | 证据或原因 |
| --- | --- | --- |
| 配置 | <状态> | <客户端、配置位置、处理结果、程序存在性>，match=<true/false/unknown> |
| 工具发现 | <状态> | <当前客户端的三个工具是否可见；加载状态或本次启动错误> |
| server_info | <状态> | <version 的完整发布标签；transport=stdio> |
| desktop_sessions | <状态> | <上下文数量；本次 sessionId> |
| desktop_app_info | <状态> | <version 的完整发布标签> |
| 启动写权限 | <状态> | <本次 server_info.allowWrite，须为 true> |

启动配置：
{configuration}`,
    },
    "en-us": {
        "mcp.connectionsTitle": "Connected MCP clients",
        "mcp.connectionsRefresh": "Refresh connections",
        "mcp.connectionsDescription":
            "Manage only MCP connections for this user and installation. Client names and versions are self-reported; missing values display -. Disconnect waits for active operations to drain. Pausing admission persists, blocks new connections and drains all connections. This app does not initiate reconnection after resuming; AI clients may reconnect automatically. Close the desktop app normally before updating files; the desktop app and background service themselves also hold files open.",
        "mcp.connectionsWorking": "Updating MCP connection management…",
        "mcp.connectionsRefreshed": "Connection status refreshed.",
        "mcp.connectionsFailed": "Could not read MCP connection status.",
        "mcp.disconnectAccepted": "Disconnect request accepted. Waiting for operations to drain and the process to exit.",
        "mcp.connectionGone": "The connection has left or expired. Refreshing the list.",
        "mcp.admissionUpdated": "Admission updated. Check the list for process exit progress.",
        "mcp.pauseAdmission": "Pause admission and disconnect all",
        "mcp.resumeAdmission": "Resume admission",
        "mcp.acceptingStatus": "Accepting connections · {count} connected",
        "mcp.pausedStatus": "Admission paused · {count} connected",
        "mcp.connectionsStale": "Connection status is unverified. Management is disabled; refresh to continue.",
        "mcp.connectionsEmpty": "No MCP clients connected.",
        "mcp.disconnect": "Disconnect",
        "mcp.connectionPid": "Process PID",
        "mcp.processStarted": "Process started",
        "mcp.connectedAt": "Connected at",
        "mcp.connectionPermission": "Permission",
        "mcp.canWrite": "Allow changes",
        "mcp.readOnly": "Read-only",
        "mcp.connectionState": "State",
        "mcp.activeRequests": "Active requests",
        "mcp.state.connected": "Connected",
        "mcp.state.draining": "Draining",
        "mcp.state.exiting": "Waiting for process exit",

        "mcp.title": "Local MCP",
        "mcp.searchDescription": "Use pbi-utils with a third-party AI",
        "mcp.description": "The server is bundled with this app. Copy the prompt into an AI client that supports local MCP to configure and verify access.",
        "mcp.desktop":
            "The desktop app and multiple MCP clients can run together; their connections and permissions are independent. The shared background service starts on demand. Write conflicts are reported explicitly.",
        "mcp.boundary": "Power BI Service / SSAS models always remain read-only.",
        "mcp.privacy": "Third-party AI may send tool inputs and returned model information to its provider. Check the client's privacy settings first.",
        "mcp.simulation": "Simulated browser path for preview only. Copy the actual setup prompt from the desktop app.",
        "mcp.loadFailed": "Could not read the local MCP configuration.",
        "mcp.reload": "Reload",
        "mcp.copyPrompt": "Copy AI setup prompt",
        "mcp.showPrompt": "View full prompt",
        "mcp.hidePrompt": "Hide prompt",
        "mcp.permission":
            "MCP is read-only by default. This prompt uses --allow-write to allow local model connections and edits, file generation and settings changes. Copying alone grants no permission.",
        "mcp.setupPrompt": `Configure pbi-utils as a local MCP server in this AI client.
1. Confirm that the current client and its execution environment support local stdio MCP and that the command executable below exists there. Compare command and the complete ordered args against the configuration this client actually reads. Reuse a match, add a missing entry, or make only necessary corrections. Preserve other services. Open your reply with the actual command and complete ordered args that you read back. Use "Readback unavailable" if you could not read them. Set match=true/false/unknown in the table.
2. When the entry is first added or corrected, confirm that the client has loaded the saved configuration. If it needs to reload, prefer the client's option to reload MCP configuration or reconnect the connector. If the current session still lacks the tools, retry in a new session that supports local MCP. Ask the user to restart the AI client only if the client requires it or the available reload, reconnect, and new-session options still leave the configuration inactive.
3. If the user still needs to confirm trust, reload, open a new session, or restart, place a bold "Action required" section above the table and list the steps they actually need. If the client prompts to trust or authorize pbi-utils MCP, let the user confirm it in the client. If runtime evidence is missing and there is no confirmed error, report PENDING and mark unexecuted checks UNRUN. When the configuration is active and the three tools are available, proceed directly with verification.
4. If the client reports startup failure, a closed handshake, or a timeout, check the pbi-utils child process stderr and exit code from this attempt. You can also start the command/args below separately and close stdin to get a startup diagnostic. Use that result only to diagnose startup. For MCP_CONNECTIONS_PAUSED, ask the user to select Resume admission in pbi-utils Settings → Local MCP and then retry the client.
5. When the tools are available, call server_info {} → desktop_sessions {} → desktop_app_info {"parameters":{},"sessionId":"sessions[0].id from this run"} through this client. Require exactly one context with a nonempty id. Verify versions, transport, and startup write permission with live tool responses. Limit this check to setup diagnostics. Do not connect to models, perform business writes, or resume paused admission automatically.
6. Reply in the order below, keeping 3 columns and 6 data rows. Use actual values or reasons and write "-" for unknown values. Report PASS when all six checks pass. Report FAIL for a confirmed error from this attempt and record its code and cause. Otherwise report PENDING. Show the bold heading and its steps only when the user needs to act.

### pbi-utils configuration readback

\`\`\`json
<Actual command and complete ordered args read back>
\`\`\`

**Action required**

<List the remaining actions for this client. List trust confirmation separately when required. Prefer reload or reconnect, and give instructions to retry in a new session if needed. Include an AI client restart only when necessary.>

Result: <PASS/PENDING/FAIL>

| Check | Status | Evidence or reason |
| --- | --- | --- |
| Configuration | <status> | <Client, config location, action, executable exists>, match=<true/false/unknown> |
| Tool discovery | <status> | <Whether the three tools are visible in this client; load state or startup error from this attempt> |
| server_info | <status> | <Full release tag from version; transport=stdio> |
| desktop_sessions | <status> | <Context count; this run's sessionId> |
| desktop_app_info | <status> | <Full release tag from version> |
| Startup write permission | <status> | <This run's server_info.allowWrite, must be true> |

Launch configuration:
{configuration}`,
    },
}
