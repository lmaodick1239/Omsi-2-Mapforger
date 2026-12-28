using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// The texts of files a step holds, such as tile files before and after: the bytes are taken when the step is asked and decoded only
    /// while the texts are read, which may be on another thread.
    /// </summary>
    public sealed class OmsiStateTexts : IEnumerable<string>
    {
        // "mapforge" in lower case; every name of a made folder holds it (Sceneryobjects\Mapforge\...).
        private static readonly byte[] Word = { (byte)'m', (byte)'a', (byte)'p', (byte)'f', (byte)'o', (byte)'r', (byte)'g', (byte)'e' };
        private static readonly int[] Shifts = WordShifts();

        private readonly List<byte[]> states;

        internal OmsiStateTexts(List<byte[]> states)
        {
            this.states = states ?? throw new ArgumentNullException(nameof(states));
        }

        public IEnumerator<string> GetEnumerator()
        {
            foreach (var bytes in states)
                yield return OmsiTextFile.Decode(bytes);
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        /// <summary>
        /// The texts of <paramref name="parts"/> one after another, for <see cref="OmsiMadeObjects.MarkUsed"/> and the scan's keep list. Of
        /// the states of <see cref="OmsiStateTexts"/> parts each array is read once, however many steps hold it, and a state is decoded only
        /// when it may name a made object: it holds "mapforge" in any case (<see cref="MayNameMadeObject"/>), as every name of a made
        /// folder does. Other parts are passed on as they are.
        /// </summary>
        public static IEnumerable<string> NamingMadeObjects(IEnumerable<IEnumerable<string>> parts)
        {
            if (parts == null)
                yield break;
            var seen = new HashSet<byte[]>(SameArray.Instance);
            foreach (var part in parts)
            {
                if (part == null)
                    continue;
                if (!(part is OmsiStateTexts texts))
                {
                    foreach (var text in part)
                        yield return text;
                    continue;
                }
                foreach (var bytes in texts.states)
                    if (seen.Add(bytes) && MayNameMadeObject(bytes))
                        yield return OmsiTextFile.Decode(bytes);
            }
        }

        /// <summary>
        /// Whether the text <see cref="OmsiTextFile.Decode(byte[])"/> makes of <paramref name="bytes"/> may hold "mapforge" in any case.
        /// UTF-8, with or without its byte order mark, and Windows-1252 write every ASCII character as the same single byte and no other
        /// character with such a byte, so the text holds the word only when the bytes do. UTF-16 (byte order mark FF FE or FE FF, as the OMSI
        /// editor writes maps) is searched by its code units after the mark the same way: an ASCII character is the one code unit of its value.
        /// </summary>
        internal static bool MayNameMadeObject(byte[] bytes)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Holds(bytes, 2, 2, true);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Holds(bytes, 2, 2, false);
            return Holds(bytes, 0, 1, true);
        }

        // Horspool's search for the word, its letters in either case, among the code units from start; the letters all differ, so it mostly
        // moves on by eight units. A unit above 0xFF is no ASCII letter.
        private static bool Holds(byte[] bytes, int start, int width, bool littleEndian)
        {
            var count = (bytes.Length - start) / width;
            var last = Word.Length - 1;
            var index = last;
            while (index < count)
            {
                var offset = 0;
                while (offset <= last && (Unit(bytes, start, width, littleEndian, index - offset) | 0x20) == Word[last - offset])
                    offset++;
                if (offset > last)
                    return true;
                var unit = Unit(bytes, start, width, littleEndian, index);
                index += unit < Shifts.Length ? Shifts[unit] : Word.Length;
            }
            return false;
        }

        private static int Unit(byte[] bytes, int start, int width, bool littleEndian, int position)
        {
            var at = start + position * width;
            if (width == 1)
                return bytes[at];
            return littleEndian ? bytes[at] | (bytes[at + 1] << 8) : (bytes[at] << 8) | bytes[at + 1];
        }

        private static int[] WordShifts()
        {
            var shifts = new int[256];
            for (var value = 0; value < shifts.Length; value++)
                shifts[value] = Word.Length;
            for (var position = 0; position < Word.Length - 1; position++)
            {
                var shift = Word.Length - 1 - position;
                shifts[Word[position]] = shift;
                shifts[Word[position] & ~0x20] = shift;
            }
            return shifts;
        }

        private sealed class SameArray : IEqualityComparer<byte[]>
        {
            public static readonly SameArray Instance = new SameArray();

            public bool Equals(byte[] first, byte[] second)
            {
                return ReferenceEquals(first, second);
            }

            public int GetHashCode(byte[] bytes)
            {
                return RuntimeHelpers.GetHashCode(bytes);
            }
        }
    }

    /// <summary>An object folder the editor made under Sceneryobjects\Mapforge\&lt;project&gt; (ADR 026).</summary>
    public sealed class OmsiMadeObject
    {
        /// <summary>The folder, as a full path.</summary>
        public string FolderPath { get; internal set; }

        public string Name => Path.GetFileName(FolderPath);

        public long Bytes { get; internal set; }

        /// <summary>
        /// What deleting the folder gives back on the disk, set by <see cref="OmsiMadeObjects.MeasureFreedBytes"/>: less than
        /// <see cref="Bytes"/> when a file has another name (hard link) that stays, and a file shared by several unused folders counts once.
        /// </summary>
        public long FreedBytes { get; internal set; }

        /// <summary>A map file or other place that still names the object, or null when nothing does.</summary>
        public string UsedBy { get; internal set; }

        public bool Used => UsedBy != null;
    }

    /// <summary>The objects made for one project and whether anything still names them.</summary>
    public sealed class OmsiMadeObjectScan
    {
        /// <summary>Sceneryobjects\Mapforge\&lt;project&gt; of the installation, as a full path.</summary>
        public string ProjectFolder { get; internal set; }

        public List<OmsiMadeObject> Objects { get; } = new List<OmsiMadeObject>();

        /// <summary>How many map files were read.</summary>
        public int ScannedFiles { get; internal set; }

        /// <summary>
        /// The tile file that could not be read, with the reason, when one could not: every folder then counts as used, as it may name
        /// any of them. Null when every file was read.
        /// </summary>
        public string Unreadable { get; internal set; }

        public List<OmsiMadeObject> Unused => Objects.FindAll(item => !item.Used);

        /// <summary>What deleting all unused folders gives back; see <see cref="OmsiMadeObject.FreedBytes"/>.</summary>
        public long UnusedFreedBytes
        {
            get
            {
                var bytes = 0L;
                foreach (var item in Unused)
                    bytes += item.FreedBytes;
                return bytes;
            }
        }

        public long UnusedBytes
        {
            get
            {
                var bytes = 0L;
                foreach (var item in Unused)
                    bytes += item.Bytes;
                return bytes;
            }
        }
    }

    /// <summary>
    /// The offer to delete old versions of made objects after an export (ADR 036, addendum of 15 December 2026): the unused folders and
    /// what deleting them gives back. Preparing it deletes nothing; <see cref="Delete"/> is the only way to delete and the shell calls it
    /// only after the person pressed Delete.
    /// </summary>
    public sealed class OmsiMadeObjectCleanup
    {
        private OmsiMadeObjectCleanup(OmsiMadeObjectScan scan)
        {
            Scan = scan;
        }

        public OmsiMadeObjectScan Scan { get; }

        /// <summary>Whether <see cref="Delete"/> ran; an offer deletes at most once.</summary>
        public bool Done { get; private set; }

        /// <summary>
        /// Looks for unused folders of the project, reading every map of the installation. Null when nothing is unused or the folder is
        /// not there. Nothing named by a map, by <paramref name="keep"/> or by <paramref name="extraMapFolders"/> counts as unused.
        /// </summary>
        public static OmsiMadeObjectCleanup Prepare(string installationRoot, string projectName, string workspaceFolder, IEnumerable<string> keep,
            IEnumerable<string> extraMapFolders)
        {
            return Prepare(installationRoot, projectName, workspaceFolder, keep, extraMapFolders, out _);
        }

        /// <summary>
        /// As <see cref="Prepare(string, string, string, IEnumerable{string}, IEnumerable{string})"/>; <paramref name="scan"/> is the scan
        /// also when nothing is offered, so the caller can tell why, such as a tile file that could not be read
        /// (<see cref="OmsiMadeObjectScan.Unreadable"/>).
        /// </summary>
        public static OmsiMadeObjectCleanup Prepare(string installationRoot, string projectName, string workspaceFolder, IEnumerable<string> keep,
            IEnumerable<string> extraMapFolders, out OmsiMadeObjectScan scan)
        {
            scan = OmsiMadeObjects.Find(installationRoot, projectName, workspaceFolder, keep ?? new string[0], extraMapFolders);
            if (scan.Unused.Count == 0)
                return null;
            OmsiMadeObjects.MeasureFreedBytes(scan);
            return new OmsiMadeObjectCleanup(scan);
        }

        /// <summary>
        /// Takes the folders that <paramref name="keep"/> names out of the offer, by the same rule as the scan, and works out again what
        /// deleting the rest gives back. The shell calls it with what the session holds when Delete is pressed, as steps done while the
        /// scan ran may name a folder again. Returns the names of the folders taken out.
        /// </summary>
        public List<string> KeepAlso(IEnumerable<string> keep)
        {
            if (Done)
                throw new InvalidOperationException("This offer was carried out already.");
            var kept = OmsiMadeObjects.MarkUsed(Scan, keep, "the open project's undo history, placement or map when Delete was pressed");
            if (kept.Count > 0)
                OmsiMadeObjects.MeasureFreedBytes(Scan);
            return kept;
        }

        /// <summary>Deletes the unused folders; the names of those deleted. Problems are named in <paramref name="problems"/>.</summary>
        public List<string> Delete(List<string> problems)
        {
            if (Done)
                throw new InvalidOperationException("This offer was carried out already.");
            Done = true;
            return OmsiMadeObjects.DeleteUnused(Scan, problems);
        }
    }

    /// <summary>
    /// Finds and deletes objects the editor made for a project that no map names any more, such as junctions made again
    /// after an arm turned (ADR 035): those stay behind, as undo needs them and made files are never overwritten (ADR 026).
    /// An object counts as used while a tile file of any map of the installation names it, with exports and chrono
    /// variants, or one in the project's workspace, or something the session still holds, such as its undo history.
    /// </summary>
    public static class OmsiMadeObjects
    {
        /// <param name="workspaceFolder">The project's folder of edited map files, or null.</param>
        /// <param name="keep">
        /// Object files the session still needs, relative to the installation, or texts naming them, such as tile files an
        /// undo would bring back.
        /// </param>
        /// <param name="extraMapFolders">
        /// Further folders to read tile files from, such as the folder an export was just written to when it lies outside the
        /// installation's <c>maps</c> folder, or the workspaces of the project's other files.
        /// </param>
        public static OmsiMadeObjectScan Find(string installationRoot, string projectName, string workspaceFolder, IEnumerable<string> keep,
            IEnumerable<string> extraMapFolders = null)
        {
            if (string.IsNullOrWhiteSpace(installationRoot))
                throw new ArgumentException("The OMSI installation folder is required.", nameof(installationRoot));
            var root = Path.GetFullPath(installationRoot);
            var project = OmsiGeneratedObjectStore.SafeName(projectName, "Project");
            var scan = new OmsiMadeObjectScan { ProjectFolder = Path.Combine(root, OmsiGeneratedObjectStore.Folder, project) };
            if (!Directory.Exists(scan.ProjectFolder))
                return scan;

            foreach (var folder in Directory.GetDirectories(scan.ProjectFolder))
            {
                // The editor never makes a junction or symbolic link: such a folder is not its own and is neither listed nor deleted.
                if (OmsiFolderTree.IsLink(folder))
                    continue;
                scan.Objects.Add(new OmsiMadeObject { FolderPath = folder, Bytes = SizeOf(folder) });
            }
            var marks = Marks(scan);
            MarkKept(marks, keep, "the open project's undo history or placement");

            var folders = new List<string> { Path.Combine(root, "maps") };
            if (!string.IsNullOrWhiteSpace(workspaceFolder))
                folders.Add(workspaceFolder);
            if (extraMapFolders != null)
                foreach (var extra in extraMapFolders)
                    if (!string.IsNullOrWhiteSpace(extra) && !folders.Exists(known => string.Equals(Path.GetFullPath(known), Path.GetFullPath(extra), StringComparison.OrdinalIgnoreCase)))
                        folders.Add(extra);
            foreach (var folder in folders)
            {
                if (!Directory.Exists(folder))
                    continue;
                // Map folders are read through junctions and links on purpose: a map kept elsewhere still names objects, and reading
                // more can only keep a folder, never delete one.
                foreach (var file in Directory.EnumerateFiles(folder, "*.map", SearchOption.AllDirectories))
                {
                    if (scan.Objects.TrueForAll(item => item.Used))
                        return scan;
                    string text;
                    try
                    {
                        text = OmsiTextFile.Decode(File.ReadAllBytes(file));
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                    {
                        // A file that cannot be read may name anything: nothing counts as unused then.
                        foreach (var item in scan.Objects)
                            item.UsedBy = item.UsedBy ?? "possibly " + file + ", which could not be read";
                        scan.Unreadable = file + " (" + exception.Message + ")";
                        return scan;
                    }
                    scan.ScannedFiles++;
                    if (text.IndexOf("mapforge", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var named = Mark(text);
                    foreach (var pair in marks)
                        if (pair.Key.UsedBy == null && named.IndexOf(pair.Value, StringComparison.Ordinal) >= 0)
                            pair.Key.UsedBy = file;
                }
            }
            return scan;
        }

        /// <summary>
        /// Deletes the unused folders of a scan, only ever inside its project folder and never through a junction or symbolic link
        /// (<see cref="OmsiFolderTree.Delete"/>). Returns the names of those deleted; folders that could not be deleted are named in
        /// <paramref name="problems"/>.
        /// </summary>
        public static List<string> DeleteUnused(OmsiMadeObjectScan scan, List<string> problems)
        {
            if (scan == null)
                throw new ArgumentNullException(nameof(scan));
            var deleted = new List<string>();
            var inside = Path.GetFullPath(scan.ProjectFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var item in scan.Unused)
            {
                var folder = Path.GetFullPath(item.FolderPath);
                if (!folder.StartsWith(inside, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(folder + " lies outside " + scan.ProjectFolder + ".");
                // Its path may still be in a cache of the editor: the name is never given to a new object again while it runs.
                OmsiGeneratedObjectStore.NoteUsedFolder(folder);
                try
                {
                    // A junction or symbolic link below the folder loses only the link; what it leads to stays.
                    OmsiFolderTree.Delete(folder);
                    deleted.Add(item.Name);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    problems?.Add(item.Name + ": " + exception.Message);
                }
            }
            return deleted;
        }

        /// <summary>
        /// Works out what deleting each unused folder gives back. Textures of a version made again are hard links of the former version
        /// (ADR 106): a file counts as freed only when every name it has lies in an unused folder, and once however many unused folders
        /// name it. Where the identity of a file cannot be read, the file counts as one name, so the sum may be too high: it is an upper
        /// bound ("up to").
        /// </summary>
        public static void MeasureFreedBytes(OmsiMadeObjectScan scan)
        {
            if (scan == null)
                throw new ArgumentNullException(nameof(scan));
            var unusedNames = new Dictionary<string, int>(StringComparer.Ordinal);
            var keptNames = new HashSet<string>(StringComparer.Ordinal);
            var perFile = new List<(OmsiMadeObject Item, long Length, string Identity, int Links)>();
            foreach (var item in scan.Objects)
            {
                foreach (var file in OmsiFolderTree.EnumerateFiles(item.FolderPath))
                {
                    var length = new FileInfo(file).Length;
                    if (!OmsiHardLinks.TryGetIdentity(file, out var identity, out var links))
                    {
                        identity = null;
                        links = 1;
                    }
                    if (item.Used)
                    {
                        if (identity != null)
                            keptNames.Add(identity);
                        continue;
                    }
                    perFile.Add((item, length, identity, links));
                    if (identity != null)
                        unusedNames[identity] = (unusedNames.TryGetValue(identity, out var seen) ? seen : 0) + 1;
                }
                item.FreedBytes = 0;
            }
            var counted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (item, length, identity, links) in perFile)
            {
                if (identity == null)
                {
                    item.FreedBytes += length;
                    continue;
                }
                // Another name in a kept folder or anywhere else stays, so the data stays; a name already counted is counted once.
                if (keptNames.Contains(identity) || unusedNames[identity] < links || !counted.Add(identity))
                    continue;
                item.FreedBytes += length;
            }
        }

        /// <summary>
        /// Counts the folders of a scan that <paramref name="keep"/> names as used, by the same rule as <see cref="Find"/>, so an offer can
        /// be checked again against what the session holds just before deleting. Returns the names of the folders that were unused before.
        /// </summary>
        /// <param name="keep">Object files relative to the installation, or texts naming them, such as tile files an undo would bring back.</param>
        /// <param name="usedBy">What names them, for <see cref="OmsiMadeObject.UsedBy"/>.</param>
        public static List<string> MarkUsed(OmsiMadeObjectScan scan, IEnumerable<string> keep, string usedBy)
        {
            if (scan == null)
                throw new ArgumentNullException(nameof(scan));
            var unused = scan.Unused;
            MarkKept(Marks(scan), keep, usedBy);
            var kept = new List<string>();
            foreach (var item in unused)
                if (item.Used)
                    kept.Add(item.Name);
            return kept;
        }

        /// <summary>How a tile file names a file in each folder of a scan: its path from the installation, any case, either slash.</summary>
        private static Dictionary<OmsiMadeObject, string> Marks(OmsiMadeObjectScan scan)
        {
            var project = Path.GetFileName(scan.ProjectFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var marks = new Dictionary<OmsiMadeObject, string>();
            foreach (var item in scan.Objects)
                marks[item] = Mark(OmsiGeneratedObjectStore.Folder + "\\" + project + "\\" + item.Name + "\\");
            return marks;
        }

        private static void MarkKept(Dictionary<OmsiMadeObject, string> marks, IEnumerable<string> keep, string usedBy)
        {
            if (keep == null)
                return;
            foreach (var path in keep)
            {
                if (marks.Count == 0 || AllUsed(marks))
                    return;
                // Every name of a made folder holds "Mapforge"; a text without it, such as a tile file of plain objects, names none.
                if (string.IsNullOrEmpty(path) || path.IndexOf("mapforge", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                var kept = Mark(path);
                foreach (var pair in marks)
                    if (pair.Key.UsedBy == null && kept.IndexOf(pair.Value, StringComparison.Ordinal) >= 0)
                        pair.Key.UsedBy = usedBy;
            }
        }

        private static bool AllUsed(Dictionary<OmsiMadeObject, string> marks)
        {
            foreach (var item in marks.Keys)
                if (!item.Used)
                    return false;
            return true;
        }

        private static string Mark(string text)
        {
            return text.Replace('/', '\\').ToLowerInvariant();
        }

        /// <summary>The bytes of the folder's files, going into no junction or symbolic link, as deleting it gives back no more.</summary>
        private static long SizeOf(string folder)
        {
            var bytes = 0L;
            foreach (var file in OmsiFolderTree.EnumerateFiles(folder))
                bytes += new FileInfo(file).Length;
            return bytes;
        }
    }
}
