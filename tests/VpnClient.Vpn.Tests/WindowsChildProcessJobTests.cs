using System.Diagnostics;
using VpnClient.Vpn.Engines;

namespace VpnClient.Vpn.Tests;

public sealed class WindowsChildProcessJobTests
{
    [Fact]
    public async Task Closing_the_job_terminates_the_assigned_process()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pingPath = Path.Combine(Environment.SystemDirectory, "ping.exe");
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = pingPath,
            Arguments = "127.0.0.1 -t",
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Failed to start the Windows ping test process.");
        Assert.False(process.HasExited);

        var job = WindowsChildProcessJob.AssignToNewKillOnCloseJob(process);
        job.Dispose();

        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(process.HasExited);
    }
}
