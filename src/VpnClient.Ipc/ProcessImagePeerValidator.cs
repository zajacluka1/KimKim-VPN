using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace VpnClient.Ipc;

/// <summary>Проверка подключившегося к pipe клиента (ревью: ACL пускает всех Authenticated Users).</summary>
public interface IPipePeerValidator
{
    bool IsAllowed(NamedPipeServerStream pipe);
}

/// <summary>
/// Допускает только процессы, запущенные из указанного каталога (наш пакет).
/// Идентификация по образу процесса клиента pipe.
/// </summary>
public sealed class ProcessImagePeerValidator(string allowedBaseDirectory) : IPipePeerValidator
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>
    /// Каталог, из которого запущен GUI, для ручного запуска службы при отладке IPC
    /// (в пакете каталог определяется по расположению службы, переменная не нужна).
    /// </summary>
    public const string AllowedDirectoryVariable = "KIMKIM_IPC_ALLOWED_DIR";

    /// <summary>Разрешённый каталог с завершающим разделителем.</summary>
    private readonly string _allowedRoot = NormalizeRoot(allowedBaseDirectory);

    /// <summary>Разрешённый каталог — для журнала службы при диагностике подключений.</summary>
    public string AllowedRoot => _allowedRoot;

    public bool IsAllowed(NamedPipeServerStream pipe)
    {
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid))
            {
                return false;
            }

            var process = Process.GetProcessById((int)pid);
            var image = GetFullImageName(process);
            return image is not null && IsAllowedImage(image);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>Правило доступа: образ процесса обязан лежать внутри разрешённого каталога.</summary>
    public bool IsAllowedImage(string imagePath)
    {
        if (string.IsNullOrEmpty(imagePath))
        {
            return false;
        }

        try
        {
            return Path.GetFullPath(imagePath).StartsWith(_allowedRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Валидатор для службы: в пакете VpnClient.App\ (GUI) и VpnClient.Service\ (служба) —
    /// вложенные каталоги корня пакета, значит GUI лежит в родительском каталоге службы.
    /// Переопределение — для ручного запуска службы при отладке IPC.
    /// </summary>
    public static ProcessImagePeerValidator ForServiceDirectory(string serviceDirectory, string? allowedDirectoryOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(allowedDirectoryOverride))
        {
            return new ProcessImagePeerValidator(allowedDirectoryOverride);
        }

        var trimmed = serviceDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return new ProcessImagePeerValidator(Path.GetDirectoryName(trimmed) ?? serviceDirectory);
    }

    private static string NormalizeRoot(string directory)
        => Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

    private static string? GetFullImageName(Process process)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)process.Id);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder imageName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
