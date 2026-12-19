using System.Collections.Concurrent;
using System.Reflection;
using CPALauncher.Services;
using CPALauncher.ViewModels;
using Xunit;

namespace CPALauncher.Wpf.Tests;

public sealed class DiagnosticLogBatchTests
{
    [Fact]
    public void ClearingLogFilters_RestoresRowsWithoutChangingHistoryOrFollowMode()
    {
        var vm = new TestViewModel { LogSearchText = "connection refused", LogScope = 1, AutoScrollLogs = false };
        Assert.DoesNotContain("已清空", vm.EmptyLogHint);
        vm.DiagnosticLines.Add("stdout | ready");
        vm.DiagnosticLines.Add("stderr | timeout");
        Assert.True(vm.DiagnosticView.IsEmpty);
        Assert.False(vm.CopyVisibleLogsCommand.CanExecute(null));
        Assert.True(vm.CopyLogsCommand.CanExecute(null));
        Assert.True(vm.ExportLogsCommand.CanExecute(null));
        vm.ClearLogFiltersCommand.Execute(null);
        Assert.Equal("", vm.LogSearchText);
        Assert.Equal(0, vm.LogScope);
        Assert.False(vm.AutoScrollLogs);
        Assert.Equal(["stdout | ready", "stderr | timeout"], vm.DiagnosticView.Cast<string>());
        Assert.True(vm.CopyVisibleLogsCommand.CanExecute(null));
        vm.DiagnosticLines.Clear();
        Assert.Contains("已清空", vm.EmptyLogHint);
        Assert.False(vm.CopyLogsCommand.CanExecute(null));
        Assert.False(vm.ExportLogsCommand.CanExecute(null));
        Assert.False(vm.ClearLogsCommand.CanExecute(null));
    }

    [Fact]
    public void FlushOutputBatch_RefreshesOverviewOnceWhileKeepingFilteredRowsInOrder()
    {
        var vm = new TestViewModel { LogSearchText = "error" };
        vm.SetRecentLogCapacity(3);
        for (int i = 0; i < 400; i++) vm.DiagnosticLines.Add($"old {i}");

        // Drive the same batch as a dispatcher callback, without starting a WPF application.
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var queue = (ConcurrentQueue<string>)typeof(MainViewModel).GetField("_pendingOutput", flags)!.GetValue(vm)!;
        var flush = typeof(MainViewModel).GetMethod("FlushOutputBatch", flags)!.CreateDelegate<Action>(vm);
        for (int i = 0; i <= 200; i++) queue.Enqueue(i % 100 == 0 ? $"error {i}" : $"ok {i}");
        int refreshes = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.RecentActivityLines)) refreshes++; };

        flush();
        Assert.Equal(1, refreshes);
        Assert.Equal(400, vm.DiagnosticLines.Count);
        Assert.Equal("old 200", vm.DiagnosticLines[0]);
        Assert.Equal(["ok 197", "ok 198", "ok 199"], vm.RecentActivityLines);
        Assert.Equal(["error 0", "error 100"], vm.DiagnosticView.Cast<string>());

        flush();
        flush(); // A queued callback may run after the user cleared the logs.
        Assert.Equal(2, refreshes);
        Assert.Equal("error 200", vm.RecentActivityLines[^1]);
        Assert.Equal(["error 0", "error 100", "error 200"], vm.DiagnosticView.Cast<string>());
        vm.DiagnosticLines.Clear();
        Assert.Equal(3, refreshes);
        Assert.Empty(vm.RecentActivityLines);
        Assert.False(vm.CopyVisibleLogsCommand.CanExecute(null));
    }

    private sealed class TestViewModel() : MainViewModel(skipInitialization: true,
        settingsStore: new LauncherSettingsStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
}
