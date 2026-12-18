using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace VpnClient.Ipc;

/// <summary>Validates that the named-pipe client is the exact packaged GUI executable.</summary>
public interface IPipePeerValidator
{
    bool IsAllowed(NamedPipeServerStream pipe);
}

/// <summary>
/// Accepts only the one GUI executable installed beside the packaged service.
/// A directory-prefix check would also trust every other EXE placed under the package root.
/// </summary>
public sealed class ProcessImagePeerValidator(string allowedClientImagePath) : IPipePeerValidator
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>
    /// Package root for local development. The expected GUI executable is resolved as
    /// VpnClient.App\\VpnClient.App.exe below this directory.
    /// </summary>
    public const string AllowedDirectoryVariable = "KIMKIM_IPC_ALLOWED_DIR";

    private readonly string _allowedImagePath = NormalizeImagePath(allowedClientImagePath);

    /// <summary>Exact GUI image path accepted by the service.</summary>
    public string AllowedImagePath => _allowedImagePath;

    public bool IsAllowed(NamedPipeServerStream pipe)
    {
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid))
            {
                return false;
            }

            var image = GetFullImageName(pid);
            return image is not null && IsAllowedImage(image);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>The process image must resolve to the exact packaged GUI path.</summary>
    public bool IsAllowedImage(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return false;
        }

        try
        {
            return string.Equals(NormalizeImagePath(imagePath), _allowedImagePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// In an MSIX layout, the GUI and service are sibling directories under the package root.
    /// The debug override names that root, not an arbitrary collection of trusted executables.
    /// </summary>
    public static ProcessImagePeerValidator ForServiceDirectory(string serviceDirectory, string? allowedDirectoryOverride = null)
    {
        string packageRoot;
        if (!string.IsNullOrWhiteSpace(allowedDirectoryOverride))
        {
            packageRoot = allowedDirectoryOverride;
        }
        else
        {
            var trimmed = serviceDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            packageRoot = Path.GetDirectoryName(trimmed) ?? serviceDirectory;
        }

        return new ProcessImagePeerValidator(
            Path.Combine(packageRoot, "VpnClient.App", "VpnClient.App.exe"));
    }

    private static string NormalizeImagePath(string path)
        => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string? GetFullImageName(uint processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (GetProcessId(handle) != processId)
            {
                return null;
            }

            var buffer = new StringBuilder(32768);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(IntPtr process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder imageName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
