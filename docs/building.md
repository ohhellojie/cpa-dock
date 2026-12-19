# 从源码运行和打包 CPA Dock

[项目首页](../README.md) · [使用与恢复](usage.md) · [Windows 构建流程](../.github/workflows/windows.yml)

在 Windows 上安装 .NET 8 SDK。桌面界面使用 WPF 和 [HandyControl](https://github.com/HandyOrg/HandyControl)。部分集成测试还会调用 Windows PowerShell 和 .NET Framework 的 C# 编译器。公开内容检查和打包还需要 Python 3.12 或更高版本。

## 运行与测试

在 PowerShell 中克隆仓库，进入项目根目录。后续命令均从这里运行。

```powershell
git clone https://github.com/ohhellojie/cpa-dock.git
cd cpa-dock
dotnet test tests/CPALauncher.Wpf.Tests/CPALauncher.Wpf.Tests.csproj -c Release
dotnet run --project src/CPALauncher.Wpf/CPALauncher.Wpf.csproj
```

CPA Dock 沿用 `CPALauncher` 项目名和设置目录。调试前先退出正在运行的启动器。若需要保留现有 CPA 进程，可选择「保留服务并退出」。

## 按行为找源码

| 想了解的行为 | 实现与测试 |
| --- | --- |
| 为什么概览显示「地址有响应，未托管」？ | [状态判断](../src/CPALauncher.Wpf/ViewModels/MainViewModel.cs)同时检查 [HTTP 响应](../src/CPALauncher.Wpf/Services/ServiceProbe.cs)和[托管进程](../src/CPALauncher.Wpf/Services/CpaProcessManager.cs)。地址返回 2xx 且没有托管进程时，[概览](../src/CPALauncher.Wpf/ViewModels/MainViewModel.Overview.cs)显示「地址有响应，未托管」，[诊断页](../src/CPALauncher.Wpf/ViewModels/MainViewModel.Experience.cs)的「托管进程」显示「外部运行」。见[状态测试](../tests/CPALauncher.Wpf.Tests/LauncherExperienceTests.cs)。 |
| 如何分享排查信息？ | [诊断摘要](../src/CPALauncher.Wpf/ViewModels/MainViewModel.Overview.cs)只拼接状态字段。[日志脱敏](../src/CPALauncher.Wpf/Services/DiagnosticLogRedactor.cs)处理复制和导出的文本，界面使用[单独的日志格式](../src/CPALauncher.Wpf/Views/LogLineConverter.cs)。 |
| 导入凭证后，谁负责重启？ | [TokenImportService](../src/CPALauncher.Wpf/Services/TokenImportService.cs) 检查并写入文件，视图模型根据当前服务状态决定后续动作。见[凭证生效测试](../tests/CPALauncher.Wpf.Tests/MainViewModelTokenImportActivationTests.cs)。 |
| CPA 更新失败后，如何恢复到先前状态？ | [CpaUpdateCoordinator](../src/CPALauncher.Wpf/Services/CpaUpdateCoordinator.cs) 协调替换、启动检查和回滚。见[更新事务测试](../tests/CPALauncher.Wpf.Tests/CpaTransactionTests.cs)。 |
| 启动器如何替换自身？ | [热更新服务](../src/CPALauncher.Wpf/Services/LauncherHotUpdateService.cs) 准备文件，[PowerShell 脚本](../src/CPALauncher.Wpf/Services/ApplyLauncherUpdate.ps1) 执行替换，[恢复逻辑](../src/CPALauncher.Wpf/Services/LauncherUpdateRecovery.cs) 处理未完成的更新。见[恢复测试](../tests/CPALauncher.Wpf.Tests/UpdateRecoveryTests.cs)。 |

图标源文件是 [logo.svg](../src/CPALauncher.Wpf/Assets/logo.svg)。修改图标后，运行 [build-icon.ps1](../scripts/build-icon.ps1) 生成 PNG 和 ICO。

## 生成 Windows x64 下载包

在完整的 Git 仓库中执行以下命令。[发布脚本](../scripts/publish-win-x64.ps1) 会检查源码和 Git 历史，调用 `dotnet publish`，再分别验证两个压缩包。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\publish-win-x64.ps1
```

输出目录为 `artifacts\release\`。两个 ZIP 使用同一份程序，均包含 .NET 运行时。保留旧文件名是为了让早期版本的自动更新仍能找到程序。

| 文件 | 用途 |
| --- | --- |
| `CPA-Dock-win-x64-self-contained.zip` | 新安装和手动升级，入口是 `CPA Dock.exe`。 |
| `CPALauncher-win-x64-self-contained.zip` | 旧版自动更新，入口是 `CPALauncher.exe`。 |
| `SHA256SUMS.txt` | 两个 ZIP 各自的 SHA-256 校验值。 |

[包校验脚本](../scripts/verify-package.ps1) 检查文件清单、可执行文件与构建产物的哈希，以及程序和压缩包中的公开内容。构建后可用以下命令复核每个 ZIP 的哈希。核对下载文件时，请将路径换成实际下载目录，使用同一版本的校验清单。

```powershell
Get-FileHash .\artifacts\release\*.zip -Algorithm SHA256
Get-Content .\artifacts\release\SHA256SUMS.txt
```

GitHub Actions 在 Windows Server 2022 和 2025 上运行测试，全部通过后在 Windows Server 2022 上打包。测试结果和构建产物保留 14 天，GitHub Release 由维护者手动发布。

## 提交前检查

首次配置本地仓库时，运行 `python scripts/privacy_guard.py --install-hooks` 安装提交和推送钩子。暂存准备提交的文件后执行以下检查。

```powershell
git diff --cached --check
python scripts/privacy_guard.py --staged
python scripts/privacy_guard.py --history
```

提交使用公开署名和 GitHub noreply 邮箱。新的公开署名需加入[隐私策略](../.privacy-policy.json)的允许名单。新增或替换图片时，先检查画面，再登记最终文件的 SHA-256。

调试信息中的源码路径统一映射到 `/_/`。无法读取或不支持的容器会中止打包。凭证、运行数据、客户日志和内部计划保存在仓库外。
