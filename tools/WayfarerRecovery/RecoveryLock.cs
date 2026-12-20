using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WayfarerRecovery;

/// <summary>Single-host Linux POSIX byte-range exclusion, independent of database availability.</summary>
public sealed class RecoveryLock : IDisposable
{
    private readonly SafeFileHandle handle;

    [StructLayout(LayoutKind.Sequential)]
    private struct Range
    {
        public short Type;
        public short Whence;
        public long Start;
        public long Length;
        public int Process;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int fcntl(SafeFileHandle descriptor, int command, ref Range range);

    /// <summary>Open an already-provisioned stable inode; never create, replace or unlink the lock.</summary>
    public RecoveryLock(string path)
    {
        _ = NativePlatform.Current;
        using var directory = new SafeDirectory(Path.GetDirectoryName(path)!);
        directory.RequireLocalControl();
        var parent = directory.Identity;
        if (parent.User != 0 || parent.Group != 0 || (parent.Mode & 0x1ff) != 0x1ed)
            throw new RecoveryLockException("unsafe-parent");
        var descriptor = open(path, 2 | NativePlatform.OpenFlags(RuntimeInformation.ProcessArchitecture).NoFollow | 0x80000); // O_RDWR | O_NOFOLLOW | O_CLOEXEC.
        if (descriptor < 0)
        {
            var code = Marshal.GetLastPInvokeError();
            throw new RecoveryLockException(code is 1 or 13 ? "open-denied" : "open-failed", code);
        }
        handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var facts = SafeDirectory.Inspect(handle);
        if (!facts.IsFile || facts.User != 0 || facts.Group != 1654 || (facts.Mode & 0x1ff) != 0x1b0)
        {
            handle.Dispose();
            throw new RecoveryLockException("unsafe-identity");
        }
        try { LockByte(handle); }
        catch { handle.Dispose(); throw; }
    }

    /// <summary>Shared with the disposable syscall probe. Capture errno before closing the descriptor.</summary>
    internal static void LockByte(SafeFileHandle handle)
    {
        var range = new Range { Type = 1, Length = 1 }; // F_WRLCK; SEEK_SET; byte [0,1).
        if (fcntl(handle, 6, ref range) == 0) return; // F_SETLK, nonblocking.
        var error = Marshal.GetLastPInvokeError();
        throw new RecoveryLockException(error is 11 or 13 ? "contention" : "fcntl-failed", error);
    }

    /// <summary>Kernel ownership ends on close or process death, with no stale-file recovery.</summary>
    public void Dispose() => handle.Dispose();
}

/// <summary>Fixed recovery lock failure category and immediate Linux syscall result.</summary>
public sealed class RecoveryLockException : IOException
{
    /// <summary>Only a nonblocking byte-lock refusal can establish contention.</summary>
    public string Reason { get; }

    /// <summary>Immediate native code, or zero when no syscall failure was observed.</summary>
    public int NativeCode { get; }

    internal RecoveryLockException(string reason, int code = 0)
        : base($"Recovery lock {reason} code={code}. Preserve the lock and reconcile with the retained owner.")
        => (Reason, NativeCode) = (reason, code);
}
