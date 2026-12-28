using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OmsiMapEditor.OMSI
{
    public enum OmsiObjectChangeKind
    {
        Placement,
        Deletion,

        /// <summary>The object moved into another tile, keeping its ID.</summary>
        Transfer,

        /// <summary>The object got another object file, keeping its ID and place, such as a junction made again.</summary>
        Replacement,

        /// <summary>
        /// A chrono variant took an object of the base map or of an earlier variant away and added a copy with a new ID
        /// where it was moved or turned to; chrono change lists cannot move what they did not add.
        /// </summary>
        Copy,

        /// <summary>The [rule] records after the object changed, such as the right of way of its paths (ADR 047).</summary>
        Rules,

        /// <summary>
        /// An object or attached object got another object file, keeping its ID, place and labels; in a chrono variant that is
        /// a [typ] after a [selobject] unless the variant added the element itself (ADR 060).
        /// </summary>
        Retype,

        /// <summary>The labels of an object or attached object changed; in a chrono variant a [relabel] (ADR 060).</summary>
        Labels,

        /// <summary>The [varparent] of an object or attached object was set, changed or taken away (ADR 082).</summary>
        VarParent
    }

    /// <summary>
    /// A placed, deleted, transferred or replaced object. It keeps the bytes of every file it changed, before and after, so undo
    /// and redo restore exactly what the change wrote, including rules and variables that went with the object.
    /// </summary>
    public sealed class OmsiObjectChange
    {
        internal sealed class FileState
        {
            public string RelativePath;
            public byte[] Before;
            public byte[] After;

            /// <summary>
            /// The text of every tile file (<c>.map</c>, chrono change lists included) among the states, before and after. The bytes are
            /// taken now; they are decoded only while the result is read, so that can happen on another thread.
            /// </summary>
            internal static IEnumerable<string> MapTexts(IEnumerable<FileState> files)
            {
                var states = new List<byte[]>();
                foreach (var file in files)
                {
                    if (file.RelativePath == null || !file.RelativePath.EndsWith(".map", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (file.Before != null)
                        states.Add(file.Before);
                    if (file.After != null)
                        states.Add(file.After);
                }
                return DecodeLater(states);
            }

            /// <summary>
            /// The texts of <paramref name="states"/>, decoded while read. <see cref="OmsiStateTexts.NamingMadeObjects"/> reads each array
            /// once and leaves out those that cannot name a made object.
            /// </summary>
            internal static IEnumerable<string> DecodeLater(List<byte[]> states)
            {
                return new OmsiStateTexts(states);
            }
        }

        internal OmsiObjectChange(OmsiObjectChangeKind kind, OmsiTileSummary tile, OmsiObjectRecord record, int listIndex)
        {
            Kind = kind;
            Tile = tile;
            Record = record;
            ListIndex = listIndex;
        }

        public OmsiObjectChangeKind Kind { get; }

        /// <summary>The tile that holds the object, for a transfer the tile it left.</summary>
        public OmsiTileSummary Tile { get; }

        /// <summary>The tile a transferred object moved into; null for other changes.</summary>
        public OmsiTileSummary TargetTile { get; internal set; }

        public OmsiObjectRecord Record { get; }

        /// <summary>True while the change is in effect, false after it was undone.</summary>
        public bool IsApplied { get; internal set; } = true;

        /// <summary>True when the object exists in the summary in the current state of the change.</summary>
        public bool ObjectExists => Kind == OmsiObjectChangeKind.Deletion
            ? !IsApplied
            : Kind == OmsiObjectChangeKind.Transfer || Kind == OmsiObjectChangeKind.Replacement || Kind == OmsiObjectChangeKind.Copy ||
              Kind == OmsiObjectChangeKind.Rules || Kind == OmsiObjectChangeKind.Retype || Kind == OmsiObjectChangeKind.Labels || Kind == OmsiObjectChangeKind.VarParent ||
              IsApplied;

        /// <summary>
        /// The object in the summary in the current state of the change: for an undone copy the original; for a new type or
        /// new labels of an object the record that stands in the tile now, for an attached object the object it hangs on.
        /// </summary>
        public OmsiObjectRecord CurrentRecord
        {
            get
            {
                if (Kind == OmsiObjectChangeKind.Copy && !IsApplied)
                    return ReplacedRecord;
                if ((Kind == OmsiObjectChangeKind.Retype || Kind == OmsiObjectChangeKind.Labels || Kind == OmsiObjectChangeKind.Rules || Kind == OmsiObjectChangeKind.VarParent) &&
                    ElementAfter is OmsiObjectRecord after &&
                    ElementBefore is OmsiObjectRecord before)
                    return IsApplied ? after : before;
                return Record;
            }
        }

        /// <summary>The ID of the object or attached object a new type or new labels concern; 0 for other changes.</summary>
        public int ElementId { get; internal set; }

        /// <summary>True when the element is an attached object, whose parent is <see cref="Record"/>.</summary>
        public bool ElementIsAttached => ElementBefore is OmsiAttachedObjectRecord;

        /// <summary>
        /// The element before and after a new type or new labels. The same record when it was changed in place; two records
        /// when the overlay of a chrono variant shares the original with the base map, so a copy takes its place.
        /// </summary>
        internal object ElementBefore { get; set; }

        internal object ElementAfter { get; set; }

        /// <summary>The labels before and after a change of labels; null for other changes.</summary>
        internal IReadOnlyList<string> LabelsBefore { get; set; }

        internal IReadOnlyList<string> LabelsAfter { get; set; }

        /// <summary>The [varparent] before and after a change of it; null for none. Not used by other changes.</summary>
        internal int? VarParentBefore { get; set; }

        internal int? VarParentAfter { get; set; }

        /// <summary>For a copy the object it replaces; null for other changes.</summary>
        public OmsiObjectRecord ReplacedRecord { get; internal set; }

        /// <summary>Attached objects a copy added on the copied object, in place of <see cref="RemovedAttachedObjects"/>.</summary>
        internal List<OmsiAttachedObjectRecord> AddedAttachedObjects { get; } = new List<OmsiAttachedObjectRecord>();

        /// <summary>
        /// References to the objects a copy replaced that name their IDs and do not follow to the copy, such as bus stops
        /// and timetables; the copy is saved anyway.
        /// </summary>
        public List<OmsiReference> StaleReferences { get; } = new List<OmsiReference>();

        /// <summary>The tile that holds the object in the current state of the change.</summary>
        public OmsiTileSummary CurrentTile => Kind == OmsiObjectChangeKind.Transfer && IsApplied ? TargetTile : Tile;

        /// <summary>The record's position in <see cref="OmsiTileSummary.Objects"/> of <see cref="Tile"/> while it is there.</summary>
        internal int ListIndex { get; }

        internal int TargetListIndex { get; set; }

        /// <summary>Tile-local position before and after a transfer.</summary>
        internal double[] PositionBefore { get; set; }

        internal double[] PositionAfter { get; set; }

        /// <summary>Attached objects a transfer took along into the target tile.</summary>
        internal List<OmsiAttachedObjectRecord> MovedAttachedObjects { get; } = new List<OmsiAttachedObjectRecord>();

        /// <summary>Attached objects a deletion took off with the object.</summary>
        internal List<OmsiAttachedObjectRecord> RemovedAttachedObjects { get; } = new List<OmsiAttachedObjectRecord>();

        /// <summary>How many attached objects a deletion took off with the object.</summary>
        public int RemovedAttachedObjectCount => RemovedAttachedObjects.Count;

        /// <summary>
        /// Tile-local east, north, height, heading, pitch and bank before and after a replacement that also moved the object, such as a road
        /// piece whose mouth moved along it (ADR 106, G2); null for other changes and for replacements that keep the object's place.
        /// </summary>
        internal double[] PoseBefore { get; set; }

        internal double[] PoseAfter { get; set; }

        /// <summary>The object file before and after a replacement; null for other changes.</summary>
        public string AssetBefore { get; internal set; }

        public string AssetAfter { get; internal set; }

        /// <summary>The object's rules before and after a change of its rules; null for other changes.</summary>
        internal List<OmsiPathRule> RulesBefore { get; set; }

        internal List<OmsiPathRule> RulesAfter { get; set; }

        internal List<FileState> Files { get; } = new List<FileState>();

        /// <summary>True when the change also writes timetable files, as deleting an unused bus stop does with its entries (ADR 096, addendum).</summary>
        public bool ChangesTimetable => Files.Exists(file => file.RelativePath != null && file.RelativePath.StartsWith("TTData\\", StringComparison.OrdinalIgnoreCase));

        /// <summary>The text of every tile file the change wrote, before and after, such as to see what undoing or redoing it brings back.</summary>
        public IEnumerable<string> TileTexts()
        {
            return FileState.MapTexts(Files);
        }

        /// <summary>
        /// The object files of every record the change holds, on either side: the object, its file before and after, the object a copy
        /// replaced, attached objects moved, taken off or added, and the element of a new type or new labels.
        /// </summary>
        public List<string> AssetPaths()
        {
            var paths = new List<string>();
            void Add(string path)
            {
                if (!string.IsNullOrEmpty(path))
                    paths.Add(path);
            }
            void AddElement(object element)
            {
                if (element is OmsiObjectRecord item)
                    Add(item.AssetPath);
                else if (element is OmsiAttachedObjectRecord attached)
                    Add(attached.AssetPath);
            }
            Add(Record?.AssetPath);
            Add(AssetBefore);
            Add(AssetAfter);
            Add(ReplacedRecord?.AssetPath);
            foreach (var attached in MovedAttachedObjects)
                Add(attached.AssetPath);
            foreach (var attached in RemovedAttachedObjects)
                Add(attached.AssetPath);
            foreach (var attached in AddedAttachedObjects)
                Add(attached.AssetPath);
            AddElement(ElementBefore);
            AddElement(ElementAfter);
            return paths;
        }
    }

    /// <summary>A place and orientation to give an object of a tile summary, for <see cref="OmsiMapSession.UpdateObjects"/>.</summary>
    public sealed class OmsiObjectValueEdit
    {
        public OmsiObjectValueEdit(OmsiTileSummary tile, OmsiObjectRecord record, double x, double y, double z, double headingDegrees,
            double pitchDegrees, double bankDegrees, bool moved = false)
        {
            Tile = tile ?? throw new ArgumentNullException(nameof(tile));
            Record = record ?? throw new ArgumentNullException(nameof(record));
            X = x;
            Y = y;
            Z = z;
            HeadingDegrees = headingDegrees;
            PitchDegrees = pitchDegrees;
            BankDegrees = bankDegrees;
            Moved = moved;
        }

        /// <summary>
        /// True when the object already left its place in the same edit, such as by a move into another tile just before: its connection
        /// points left the road ends, so no road follows its height (<see cref="OmsiMapSession.JunctionRoadEnds"/>).
        /// </summary>
        public bool Moved { get; }

        public OmsiTileSummary Tile { get; }
        public OmsiObjectRecord Record { get; }

        /// <summary>Tile-local position east and north, and height, in metres.</summary>
        public double X { get; }

        public double Y { get; }
        public double Z { get; }
        public double HeadingDegrees { get; }
        public double PitchDegrees { get; }
        public double BankDegrees { get; }
    }

    /// <summary>Outcome of deleting or transferring an object: the change, or the references that prevented it.</summary>
    public sealed class OmsiObjectChangeResult
    {
        internal OmsiObjectChangeResult(OmsiObjectChange change, IReadOnlyList<OmsiReference> blockers)
        {
            Change = change;
            Blockers = blockers;
        }

        /// <summary>The applied change, or null when nothing changed.</summary>
        public OmsiObjectChange Change { get; }

        /// <summary>References that prevented the change; the files were left unchanged.</summary>
        public IReadOnlyList<OmsiReference> Blockers { get; }

        public bool Succeeded => Change != null;
    }

    /// <summary>
    /// An opened map: read-only when opened directly, editable through the project workspace when opened as a
    /// project. Edits are saved into the workspace immediately (ADR 009).
    /// </summary>
    public sealed partial class OmsiMapSession
    {
        // Read once on the first placement; it remembers every ID handed out since, also of undone placements.
        private OmsiIdAllocator ids;

        // What each file contributed to the last reference index; deletions and moves read only files changed since.
        private readonly OmsiReferenceCache referenceCache = new OmsiReferenceCache();
        private readonly object referenceLock = new object();
        private readonly object referenceBuildLock = new object();
        private OmsiReferenceIndex cachedReferenceIndex;
        private int cachedReferenceWriteCount = -1;
        private System.Threading.Tasks.Task<OmsiReferenceIndex> referenceWarmupTask;
        private int referenceWarmupWriteCount = -1;

        private OmsiMapSession(string globalConfigPath, IOmsiFileSource source, OmsiMapWorkspace workspace, string projectFilePath)
        {
            GlobalConfigPath = globalConfigPath;
            Source = source;
            Workspace = workspace;
            ProjectFilePath = projectFilePath;
        }

        /// <summary>The original map's global.cfg.</summary>
        public string GlobalConfigPath { get; }

        public IOmsiFileSource Source { get; }

        /// <summary>The project's working copy, or null when the map is open read-only.</summary>
        public OmsiMapWorkspace Workspace { get; }

        /// <summary>The .omproj file, or null when the map is open without a project.</summary>
        public string ProjectFilePath { get; }

        public bool CanEdit => Workspace != null;

        private string GlobalConfigFileName => Path.GetFileName(GlobalConfigPath);

        public static OmsiMapSession OpenReadOnly(string globalConfigPath)
        {
            var configPath = CheckConfig(globalConfigPath);
            return new OmsiMapSession(configPath, new OmsiFolderSource(Path.GetDirectoryName(configPath)), null, null);
        }

        /// <summary>Opens the map with the workspace that belongs to the project file (<c>Name.workspace</c> next to it).</summary>
        public static OmsiMapSession OpenProject(string globalConfigPath, string projectFilePath)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
                throw new ArgumentException("A project file path is required.", nameof(projectFilePath));
            var configPath = CheckConfig(globalConfigPath);
            var projectPath = Path.GetFullPath(projectFilePath);
            var workspace = new OmsiMapWorkspace(Path.GetDirectoryName(configPath), OmsiMapWorkspace.FolderForProject(projectPath));
            return new OmsiMapSession(configPath, workspace, workspace, projectPath);
        }

        public OmsiMapSummary Read()
        {
            return OmsiMapReader.Read(Source, GlobalConfigFileName);
        }

        public bool IsTileModified(string tileFileName)
        {
            return Workspace != null && Workspace.IsModified(OmsiRelativePath.Normalize(tileFileName));
        }

        public IReadOnlyList<string> ModifiedFiles()
        {
            return Workspace != null ? (IReadOnlyList<string>)Workspace.ModifiedFiles() : new string[0];
        }

        /// <summary>
        /// Sets an object's position and heading and saves the tile into the workspace; entry points on the object follow
        /// it in global.cfg. Values equal to the stored ones keep their original text. Returns false when nothing changed.
        /// The tile and global.cfg are written all or none: when a write fails, what was written is put back and the failure is
        /// thrown as it was, so the files are as before the call; when putting them back fails too,
        /// <see cref="OmsiRollBackFailedException"/> reports both and <see cref="RollBackFailed"/> is raised.
        /// </summary>
        public bool UpdateObject(string tileFileName, int objectId, double x, double y, double z, double headingDegrees)
        {
            return UpdateObject(tileFileName, objectId, x, y, z, headingDegrees, null, null);
        }

        /// <summary>Like the method above and also sets pitch and bank.</summary>
        public bool UpdateObject(string tileFileName, int objectId, double x, double y, double z, double headingDegrees,
            double pitchDegrees, double bankDegrees)
        {
            return UpdateObject(tileFileName, objectId, x, y, z, headingDegrees, (double?)pitchDegrees, bankDegrees);
        }

        /// <param name="pitchDegrees">Null keeps the stored pitch; the same for bank.</param>
        private bool UpdateObject(string tileFileName, int objectId, double x, double y, double z, double headingDegrees,
            double? pitchDegrees, double? bankDegrees)
        {
            var edit = new ValueEditInFile(OmsiRelativePath.Normalize(tileFileName), tileFileName, objectId, x, y, z, headingDegrees, pitchDegrees, bankDegrees);
            return WriteValueEdits(new[] { edit })[0];
        }

        /// <summary>
        /// Same as <see cref="UpdateObject(OmsiTileSummary,OmsiObjectRecord,double,double,double,double,double,double)"/> for several
        /// objects at once, such as a moved selection or its undo: each file is read once, the edits are made in the order given, as if one
        /// came after the other, and every file they change, tiles and global.cfg, is written all or none in one go. The records receive
        /// the values as written, and only once every file is written. A failure writes nothing, or puts back what was written, and leaves
        /// every record as it was; <see cref="OmsiRollBackFailedException"/> and <see cref="RollBackFailed"/> report a failed putting back,
        /// as for one object. Returns, for each edit, whether it changed its object.
        /// </summary>
        public IReadOnlyList<bool> UpdateObjects(IReadOnlyList<OmsiObjectValueEdit> edits)
        {
            if (edits == null)
                throw new ArgumentNullException(nameof(edits));
            var inFiles = new ValueEditInFile[edits.Count];
            for (var index = 0; index < edits.Count; index++)
            {
                var edit = edits[index] ?? throw new ArgumentException("An edit is missing.", nameof(edits));
                var path = FileHolding(edit.Tile, edit.Record);
                inFiles[index] = new ValueEditInFile(path, path, edit.Record.Id, edit.X, edit.Y, edit.Z, edit.HeadingDegrees, edit.PitchDegrees, edit.BankDegrees);
            }
            var changed = WriteValueEdits(inFiles);
            for (var index = 0; index < edits.Count; index++)
            {
                if (!changed[index])
                    continue;
                var edit = edits[index];
                edit.Record.LocalX = AsWritten(edit.X);
                edit.Record.LocalY = AsWritten(edit.Y);
                edit.Record.Height = AsWritten(edit.Z);
                edit.Record.HeadingDegrees = AsWritten(edit.HeadingDegrees);
                edit.Record.PitchDegrees = AsWritten(edit.PitchDegrees);
                edit.Record.BankDegrees = AsWritten(edit.BankDegrees);
            }
            return changed;
        }

        /// <summary>One move or turn by values, by the file that holds the object.</summary>
        private sealed class ValueEditInFile
        {
            public ValueEditInFile(string path, string shownName, int objectId, double x, double y, double z, double headingDegrees,
                double? pitchDegrees, double? bankDegrees)
            {
                Path = path;
                ShownName = shownName;
                ObjectId = objectId;
                X = x;
                Y = y;
                Z = z;
                HeadingDegrees = headingDegrees;
                PitchDegrees = pitchDegrees;
                BankDegrees = bankDegrees;
            }

            public string Path { get; }

            /// <summary>The file as the caller named it, for messages.</summary>
            public string ShownName { get; }

            public int ObjectId { get; }
            public double X { get; }
            public double Y { get; }
            public double Z { get; }
            public double HeadingDegrees { get; }

            /// <summary>Null keeps the stored pitch; the same for bank.</summary>
            public double? PitchDegrees { get; }

            public double? BankDegrees { get; }
        }

        /// <summary>A file the value edits of one call change, read and parsed once.</summary>
        private sealed class ValueEditFile
        {
            public byte[] Before;
            public OmsiRecordFile File;
            public Dictionary<int, OmsiObjectView> Objects;
            public bool IsChrono;
            public int? TileIndex;
            public bool Changed;
        }

        /// <summary>
        /// Makes value edits in memory, in the order given, and writes the files they changed all or none, the tiles in the order first
        /// edited and global.cfg last (ADR 098, failure contract): a failure leaves the files as they were, or throws
        /// <see cref="OmsiRollBackFailedException"/> when putting them back failed too. Throws before writing anything when an object
        /// is not found. Entry points on the objects follow them in global.cfg, as for one object. Returns whether each edit changed its object.
        /// </summary>
        private bool[] WriteValueEdits(IReadOnlyList<ValueEditInFile> edits)
        {
            var workspace = RequireWorkspace();
            var changed = new bool[edits.Count];
            var files = new Dictionary<string, ValueEditFile>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            byte[] configBefore = null;
            OmsiRecordFile config = null;
            var configHasEntryPoints = false;
            var configChanged = false;
            for (var index = 0; index < edits.Count; index++)
            {
                var edit = edits[index];
                if (!files.TryGetValue(edit.Path, out var file))
                {
                    var bytes = workspace.ReadAllBytes(edit.Path);
                    var parsed = OmsiRecordFile.Parse(bytes, OmsiTileRecordLayouts.Instance);
                    // The first object with the ID, as a search from the top finds it.
                    var objects = new Dictionary<int, OmsiObjectView>();
                    foreach (var view in OmsiTileRecords.Of<OmsiObjectView>(parsed))
                        if (!objects.ContainsKey(view.Id))
                            objects.Add(view.Id, view);
                    // Entry points name base tiles only; objects of a chrono change list have none.
                    file = new ValueEditFile { Before = bytes, File = parsed, Objects = objects, IsChrono = IsChronoFile(edit.Path) };
                    files.Add(edit.Path, file);
                    order.Add(edit.Path);
                }
                if (!file.Objects.TryGetValue(edit.ObjectId, out var target))
                    throw new InvalidOperationException("Object " + edit.ObjectId + " was not found in " + edit.ShownName + ".");

                var oldX = target.X;
                var oldY = target.Y;
                var oldZ = target.Z;
                var oldHeading = target.HeadingDegrees;
                var moved = false;
                if (target.X != edit.X) { target.X = edit.X; moved = true; }
                if (target.Y != edit.Y) { target.Y = edit.Y; moved = true; }
                if (target.Z != edit.Z) { target.Z = edit.Z; moved = true; }
                if (target.HeadingDegrees != edit.HeadingDegrees) { target.HeadingDegrees = edit.HeadingDegrees; moved = true; }
                if (edit.PitchDegrees.HasValue && target.PitchDegrees != edit.PitchDegrees.Value) { target.PitchDegrees = edit.PitchDegrees.Value; moved = true; }
                if (edit.BankDegrees.HasValue && target.BankDegrees != edit.BankDegrees.Value) { target.BankDegrees = edit.BankDegrees.Value; moved = true; }
                if (!moved)
                    continue;
                changed[index] = true;
                file.Changed = true;
                if (file.IsChrono)
                    continue;
                if (config == null)
                {
                    configBefore = workspace.ReadAllBytes(GlobalConfigFileName);
                    config = OmsiRecordFile.Parse(configBefore, OmsiGlobalConfigLayouts.Instance);
                    configHasEntryPoints = config.Records.Exists(record => string.Equals(record.Name, "entrypoints", StringComparison.OrdinalIgnoreCase));
                }
                if (!configHasEntryPoints)
                    continue;
                file.TileIndex = file.TileIndex ?? TileIndexOf(config, edit.Path);
                if (OmsiTileEditing.FollowEntryPoints(file.File, target, file.TileIndex.Value, config, oldX, oldY, oldZ, oldHeading) > 0)
                    configChanged = true;
            }

            var states = new List<OmsiObjectChange.FileState>();
            foreach (var path in order)
            {
                var file = files[path];
                if (file.Changed)
                    states.Add(new OmsiObjectChange.FileState { RelativePath = path, Before = file.Before, After = file.File.ToBytes() });
            }
            if (configChanged)
                states.Add(new OmsiObjectChange.FileState { RelativePath = GlobalConfigFileName, Before = configBefore, After = config.ToBytes() });
            if (states.Count > 0)
                // Values change in place: no element comes, goes or changes its file, so no path number of a signal route moves.
                ApplyFiles(states, false, false);
            return changed;
        }

        /// <summary>
        /// Same as <see cref="UpdateObject(string,int,double,double,double,double)"/> and also updates the object in a
        /// summary read from this session, so the map does not have to be read again. The record receives the values
        /// as written to the file, and only once the files are written: a failure leaves the record as it was.
        /// </summary>
        public bool UpdateObject(OmsiTileSummary tile, OmsiObjectRecord record, double x, double y, double z, double headingDegrees)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            return UpdateObject(tile, record, x, y, z, headingDegrees, record.PitchDegrees, record.BankDegrees);
        }

        /// <summary>Like the method above and also sets pitch and bank.</summary>
        public bool UpdateObject(OmsiTileSummary tile, OmsiObjectRecord record, double x, double y, double z, double headingDegrees,
            double pitchDegrees, double bankDegrees)
        {
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            return UpdateObjects(new[] { new OmsiObjectValueEdit(tile, record, x, y, z, headingDegrees, pitchDegrees, bankDegrees) })[0];
        }

        private static double AsWritten(double value)
        {
            return double.Parse(OmsiNumberFormat.Format(value), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Appends a new object to a tile with a new map-wide ID, raises [NextIDCode] in global.cfg and adds the
        /// object to the summary. Existing indices do not change, so nothing else has to be updated.
        /// </summary>
        public OmsiObjectChange PlaceObject(OmsiMapSummary summary, OmsiTileSummary tile, string assetPath,
            double x, double y, double z, double headingDegrees, double pitchDegrees = 0.0, double bankDegrees = 0.0, IList<string> labels = null,
            IEnumerable<OmsiPathRule> rules = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (!tile.IsAvailable)
                throw new InvalidOperationException("The tile file " + tile.FileName + " is missing.");

            var workspace = RequireWorkspace();
            // While a chrono variant is edited, new objects go into its change list for the tile.
            var tilePath = EditedVariant != null ? ChronoFileOf(tile) : OmsiRelativePath.Normalize(tile.FileName);
            var tileBefore = workspace.FileExists(tilePath) ? workspace.ReadAllBytes(tilePath) : null;
            var configBefore = workspace.ReadAllBytes(GlobalConfigFileName);
            var tileFile = tileBefore != null ? OmsiRecordFile.Parse(tileBefore, OmsiTileRecordLayouts.Instance) : NewChronoTileFor(tile);
            var config = OmsiRecordFile.Parse(configBefore, OmsiGlobalConfigLayouts.Instance);

            ids = ids ?? OmsiIdAllocator.FromSummary(summary, workspace, GlobalConfigFileName);
            var view = OmsiTileEditing.AppendObject(tileFile, ids, assetPath, x, y, z, headingDegrees, labels, pitchDegrees, bankDegrees);
            // The rules lie right after the object, before anything appended later (a sign hung on it, say).
            var written = new List<OmsiPathRule>();
            foreach (var rule in rules ?? Enumerable.Empty<OmsiPathRule>())
            {
                if (rule.Kills)
                    continue;
                var counted = string.Equals(rule.Name, "speedlimit", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(rule.Name, "trafficdensity", StringComparison.OrdinalIgnoreCase);
                tileFile.InsertRecord(tileFile.Records.Count, tileFile.CreateRecord("rule", new[]
                {
                    rule.PathIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), rule.Name,
                    rule.Value.ToString(counted ? "0.000" : "0.###", System.Globalization.CultureInfo.InvariantCulture),
                    rule.Extra.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                }));
                written.Add(new OmsiPathRule(rule.PathIndex, rule.Name, rule.Value, rule.Extra));
            }
            ids.ApplyTo(config);

            var record = new OmsiObjectRecord
            {
                AssetPath = view.AssetPath,
                Id = view.Id,
                LocalX = view.X,
                LocalY = view.Y,
                Height = view.Z,
                HeadingDegrees = view.HeadingDegrees,
                PitchDegrees = view.PitchDegrees,
                BankDegrees = view.BankDegrees,
                Labels = labels != null && labels.Count > 0 ? new List<string>(labels) : OmsiLabels.None
            };
            record.Rules.AddRange(written);
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Placement, tile, record, tile.Objects.Count);
            AddFile(change, tilePath, tileBefore, tileFile.ToBytes());
            AddFile(change, GlobalConfigFileName, configBefore, config.ToBytes());
            WriteFiles(change, false);
            AddToSummary(summary, change);
            if (EditedVariant != null)
                AddToEditedVariant(record, tilePath);
            else
                summary.HighestBaseTileId = Math.Max(summary.HighestBaseTileId, record.Id);
            summary.NextIdCode = ids.NextFreeId;
            return change;
        }

        /// <summary>
        /// Deletes an object with the rules and variables that follow it, and the attached objects hanging on it, and keeps
        /// the entry point indices of global.cfg valid. Nothing changes while tiles, chrono patches, entry points or
        /// timetables still refer to one of them; those references are returned instead.
        /// </summary>
        /// <param name="references">An index of the current files, shared by several deletions; null builds one.</param>
        public OmsiObjectChangeResult DeleteObject(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord record,
            OmsiReferenceIndex references = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (EditedVariant != null)
                return DeleteInEditedVariant(summary, tile, record, references);

            var workspace = RequireWorkspace();
            var tilePath = OmsiRelativePath.Normalize(tile.FileName);
            var tileBefore = workspace.ReadAllBytes(tilePath);
            var configBefore = workspace.ReadAllBytes(GlobalConfigFileName);
            var tileFile = OmsiRecordFile.Parse(tileBefore, OmsiTileRecordLayouts.Instance);
            var config = OmsiRecordFile.Parse(configBefore, OmsiGlobalConfigLayouts.Instance);
            var view = FindObject(tileFile, record.Id, tile.FileName);
            var family = OmsiTileEditing.Family(tileFile, view);

            references = references ?? BuildReferenceIndex();
            var ids = new HashSet<int>();
            foreach (var member in family)
                ids.Add(member is OmsiAttachedObjectView attachedMember ? attachedMember.Id : view.Id);
            var stopFiles = UnusedStopEntries(summary, tile, ids, references, out var resolved);
            var result = OmsiTileEditing.RemoveWithFamily(tileFile, view, tilePath, TileIndexOf(config, tilePath), config, references, resolved);
            if (!result.Removed)
                return new OmsiObjectChangeResult(null, result.Blockers);
            if (stopFiles == null && resolved != null && resolved.Count > 0)
                throw new InvalidOperationException("The timetable still names object " + view.Id + ", but nothing blocked its deletion.");

            var listIndex = tile.Objects.IndexOf(record);
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Deletion, tile, record, listIndex < 0 ? tile.Objects.Count : listIndex);
            foreach (var member in family)
                if (member is OmsiAttachedObjectView attachedView)
                {
                    var attached = tile.AttachedObjects.Find(item => item.Id == attachedView.Id);
                    if (attached != null)
                        change.RemovedAttachedObjects.Add(attached);
                }
            AddFile(change, tilePath, tileBefore, tileFile.ToBytes());
            if (result.ShiftedEntryPointIndices > 0)
                AddFile(change, GlobalConfigFileName, configBefore, config.ToBytes());
            if (stopFiles != null)
                change.Files.AddRange(stopFiles);
            WriteFiles(change, false);
            RemoveFromSummary(summary, change);
            return new OmsiObjectChangeResult(change, new OmsiReference[0]);
        }

        /// <summary>
        /// Moves an object into another tile at a position in that tile, with its rules, the attached objects hanging on it
        /// and the same IDs (ADR 012). What names them by tile follows: entry points get the new tile, index and position,
        /// and chrono selections move into the chrono file of the new tile in each variant. Variable parents name IDs and
        /// reach into neighbouring tiles, so a [varparent] that would end up further away keeps the object in its tile, as
        /// do references that cannot follow, such as an attached object a chrono variant adds; they are returned instead.
        /// </summary>
        /// <param name="references">An index of the current files, shared by several transfers; null builds one.</param>
        public OmsiObjectChangeResult TransferObject(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord record,
            OmsiTileSummary target, double x, double y, OmsiReferenceIndex references = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (target == null)
                throw new ArgumentNullException(nameof(target));
            if (ReferenceEquals(tile, target))
                throw new ArgumentException("The target must be another tile.", nameof(target));
            if (!target.IsAvailable)
                throw new InvalidOperationException("The tile file " + target.FileName + " is missing.");
            if (EditedVariant != null)
                throw new InvalidOperationException("Objects of a chrono variant stay in their tile; end editing the variant to move objects between tiles.");

            var workspace = RequireWorkspace();
            var tilePath = OmsiRelativePath.Normalize(tile.FileName);
            var targetPath = OmsiRelativePath.Normalize(target.FileName);
            var tileBefore = workspace.ReadAllBytes(tilePath);
            var targetBefore = workspace.ReadAllBytes(targetPath);
            var configBefore = workspace.ReadAllBytes(GlobalConfigFileName);
            var tileFile = OmsiRecordFile.Parse(tileBefore, OmsiTileRecordLayouts.Instance);
            var targetFile = OmsiRecordFile.Parse(targetBefore, OmsiTileRecordLayouts.Instance);
            var config = OmsiRecordFile.Parse(configBefore, OmsiGlobalConfigLayouts.Instance);
            var view = FindObject(tileFile, record.Id, tile.FileName);

            var ids = new HashSet<int>();
            foreach (var member in OmsiTileEditing.Family(tileFile, view))
                ids.Add(member is OmsiAttachedObjectView attached ? attached.Id : view.Id);
            var chronoTiles = new List<string>();
            foreach (var file in workspace.EnumerateFiles("Chrono", Path.GetFileName(tilePath), true))
                chronoTiles.Add(file);
            references = references ?? BuildReferenceIndex();
            var blockers = new List<OmsiReference>();
            foreach (var id in ids)
                foreach (var reference in references.To(id))
                {
                    switch (reference.Kind)
                    {
                        case "attached object parent":
                            // Attached objects in the tile move along; elsewhere they could not follow.
                            if (!SamePath(reference.File, tilePath))
                                blockers.Add(reference);
                            break;
                        case "variable parent":
                            var holder = summary.Tiles.Find(candidate => SamePath(reference.File, OmsiRelativePath.Normalize(candidate.FileName)));
                            if (holder == null || !Neighbours(holder, target))
                                blockers.Add(new OmsiReference(id, reference.File, "variable parent out of reach"));
                            break;
                        case "chrono selection":
                            if (!chronoTiles.Exists(file => SamePath(reference.File, file)))
                                blockers.Add(reference);
                            break;
                    }
                }
            // A chrono variant may hang objects of its own on one that moves; they would stay behind in the old tile.
            var chronoFiles = new List<KeyValuePair<string, OmsiRecordFile>>();
            foreach (var file in chronoTiles)
            {
                var chrono = OmsiRecordFile.Parse(workspace.ReadAllBytes(file), OmsiTileRecordLayouts.Instance);
                foreach (var attached in OmsiTileRecords.Of<OmsiAttachedObjectView>(chrono))
                    if (ids.Contains(attached.ParentId))
                        blockers.Add(new OmsiReference(attached.ParentId, file, "attached object of a chrono variant"));
                chronoFiles.Add(new KeyValuePair<string, OmsiRecordFile>(file, chrono));
            }

            var result = OmsiTileEditing.MoveObjectToTile(tileFile, view, TileIndexOf(config, tilePath), targetFile, TileIndexOf(config, targetPath), x, y,
                config, blockers, parent => TileOf(summary, parent) is OmsiTileSummary parentTile && Neighbours(parentTile, target));
            if (!result.Removed)
                return new OmsiObjectChangeResult(null, result.Blockers);

            var listIndex = tile.Objects.IndexOf(record);
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Transfer, tile, record, listIndex < 0 ? tile.Objects.Count : listIndex)
            {
                TargetTile = target,
                TargetListIndex = target.Objects.Count,
                PositionBefore = new[] { record.LocalX, record.LocalY },
                PositionAfter = new[] { AsWritten(x), AsWritten(y) }
            };
            AddFile(change, tilePath, tileBefore, tileFile.ToBytes());
            AddFile(change, targetPath, targetBefore, targetFile.ToBytes());
            if (result.ShiftedEntryPointIndices > 0 || result.MovedEntryPoints > 0)
                AddFile(change, GlobalConfigFileName, configBefore, config.ToBytes());
            foreach (var pair in chronoFiles)
            {
                var targetChronoPath = Path.Combine(Path.GetDirectoryName(pair.Key) ?? string.Empty, Path.GetFileName(targetPath));
                var targetChronoBefore = workspace.FileExists(targetChronoPath) ? workspace.ReadAllBytes(targetChronoPath) : null;
                var targetChrono = targetChronoBefore != null
                    ? OmsiRecordFile.Parse(targetChronoBefore, OmsiTileRecordLayouts.Instance)
                    : NewChronoTile(pair.Value);
                if (OmsiTileEditing.MoveChronoSelections(pair.Value, targetChrono, ids) == 0)
                    continue;
                AddFile(change, pair.Key, workspace.ReadAllBytes(pair.Key), pair.Value.ToBytes());
                AddFile(change, targetChronoPath, targetChronoBefore, targetChrono.ToBytes());
            }
            // Signal routes over the object follow it into the new tile, or keep it where it is (ADR 105).
            var routeRefusals = KeepSignalRoutes(change.Files);
            if (routeRefusals.Count > 0)
                return new OmsiObjectChangeResult(null, routeRefusals.ConvertAll(reason => new OmsiReference(record.Id, OmsiSignalRoutes.FileName, reason)));
            // The routes are kept above; writing them is all that is left.
            ApplyFiles(change.Files, false, false);
            MoveInSummary(change, true);
            foreach (var attached in tile.AttachedObjects.FindAll(candidate => ids.Contains(candidate.Id)))
            {
                tile.AttachedObjects.Remove(attached);
                target.AttachedObjects.Add(attached);
                change.MovedAttachedObjects.Add(attached);
            }
            return new OmsiObjectChangeResult(change, new OmsiReference[0]);
        }

        /// <summary>An empty chrono tile file like another: its encoding and version, without changes.</summary>
        private static OmsiRecordFile NewChronoTile(OmsiRecordFile like)
        {
            var text = "File created with OMSI MapWorks on " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) +
                       "\r\n\r\n[version]\r\n" + (like.Version > 0 ? like.Version : 14).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n\r\n";
            return OmsiRecordFile.Parse(OmsiTextFile.Encode(text, like.Encoding), OmsiTileRecordLayouts.Instance);
        }

        /// <summary>True when two tiles are the same or touch, also at a corner.</summary>
        private static bool Neighbours(OmsiTileSummary first, OmsiTileSummary second)
        {
            return Math.Abs(first.X - second.X) <= 1 && Math.Abs(first.Y - second.Y) <= 1;
        }

        /// <summary>The tile holding an element by ID: an object, attached object, spline or object along a spline; or null.</summary>
        private static OmsiTileSummary TileOf(OmsiMapSummary summary, int id)
        {
            foreach (var candidate in summary.Tiles)
                if (candidate.Objects.Exists(item => item.Id == id) || candidate.AttachedObjects.Exists(item => item.Id == id) ||
                    candidate.Splines.Exists(spline => spline.Id == id) || candidate.SplineAttachments.Exists(item => item.Id == id))
                    return candidate;
            return null;
        }

        /// <summary>
        /// Gives a placed object another object file and keeps everything else: its ID, place, orientation and the rules
        /// that follow it. Used to put a junction made again in place of the one it replaces.
        /// </summary>
        public OmsiObjectChange ReplaceObject(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord record, string assetPath)
        {
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (string.IsNullOrWhiteSpace(assetPath))
                throw new ArgumentException("An object file is required.", nameof(assetPath));

            var workspace = RequireWorkspace();
            var tilePath = OmsiRelativePath.Normalize(tile.FileName);
            var tileBefore = workspace.ReadAllBytes(tilePath);
            var tileFile = OmsiRecordFile.Parse(tileBefore, OmsiTileRecordLayouts.Instance);
            var view = FindObject(tileFile, record.Id, tile.FileName);
            view.AssetPath = assetPath;

            var listIndex = tile.Objects.IndexOf(record);
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Replacement, tile, record, listIndex < 0 ? tile.Objects.Count : listIndex)
            {
                AssetBefore = record.AssetPath,
                AssetAfter = view.AssetPath
            };
            AddFile(change, tilePath, tileBefore, tileFile.ToBytes());
            WriteFiles(change, false);
            record.AssetPath = change.AssetAfter;
            return change;
        }

        /// <summary>
        /// Pre-builds the reference index on a background thread so the first deletion or move does not stall reading
        /// every tile. No-op when the map is read-only, already warm for the current workspace writes, or warming up.
        /// </summary>
        public void WarmUpReferenceIndex()
        {
            var workspace = Workspace;
            if (workspace == null)
                return;

            var configName = GlobalConfigFileName;
            var currentWrites = workspace.WriteCount;
            lock (referenceLock)
            {
                if (cachedReferenceIndex != null && cachedReferenceWriteCount == currentWrites)
                    return;
                if (referenceWarmupTask != null && !referenceWarmupTask.IsCompleted && referenceWarmupWriteCount == currentWrites)
                    return;

                referenceWarmupWriteCount = currentWrites;
                var task = System.Threading.Tasks.Task.Run(() => BuildReferenceIndexCore(workspace, configName));
                task.ContinueWith(t => { _ = t.Exception; }, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
                referenceWarmupTask = task;
            }
        }

        /// <summary>
        /// Returns the cached reference index immediately without blocking when it is already up to date for the current
        /// workspace writes; otherwise returns false.
        /// </summary>
        public bool TryGetReadyReferenceIndex(out OmsiReferenceIndex index)
        {
            var workspace = Workspace;
            if (workspace == null)
            {
                index = null;
                return false;
            }
            var currentWrites = workspace.WriteCount;
            lock (referenceLock)
            {
                if (cachedReferenceIndex != null && cachedReferenceWriteCount == currentWrites)
                {
                    index = cachedReferenceIndex;
                    return true;
                }
            }
            index = null;
            return false;
        }

        /// <summary>
        /// Returns a task yielding the current reference index without blocking the calling thread. Reuses the cached
        /// index when up to date or an in-flight background warmup for the current workspace writes; otherwise starts
        /// a background build.
        /// </summary>
        public System.Threading.Tasks.Task<OmsiReferenceIndex> GetReferenceIndexAsync()
        {
            var workspace = RequireWorkspace();
            var configName = GlobalConfigFileName;
            var currentWrites = workspace.WriteCount;
            lock (referenceLock)
            {
                if (cachedReferenceIndex != null && cachedReferenceWriteCount == currentWrites)
                    return System.Threading.Tasks.Task.FromResult(cachedReferenceIndex);
                if (referenceWarmupTask != null && !referenceWarmupTask.IsCompleted && referenceWarmupWriteCount == currentWrites)
                    return referenceWarmupTask;

                referenceWarmupWriteCount = currentWrites;
                var task = System.Threading.Tasks.Task.Run(() => BuildReferenceIndexCore(workspace, configName));
                referenceWarmupTask = task;
                return task;
            }
        }

        /// <summary>
        /// Every reference to an ID in the current files, reused while no workspace writes have occurred since it was
        /// built; otherwise updated incrementally using the file cache.
        /// </summary>
        public OmsiReferenceIndex GetReferenceIndex()
        {
            var workspace = RequireWorkspace();
            System.Threading.Tasks.Task<OmsiReferenceIndex> warmup;
            var currentWrites = workspace.WriteCount;
            lock (referenceLock)
            {
                if (cachedReferenceIndex != null && cachedReferenceWriteCount == currentWrites)
                    return cachedReferenceIndex;
                warmup = referenceWarmupTask;
            }

            if (warmup != null && !warmup.IsCompleted)
            {
                try
                {
                    warmup.Wait();
                }
                catch
                {
                    // Background warmup is best-effort; fall through to synchronous build below.
                }
            }

            return BuildReferenceIndexCore(workspace, GlobalConfigFileName);
        }

        private OmsiReferenceIndex BuildReferenceIndexCore(OmsiMapWorkspace workspace, string configName)
        {
            lock (referenceBuildLock)
            {
                var buildWrites = workspace.WriteCount;
                lock (referenceLock)
                {
                    if (cachedReferenceIndex != null && cachedReferenceWriteCount == buildWrites)
                        return cachedReferenceIndex;
                }

                var built = OmsiReferenceIndex.Build(workspace, configName, referenceCache);
                if (workspace.WriteCount == buildWrites)
                {
                    lock (referenceLock)
                    {
                        cachedReferenceIndex = built;
                        cachedReferenceWriteCount = buildWrites;
                    }
                }
                return built;
            }
        }

        /// <summary>Every reference to an ID in the current files; build it once for a group of deletions or transfers.</summary>
        public OmsiReferenceIndex BuildReferenceIndex()
        {
            return GetReferenceIndex();
        }

        /// <summary>
        /// Takes back a placement, deletion, transfer or replacement: writes the files as they were before and updates the summary. Fails
        /// without writing anything when a file was changed since, so later edits are never overwritten.
        /// </summary>
        public void Undo(OmsiMapSummary summary, OmsiObjectChange change)
        {
            if (change == null)
                throw new ArgumentNullException(nameof(change));
            if (!change.IsApplied)
                throw new OmsiStepRefusedException("The change has already been undone.");
            WriteFiles(change, true);
            // The flag follows the files, so a failure below shows that the files were written.
            change.IsApplied = false;
            if (change.Kind == OmsiObjectChangeKind.Placement)
                RemoveFromSummary(summary, change);
            else if (change.Kind == OmsiObjectChangeKind.Deletion)
                AddToSummary(summary, change);
            else if (change.Kind == OmsiObjectChangeKind.Replacement)
            {
                change.Record.AssetPath = change.AssetBefore;
                // A road piece made again also renumbers the rules of its paths (ADR 106, M1 step 7), and moves when its mouth moved (G2).
                if (change.RulesBefore != null)
                    SetRules(change.Record, change.RulesBefore);
                if (change.PoseBefore != null)
                    SetPose(change.Record, change.PoseBefore);
            }
            else if (change.Kind == OmsiObjectChangeKind.Rules)
            {
                // In a chrono variant the base map's record stays and a copy with the other rules takes its place.
                if (change.ElementAfter != null)
                    ApplyElementChange(change, false);
                else
                    SetRules(change.Record, change.RulesBefore);
            }
            else if (change.Kind == OmsiObjectChangeKind.Copy)
                SwapCopyInSummary(change, false);
            else if (change.Kind == OmsiObjectChangeKind.Retype || change.Kind == OmsiObjectChangeKind.Labels || change.Kind == OmsiObjectChangeKind.VarParent)
                ApplyElementChange(change, false);
            else
                MoveInSummary(change, false);
        }

        /// <summary>Applies an undone change again.</summary>
        public void Redo(OmsiMapSummary summary, OmsiObjectChange change)
        {
            if (change == null)
                throw new ArgumentNullException(nameof(change));
            if (change.IsApplied)
                throw new OmsiStepRefusedException("The change is already applied.");
            ReplayFiles(change.Files, false);
            change.IsApplied = true;
            if (change.Kind == OmsiObjectChangeKind.Placement)
                AddToSummary(summary, change);
            else if (change.Kind == OmsiObjectChangeKind.Deletion)
                RemoveFromSummary(summary, change);
            else if (change.Kind == OmsiObjectChangeKind.Replacement)
            {
                change.Record.AssetPath = change.AssetAfter;
                if (change.RulesAfter != null)
                    SetRules(change.Record, change.RulesAfter);
                if (change.PoseAfter != null)
                    SetPose(change.Record, change.PoseAfter);
            }
            else if (change.Kind == OmsiObjectChangeKind.Rules)
            {
                if (change.ElementAfter != null)
                    ApplyElementChange(change, true);
                else
                    SetRules(change.Record, change.RulesAfter);
            }
            else if (change.Kind == OmsiObjectChangeKind.Copy)
                SwapCopyInSummary(change, true);
            else if (change.Kind == OmsiObjectChangeKind.Retype || change.Kind == OmsiObjectChangeKind.Labels || change.Kind == OmsiObjectChangeKind.VarParent)
                ApplyElementChange(change, true);
            else
                MoveInSummary(change, true);
        }

        /// <summary>Gives a record a place and orientation: tile-local east, north, height, heading, pitch and bank.</summary>
        private static void SetPose(OmsiObjectRecord record, double[] pose)
        {
            record.LocalX = pose[0];
            record.LocalY = pose[1];
            record.Height = pose[2];
            record.HeadingDegrees = pose[3];
            record.PitchDegrees = pose[4];
            record.BankDegrees = pose[5];
        }

        private static void AddFile(OmsiObjectChange change, string relativePath, byte[] before, byte[] after)
        {
            change.Files.Add(new OmsiObjectChange.FileState { RelativePath = relativePath, Before = before, After = after });
        }

        /// <summary>Writes the after state, or the before state when undoing, after checking every file first.</summary>
        private void WriteFiles(OmsiObjectChange change, bool undo)
        {
            ApplyFiles(change.Files, undo);
        }

        private static void AddToSummary(OmsiMapSummary summary, OmsiObjectChange change)
        {
            change.Tile.Objects.Insert(Math.Min(change.ListIndex, change.Tile.Objects.Count), change.Record);
            change.Tile.ObjectCount++;
            if (summary != null)
                summary.ObjectCount++;
            foreach (var attached in change.RemovedAttachedObjects)
                if (!change.Tile.AttachedObjects.Contains(attached))
                {
                    change.Tile.AttachedObjects.Add(attached);
                    change.Tile.AttachmentCount++;
                    if (summary != null)
                        summary.AttachmentCount++;
                }
        }

        private static void RemoveFromSummary(OmsiMapSummary summary, OmsiObjectChange change)
        {
            foreach (var attached in change.RemovedAttachedObjects)
                if (change.Tile.AttachedObjects.Remove(attached))
                {
                    change.Tile.AttachmentCount--;
                    if (summary != null)
                        summary.AttachmentCount--;
                }
            if (!change.Tile.Objects.Remove(change.Record))
                return;
            change.Tile.ObjectCount--;
            if (summary != null)
                summary.ObjectCount--;
        }

        /// <summary>Moves a transferred record between the tiles of the summary; the map total stays the same.</summary>
        private static void MoveInSummary(OmsiObjectChange change, bool forward)
        {
            var from = forward ? change.Tile : change.TargetTile;
            var to = forward ? change.TargetTile : change.Tile;
            foreach (var attached in change.MovedAttachedObjects)
                if (from.AttachedObjects.Remove(attached))
                    to.AttachedObjects.Add(attached);
            if (from.Objects.Remove(change.Record))
                from.ObjectCount--;
            var position = forward ? change.PositionAfter : change.PositionBefore;
            change.Record.LocalX = position[0];
            change.Record.LocalY = position[1];
            to.Objects.Insert(Math.Min(forward ? change.TargetListIndex : change.ListIndex, to.Objects.Count), change.Record);
            to.ObjectCount++;
        }

        private static OmsiObjectView FindObject(OmsiRecordFile tile, int objectId, string tileFileName)
        {
            foreach (var view in OmsiTileRecords.Of<OmsiObjectView>(tile))
                if (view.Id == objectId)
                    return view;
            throw new InvalidOperationException("Object " + objectId + " was not found in " + tileFileName + ".");
        }

        /// <summary>The tile's position in global.cfg's [map] list, which entry points use to name their tile.</summary>
        private static int TileIndexOf(OmsiRecordFile config, string tilePath)
        {
            var index = 0;
            foreach (var record in config.Records)
            {
                if (!string.Equals(record.Name, "map", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (record.Fields.Count == 3 && SamePath(record.GetField(2), tilePath))
                    return index;
                index++;
            }
            throw new InvalidOperationException(tilePath + " is not listed in global.cfg.");
        }

        private static bool SamePath(string omsiPath, string relativePath)
        {
            try
            {
                return string.Equals(OmsiRelativePath.Normalize(omsiPath), relativePath, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static bool SameBytes(byte[] first, byte[] second)
        {
            if (first.Length != second.Length)
                return false;
            for (var index = 0; index < first.Length; index++)
                if (first[index] != second[index])
                    return false;
            return true;
        }

        /// <summary>
        /// Discards the workspace copy of a tile, so the original is shown again, without a summary to keep up to date. See
        /// <see cref="RevertTile(OmsiMapSummary, string)"/>.
        /// </summary>
        public OmsiTileRevertChange RevertTile(string tileFileName)
        {
            return RevertTile(null, tileFileName);
        }

        /// <summary>
        /// Discards the workspace copy of a tile, so the original is shown again. Entry points of that tile get their
        /// original object indices back, because deleting objects in the tile may have shifted them, and the terrain around
        /// follows the roads that remain. The tile in <paramref name="summary"/> gets the original's records in place, so
        /// steps that hold its tile summaries stay valid. Returns the step that takes it back, or null when no file changed.
        /// When the revert fails, every file it wrote is put back and the failure is thrown, so files and summary are as before; when
        /// putting them back fails too, <see cref="OmsiRollBackFailedException"/> says so: the files may hold part of the revert while
        /// the summary is unchanged, so the map must be read again.
        /// </summary>
        public OmsiTileRevertChange RevertTile(OmsiMapSummary summary, string tileFileName)
        {
            var workspace = RequireWorkspace();
            var tilePath = OmsiRelativePath.Normalize(tileFileName);
            // Without its file the map would still list an added tile; deleting it takes it out of the list.
            if (IsTileAdded(tilePath))
                throw new InvalidOperationException(tilePath + " was added in this project and has no original; delete the tile instead.");
            var config = OmsiRecordFile.Parse(workspace.ReadAllBytes(GlobalConfigFileName), OmsiGlobalConfigLayouts.Instance);
            var change = RevertedFiles(config, tilePath, out var touched);
            var before = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in touched)
                before[path] = Existing(workspace, path);

            // Everything that reads a file happens before the summary changes: a revert that fails leaves the files and the summary as they were.
            Action present;
            try
            {
                workspace.Revert(tilePath);
                if (workspace.IsModified(GlobalConfigFileName))
                    RestoreEntryPoints(workspace, tilePath);
                // Roads of this tile may have fitted the terrain here and around; it follows the roads that remain.
                if (workspace.ModifiedFiles().Exists(path => path.EndsWith(".terrain", StringComparison.OrdinalIgnoreCase)))
                {
                    var fresh = Read();
                    var tile = fresh.Tiles.Find(candidate => SamePath(candidate.FileName, tilePath));
                    if (tile != null)
                        RefitTerrainAround(fresh, tile);
                }

                foreach (var path in touched)
                {
                    var after = Existing(workspace, path);
                    if (!SameState(before[path], after))
                        change.Files.Add(new OmsiObjectChange.FileState { RelativePath = path, Before = before[path], After = after });
                }
                if (change.Files.Count == 0)
                    return null;
                // Signal routes over the tile's track follow the original's order of elements; a route over a piece the original lacks refuses the revert (ADR 105).
                var routeRefusals = KeepSignalRoutes(change.Files);
                if (routeRefusals.Count > 0)
                    throw new OmsiStepRefusedException(string.Join(" ", routeRefusals));
                var routeState = change.Files.Find(file => string.Equals(file.RelativePath, OmsiSignalRoutes.FileName, StringComparison.OrdinalIgnoreCase));
                if (routeState != null)
                {
                    before[OmsiSignalRoutes.FileName] = routeState.Before;
                    touched.Add(OmsiSignalRoutes.FileName);
                    WriteState(workspace, OmsiSignalRoutes.FileName, routeState.After);
                }
                present = ReadRevertPresentation(summary, change);
            }
            catch (Exception failure)
            {
                // A revert that did not finish leaves no half of itself behind.
                RollBackAfter(failure, () =>
                {
                    var written = new List<OmsiObjectChange.FileState>();
                    foreach (var path in touched)
                    {
                        var now = Existing(workspace, path);
                        if (!SameState(before[path], now))
                            written.Add(new OmsiObjectChange.FileState { RelativePath = path, Before = before[path], After = now });
                    }
                    ApplyFiles(written, true);
                });
                throw;
            }

            present?.Invoke();
            return change;
        }

        /// <summary>
        /// After a tile was reverted, the entry points of that tile are the ones the original map lists: one made for an object the revert took
        /// away goes, one deleted comes back, and the numbers of the rest are the original's.
        /// </summary>
        private void RestoreEntryPoints(OmsiMapWorkspace workspace, string tilePath)
        {
            var original = OmsiRecordFile.Load(GlobalConfigPath, OmsiGlobalConfigLayouts.Instance);
            var config = OmsiRecordFile.Parse(workspace.ReadAllBytes(GlobalConfigFileName), OmsiGlobalConfigLayouts.Instance);
            var tileIndex = TileIndexOf(original, tilePath);
            var originalEntries = FindEntryList(original);
            var entries = FindEntryList(config);
            if (originalEntries == null || entries == null)
                return;

            List<string[]> Groups(OmsiRecord list, bool inTile)
            {
                var groups = new List<string[]>();
                for (var field = 1; field + EntryFieldCount <= list.Fields.Count; field += EntryFieldCount)
                {
                    var group = new string[EntryFieldCount];
                    for (var part = 0; part < EntryFieldCount; part++)
                        group[part] = list.GetField(field + part);
                    var inThisTile = list.TryGetInt(field + 10, out var entryTile) && entryTile == tileIndex;
                    if (inThisTile == inTile)
                        groups.Add(group);
                }
                return groups;
            }

            var others = Groups(entries, false);
            var restored = Groups(originalEntries, true);
            // The restored ones take the place the tile's had in the list, else the end.
            var firstOfTile = -1;
            var seen = 0;
            for (var field = 1; field + EntryFieldCount <= entries.Fields.Count && firstOfTile < 0; field += EntryFieldCount)
            {
                if (entries.TryGetInt(field + 10, out var entryTile) && entryTile == tileIndex)
                    firstOfTile = seen;
                else
                    seen++;
            }
            var all = new List<string[]>(others);
            all.InsertRange(firstOfTile < 0 ? all.Count : firstOfTile, restored);
            if (all.Count == 0)
                return;
            ReplaceEntryList(config, _ => all.SelectMany(group => group));
            workspace.Save(GlobalConfigFileName, config);
        }

        private OmsiMapWorkspace RequireWorkspace()
        {
            if (Workspace == null)
                throw new InvalidOperationException("Save a MapWorks project before editing; the map is open read-only.");
            return Workspace;
        }

        private static string CheckConfig(string globalConfigPath)
        {
            return OmsiMapReader.ResolveGlobalConfig(globalConfigPath);
        }
    }
}
