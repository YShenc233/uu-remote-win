# 实测与复现

[返回使用说明](../README.md)

## 兼容性

| 环境 | 已验证 | 尚未验证 |
| --- | --- | --- |
| Windows 11 x64 | 系统 C# 编译器、WinForms、回环监听、离线测试、HTTPS 探测、UU 客户端联网与设备列表 | 对另一台设备的远控会话 |
| Windows 10 | 使用微软 .NET Framework 4.6 参考程序集编译通过 | Windows 10 真机运行 |
| 网络切换 | 本地模拟直连 → 兼容 → 备用 → 直连 | 实际跨 Wi-Fi 漫游、断网后的会话保持 |

Windows 10 最早随附 .NET Framework 4.6，后续系统使用更新版本。程序针对桌面版完整框架，使用 C# 5 语法和 AnyCPU。系统版本可对照[微软文档](https://learn.microsoft.com/dotnet/framework/install/on-windows-10)。受应用管控、精简系统或缺少编译器的电脑可能无法本地构建。

## 网络对照

在同一台 Windows 11 电脑、同一个 i-HDU 网络上，对 `api.nrd.nie.163.com:443` 做对照。接口探测只访问根路径，不带凭据。客户端验收由 UU 自己处理已保存的登录状态。

| 测试 | 当次结果 |
| --- | --- |
| 系统 DNS 与 TCP DNS | 可获取地址 |
| 直连及兼容分段，不设备用 | 未取得可用 TLS 响应 |
| 已有代理沿用网易域名直连规则 | 仍然失败 |
| 将 UU 的 `nrd.nie.163.com` 域名组的 443 请求指向可达节点，开启本机备用 | 连续 5 次探测均返回 `TLS OK / HTTP 404` |
| 使用 UU Link 0.1.0 验证客户端的四个 API 域名 | `api`、`api-ipv4`、`api-event`、`api-dcdn` 均通过 TLS 校验并收到 HTTP 响应 |
| UU 远程 4.52.0.7792 启用本机 SOCKS5 | 内置检测通过，错误码 `-100` 消失。客户端诊断从 `disconnected` 变为 `connected`，设备列表查询成功 |

以上是一次环境记录。早期备用节点曾出现连接重置，不能把 5 次成功外推为长期可用率。服务端以 404 回应根路径的 HEAD 请求不等同于登录成功，也不证明能建立远程桌面会话。

## 怎么自己验证

源代码目录下运行以下命令。

```powershell
# 离线检查。所有模拟服务只监听回环地址
.\Test.cmd

# 再进行一次真实的 HTTPS 请求，不使用备用
.\Test.cmd probe

# 仅在确实有可用的本机 SOCKS5 服务时使用自己的端口
.\Test.cmd probe 7897
```

在线探测会新建临时回环监听器，完成后关闭，不依赖主窗口或它的保存设置。退出码为 0 表示收到经过证书验证的 HTTP 响应。离线检查覆盖请求解析、拒绝非法目的地、DNS 响应过滤、TLS 记录字节一致性、端口冲突和路径选择。模拟的 ServerHello 只用于验证选择逻辑，不参与真实证书校验。

要验证正在运行的托盘程序，可在装有 curl 的系统上使用以下命令。

```powershell
curl.exe --proxy socks5h://127.0.0.1:17891 --head --max-time 16 --silent --show-error --output NUL --write-out "HTTP=%{http_code} verify=%{ssl_verify_result}" https://api.nrd.nie.163.com/
```

请同时确认 curl 成功退出、HTTP 状态码不是 000，并且 `verify=0`。最后回到 UU 远程点“检测”和“启用”，确认能刷新设备列表。

如果安装目录的 `bin` 下带有 `uuyc-cli.exe`，可在该目录打开 PowerShell 查看 UU 自身的状态。以下命令只显示版本和联网状态。

```powershell
(.\uuyc-cli.exe status --json | ConvertFrom-Json).data |
    Select-Object appVersion, serviceStatus, networkStatus
```

报告问题时只需提供系统版本、测试路径、状态码和错误类别。请勿贴出设备码、账号、代理订阅或完整日志。

## 协议限制

- 本地监听使用独占端口，最多同时处理 48 个会话。不提供远程监听、代理认证、HTTP CONNECT 或 UDP ASSOCIATE。
- 只接受 `nrd.nie.163.com`、`uuyc.163.com`、`uu.163.com`、`gameviewer.com` 及其子域。域名形式的 SOCKS 请求须与 TLS SNI 一致。数字 IP 不能指定任意转发目标。
- 仅处理单个 TLS 记录内完整的 ClientHello。兼容模式保留完整握手字节，将首记录负载分成首字节和余下部分，两次发送间隔约 20 毫秒。不同路径只尝试首个握手消息。客户端证书、用户凭据和应用请求不会用于重试。
- 路径选择以收到 TLS ServerHello 起始字节为准，随后由 UU 继续完成证书校验。若选中路径随后失败，要由客户端新建连接。探测工具另用 Windows SslStream 以 TLS 1.2 校验证书和主机名。
- 断网、门户未认证、服务中断、无可用上游、域名或客户端协议变更时仍可能失败。未解密业务流量，也不能修复被控端断电或睡眠。
- 程序不写入业务日志。窗口只显示最近一次路径或错误。备用端口保存在当前用户的 `Software\UULinkWin` 中。勾选登录启动后才会写入当前用户的 `Software\Microsoft\Windows\CurrentVersion\Run` 下名为 `UULinkWin` 的值。
