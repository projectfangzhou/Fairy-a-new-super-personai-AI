using System.IO;
using System.Runtime.InteropServices;

namespace MyAiAssistant.Services.Sandbox;

/// <summary>
/// Reads the real Windows host: where VirtualBox would be, whether firmware virtualisation is on, and
/// how much machine there is. Nothing here installs, downloads, or changes a setting — it only looks.
/// </summary>
public sealed class WindowsSandboxHost : ISandboxHost
{
    private const uint PfVirtFirmwareEnabled = 21;

    private readonly IReadOnlyList<string> _searchDirectories;
    private readonly string _diskPath;

    public WindowsSandboxHost(IReadOnlyList<string>? vboxSearchDirectories = null, string? diskPath = null)
    {
        _searchDirectories = vboxSearchDirectories ?? DefaultSearchDirectories();
        _diskPath = diskPath ?? Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
                    ?? Path.GetPathRoot(AppContext.BaseDirectory)
                    ?? "C:\\";
    }

    public static IReadOnlyList<string> DefaultSearchDirectories()
    {
        var directories = new List<string>();

        foreach (var variable in new[] { "ProgramFiles", "ProgramW6432", "ProgramFiles(x86)" })
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(root)) directories.Add(Path.Combine(root, "Oracle", "VirtualBox"));
        }

        // Some users install VirtualBox elsewhere and put it on PATH.
        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
            directories.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));

        return directories.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public string? FindVBoxManage()
    {
        foreach (var directory in _searchDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try
            {
                var candidate = Path.Combine(directory, "VBoxManage.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // A PATH entry that is not a valid path cannot hold VirtualBox; skip it.
            }
        }
        return null;
    }

    public bool FirmwareVirtualizationEnabled
    {
        get
        {
            try
            {
                return IsProcessorFeaturePresent(PfVirtFirmwareEnabled);
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    public int LogicalProcessors => Environment.ProcessorCount;

    public long TotalPhysicalMemoryBytes
    {
        get
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref status) ? (long)status.TotalPhysical : 0;
        }
    }

    public long FreeDiskBytes
    {
        get
        {
            try
            {
                return new DriveInfo(_diskPath).AvailableFreeSpace;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessorFeaturePresent(uint processorFeature);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }
}
