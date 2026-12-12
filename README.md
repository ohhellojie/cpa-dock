<p align="center">
  <img src="src/CPALauncher.Wpf/Assets/logo.svg" width="60" alt="CPA Dock">
</p>

<h1 align="center">CPA Dock</h1>

<p align="center">
  在 Windows 桌面启动和管理 <a href="https://github.com/router-for-me/CLIProxyAPI">CLIProxyAPI</a>
</p>

<p align="center">
  <strong><a href="https://github.com/ohhellojie/cpa-dock/releases/latest/download/CPA-Dock-win-x64-self-contained.zip">下载 Windows x64 版</a></strong> ·
  <a href="docs/usage.md">使用与恢复</a> ·
  <a href="https://github.com/ohhellojie/cpa-dock/releases">发布记录</a> ·
  <a href="docs/building.md">源码构建</a>
</p>

[![CPA Dock 概览，显示服务状态、管理页入口、凭证目录和最近日志。画面使用示例数据](docs/screenshot.png)](docs/screenshot.png)

打开 CPA Dock，就能看到本机的 CLIProxyAPI（CPA）是否已响应、正在使用哪个地址，以及最近几条日志。平时可以让它留在托盘，需要时再打开管理页、导入凭证或排查启动问题。

## 第一次打开

解压下载的 ZIP，运行 `CPA Dock.exe`。安装包已包含 .NET 运行时，CPA 服务可单独安装，也可以沿用已有版本。

| 你的电脑上 | 从「概览」开始 |
| --- | --- |
| 还没装 CPA | 点 **安装 CPA**，按向导完成配置。默认监听 `127.0.0.1:8317`。 |
| 已经有 CPA | 点 **选择已有安装**，在设置里选中原来的程序和 `config.yaml`。 |

显示「已停止」时，点击「启动 CPA」。等到「运行中」，就可以打开管理页了。如果看到「外部运行」，说明服务地址已有响应，当前窗口没有托管该进程。[了解如何切换到 CPA Dock 管理](docs/usage.md#接入已有安装)。

## 日常使用

- **概览**　复制服务地址，打开凭证目录，选择或拖入 JSON 文件。[导入前先看是否会重启](docs/usage.md#导入凭证)。
- **诊断**　分别查看进程、配置和 HTTP 状态。按来源或错误筛选日志，搜索、复制或导出需要的记录。
- **设置**　选择登录时打开、延迟启动 CPA、关闭到托盘或深色外观。CPA 和 CPA Dock 可以分别更新。

CPA Dock 原名 CPA Launcher，沿用原有设置。源码采用 [MIT 许可证](LICENSE)。
