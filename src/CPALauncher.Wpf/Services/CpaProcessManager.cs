using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace CPALauncher.Services;

public sealed class CpaProcessManager : IDisposable
{
    private const int MaxBufferedLines = 400;
    private readonly object syncRoot = new();
    private readonly Queue<string> recentOutput = new(MaxBufferedLines);
    private Session? current;
    private bool disposed;

    private sealed class Session(Process process)
    {
        public Process Process { get; } = process;
        public bool StopRequested { get; set; }
        public TaskCompletionSource OutputClosed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ErrorClosed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public event EventHandler<string>? OutputReceived;

    public event EventHandler<int>? ProcessExited;

    public bool IsManagedProcessRunning => ManagedProcessId.HasValue;

    public int? ManagedProcessId
    {
        get
        {
            lock (syncRoot)
            {
                return current?.Process is { HasExited: false } process ? process.Id : null;
            }
        }
    }

    public IReadOnlyList<string> GetRecentOutput()
    {
        lock (syncRoot) return recentOutput.ToArray();
    }

    public void ClearRecentOutput()
    {
        lock (syncRoot) recentOutput.Clear();
    }

    public async Task<ProcessCommandResult> StartAsync(string executablePath, string configPath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return ProcessCommandResult.Failed("找不到 cli-proxy-api.exe。");

        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
            return ProcessCommandResult.Failed("找不到 config.yaml。");

        ProcessCommandResult result;
        string? startedLine;
        while (true)
        {
            Task previousExit;
            lock (syncRoot)
            {
                if (disposed) return ProcessCommandResult.Failed("启动器正在退出。");
                if (current is null)
                {
                    result = StartUnderLock(executablePath, configPath, out startedLine);
                    break;
                }
                if (!current.Process.HasExited)
                {
                    if (current.StopRequested) return ProcessCommandResult.Failed("CPA 正在停止，请稍后重试。");
                    return ProcessCommandResult.Succeeded($"CPA 已在运行，PID={current.Process.Id}", true);
                }

                // Keep the previous process's last messages out of the next session.
                previousExit = current.Finished.Task;
            }
            await previousExit.ConfigureAwait(false);
        }

        if (startedLine is not null) OutputReceived?.Invoke(this, startedLine);
        return result;
    }

    private ProcessCommandResult StartUnderLock(string executablePath, string configPath, out string? startedLine)
    {
        startedLine = null;
        Process? process = null;
        try
        {
            process = BuildProcess(executablePath, configPath);
            var session = new Session(process);
            process.OutputDataReceived += (_, args) => ReadLine(session, "stdout", args.Data, session.OutputClosed);
            process.ErrorDataReceived += (_, args) => ReadLine(session, "stderr", args.Data, session.ErrorClosed);
            process.Exited += (_, _) => _ = FinishExitAsync(session);

            if (!process.Start())
            {
                process.Dispose();
                return ProcessCommandResult.Failed("CPA 进程启动失败，系统没有返回有效进程句柄。");
            }

            current = session;
            recentOutput.Clear();
            process.EnableRaisingEvents = true;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var pid = process.Id;
            startedLine = AppendUnderLock("launcher", $"已启动 CPA 进程，PID={pid}");
            return ProcessCommandResult.Succeeded($"CPA 已启动，PID={pid}");
        }
        catch (Exception ex)
        {
            if (current is not null)
            {
                try
                {
                    if (!current.Process.HasExited) current.Process.Kill(entireProcessTree: true);
                }
                catch (Exception stopError)
                {
                    return ProcessCommandResult.Failed($"启动 CPA 失败：{ex.Message}。停止进程失败：{stopError.Message}");
                }
                current.Finished.TrySetResult(false);
                current = null;
            }
            process?.Dispose();
            return ProcessCommandResult.Failed($"启动 CPA 失败：{ex.Message}");
        }
    }

    public async Task<ProcessCommandResult> StopAsync()
    {
        Session session;
        string? stoppingLine = null;
        lock (syncRoot)
        {
            if (current is null)
                return ProcessCommandResult.Succeeded("当前没有由启动器托管的 CPA 进程。", true);

            session = current;
            var process = session.Process;
            if (!session.StopRequested && !process.HasExited)
            {
                session.StopRequested = true;
                try
                {
                    process.Kill(entireProcessTree: true);
                    stoppingLine = AppendUnderLock("launcher", $"正在停止 CPA 进程，PID={process.Id}");
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
                {
                    if (!process.HasExited)
                    {
                        session.StopRequested = false;
                        return ProcessCommandResult.Failed($"停止 CPA 失败：{ex.Message}");
                    }
                }
            }
        }

        if (stoppingLine is not null) OutputReceived?.Invoke(this, stoppingLine);
        try
        {
            return await session.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false)
                ? ProcessCommandResult.Succeeded("CPA 已停止。")
                : ProcessCommandResult.Failed("启动器已退出，无法确认 CPA 是否停止。");
        }
        catch (TimeoutException)
        {
            lock (syncRoot) session.StopRequested = false;
            return ProcessCommandResult.Failed("等待 CPA 退出超时，请重试。");
        }
    }

    public void Dispose()
    {
        lock (syncRoot)
        {
            disposed = true;
            // Detach only. Closing the launcher can intentionally leave CPA running.
            current?.Process.Dispose();
            current?.Finished.TrySetResult(false);
            current = null;
        }
    }

    private static Process BuildProcess(string executablePath, string configPath)
    {
        var process = new Process
        {
            StartInfo =
            {
                FileName = Path.GetFullPath(executablePath),
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath)) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true,
            },
        };

        process.StartInfo.ArgumentList.Add("--config");
        process.StartInfo.ArgumentList.Add(Path.GetFullPath(configPath));
        return process;
    }

    private void ReadLine(Session session, string source, string? line, TaskCompletionSource closed)
    {
        if (line is null)
        {
            closed.TrySetResult();
            return;
        }
        if (string.IsNullOrWhiteSpace(line)) return;

        string formatted;
        lock (syncRoot)
        {
            if (current != session) return;
            formatted = AppendUnderLock(source, line);
        }
        OutputReceived?.Invoke(this, formatted);
    }

    private string AppendUnderLock(string source, string line)
    {
        var formatted = $"[{DateTime.Now:HH:mm:ss}] {source} | {line}";
        if (recentOutput.Count == MaxBufferedLines) recentOutput.Dequeue();
        recentOutput.Enqueue(formatted);
        return formatted;
    }

    private async Task FinishExitAsync(Session session)
    {
        // Exited may run inside HasExited, before asynchronous stdout/stderr have reached EOF.
        try
        {
            await Task.WhenAll(session.OutputClosed.Task, session.ErrorClosed.Task)
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        catch (TimeoutException)
        {
            // An inherited pipe can remain open even after CPA has exited.
        }

        int exitCode;
        string exitedLine;
        lock (syncRoot)
        {
            if (current != session) return;
            exitCode = session.Process.ExitCode;
            session.Process.Dispose();
            current = null;
            exitedLine = AppendUnderLock("launcher", $"CPA 进程已退出，ExitCode={exitCode}");
        }

        try
        {
            OutputReceived?.Invoke(this, exitedLine);
            ProcessExited?.Invoke(this, exitCode);
        }
        finally
        {
            session.Finished.TrySetResult(true);
        }
    }
}

public sealed record ProcessCommandResult(bool Success, string Message, bool AlreadyInDesiredState = false)
{
    public static ProcessCommandResult Succeeded(string message, bool alreadyInDesiredState = false)
        => new(true, message, alreadyInDesiredState);

    public static ProcessCommandResult Failed(string message)
        => new(false, message);
}
