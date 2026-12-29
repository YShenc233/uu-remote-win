![UU Link for Windows · 本机 SOCKS5 连接助手](docs/cover.svg)

<p align="center">
  <strong>给 Windows 10 / 11 上的网易 UU 远程多一条连接路径</strong>
</p>
<p align="center">
  <a href="https://github.com/YShenc233/uu-remote-win/releases/latest"><strong>下载 Windows 版</strong></a> ·
  <a href="#快速开始">快速开始</a> ·
  <a href="#检测失败怎么办">故障排查</a> ·
  <a href="docs/testing.md">实测与测试</a> ·
  <a href="LICENSE">MIT</a>
</p>

当 UU 远程显示 **“无法连接至服务器”** 或 **`-100`**，尤其是换到手机热点就恢复时，可以用 UU Link 检查连接。它运行在本机，优先直连，保留 UU 客户端与网易之间的 TLS 会话。

**无须安装 Python、Node.js 或额外的 .NET SDK。** 默认不使用第三方代理，不改系统代理、DNS、防火墙或证书。

> [!IMPORTANT]
> 在本次 i-HDU 校园网实测中，普通直连和兼容模式都超时，启用已有的可用 SOCKS5 备用路径后，UU 接口连续 5 次通过 HTTPS 验证。工具本身不提供代理节点。请在有权使用的网络中运行。

## 快速开始

1. 从 [Releases](https://github.com/YShenc233/uu-remote-win/releases/latest) 下载 `UULink-Windows.zip`，解压到固定目录，双击 **`UULink.exe`**。也可以[下载源码](https://github.com/YShenc233/uu-remote-win/archive/refs/heads/main.zip)，完整解压后双击 **`Start.cmd`**，首次运行会调用系统自带的 C# 编译器。
2. 点 **检测连接**。看到 `TLS OK` 和 HTTP 状态码，说明本机可以通过助手访问 UU 接口。失败时请看[故障排查](#检测失败怎么办)。
3. 打开 **UU 远程 → 设置 → 网络 → 代理设置 → 手动设置**，按下表填写，然后点 **检测 → 启用**。

| 协议类型 | 代理地址 | 端口 | 用户名与密码 |
| :---: | :---: | :---: | :---: |
| **SOCKS5** | **`127.0.0.1`** | **`17891`** | 留空 |

点窗口右上角的 **×** 可以收起到托盘。双击托盘图标或再次运行程序可打开窗口。需要长期使用时，可勾选“登录 Windows 时启动”。

### 怎么判断恢复了

| 看到的结果 | 能说明什么 |
| --- | --- |
| 正在监听 | 本机端口已打开。还需要点检测。 |
| `TLS OK / HTTP 404` | UU 接口返回了有效的 HTTPS 响应。根路径没有网页也可能返回 404。 |
| UU 的红色错误提示消失，设备列表刷新 | 客户端已恢复服务连接。仍需检查被控设备是否开机、联网并运行 UU。 |

## 检测失败怎么办

**先看助手窗口下方的路径。** 每次新建连接都会重新尝试直连，切换网络后可以直接重试。

| 现象 | 处理方式 |
| --- | --- |
| 端口已占用 | 退出另一个占用 `17891` 的连接助手。不要同时运行两个版本。 |
| 直连与兼容都失败 | 先完成校园网认证。若已有获准使用的本机 SOCKS5 服务，可按下方说明设置备用。 |
| 助手通过，UU 仍报错 | 确认 UU 里已点“启用”，地址没有协议前缀。完全退出 UU 后重新打开，再检查设备列表。 |
| 只有某台设备离线，或画面卡顿 | 本工具只处理指定服务的 HTTPS 连接。它不转发 UDP、远程画面或 P2P 数据，也不能唤醒离线设备。 |

<details>
<summary><strong>如何使用可选的备用路径</strong></summary>

勾选“直连失败时使用本机 SOCKS5 备用端口”，填写你自己的本机 SOCKS5 服务端口，再点检测。只支持 `127.0.0.1` 上的免认证 SOCKS5 服务。

- **UU 客户端仍填 17891**。备用端口填在 UU Link 中，两者不能相同。
- 若该服务把全部 `163.com` 连接设为直连，备用路径也可能失败。请检查其规则是否允许通过可用节点访问 `nrd.nie.163.com` 的 HTTPS 服务。
- 当普通路径超过约 1.2 秒还没有返回有效的握手响应，已启用的备用服务也会收到该连接请求。运营方可以看到目的域名、连接时间和流量大小，可能消耗代理流量。
- 不需要备用时取消勾选。程序不读取订阅、不写入第三方配置、不切换系统代理。

</details>

<details>
<summary><strong>从源码构建与测试</strong></summary>

在解压后的项目目录打开 Windows 终端。以下命令使用系统自带的 .NET Framework 编译器。

```powershell
.\Build.cmd
.\Test.cmd
.\Test.cmd probe
```

`Build.cmd` 在 `bin` 中生成应用。更新源码后，请先退出旧版再重新构建。`Test.cmd` 仅运行离线测试。加上 `probe` 会实际连接 UU 接口。测试指定的本机备用端口可运行 `.\Test.cmd probe 7897`，请按实际配置替换示例端口。

[查看测试方法、兼容性和验证范围 →](docs/testing.md)

</details>

### 恢复原设置

先把 UU 远程的代理恢复为之前的模式，通常是“不使用代理”。在 UU Link 中取消登录启动和备用选项，点 **退出**，然后删除解压目录。程序没有安装 Windows 服务。若要彻底移除偏好设置，可以删除当前用户下的 `HKCU\Software\UULinkWin` 项。

## 工作原理与边界

- **解析** · 先用 Windows 解析域名。若连接仍在等待，向 `223.5.5.5:53` 发送 TCP DNS 查询，该解析服务能看到查询的域名。
- **连接** · 先发送原始握手，必要时再试兼容分段。只有收到 TLS ServerHello 的路径才能进入转发阶段，后续数据只走选中的一条路径。证书由 UU 原客户端验证。
- **范围** · 仅监听 `127.0.0.1:17891`，仅支持白名单内域名的 SOCKS5 CONNECT 与 TCP 443。客户端传入 IP 时也会核对 TLS 里的域名，并重新解析。其他本机进程也能访问此端口。详见[协议限制](docs/testing.md#协议限制)。

## 致谢

感谢 [wucongkai/uu-remote-macos-network-fix](https://github.com/wucongkai/uu-remote-macos-network-fix) 公开的[杭电校园网故障分析](https://github.com/wucongkai/uu-remote-macos-network-fix/blob/main/docs/diagnosis.md)。本项目参考其 TCP DNS、回环代理及 TLS 记录分段思路，用 C# 独立实现 Windows 版，未打包原项目代码。

[MIT License](LICENSE) · 社区项目，与网易或 UU 官方无隶属关系。
