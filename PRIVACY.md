# 隐私与问题反馈

- **只看额度**　通过官方 Codex 读取账号及额度窗口。程序不向作者发送遥测。官方客户端仍会联网并管理自己的认证与历史记录。
- **保护任务**　连接程序以当前用户权限运行，可能在内存接触工具参数和输出。程序在本机传递任务标识并核对轮次。会话选择和读取标题可能显示私人项目名称。
- **自动复工**　需另行授权。默认范围为本批收到停工回执的受保护主会话，也可指定单个会话。批量授权只在内存有效。程序在本机逐个检查最近一轮的完整内容，可能包括消息和工具输出。恢复后通过官方队列发送继续指令，会消耗额度。默认退出即取消。可选跨关机复工将会话及轮次标识、账号及用户消息摘要、额度窗口、停工状态与策略通过 Windows 当前用户加密保存为 .resume 文件，不防同一用户下的恶意程序。撤销或提交前移除许可，已排队消息可能延迟执行，无法撤回。
- **本地数据**　语言偏好单独保存于 language.txt。设置和旧版计划记录可能保留在 %LOCALAPPDATA%\CodexReserve。连接配置、备份及信任记录可能保留在 Codex 配置目录。卸载不清除个人设置、信任记录或备份。详见 [使用说明](README.md)。
- **位置迁移**　确认切换时本地保存与配置目录、程序路径绑定的 .moved 摘要。旧入口只在当前配置匹配时转交事件，不执行其他程序。
- **检查更新**　点击后会访问 GitHub 的公开发布接口，下载时可能访问其文件分发服务。请求包含版本号，服务可见 IP 地址。无需登录 GitHub，不发送 Codex 账号、额度或会话信息。
- **反馈**　请通过 my@dlochon.com 报告异常。仅提供版本、系统、复现步骤和脱敏结果。请勿附上登录文件、令牌、对话全文、会话标识或未遮挡的截图。如有误复工，先撤销授权，再到原会话确认是否仍在执行。

# Privacy and reporting

The app uses the official Codex engine for account and limit data. It sends no telemetry to the author. Codex manages its own network access, authentication and history. The local hook can see tool input and output in memory. Task checks use local identifiers. Session titles may reveal project names.

Opt-in resume defaults to the next batch of acknowledged protected main threads. Batch grants stay in memory. Single-thread mode is optional. The app examines the full latest turn locally and queues a continuation through Codex. This can use quota. Exit cancels by default. Optional restart recovery stores thread and turn IDs, account and input digests, quota windows, stop evidence and policy in a Windows user-encrypted .resume file. This does not protect against malicious programs running as the same user. Revocation removes the ticket but cannot recall queued messages. The local language preference (language.txt), other preferences, legacy plans, trust records and backups may remain after uninstall. See [English instructions](README.en.md).

Manual update checks contact GitHub and its download service. They can see your IP address and app version. No GitHub login or Codex data is required.

Email my@dlochon.com to report issues with the version, OS, steps and redacted results. Omit credentials, conversations and identifiers. If an unexpected continuation occurs, revoke permission and check the original session.
