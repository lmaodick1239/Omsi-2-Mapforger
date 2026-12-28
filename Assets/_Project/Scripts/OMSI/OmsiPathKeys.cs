using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// How the [path]s of an object made again relate to its paths before (ADR 106, M1 step 6): the new order of the stable keys and,
    /// for each old path index, its new index or -1 when the path is gone.
    /// </summary>
    public sealed class OmsiPathKeyMapping
    {
        private readonly int[] newIndexOfOld;
        private Dictionary<string, int> placeOfKey;

        internal OmsiPathKeyMapping(List<string> oldKeys, List<string> keys)
        {
            OldKeys = oldKeys;
            Keys = keys;
            var places = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var index = 0; index < keys.Count; index++)
                places[keys[index]] = index;
            newIndexOfOld = new int[oldKeys.Count];
            var oldSet = new HashSet<string>(oldKeys, StringComparer.Ordinal);
            for (var index = 0; index < oldKeys.Count; index++)
            {
                newIndexOfOld[index] = places.TryGetValue(oldKeys[index], out var place) ? place : -1;
                if (newIndexOfOld[index] < 0)
                    Removed.Add(oldKeys[index]);
            }
            foreach (var key in keys)
                if (!oldSet.Contains(key))
                    Added.Add(key);
        }

        /// <summary>The keys the paths had, in their old order (position = old path index).</summary>
        public IReadOnlyList<string> OldKeys { get; }

        /// <summary>The keys in the new order (position = new path index).</summary>
        public IReadOnlyList<string> Keys { get; }

        /// <summary>Old keys without a path now.</summary>
        public List<string> Removed { get; } = new List<string>();

        /// <summary>New keys, appended after the kept ones.</summary>
        public List<string> Added { get; } = new List<string>();

        /// <summary>True when every old path keeps its index.</summary>
        public bool KeepsIndices
        {
            get
            {
                for (var index = 0; index < newIndexOfOld.Length; index++)
                    if (newIndexOfOld[index] != index)
                        return false;
                return true;
            }
        }

        /// <summary>The new index of the path that had <paramref name="oldIndex"/>; -1 when it is gone or the index was never a path.</summary>
        public int NewIndexOf(int oldIndex)
        {
            return oldIndex >= 0 && oldIndex < newIndexOfOld.Length ? newIndexOfOld[oldIndex] : -1;
        }

        /// <summary>
        /// For a path that is gone: the path that now carries its stretch, looked for in this order so a rule stays on its own way:
        /// <list type="number">
        /// <item>a piece of a crossing's cut (<c>key.c1</c>) whose path is whole again: the whole path <c>key</c>;</item>
        /// <item>a whole path that is cut now: its first piece <c>key.c0</c>;</item>
        /// <item>a piece of a cut that is cut into fewer pieces now: the first piece of its path, <c>key.c0</c> (a piece whose number is still
        /// there keeps its key and is never looked for here);</item>
        /// <item>else the first path of the same lane (the key without its last part number, <c>node.arm.lane.</c>; for a piece of a cut that of
        /// the cut path, so a piece whose path is gone with all its pieces finds the lane's other parts), preferring paths that are new, in the
        /// order they were made (the direction of travel).</item>
        /// </list>
        /// -1 when no path of that lane is left.
        /// </summary>
        public int SameLaneIndexOf(int oldIndex)
        {
            if (oldIndex < 0 || oldIndex >= OldKeys.Count)
                return -1;
            var old = OldKeys[oldIndex];
            var piece = OmsiPathKeys.CrossingPieceOf(old, out var whole);
            if (piece >= 0 && TryPlace(whole, out var place))
                return place;
            if (TryPlace(OmsiPathKeys.CrossingPart(old, 0), out place))
                return place;
            if (piece >= 0 && TryPlace(OmsiPathKeys.CrossingPart(whole, 0), out place))
                return place;
            // The lane: for a piece of a cut, that of the cut path, so a piece whose path is gone with all its pieces finds the lane's other parts.
            var lanePart = whole ?? old;
            var dot = lanePart.LastIndexOf('.');
            if (dot <= 0)
                return -1;
            var prefix = lanePart.Substring(0, dot + 1);
            var added = new HashSet<string>(Added, StringComparer.Ordinal);
            var first = -1;
            for (var index = 0; index < Keys.Count; index++)
            {
                if (!Keys[index].StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                if (added.Contains(Keys[index]))
                    return index;
                if (first < 0)
                    first = index;
            }
            return first;
        }

        private bool TryPlace(string key, out int place)
        {
            if (placeOfKey == null)
            {
                placeOfKey = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var index = 0; index < Keys.Count; index++)
                    placeOfKey[Keys[index]] = index;
            }
            return placeOfKey.TryGetValue(key, out place);
        }
    }

    /// <summary>The result of rewriting path indices in a file: the new bytes (null when nothing changed), warnings and blockers.</summary>
    public sealed class OmsiPathRemapResult
    {
        /// <summary>The rewritten file, or null when it did not change or a blocker stopped the change.</summary>
        public byte[] Bytes { get; internal set; }

        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Reasons the file cannot follow the new paths; with any, nothing is changed.</summary>
        public List<string> Blockers { get; } = new List<string>();

        /// <summary>How many records were changed or removed.</summary>
        public int Changed { get; internal set; }
    }

    /// <summary>
    /// Stable keys for the [path]s of a road piece (ADR 106, M1 step 6, design 4.2), the order that keeps old paths at their places, and the
    /// rewriting of the path indices that [rule]s, tracks (.ttr) and station links (StnLinks.cfg) name when the piece is made again
    /// (design 4.3). Pure logic: files go in as bytes or records and come out as new bytes; nothing given is changed and nothing is written here.
    /// <list type="bullet">
    /// <item>A lane of an arm: <c>node.arm.lane.part</c>, arm 0 the piece's start, 1 its end, 2 the mouth; the lane is the [path]'s place in
    /// the arm's profile; the part counts from the lane's start in fixed places.</item>
    /// <item>A turn from one arm's lane to another's: <c>node.arm.lane&gt;node.arm.lane.part</c>, the lane connection's key with nodes.</item>
    /// <item>A path cut where a crossing's surface bends (ADR 106, M1.9): its key and <c>.c</c> with the piece's number, <c>key.c0</c>, <c>key.c1</c> …
    /// (<see cref="CrossingPart"/>). <see cref="OmsiPathKeyMapping.SameLaneIndexOf"/> reads the pieces as parts of the cut path.</item>
    /// <item>Pedestrian paths start with <c>f</c>.</item>
    /// </list>
    /// </summary>
    public static class OmsiPathKeys
    {
        /// <summary>The prefix of a pedestrian path's key.</summary>
        public const string FootpathPrefix = "f";

        /// <summary>The arm of the piece's start (the main road before the piece).</summary>
        public const int StartArm = 0;

        /// <summary>The arm of the piece's end (the main road after the piece).</summary>
        public const int EndArm = 1;

        /// <summary>The first mouth's arm; later mouths get 3, 4 … so nothing is renumbered (M2).</summary>
        public const int MouthArm = 2;

        private static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Prefix(int kind)
        {
            return kind == 1 ? FootpathPrefix : string.Empty;
        }

        /// <summary>A part of a lane along an arm.</summary>
        public static string Lane(int kind, int node, int arm, int lane, int part)
        {
            return Prefix(kind) + Int(node) + "." + Int(arm) + "." + Int(lane) + "." + Int(part);
        }

        /// <summary>A part of the path from one arm's lane to another's.</summary>
        public static string Turn(int kind, int node, int fromArm, int fromLane, int toArm, int toLane, int part)
        {
            return Prefix(kind) + Int(node) + "." + Int(fromArm) + "." + Int(fromLane) + ">" + Int(node) + "." + Int(toArm) + "." + Int(toLane) + "." + Int(part);
        }

        /// <summary>
        /// The <paramref name="piece"/>-th piece (from 0) of the path <paramref name="key"/> where a crossing cuts it (ADR 106, M1.9):
        /// <c>key.c0</c>, <c>key.c1</c> … The cut path's own key is not made then, so a piece built before with that key counts as gone.
        /// </summary>
        public static string CrossingPart(string key, int piece)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("A path key is needed.", nameof(key));
            if (piece < 0)
                throw new ArgumentOutOfRangeException(nameof(piece), piece, "A piece is counted from 0.");
            return key + ".c" + Int(piece);
        }

        /// <summary>
        /// The piece number of a key made by <see cref="CrossingPart"/> and the cut path's key in <paramref name="whole"/>; -1 (and
        /// <paramref name="whole"/> null) for any other key.
        /// </summary>
        public static int CrossingPieceOf(string key, out string whole)
        {
            whole = null;
            if (string.IsNullOrEmpty(key))
                return -1;
            var at = key.LastIndexOf(".c", StringComparison.Ordinal);
            if (at <= 0 || at + 2 >= key.Length)
                return -1;
            for (var index = at + 2; index < key.Length; index++)
                if (key[index] < '0' || key[index] > '9')
                    return -1;
            if (!int.TryParse(key.Substring(at + 2), NumberStyles.None, CultureInfo.InvariantCulture, out var piece))
                return -1;
            whole = key.Substring(0, at);
            return piece;
        }

        /// <summary>
        /// The order of the paths made again: every key that was there before keeps its place among the kept ones (in the order of
        /// <paramref name="oldKeys"/>), new keys follow in the order they were made. Keys that are gone leave no gap, so the paths after them move
        /// up; the mapping says where each old index went.
        /// </summary>
        /// <param name="oldKeys">The keys as the piece's .sco had them (position = path index); empty for a new piece.</param>
        /// <param name="made">The keys of the paths made now, each once.</param>
        public static OmsiPathKeyMapping Order(IEnumerable<string> oldKeys, IEnumerable<string> made)
        {
            if (made == null)
                throw new ArgumentNullException(nameof(made));
            var madeList = new List<string>();
            var madeSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in made)
            {
                if (string.IsNullOrEmpty(key) || key.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0)
                    throw new ArgumentException("A path key must be a word without spaces: \"" + key + "\".", nameof(made));
                if (!madeSet.Add(key))
                    throw new ArgumentException("The path key " + key + " is made twice.", nameof(made));
                madeList.Add(key);
            }
            var oldList = new List<string>(oldKeys ?? new string[0]);
            var keys = new List<string>();
            var placed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in oldList)
                if (madeSet.Contains(key) && placed.Add(key))
                    keys.Add(key);
            foreach (var key in madeList)
                if (placed.Add(key))
                    keys.Add(key);
            return new OmsiPathKeyMapping(oldList, keys);
        }

        // ---- Rules ----

        private static readonly HashSet<string> FollowingSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "rule", "kill_rule", "varparent", "spline_terrain_align", "spline_terrain_align_2"
        };

        /// <summary>
        /// Rewrites the path index of every [rule] and [kill_rule] after <paramref name="element"/> in its tile file: a rule of a path that is
        /// still there gets its new index, a rule of a path that is gone (or of an index the piece never had) is removed with a warning.
        /// <para>Contract: <paramref name="tile"/> is not changed. The result carries the rewritten file as bytes (null when nothing changed or a
        /// blocker stopped it), so the caller can check every file first and then write them all through the workspace, or none. Other records
        /// stay byte for byte.</para>
        /// <para>When the piece before had no keys (<see cref="OmsiPathKeyMapping.OldKeys"/> empty) but its element has rules, nothing tells
        /// which path a rule meant, so that is a blocker rather than removing every rule.</para>
        /// </summary>
        /// <param name="tile">The tile file as read with <see cref="OmsiTileRecordLayouts.Instance"/>.</param>
        public static OmsiPathRemapResult RemapRules(OmsiRecordFile tile, OmsiRecord element, OmsiPathKeyMapping mapping)
        {
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (element == null)
                throw new ArgumentNullException(nameof(element));
            var at = tile.Records.IndexOf(element);
            if (at < 0)
                throw new ArgumentException("The element is not a record of the tile.", nameof(element));
            return RemapRules(tile.ToBytes(), at, mapping);
        }

        /// <summary>
        /// The same for a tile file as bytes, the element given by its place among the file's records (as <see cref="OmsiRecordFile.Records"/>
        /// lists them when read with <see cref="OmsiTileRecordLayouts.Instance"/>).
        /// </summary>
        public static OmsiPathRemapResult RemapRules(byte[] tileBytes, int elementRecord, OmsiPathKeyMapping mapping)
        {
            if (tileBytes == null)
                throw new ArgumentNullException(nameof(tileBytes));
            if (mapping == null)
                throw new ArgumentNullException(nameof(mapping));
            var tile = OmsiRecordFile.Parse(tileBytes, OmsiTileRecordLayouts.Instance);
            if (elementRecord < 0 || elementRecord >= tile.Records.Count)
                throw new ArgumentOutOfRangeException(nameof(elementRecord), elementRecord, "The tile has no such record.");
            var result = new OmsiPathRemapResult();
            var rules = new List<OmsiRecord>();
            for (var index = elementRecord + 1; index < tile.Records.Count && FollowingSections.Contains(tile.Records[index].Name); index++)
            {
                var record = tile.Records[index];
                if ((string.Equals(record.Name, "rule", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(record.Name, "kill_rule", StringComparison.OrdinalIgnoreCase)) && record.TryGetInt(0, out _))
                    rules.Add(record);
            }
            if (rules.Count > 0 && mapping.OldKeys.Count == 0)
            {
                result.Blockers.Add("The element has " + Int(rules.Count) + " rule(s), but its paths before have no keys, so it is not known which " +
                                    "path each rule belongs to now.");
                return result;
            }
            foreach (var record in rules)
            {
                record.TryGetInt(0, out var oldIndex);
                var newIndex = mapping.NewIndexOf(oldIndex);
                if (newIndex == oldIndex)
                    continue;
                var name = record.Fields.Count > 1 ? record.GetField(1) : "?";
                var kind = record.Name.Equals("kill_rule", StringComparison.OrdinalIgnoreCase) ? "kill rule " : "rule ";
                var oldKey = oldIndex >= 0 && oldIndex < mapping.OldKeys.Count ? mapping.OldKeys[oldIndex] : null;
                var sameLane = newIndex < 0 ? mapping.SameLaneIndexOf(oldIndex) : -1;
                if (sameLane >= 0)
                {
                    // The stretch the rule sat on is gone but its lane is not: the rule goes to the lane's first new stretch.
                    newIndex = sameLane;
                    result.Warnings.Add("The " + kind + name + " of path " + Int(oldIndex) + " (" + oldKey + ") is moved to path " + Int(newIndex) + " (" +
                                        mapping.Keys[newIndex] + "): the stretch it was on is gone, its lane is not.");
                    if (newIndex == oldIndex)
                        continue;
                }
                if (newIndex < 0)
                {
                    var key = oldKey;
                    result.Warnings.Add("The " + (record.Name.Equals("kill_rule", StringComparison.OrdinalIgnoreCase) ? "kill rule " : "rule ") + name + " of path " +
                                        Int(oldIndex) + (key != null ? " (" + key + ")" : string.Empty) + " is removed: the piece has no such path any more.");
                    tile.RemoveRecord(record);
                }
                else
                    ReplaceCore(record.Fields[0], Int(newIndex));
                result.Changed++;
            }
            if (result.Changed > 0)
                result.Bytes = tile.ToBytes();
            return result;
        }

        // ---- Timetables ----

        /// <summary>
        /// Rewrites the path indices a timetable file names for one element: the [track_entry]s of a track (.ttr) and the [stnlink_entry]s of
        /// StnLinks.cfg; other files come back unchanged. An entry on a path that is gone is a blocker, and then nothing changes, since the
        /// timetable would drive a path the piece no longer has. An entry on a kept path takes the path's new index and its new length
        /// (<paramref name="pathLengths"/>, the field after the tile-wide number in a track, after the tile index in a station link), written as
        /// OMSI writes numbers; a length within 0.1 mm stays as it was. The tile-wide number of a track entry moves with its path; with
        /// <paramref name="pathNumberBase"/> (the number of the element's first path in its tile, <see cref="OmsiTilePathNumbers"/>) the
        /// numbers of later elements in the same tile move by the change in the element's path count as well.
        /// </summary>
        /// <param name="tileIndex">The tile's place in the [map] list of global.cfg, as the entries name it.</param>
        /// <param name="pathLengths">The length of each new path (position = new path index), as many as <see cref="OmsiPathKeyMapping.Keys"/>.</param>
        public static OmsiPathRemapResult RemapTimetable(byte[] bytes, string fileName, int tileIndex, int elementId, OmsiPathKeyMapping mapping,
            IReadOnlyList<double> pathLengths, int? pathNumberBase = null)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            if (mapping == null)
                throw new ArgumentNullException(nameof(mapping));
            if (pathLengths == null)
                throw new ArgumentNullException(nameof(pathLengths));
            if (pathLengths.Count != mapping.Keys.Count)
                throw new ArgumentException("Expected a length for each of the " + Int(mapping.Keys.Count) + " paths, got " + Int(pathLengths.Count) + ".",
                    nameof(pathLengths));
            var result = new OmsiPathRemapResult();
            var name = Path.GetFileName(fileName ?? string.Empty);
            var track = string.Equals(Path.GetExtension(name), ".ttr", StringComparison.OrdinalIgnoreCase);
            var links = string.Equals(name, "StnLinks.cfg", StringComparison.OrdinalIgnoreCase);
            if (!track && !links)
                return result;
            var entryName = track ? "track_entry" : "stnlink_entry";
            var lengthPosition = track ? 4 : 3;
            var file = OmsiRecordFile.Parse(bytes, null);
            var growth = mapping.Keys.Count - mapping.OldKeys.Count;
            var changes = 0;
            for (var number = 0; number < file.Records.Count; number++)
            {
                var record = file.Records[number];
                if (!string.Equals(record.Name, entryName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!TryValue(record, 0, out var element) || !TryValue(record, 1, out var path) || !TryValue(record, 2, out var tile) || tile != tileIndex)
                    continue;
                if (element != elementId)
                {
                    // A later element of the same tile: its tile-wide number moves with the piece's path count.
                    if (track && pathNumberBase.HasValue && growth != 0 && TryValue(record, 3, out var otherNumber) &&
                        otherNumber >= pathNumberBase.Value + mapping.OldKeys.Count)
                    {
                        SetValue(record, 3, otherNumber + growth);
                        changes++;
                    }
                    continue;
                }
                var newPath = mapping.NewIndexOf(path);
                if (newPath < 0)
                {
                    var key = path >= 0 && path < mapping.OldKeys.Count ? " (" + mapping.OldKeys[path] + ")" : string.Empty;
                    var blocker = (track ? "The track " + name : "A station link of StnLinks.cfg") + " drives path " + Int(path) + key +
                                  " of the piece, which it no longer has: the stretch of road it runs on was changed, and the route would run along a different way.";
                    if (!result.Blockers.Contains(blocker))
                        result.Blockers.Add(blocker);
                    continue;
                }
                var changed = false;
                if (newPath != path)
                {
                    SetValue(record, 1, newPath);
                    changed = true;
                }
                if (track && TryValue(record, 3, out var tileNumber))
                {
                    var newNumber = pathNumberBase.HasValue ? pathNumberBase.Value + newPath : tileNumber + newPath - path;
                    if (newNumber != tileNumber)
                    {
                        SetValue(record, 3, newNumber);
                        changed = true;
                    }
                }
                var lengthLine = ValueAt(record, lengthPosition);
                if (lengthLine != null)
                {
                    var newLength = pathLengths[newPath];
                    if (!double.TryParse(lengthLine.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var oldLength) ||
                        Math.Abs(oldLength - newLength) > 1e-4)
                    {
                        ReplaceCore(lengthLine, OmsiNumberFormat.Format(newLength));
                        changed = true;
                    }
                }
                if (changed)
                    changes++;
            }
            if (result.Blockers.Count > 0 || changes == 0)
                return result;
            result.Changed = changes;
            result.Bytes = file.ToBytes();
            return result;
        }

        private static OmsiLine ValueAt(OmsiRecord record, int position)
        {
            // Records without a layout keep their lines in the trailer, blank lines and comments included; values are the non-empty lines.
            var seen = 0;
            foreach (var line in record.Fields)
                if (line.Text.Trim().Length > 0 && seen++ == position)
                    return line;
            foreach (var line in record.Trailer)
                if (line.Text.Trim().Length > 0 && seen++ == position)
                    return line;
            return null;
        }

        private static bool TryValue(OmsiRecord record, int position, out int value)
        {
            value = 0;
            var line = ValueAt(record, position);
            return line != null && int.TryParse(line.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static void SetValue(OmsiRecord record, int position, int value)
        {
            ReplaceCore(ValueAt(record, position), Int(value));
        }

        /// <summary>Replaces the value of a line and keeps the blanks around it; the line ending is stored apart and stays too (ADR 008).</summary>
        internal static void ReplaceCore(OmsiLine line, string value)
        {
            var text = line.Text;
            var start = 0;
            while (start < text.Length && char.IsWhiteSpace(text[start]))
                start++;
            var end = text.Length;
            while (end > start && char.IsWhiteSpace(text[end - 1]))
                end--;
            line.Text = text.Substring(0, start) + value + text.Substring(end);
        }
    }
}
