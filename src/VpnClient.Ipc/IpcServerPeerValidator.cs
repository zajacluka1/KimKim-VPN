using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace VpnClient.Ipc;

/// <summary>
/// Authenticates the process on the other end of the pipe before the GUI sends
/// connection credentials. Packaged clients require the service executable in the
/// same package and the same Package Family Name. Development clients may pin an
/// explicit service image path or require the service apphost executable name.
/// </summary>
public sealed class IpcServerPeerValidator
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;
    private const int AppModelErrorNoPackage = 15700;
    private const string ServiceExecutableName = "VpnClient.Service.exe";

    /// <summary>Optional exact server-image path for a non-packaged development install.</summary>
    public const string ExpectedServerImageVariable = "KIMKIM_IPC_EXPECTED_SERVER_IMAGE";

    private readonly string? _expectedImagePath;
    private readonly string? _expectedPackageFamilyName;
    private readonly bool _requireServiceExecutableName;

    private IpcServerPeerValidator(
        string? expectedImagePath,
        string? expectedPackageFamilyName,
        bool requireServiceExecutableName)
    {
        _expectedImagePath = string.IsNullOrWhiteSpace(expectedImagePath)
            ? null
            : NormalizeImagePath(expectedImagePath);
        _expectedPackageFamilyName = expectedPackageFamilyName;
        _requireServiceExecutableName = requireServiceExecutableName;
    }

    /// <summary>Builds the strongest server identity check supported by the current GUI process.</summary>
    public static IpcServerPeerValidator ForCurrentClientProcess(string? expectedServerImagePath = null)
    {
        var currentPackageFamilyName = ReadCurrentPackageFamilyName();
        if (currentPackageFamilyName is null && IsUnderWindowsApps(AppContext.BaseDirectory))
        {
            throw new InvalidOperationException("The MSIX GUI process has no Package Family Name.");
        }

        if (currentPackageFamilyName is not null)
        {
            var appDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var packageRoot = Directory.GetParent(appDirectory)?.FullName
                ?? throw new InvalidOperationException("The packaged GUI directory has no package root.");

            // Do not honor environment overrides from a packaged application.
            return new IpcServerPeerValidator(
                Path.Combine(packageRoot, "VpnClient.Service", ServiceExecutableName),
                currentPackageFamilyName,
                requireServiceExecutableName: false);
        }

        var configuredPath = expectedServerImagePath;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            configuredPath = Environment.GetEnvironmentVariable(ExpectedServerImageVariable);
        }

        return string.IsNullOrWhiteSpace(configuredPath)
            ? new IpcServerPeerValidator(null, null, requireServiceExecutableName: true)
            : new IpcServerPeerValidator(configuredPath, null, requireServiceExecutableName: false);
    }

    /// <summary>Returns true only when the connected pipe server is the expected service process.</summary>
    public bool IsAllowed(NamedPipeClientStream pipe)
    {
        try
        {
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId))
            {
                return false;
            }

            var identity = GetProcessIdentity(processId);
            if (identity is null)
            {
                return false;
            }

            if (_expectedImagePath is not null
                && !string.Equals(identity.Value.ImagePath, _expectedImagePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (_requireServiceExecutableName
                && !string.Equals(Path.GetFileName(identity.Value.ImagePath), ServiceExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return _expectedPackageFamilyName is null
                || string.Equals(identity.Value.PackageFamilyName, _expectedPackageFamilyName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static string? ReadCurrentPackageFamilyName()
    {
        var currentProcess = GetCurrentProcess();
        uint length = 0;
        var result = GetPackageFamilyName(currentProcess, ref length, null);
        if (result == AppModelErrorNoPackage)
        {
            return null;
        }

        if (result != ErrorInsufficientBuffer || length == 0)
        {
            throw new Win32Exception(result, "Unable to determine the GUI package identity.");
        }

        var buffer = new StringBuilder((int)length);
        result = GetPackageFamilyName(currentProcess, ref length, buffer);
        if (result != 0)
        {
            throw new Win32Exception(result, "Unable to read the GUI package identity.");
        }

        return buffer.ToString();
    }

    private static ProcessIdentity? GetProcessIdentity(uint processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (GetProcessId(process) != processId)
            {
                return null;
            }

            var imageBuffer = new StringBuilder(32768);
            var imageLength = (uint)imageBuffer.Capacity;
            if (!QueryFullProcessImageName(process, 0, imageBuffer, ref imageLength))
            {
                return null;
            }

            var packageFamilyName = ReadPackageFamilyName(process);
            return new ProcessIdentity(NormalizeImagePath(imageBuffer.ToString()), packageFamilyName);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static string? ReadPackageFamilyName(IntPtr process)
    {
        uint length = 0;
        var result = GetPackageFamilyName(process, ref length, null);
        if (result == AppModelErrorNoPackage)
        {
            return null;
        }

        if (result != ErrorInsufficientBuffer || length == 0)
        {
            return null;
        }

        var buffer = new StringBuilder((int)length);
        return GetPackageFamilyName(process, ref length, buffer) == 0 ? buffer.ToString() : null;
    }

    private static bool IsUnderWindowsApps(string path)
    {
        try
        {
            return Path.GetFullPath(path)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => string.Equals(part, "WindowsApps", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string NormalizeImagePath(string path)
        => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private readonly record struct ProcessIdentity(string ImagePath, string? PackageFamilyName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(IntPtr process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder imageName, ref uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(IntPtr process, ref uint packageFamilyNameLength, StringBuilder? packageFamilyName);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
