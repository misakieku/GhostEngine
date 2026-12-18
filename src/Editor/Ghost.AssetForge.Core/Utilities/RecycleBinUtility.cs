using Ghost.Core;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Utilities;

/// <summary>
/// Cross-platform deletion utility that sends files/folders to the OS Recycle Bin on Windows
/// and falls back to permanent deletion on platforms without a Recycle Bin integration.
/// </summary>
public static unsafe partial class RecycleBinUtility
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHFILEOPSTRUCTW
    {
        public nint hwnd;
        public uint wFunc;
        public char* pFrom;
        public char* pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public char* lpszProgressTitle;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHFileOperationW(ref SHFILEOPSTRUCTW lpFileOp);

    public static bool IsRecycleBinSupported => OperatingSystem.IsWindows();

    public static Result DeletePath(string fullPath, bool preferRecycleBin = true)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return Result.Failure("Path cannot be empty.");
        }

        var canonical = Path.GetFullPath(fullPath);
        if (!File.Exists(canonical) && !Directory.Exists(canonical))
        {
            return Result.Success();
        }

        try
        {
            if (preferRecycleBin && IsRecycleBinSupported)
            {
                var doubleNullPath = canonical + "\0\0";
                fixed (char* pFrom = doubleNullPath)
                {
                    var op = new SHFILEOPSTRUCTW
                    {
                        hwnd = 0,
                        wFunc = FO_DELETE,
                        pFrom = pFrom,
                        pTo = null,
                        fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
                        fAnyOperationsAborted = 0,
                        hNameMappings = 0,
                        lpszProgressTitle = null,
                    };

                    var code = SHFileOperationW(ref op);
                    if (code == 0 && op.fAnyOperationsAborted == 0)
                    {
                        return Result.Success();
                    }

                    return Result.Failure($"Failed to move '{canonical}' to Recycle Bin (Shell code {code}).");
                }
            }

            if (Directory.Exists(canonical))
            {
                Directory.Delete(canonical, recursive: true);
            }
            else if (File.Exists(canonical))
            {
                File.Delete(canonical);
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to delete '{canonical}': {ex.Message}");
        }
    }
}
