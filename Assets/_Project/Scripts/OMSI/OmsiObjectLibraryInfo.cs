using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// The scenery objects of an OMSI installation for the object library: every <c>.sco</c> below
    /// <c>Sceneryobjects</c> relative to the installation and sorted, the groups each one lists, where the files come
    /// from and the tab of the object menu each belongs to. Scanning reads every object file once, so it belongs on a worker thread.
    /// </summary>
    public sealed class OmsiInstallationCatalog
    {
        private OmsiInstallationCatalog()
        {
        }

        public List<string> Objects { get; private set; } = new List<string>();

        /// <summary>The spline profiles (.sli) below <c>Splines</c>, relative to the installation, for building roads.</summary>
        public List<string> SplineProfiles { get; } = new List<string>();

        /// <summary>The <c>[groups]</c> of each object that lists any, by object path.</summary>
        public Dictionary<string, List<string>> Groups { get; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The tab of the object menu each object belongs to (ADR 030).</summary>
        public Dictionary<string, OmsiObjectCategory> Categories { get; } = new Dictionary<string, OmsiObjectCategory>(StringComparer.OrdinalIgnoreCase);

        public OmsiContentOrigins Origins { get; private set; }

        /// <summary>How many object files the listing read, and how long it took, for the player log.</summary>
        public int FilesRead { get; private set; }

        public double Milliseconds { get; private set; }

        /// <summary>True when the listing read only the editor's own folders again and took the rest from the listing before.</summary>
        public bool IsRefresh { get; private set; }

        /// <summary>The folders left out of the listing (ADR 084), as <c>Sceneryobjects\Name</c> or <c>Splines\Name</c>.</summary>
        public HashSet<string> ExcludedFolders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The length and time of last change of each object file in the editor's own folder, as read: a refresh reads only the files that differ.
        private readonly Dictionary<string, KeyValuePair<long, long>> editorStamps = new Dictionary<string, KeyValuePair<long, long>>(StringComparer.OrdinalIgnoreCase);

        private static readonly string EditorObjects = OmsiContentFolders.SceneryObjectsFolder + "\\" + OmsiContentFolders.EditorFolder + "\\";
        private static readonly string EditorProfiles = OmsiContentFolders.SplinesFolder + "\\" + OmsiContentFolders.EditorFolder + "\\";

        /// <summary>
        /// Lists and reads the objects of an installation; unreadable object files simply have no groups. Folders left out
        /// (<see cref="OmsiContentFolders"/>) are not entered.
        /// </summary>
        public static OmsiInstallationCatalog Scan(string installationRoot, IEnumerable<string> steamRoots, ICollection<string> excludedFolders = null)
        {
            var watch = Stopwatch.StartNew();
            var catalog = new OmsiInstallationCatalog();
            if (excludedFolders != null)
                foreach (var excluded in excludedFolders)
                {
                    var normal = OmsiContentFolders.Normalize(excluded);
                    if (normal != null)
                        catalog.ExcludedFolders.Add(normal);
                }
            foreach (var path in OmsiContentFolders.EnumerateFiles(installationRoot, OmsiContentFolders.SceneryObjectsFolder, "*.sco", catalog.ExcludedFolders))
            {
                var relative = Relative(installationRoot, path);
                catalog.Objects.Add(relative);
                if (relative.StartsWith(EditorObjects, StringComparison.OrdinalIgnoreCase))
                    catalog.editorStamps[relative] = Stamp(path);
                catalog.ReadObject(path, relative);
            }
            catalog.Objects.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var path in OmsiContentFolders.EnumerateFiles(installationRoot, OmsiContentFolders.SplinesFolder, "*.sli", catalog.ExcludedFolders))
                catalog.SplineProfiles.Add(Relative(installationRoot, path));
            catalog.SplineProfiles.Sort(StringComparer.OrdinalIgnoreCase);
            catalog.Origins = OmsiContentOrigins.ForInstallation(installationRoot, steamRoots);
            catalog.Milliseconds = watch.Elapsed.TotalMilliseconds;
            return catalog;
        }

        /// <summary>
        /// The listing after the editor made or removed objects or road types: what lies in the editor's own folders
        /// (<c>Sceneryobjects\Mapforge</c>, <c>Splines\Mapforge</c>) is listed again and only its object files that are new or changed are
        /// read; everything else, the origins included, is taken from <paramref name="previous"/>. Lists the whole installation as
        /// <see cref="Scan"/> does when there is no listing before or other folders are left out now.
        /// </summary>
        public static OmsiInstallationCatalog Refresh(OmsiInstallationCatalog previous, string installationRoot, IEnumerable<string> steamRoots,
            ICollection<string> excludedFolders = null)
        {
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (excludedFolders != null)
                foreach (var folder in excludedFolders)
                {
                    var normal = OmsiContentFolders.Normalize(folder);
                    if (normal != null)
                        excluded.Add(normal);
                }
            if (previous == null || previous.Origins == null || !previous.ExcludedFolders.SetEquals(excluded))
                return Scan(installationRoot, steamRoots, excluded);

            var watch = Stopwatch.StartNew();
            var catalog = new OmsiInstallationCatalog { Origins = previous.Origins, IsRefresh = true };
            catalog.ExcludedFolders.UnionWith(excluded);
            foreach (var relative in previous.Objects)
                if (!relative.StartsWith(EditorObjects, StringComparison.OrdinalIgnoreCase))
                {
                    catalog.Objects.Add(relative);
                    catalog.CopyObject(previous, relative);
                }
            foreach (var path in OmsiContentFolders.EnumerateEditorFiles(installationRoot, OmsiContentFolders.SceneryObjectsFolder, "*.sco", excluded))
            {
                var relative = Relative(installationRoot, path);
                catalog.Objects.Add(relative);
                var stamp = Stamp(path);
                catalog.editorStamps[relative] = stamp;
                // A made object is never overwritten (ADR 026); a folder name freed by deleting can be taken again, so the stamp decides.
                if (previous.editorStamps.TryGetValue(relative, out var known) && known.Equals(stamp) && previous.Categories.ContainsKey(relative))
                    catalog.CopyObject(previous, relative);
                else
                    catalog.ReadObject(path, relative);
            }
            catalog.Objects.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var relative in previous.SplineProfiles)
                if (!relative.StartsWith(EditorProfiles, StringComparison.OrdinalIgnoreCase))
                    catalog.SplineProfiles.Add(relative);
            foreach (var path in OmsiContentFolders.EnumerateEditorFiles(installationRoot, OmsiContentFolders.SplinesFolder, "*.sli", excluded))
                catalog.SplineProfiles.Add(Relative(installationRoot, path));
            catalog.SplineProfiles.Sort(StringComparer.OrdinalIgnoreCase);
            catalog.Milliseconds = watch.Elapsed.TotalMilliseconds;
            return catalog;
        }

        private void ReadObject(string path, string relative)
        {
            try
            {
                FilesRead++;
                var bytes = File.ReadAllBytes(path);
                var groups = OmsiSceneryObjectGroups.Read(bytes);
                if (groups.Count > 0)
                    Groups[relative] = groups;
                OmsiObjectCategories.ReadMarks(OmsiTextFile.Decode(bytes), out var isTree, out var hasSplineHelper);
                Categories[relative] = OmsiObjectCategories.Of(relative, groups, isTree, hasSplineHelper);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // The object stays in the library without groups, in the tab its folder suggests.
                Categories[relative] = OmsiObjectCategories.Of(relative, null, false, false);
            }
        }

        private void CopyObject(OmsiInstallationCatalog previous, string relative)
        {
            if (previous.Groups.TryGetValue(relative, out var groups))
                Groups[relative] = groups;
            if (previous.Categories.TryGetValue(relative, out var category))
                Categories[relative] = category;
        }

        private static string Relative(string installationRoot, string path)
        {
            return path.Substring(installationRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static KeyValuePair<long, long> Stamp(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return new KeyValuePair<long, long>(file.Length, file.LastWriteTimeUtc.Ticks);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                return new KeyValuePair<long, long>(-1, -1);
            }
        }

        /// <summary>A catalog without objects, for an installation that could not be listed.</summary>
        public static OmsiInstallationCatalog Empty(string reason)
        {
            return new OmsiInstallationCatalog
            {
                Origins = OmsiContentOrigins.FoldersOnly(reason)
            };
        }
    }

    /// <summary>
    /// The groups a scenery object lists in its <c>[groups]</c> section, such as <c>Buildings</c>, <c>Residential</c> and
    /// <c>Row House</c>. An object belongs to each of them; authors keep them in their own way, so they complement the
    /// folders rather than replace them.
    /// </summary>
    public static class OmsiSceneryObjectGroups
    {
        /// <summary>Reads the groups of a <c>.sco</c> file; an object without <c>[groups]</c> has none.</summary>
        public static List<string> Read(byte[] bytes)
        {
            var groups = new List<string>();
            var lines = OmsiTextFile.Decode(bytes).Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                if (!string.Equals(lines[index].Trim(), "[groups]", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (index + 1 >= lines.Length || !int.TryParse(lines[index + 1].Trim(), out var count) || count < 0)
                    continue;
                for (var offset = 0; offset < count && index + 2 + offset < lines.Length; offset++)
                {
                    var name = lines[index + 2 + offset].Trim();
                    if (name.Length == 0 || name.StartsWith("[", StringComparison.Ordinal))
                        break;
                    if (!groups.Exists(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
                        groups.Add(name);
                }
            }
            return groups;
        }
    }
}
