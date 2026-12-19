using System.Diagnostics;
using VpnClient.Vpn.Engines;

namespace VpnClient.Vpn.Tests;

public sealed class WindowsChildProcessJobTests
{
    [Fact]
    public async Task Closing_the_job_handle_terminates_the_assigned_process()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pingPath = Path.Combine(Environment.SystemDirectory, "ping.exe");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = pingPath,
                Arguments = "127.0.0.1 -t",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };

        Assert.True(process.Start());
        WindowsChildProcessJob? job = null;
        try
        {
            job = WindowsChildProcessJob.AssignToNewKillOnCloseJob(process);
            Assert.False(process.HasExited);

            // KILL_ON_JOB_CLOSE is enforced by Windows, not by a managed
            // cancellation callback. Closing the final job handle must kill it.
            job.Dispose();
            job = null;

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(process.HasExited);
        }
        finally
        {
            job?.Dispose();
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    [Fact]
    public void Job_assignment_rejects_an_already_exited_process()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/c exit 0",
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        Assert.True(process.Start());
        process.WaitForExit();

        Assert.Throws<InvalidOperationException>(
            () => WindowsChildProcessJob.AssignToNewKillOnCloseJob(process));
    }
}
