using System.ComponentModel;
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
public sealed class ProcessImagePeerValidator : IPipePeerValidator
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>
    /// Package root for local development. The expected GUI executable is resolved as
    /// VpnClient.App\\VpnClient.App.exe below this directory.
    /// </summary>
    public const string AllowedDirectoryVariable = "KIMKIM_IPC_ALLOWED_DIR";

    private readonly string _allowedImagePath;
    private readonly string? _expectedPackageFamilyName;

    public ProcessImagePeerValidator(string allowedClientImagePath, bool requirePackageIdentity = false)
    {
        _allowedImagePath = NormalizeImagePath(allowedClientImagePath);
        _expectedPackageFamilyName = requirePackageIdentity
            ? ReadPackageFamilyName(GetCurrentProcess())
                ?? throw new InvalidOperationException("The packaged VPN service has no Package Family Name.")
            : null;
    }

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

            var identity = GetProcessIdentity(pid, _expectedPackageFamilyName is not null);
            return identity is not null
                && IsAllowedImage(identity.Value.ImagePath)
                && (_expectedPackageFamilyName is null
                    || string.Equals(identity.Value.PackageFamilyName, _expectedPackageFamilyName, StringComparison.OrdinalIgnoreCase));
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
        var servicePackageFamilyName = ReadPackageFamilyName(GetCurrentProcess());
        var serviceRunsFromWindowsApps = IsUnderWindowsApps(serviceDirectory);
        if (serviceRunsFromWindowsApps && servicePackageFamilyName is null)
        {
            throw new InvalidOperationException("The MSIX service process has no Package Family Name.");
        }

        var isPackagedService = servicePackageFamilyName is not null;
        var isDevelopmentOverride = !isPackagedService && !serviceRunsFromWindowsApps
            && !string.IsNullOrWhiteSpace(allowedDirectoryOverride);

        string packageRoot;
        if (isDevelopmentOverride)
        {
            packageRoot = allowedDirectoryOverride!;
        }
        else
        {
            var trimmed = serviceDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            packageRoot = Path.GetDirectoryName(trimmed) ?? serviceDirectory;
        }

        // A packaged service always derives its package root and PFN from its own
        // MSIX identity. Environment overrides are accepted only in unpackaged dev.
        return new ProcessImagePeerValidator(
            Path.Combine(packageRoot, "VpnClient.App", "VpnClient.App.exe"),
            requirePackageIdentity: isPackagedService);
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

    private static ProcessIdentity? GetProcessIdentity(uint processId, bool includePackageIdentity)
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

            var imageBuffer = new StringBuilder(32768);
            var imageLength = (uint)imageBuffer.Capacity;
            if (!QueryFullProcessImageName(handle, 0, imageBuffer, ref imageLength))
            {
                return null;
            }

            var packageFamilyName = includePackageIdentity ? ReadPackageFamilyName(handle) : null;
            return new ProcessIdentity(imageBuffer.ToString(), packageFamilyName);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string? ReadPackageFamilyName(IntPtr process)
    {
        uint length = 0;
        var result = GetPackageFamilyName(process, ref length, null);
        if (result != ErrorInsufficientBuffer || length == 0)
        {
            return null;
        }

        var buffer = new StringBuilder((int)length);
        result = GetPackageFamilyName(process, ref length, buffer);
        return result == 0 ? buffer.ToString() : null;
    }

    private readonly record struct ProcessIdentity(string ImagePath, string? PackageFamilyName);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(IntPtr process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(IntPtr process, ref uint packageFamilyNameLength, StringBuilder? packageFamilyName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder imageName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
