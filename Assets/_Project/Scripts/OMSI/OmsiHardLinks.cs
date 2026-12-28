using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;
using Microsoft.Win32.SafeHandles;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// NTFS hard links for the textures of objects the editor makes again (ADR 106, owner's decision of 15 December 2026): a new
    /// version of an object takes a texture from its former folder by a second name for the same file instead of a copy. Links are
    /// only ever made to files below <c>Sceneryobjects\Mapforge</c>, never to the game's own files, so that changing one file the
    /// editor made never changes a file of the game. Anything that fails or cannot be proven safe falls back to a copy; on other
    /// systems than Windows nothing is linked.
    /// </summary>
    public static class OmsiHardLinks
    {
        // How much of the start and the end of both files is compared on top of their length and time of last change.
        private const int SampleBytes = 4096;

        /// <summary>
        /// Links <paramref name="target"/> to <paramref name="former"/> when that is the same texture as <paramref name="source"/> of the
        /// installation (same length, same time of last change, same first and last bytes) and lies below <paramref name="storeFolder"/>,
        /// but is not the source's very file. False when it is not linked, so the caller copies.
        /// </summary>
        public static bool TryLinkSame(string former, string source, string target, string storeFolder)
        {
            if (!IsWindows || string.IsNullOrEmpty(former) || string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target) || string.IsNullOrEmpty(storeFolder))
                return false;
            try
            {
                var store = Path.GetFullPath(storeFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var formerPath = Path.GetFullPath(former);
                var targetPath = Path.GetFullPath(target);
                if (!formerPath.StartsWith(store, StringComparison.OrdinalIgnoreCase) || !targetPath.StartsWith(store, StringComparison.OrdinalIgnoreCase))
                    return false;
                // A folder on the way that is a junction or a symbolic link may lead anywhere, the game's own folders too: copied then.
                if (HasReparsePointBelow(store, Path.GetDirectoryName(formerPath)) || HasReparsePointBelow(store, Path.GetDirectoryName(targetPath)))
                    return false;
                var formerFile = new FileInfo(formerPath);
                var sourceFile = new FileInfo(source);
                if (!formerFile.Exists || !sourceFile.Exists || (formerFile.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    (sourceFile.Attributes & FileAttributes.ReparsePoint) != 0 || formerFile.Length != sourceFile.Length ||
                    formerFile.LastWriteTimeUtc != sourceFile.LastWriteTimeUtc)
                    return false;
                if (!SameSamples(formerPath, sourceFile.FullName, formerFile.Length))
                    return false;
                return CreateHardLink(target, formerPath, IntPtr.Zero);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException ||
                                              exception is NotSupportedException || exception is DllNotFoundException || exception is EntryPointNotFoundException ||
                                              exception is Win32Exception)
            {
                return false;
            }
        }

        /// <summary>True when both paths name the very same file (one is a hard link of the other); false when not, or when it cannot be told.</summary>
        public static bool SameFile(string first, string second)
        {
            if (!IsWindows)
                return false;
            try
            {
                using (var a = Open(first))
                using (var b = Open(second))
                    return Identity(a, out var volumeA, out var indexA) && Identity(b, out var volumeB, out var indexB) && volumeA == volumeB && indexA == indexB;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException ||
                                              exception is NotSupportedException || exception is DllNotFoundException || exception is EntryPointNotFoundException)
            {
                return false;
            }
        }

        /// <summary>
        /// The identity of a file on its volume and how many names (hard links) it has. False when it cannot be told, as on other systems
        /// than Windows or for a file that cannot be opened; the caller then counts the file as a single name.
        /// </summary>
        public static bool TryGetIdentity(string path, out string identity, out int links)
        {
            identity = null;
            links = 1;
            if (!IsWindows || string.IsNullOrEmpty(path))
                return false;
            try
            {
                using (var stream = Open(path))
                {
                    if (!GetFileInformationByHandle(stream.SafeFileHandle, out var information))
                        return false;
                    // The volume serial number is part of the identity, so files of two volumes never look the same.
                    identity = information.VolumeSerialNumber.ToString("x8") + ":" + (((ulong)information.FileIndexHigh << 32) | information.FileIndexLow).ToString("x16");
                    links = (int)Math.Max(1u, information.NumberOfLinks);
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException ||
                                              exception is NotSupportedException || exception is DllNotFoundException || exception is EntryPointNotFoundException)
            {
                return false;
            }
        }

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        /// <summary>
        /// True when <paramref name="folder"/> or a folder above it up to and with <paramref name="store"/> is a reparse point (a directory
        /// junction or symbolic link), or cannot be read, or <paramref name="folder"/> does not lie below <paramref name="store"/>.
        /// </summary>
        internal static bool HasReparsePointBelow(string store, string folder)
        {
            if (string.IsNullOrEmpty(store) || string.IsNullOrEmpty(folder))
                return true;
            try
            {
                var top = Path.GetFullPath(store).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var level = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(level, top, StringComparison.OrdinalIgnoreCase) && !level.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
                while (true)
                {
                    if ((File.GetAttributes(level) & FileAttributes.ReparsePoint) != 0)
                        return true;
                    if (level.Length <= top.Length)
                        return false;
                    level = Path.GetDirectoryName(level);
                    if (level == null)
                        return true;
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException ||
                                              exception is NotSupportedException)
            {
                return true;
            }
        }

        /// <summary>The size of the native BY_HANDLE_FILE_INFORMATION as marshalled here; 52 bytes as Windows has it.</summary>
        internal static int InformationSize => Marshal.SizeOf(typeof(ByHandleFileInformation));

        /// <summary>
        /// The same first and last bytes in both files, and two different files: a former texture that is the source itself (a link made
        /// by hand) is never linked again, or the game's file would get a further name below Mapforge.
        /// </summary>
        private static bool SameSamples(string former, string source, long length)
        {
            using (var a = Open(former))
            using (var b = Open(source))
            {
                if (!Identity(a, out var volumeA, out var indexA) || !Identity(b, out var volumeB, out var indexB) || volumeA == volumeB && indexA == indexB)
                    return false;
                var size = (int)Math.Min(SampleBytes, length);
                if (!SameBytes(a, b, 0, size))
                    return false;
                return length <= SampleBytes || SameBytes(a, b, length - size, size);
            }
        }

        private static FileStream Open(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
        }

        private static bool SameBytes(FileStream a, FileStream b, long offset, int count)
        {
            var first = Read(a, offset, count);
            var second = Read(b, offset, count);
            if (first == null || second == null)
                return false;
            for (var index = 0; index < count; index++)
                if (first[index] != second[index])
                    return false;
            return true;
        }

        private static byte[] Read(FileStream stream, long offset, int count)
        {
            var buffer = new byte[count];
            stream.Position = offset;
            var done = 0;
            while (done < count)
            {
                var read = stream.Read(buffer, done, count - done);
                if (read <= 0)
                    return null;
                done += read;
            }
            return buffer;
        }

        private static bool Identity(FileStream stream, out uint volume, out ulong index)
        {
            volume = 0;
            index = 0;
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out var information))
                return false;
            volume = information.VolumeSerialNumber;
            index = ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow;
            return true;
        }

        // BY_HANDLE_FILE_INFORMATION: its FILETIMEs are two 32-bit halves each, so nothing is padded and the native layout is 52 bytes.
        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public FileTime CreationTime;
            public FileTime LastAccessTime;
            public FileTime LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);
    }

    /// <summary>
    /// Folder work on the editor's own object folders that never goes through a directory junction or symbolic link (ADR 106, addendum of
    /// 19 December 2026): a folder counts as the editor's only when this call made it, listing goes into no link, and deleting takes a
    /// link away by itself, never what it leads to.
    /// </summary>
    public static class OmsiFolderTree
    {
        private const int ErrorAlreadyExists = 183;

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        /// <summary>
        /// Makes <paramref name="folder"/> when nothing of that name is there yet. True when this call made it; false when a folder or a
        /// file of that name was there already (made by another editor window, by hand or by another program). Its parent must exist.
        /// On Windows the check and the making are one step of the file system (CreateDirectoryW), so two programs can never both get
        /// true for the same name; on other systems they are two steps. Any other failure throws.
        /// </summary>
        public static bool TryCreateNew(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("A folder is required.", nameof(folder));
            var full = Path.GetFullPath(folder);
            if (IsWindows)
            {
                if (CreateDirectory(full, IntPtr.Zero))
                    return true;
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorAlreadyExists)
                    return false;
                throw new IOException("The folder " + full + " could not be made: " + new Win32Exception(error).Message);
            }
            if (Directory.Exists(full) || File.Exists(full))
                return false;
            Directory.CreateDirectory(full);
            return true;
        }

        /// <summary>True when the file or folder is a reparse point: a directory junction, a symbolic link or the like.</summary>
        public static bool IsLink(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        /// <summary>
        /// The files below <paramref name="folder"/>, without going into a folder that is a junction or symbolic link and without files
        /// that are links themselves; none when <paramref name="folder"/> is a link.
        /// </summary>
        public static IEnumerable<string> EnumerateFiles(string folder)
        {
            if (IsLink(folder))
                yield break;
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(folder));
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                // The attributes come with the listing, so telling links apart costs no further call per entry.
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    if (entry is DirectoryInfo child)
                        pending.Push(child);
                    else
                        yield return entry.FullName;
                }
            }
        }

        /// <summary>
        /// Deletes <paramref name="folder"/> with everything in it, never going through a junction or symbolic link: such a link, also
        /// <paramref name="folder"/> itself, is taken away by itself and what it leads to stays as it is. Nothing when it is not there.
        /// Read-only files are not made writable (a hard link shares its attributes with the file's other names), so they make it throw.
        /// </summary>
        public static void Delete(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("A folder is required.", nameof(folder));
            var directory = new DirectoryInfo(Path.GetFullPath(folder));
            // Exists asks for the entry itself, so a junction whose target is gone is still found and taken away.
            if (!directory.Exists)
                return;
            DeleteEntry(directory);
        }

        private static void DeleteEntry(DirectoryInfo directory)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                RemoveLink(directory.FullName);
                return;
            }
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo child)
                    DeleteEntry(child);
                else
                    // A file that is a symbolic link loses only its link: deleting a file never deletes what a link leads to.
                    File.Delete(entry.FullName);
            }
            Directory.Delete(directory.FullName, false);
        }

        /// <summary>Takes a folder link away by itself: RemoveDirectoryW removes a junction or symbolic link, never its target.</summary>
        private static void RemoveLink(string link)
        {
            if (!IsWindows)
            {
                Directory.Delete(link, false);
                return;
            }
            if (!RemoveDirectory(link))
                throw new IOException("The link " + link + " could not be removed: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateDirectory(string pathName, IntPtr securityAttributes);

        [DllImport("kernel32.dll", EntryPoint = "RemoveDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveDirectory(string pathName);
    }
}
