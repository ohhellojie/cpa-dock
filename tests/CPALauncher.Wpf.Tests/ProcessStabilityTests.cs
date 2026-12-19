using System.Diagnostics;
using CPALauncher.Services;
using Xunit;

namespace CPALauncher.Wpf.Tests;

public sealed class ProcessStabilityTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "cpa-stability-" + Guid.NewGuid().ToString("N"));
    private readonly CpaProcessManager manager = new();
    private string Exe => Path.Combine(root, "probe.exe");
    private string Config => Path.Combine(root, "config.yaml");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Config, "isolated fixture");
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ConcurrentStartsAndStops_ManageOneChildAndReportOneExit()
    {
        await CompileAsync("System.Threading.Thread.Sleep(4000);");
        int exits = 0;
        manager.ProcessExited += (_, _) => Interlocked.Increment(ref exits);

        const int callers = 4;
        using var barrier = new Barrier(callers);
        var starts = await Task.WhenAll(Enumerable.Range(0, callers).Select(_ =>
            Task.Factory.StartNew(() =>
            {
                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                return manager.StartAsync(Exe, Config);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()));

        Assert.All(starts, result => Assert.True(result.Success, result.Message));
        Assert.Single(starts, result => !result.AlreadyInDesiredState);
        using var child = Process.GetProcessById(manager.ManagedProcessId!.Value);
        Assert.All(starts, result => Assert.EndsWith($"PID={child.Id}", result.Message));
        var stops = await Task.WhenAll(Enumerable.Range(0, callers).Select(_ => manager.StopAsync()));
        Assert.All(stops, result => Assert.True(result.Success, result.Message));
        Assert.True(child.HasExited);
        Assert.Equal(1, exits);
        Assert.Null(manager.ManagedProcessId);
    }

    [Fact]
    public async Task ImmediateExit_DrainsBothUtf8StreamsBeforeReportingExit()
    {
        await CompileAsync("""
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Console.WriteLine("first");
            Console.Write("配置加载失败");
            Console.Error.Write("无法绑定端口");
            Environment.ExitCode = 7;
            """);
        // Simulate a busy consumer while the process writes its final unterminated lines.
        manager.OutputReceived += (_, line) => { if (line.EndsWith("first")) Thread.Sleep(100); };
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.ProcessExited += (_, code) => exited.TrySetResult(code);
        var start = await manager.StartAsync(Exe, Config);
        Assert.True(start.Success, start.Message);
        Assert.Equal(7, await exited.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        var lines = manager.GetRecentOutput();
        Assert.Contains(lines, line => line.EndsWith("stdout | 配置加载失败"));
        Assert.Contains(lines, line => line.EndsWith("stderr | 无法绑定端口"));
        Assert.EndsWith("ExitCode=7", lines[^1]);
        Assert.Null(manager.ManagedProcessId);
    }

    [Fact]
    public async Task Dispose_DetachesWithoutStoppingAndRejectsLaterStarts()
    {
        await CompileAsync("System.Threading.Thread.Sleep(4000);");
        Assert.True((await manager.StartAsync(Exe, Config)).Success);
        using var child = Process.GetProcessById(manager.ManagedProcessId!.Value);
        try
        {
            manager.Dispose();
            Assert.False(child.HasExited);
            Assert.Null(manager.ManagedProcessId);
            Assert.False((await manager.StartAsync(Exe, Config)).Success);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task RepeatedStartStop_WithOutputFlood_KeepsLogsBoundedAndReleasesChildren()
    {
        await CompileAsync("""
            for(int i=0;i<10000;i++) Console.WriteLine("burst "+i);
            Console.WriteLine("READY");
            System.Threading.Thread.Sleep(-1);
            """);
        for (var cycle = 0; cycle < 20; cycle++)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<string> observe = (_, text) => { if (text.EndsWith("READY")) ready.TrySetResult(); };
            manager.OutputReceived += observe;
            try
            {
                var start = await manager.StartAsync(Exe, Config);
                Assert.True(start.Success, start.Message);
                using var child = Process.GetProcessById(manager.ManagedProcessId!.Value);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(400, manager.GetRecentOutput().Count);
                var stop = await manager.StopAsync();
                Assert.True(stop.Success, stop.Message);
                Assert.False(manager.IsManagedProcessRunning);
                Assert.Null(manager.ManagedProcessId);
                Assert.True(child.HasExited);
                Assert.True((await manager.StopAsync()).Success);
            }
            finally { manager.OutputReceived -= observe; }
        }
        Assert.Equal("isolated fixture", File.ReadAllText(Config));
    }

    private async Task CompileAsync(string body)
    {
        var source = Path.Combine(root, "probe.cs");
        File.WriteAllText(source, "using System; class Probe { static void Main() { " + body + " } }", System.Text.Encoding.UTF8);
        var compile = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Microsoft.NET/Framework64/v4.0.30319/csc.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        foreach (var arg in new[] { "/nologo", "/out:" + Exe, source }) compile.ArgumentList.Add(arg);
        using var compiler = Process.Start(compile)!;
        var output = compiler.StandardOutput.ReadToEndAsync();
        await compiler.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(compiler.ExitCode == 0, await output);
    }

    public async Task DisposeAsync()
    {
        await manager.StopAsync();
        manager.Dispose();
        // Windows can retain the executable mapping briefly after process exit.
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Delete(root, true); break; }
            catch (Exception ex) when (attempt < 50 && ex is IOException or UnauthorizedAccessException)
            { await Task.Delay(100); }
        }
    }
}
