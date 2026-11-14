using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Win32.SafeHandles;

namespace doc_reader.Infrastructure.Documents;

// Deliberately fail closed on platforms without an implementation that deletes an opened file.
public sealed class WindowsDocumentSourceDeleter(BackendOptions options) : IDocumentSourceDeleter
{
    public bool IsSupported => OperatingSystem.IsWindows();
    private const uint GenericRead = 0x80000000, DeleteAccess = 0x00010000;
    private const uint ShareRead = 1, ShareWrite = 2;
    private const uint OpenExisting = 3, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const uint ReparsePoint = 0x400, DirectoryAttribute = 0x10;

    public async Task DeleteIfUnchangedAsync(string relativePath, string expectedContentHash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new DocumentFileUnavailableException();
        if (expectedContentHash is not { Length: 64 } || expectedContentHash.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new ArgumentException("Invalid document hash.", nameof(expectedContentHash));
        try
        {
            var rootPath = Path.GetFullPath(options.Storage.DocumentRoot);
            string filePath;
            try { filePath = DocumentContentReader.ResolvePath(rootPath, relativePath); }
            catch (FileNotFoundException)
            {
                // A recovered deletion may already have removed the file. Only treat it
                // as complete when the root and every parent are reachable and safe.
                var parent = rootPath;
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) throw new ResourceAccessDeniedException();
                foreach (var component in relativePath.Split('/').SkipLast(1))
                {
                    parent = Path.Combine(parent, component);
                    var attributes = File.GetAttributes(parent);
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                        throw new ResourceAccessDeniedException();
                }
                return;
            }
            using var root = Open(rootPath, 0, ShareRead | ShareWrite, BackupSemantics | OpenReparsePoint);
            var rootAttributes = Attributes(root);
            if ((rootAttributes & ReparsePoint) != 0 || (rootAttributes & DirectoryAttribute) == 0) throw new ResourceAccessDeniedException();
            var resolvedRoot = FinalPath(root).TrimEnd('\\') + "\\";
            var directories = new List<SafeFileHandle>();
            try
            {
                var directoryPath = rootPath;
                foreach (var component in relativePath.Split('/').SkipLast(1))
                {
                    directoryPath = Path.Combine(directoryPath, component);
                    var directory = Open(directoryPath, 0, ShareRead | ShareWrite, BackupSemantics | OpenReparsePoint);
                    directories.Add(directory);
                    var attributes = Attributes(directory);
                    if ((attributes & ReparsePoint) != 0 || (attributes & DirectoryAttribute) == 0 ||
                        !FinalPath(directory).StartsWith(resolvedRoot, StringComparison.OrdinalIgnoreCase))
                        throw new ResourceAccessDeniedException();
                }
                using var file = Open(filePath, GenericRead | DeleteAccess, ShareRead, OpenReparsePoint);
                if ((Attributes(file) & (ReparsePoint | DirectoryAttribute)) != 0 ||
                    !FinalPath(file).StartsWith(resolvedRoot, StringComparison.OrdinalIgnoreCase)) throw new ResourceAccessDeniedException();
                // Denying write and delete sharing prevents replacement or rename during the check.
                await using var stream = new FileStream(file, FileAccess.Read);
                var actualHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
                if (!string.Equals(actualHash, expectedContentHash, StringComparison.Ordinal)) throw new DocumentFileChangedException();
                token.ThrowIfCancellationRequested();
                var disposition = new FileDispositionInformation { DeleteFile = true };
                if (!SetFileInformationByHandle(file, 4, ref disposition, (uint)Marshal.SizeOf<FileDispositionInformation>()))
                    throw new DocumentFileUnavailableException();
            }
            finally { foreach (var directory in directories) directory.Dispose(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new DocumentFileUnavailableException();
        }
    }

    private static SafeFileHandle Open(string path, uint access, uint share, uint flags)
    {
        var handle = CreateFile(path, access, share, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        throw new DocumentFileUnavailableException();
    }

    private static uint Attributes(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 9, out var info, (uint)Marshal.SizeOf<FileAttributeTagInformation>()))
            throw new DocumentFileUnavailableException();
        return info.Attributes;
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0) throw new DocumentFileUnavailableException();
        if (length >= buffer.Capacity)
        {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity) throw new DocumentFileUnavailableException();
        }
        return buffer.ToString();
    }

    [StructLayout(LayoutKind.Sequential)] private struct FileAttributeTagInformation { public uint Attributes; public uint ReparseTag; }
    [StructLayout(LayoutKind.Sequential)] private struct FileDispositionInformation { [MarshalAs(UnmanagedType.U1)] public bool DeleteFile; }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileAttributeTagInformation info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref FileDispositionInformation info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
}
