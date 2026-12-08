using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Infrastructure.System;

public sealed class WindowsPlatformService : ISystemPlatformService
{
    public SystemHealthStatusDto GetSystemHealth()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new SystemHealthStatusDto
            {
                IsAdministrator = false,
                Summary = "非 Windows 环境（测试模式）"
            };
        }

        var isAdmin = CheckIsAdministrator();
        var wuReboot = RegistryKeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        var cbsReboot = RegistryKeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")
            || RegistryKeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\PackagesPending");
        var cbsActive = CheckCbsLogRecentlyActive();

        var parts = new List<string>
        {
            isAdmin ? "管理员模式" : "标准用户权限（系统级项需按需提权）"
        };
        if (wuReboot || cbsReboot)
        {
            parts.Add("系统有待重启生效的更新，建议先重启再清理更新缓存");
        }
        if (cbsActive)
        {
            parts.Add("Windows 组件服务(CBS)近期活跃，磁盘剩余空间可能短暂波动");
        }

        return new SystemHealthStatusDto
        {
            IsAdministrator = isAdmin,
            WindowsUpdateRebootPending = wuReboot,
            CbsRebootPending = cbsReboot,
            CbsLogRecentlyActive = cbsActive,
            Summary = string.Join(" · ", parts)
        };
    }

    public IReadOnlyList<DriveTargetDto> GetAvailableTargetDrives()
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var drives = new List<DriveTargetDto>();

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                {
                    continue;
                }

                var isSystem = string.Equals(
                    drive.Name.TrimEnd('\\'),
                    systemRoot.TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);

                drives.Add(new DriveTargetDto
                {
                    RootPath = drive.Name,
                    Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name.TrimEnd('\\') : $"{drive.Name.TrimEnd('\\')} ({drive.VolumeLabel})",
                    DriveFormat = drive.DriveFormat,
                    TotalBytes = drive.TotalSize,
                    AvailableFreeBytes = drive.AvailableFreeSpace,
                    IsSystemDrive = isSystem
                });
            }
            catch
            {
            }
        }

        return drives
            .OrderBy(d => d.IsSystemDrive)
            .ThenByDescending(d => d.IsNtfs)
            .ThenByDescending(d => d.AvailableFreeBytes)
            .ToList();
    }

    public string GetPreferredTargetDriveRoot()
    {
        var drives = GetAvailableTargetDrives();
        var best = drives.FirstOrDefault(d => !d.IsSystemDrive && d.IsNtfs)
            ?? drives.FirstOrDefault(d => !d.IsSystemDrive);
        return best?.RootPath ?? string.Empty;
    }

    public bool IsApplicationClosed(string appName)
    {
        var processNames = appName switch
        {
            "微信" => new[] { "WeChat", "Weixin", "WeChatAppEx" },
            "企业微信" => new[] { "WXWork", "WXWorkWX", "WeCom", "WXWorkWeb" },
            _ => Array.Empty<string>()
        };

        foreach (var name in processNames)
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                {
                    return false;
                }
            }
            catch
            {
            }
        }

        return true;
    }

    public IReadOnlyList<string> GetRunningProcessNames()
    {
        try
        {
            return Process.GetProcesses()
                .Select(p =>
                {
                    try { return p.ProcessName; }
                    catch { return string.Empty; }
                    finally { p.Dispose(); }
                })
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    public long GetDriveAvailableFreeBytes(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root))
            {
                return 0;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : 0;
        }
        catch
        {
            return 0;
        }
    }

    public void MoveToRecycleBin(string path, bool isDirectory)
    {
        if (OperatingSystem.IsWindows())
        {
            var flags = FileOperationFlags.AllowUndo
                | FileOperationFlags.NoConfirmation
                | FileOperationFlags.NoErrorUi
                | FileOperationFlags.Silent;

            int result;
            bool aborted;
            if (IntPtr.Size == 4)
            {
                var op32 = new ShFileOperation32
                {
                    wFunc = FileOperationType.Delete,
                    pFrom = path + "\0\0",
                    fFlags = flags
                };
                result = SHFileOperation32(ref op32);
                aborted = op32.fAnyOperationsAborted;
            }
            else
            {
                var op64 = new ShFileOperation64
                {
                    wFunc = FileOperationType.Delete,
                    pFrom = path + "\0\0",
                    fFlags = flags
                };
                result = SHFileOperation64(ref op64);
                aborted = op64.fAnyOperationsAborted;
            }

            if (aborted)
            {
                throw new OperationCanceledException("操作已取消。");
            }

            if (result != 0)
            {
                throw new IOException($"移入回收站失败（Win32 错误码：{result}）。");
            }

            return;
        }

        DeletePermanently(path, isDirectory);
    }

    public void DeletePermanently(string path, bool isDirectory)
    {
        var target = ToExtendedPathIfNeeded(path);
        if (isDirectory)
        {
            if (!Directory.Exists(target)) return;
            DeleteDirectorySafeNoFollow(target);
        }
        else
        {
            if (!File.Exists(target)) return;
            ClearReadOnly(target);
            File.Delete(target);
        }
    }

    private static void DeleteDirectorySafeNoFollow(string dirPath)
    {
        if (File.GetAttributes(dirPath).HasFlag(FileAttributes.ReparsePoint))
        {
            Directory.Delete(dirPath, recursive: false);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dirPath))
        {
            try
            {
                ClearReadOnly(file);
                File.Delete(file);
            }
            catch
            {
            }
        }

        foreach (var sub in Directory.EnumerateDirectories(dirPath))
        {
            try
            {
                DeleteDirectorySafeNoFollow(sub);
            }
            catch
            {
            }
        }

        try
        {
            ClearReadOnly(dirPath);
            Directory.Delete(dirPath, recursive: false);
        }
        catch
        {
        }
    }

    private static void ClearReadOnly(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if (attrs.HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
        }
        catch
        {
        }
    }

    private static string ToExtendedPathIfNeeded(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && full.Length >= 248 && !full.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return @"\\?\" + full;
        }

        return full;
    }

    public void CreateDirectoryJunction(string linkPath, string targetPath)
    {
        var fullLink = Path.GetFullPath(linkPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullTarget = Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(fullLink, fullTarget);
            return;
        }

        Directory.CreateDirectory(fullLink);
        try
        {
            using var handle = CreateFile(
                fullLink,
                GenericWrite,
                FileShareRead | FileShareWrite | FileShareDelete,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                throw new IOException($"无法打开目录句柄以创建联接（Win32={Marshal.GetLastWin32Error()}）。");
            }

            var substituteName = @"\??\" + fullTarget;
            var printName = fullTarget;
            var substituteBytes = Encoding.Unicode.GetBytes(substituteName);
            var printBytes = Encoding.Unicode.GetBytes(printName);

            var pathBufferSize = substituteBytes.Length + 2 + printBytes.Length + 2;
            var reparseDataLength = 8 + pathBufferSize;
            var totalBufferSize = 8 + reparseDataLength;
            var buffer = new byte[totalBufferSize];

            BitConverter.GetBytes(0xA0000003u).CopyTo(buffer, 0);
            BitConverter.GetBytes((ushort)reparseDataLength).CopyTo(buffer, 4);
            BitConverter.GetBytes((ushort)0).CopyTo(buffer, 6);

            BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8);
            BitConverter.GetBytes((ushort)substituteBytes.Length).CopyTo(buffer, 10);

            BitConverter.GetBytes((ushort)(substituteBytes.Length + 2)).CopyTo(buffer, 12);
            BitConverter.GetBytes((ushort)printBytes.Length).CopyTo(buffer, 14);

            Buffer.BlockCopy(substituteBytes, 0, buffer, 16, substituteBytes.Length);
            Buffer.BlockCopy(printBytes, 0, buffer, 16 + substituteBytes.Length + 2, printBytes.Length);

            var ok = DeviceIoControl(
                handle,
                FsctlSetReparsePoint,
                buffer,
                totalBufferSize,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero);

            if (!ok)
            {
                throw new IOException($"创建 NTFS 目录联接失败（Win32={Marshal.GetLastWin32Error()}）。");
            }
        }
        catch
        {
            try
            {
                if (Directory.Exists(fullLink) && !Directory.EnumerateFileSystemEntries(fullLink).Any())
                {
                    Directory.Delete(fullLink);
                }
            }
            catch
            {
            }

            throw;
        }
    }

    public (bool Success, string Message) RunElevatedDismComponentCleanup()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, "DISM 组件清理仅支持 Windows 系统。");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dism.exe",
                Arguments = "/Online /Cleanup-Image /StartComponentCleanup",
                UseShellExecute = true,
                Verb = "runas"
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, "未能启动 DISM 提权进程。");
            }

            proc.WaitForExit();
            return proc.ExitCode == 0
                ? (true, "DISM 组件存储清理已执行完成（未启用不可逆的 /ResetBase）。")
                : (false, $"DISM 执行退出码：{proc.ExitCode}。请确认已完成待重启更新后重试。");
        }
        catch (Exception ex)
        {
            return (false, $"提权执行已取消或失败：{ex.Message}");
        }
    }

    private static bool CheckIsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool RegistryKeyExists(string subKeyPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool CheckCbsLogRecentlyActive()
    {
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var cbsLog = Path.Combine(sysRoot, "Windows", "Logs", "CBS", "CBS.log");
            if (!File.Exists(cbsLog))
            {
                return false;
            }

            return DateTime.UtcNow - File.GetLastWriteTimeUtc(cbsLog) < TimeSpan.FromMinutes(30);
        }
        catch
        {
            return false;
        }
    }

    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        Microsoft.Win32.SafeHandles.SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        int nInBufferSize,
        IntPtr lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation32(ref ShFileOperation32 fileOperation);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation64(ref ShFileOperation64 fileOperation);

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct ShFileOperation32
    {
        public IntPtr hwnd;
        public FileOperationType wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public FileOperationFlags fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOperation64
    {
        public IntPtr hwnd;
        public FileOperationType wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public FileOperationFlags fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    private enum FileOperationType : uint
    {
        Delete = 0x0003
    }

    [Flags]
    private enum FileOperationFlags : ushort
    {
        Silent = 0x0004,
        NoConfirmation = 0x0010,
        AllowUndo = 0x0040,
        NoErrorUi = 0x0400
    }
}
