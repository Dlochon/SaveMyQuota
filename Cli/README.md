# Save My Quota Status

独立的只读命令行实验。依赖 .NET 8、已登录的官方 Codex 以及本地 App Server。不会注册 Hook、启用停工、开新轮次或申请复工。只把建议公开的读数输出到标准输出，错误发到标准错误。额度和时间仍属个人信息。

## Windows

在仓库根目录构建。默认沿用桌面监控程序的本地路径设置和签名检查。

```powershell
dotnet build Cli -c Release
dotnet Cli/bin/Release/net8.0/SaveMyQuota.Status.dll
dotnet Cli/bin/Release/net8.0/SaveMyQuota.Status.dll --json
```

## macOS 与 Linux

在对应系统构建，传入已核对来源、本人信任的官方 codex 文件绝对路径。不会自动搜索 PATH。示例中的路径需要与自己的安装位置一致。基本权限检查不验证发布者，也不能确保上级目录或脚本依赖可信。请勿使用不明来源的启动脚本。暂未在这两个系统实测。

```sh
dotnet build Cli -c Release
dotnet Cli/bin/Release/net8.0/SaveMyQuota.Status.dll --codex /usr/local/bin/codex --json
```

只部署托管程序时可以使用 dotnet publish Cli -c Release --no-self-contained -p:UseAppHost=false，然后复制整个 publish 目录，在装有 .NET 8 运行时的设备上使用 dotnet SaveMyQuota.Status.dll 启动。

## 输出

默认显示当地时间及 UTC 偏移。JSON 使用 UTC，minutes 为窗口分钟数，remainingPercent 是剩余百分比，resetUtc 是重置时间。没有返回的窗口不能当成零。resetCards 为 null 时没有可靠数量，firstExpiryUtc 是已知可用重置卡的最近到期时间。

| 退出码 | 含义 |
|---|---|
| 0 | 查询成功，包含只有周额度的完整情况 |
| 2 | 参数、路径或文件校验失败 |
| 3 | 超时、读取失败或数据过期 |
| 4 | 只返回了部分有效读数，例如缺少周额度 |

本命令不会自行重试。请避免高频查询。不要将其当作定时启动任务的授权信号。
