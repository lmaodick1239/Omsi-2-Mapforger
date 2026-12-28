using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OmsiMapEditor.Core;
using OmsiMapEditor.OMSI;
using UnityEngine;

namespace OmsiMapEditor.World
{
    /// <summary>
    /// Placements by tile: each tile keeps the instances its objects, attached objects and rows give each kind until its
    /// records, the terrain under its objects or the kinds it waits for change, so an edit builds only the tiles it
    /// touched again. Each kind draws its tiles' instances in map order, objects before rows as before, and leaves out
    /// tiles whose box is outside the camera's view.
    /// </summary>
    public sealed partial class MapObjectRenderer
    {
        /// <summary>The instances one tile gives a kind, from its objects and attached objects or from its rows along splines.</summary>
        private sealed class Segment
        {
            public KindData Kind;
            public TilePlacements Owner;
            public bool Row;
            public Matrix4x4[] Instances = new Matrix4x4[0];
            public Matrix4x4[] CrossInstances = new Matrix4x4[0];
            public int Count;
            public SortedDictionary<int, PreviewInstance> Previews;
        }

        private sealed class PreviewInstance
        {
            public Bounds Bounds;
            public bool Visible;
        }

        /// <summary>A placed object, attached object or first object of a row that has attachment points, with its frame.</summary>
        private sealed class AttachParent
        {
            public OmsiTileSummary Tile;
            public int Id;
            public string AssetPath;
            public Matrix4x4 Frame;
            public OmsiObjectModel Model;
        }

        /// <summary>What one tile puts on the map, and what it was built from.</summary>
        private sealed class TilePlacements
        {
            public OmsiTileSummary Tile;
            public Snapshot Records = new Snapshot();
            public readonly Dictionary<OmsiObjectRecord, Placement> Bindings = new Dictionary<OmsiObjectRecord, Placement>();
            public readonly List<Segment> Objects = new List<Segment>();
            public readonly List<Segment> Rows = new List<Segment>();

            /// <summary>The tile's records in <see cref="instanceOf"/>.</summary>
            public readonly List<OmsiObjectRecord> Placed = new List<OmsiObjectRecord>();

            public readonly List<AttachParent> AttachParents = new List<AttachParent>();

            /// <summary>The terrain tiles its objects stand on.</summary>
            public readonly HashSet<long> GroundTiles = new HashSet<long>();

            /// <summary>Kinds its objects use that are not read yet; the tile is built again once they are.</summary>
            public readonly HashSet<string> MissingKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public Bounds ObjectBounds;
            public bool HasObjectBounds;
            public Bounds RowBounds;
            public bool HasRowBounds;

            /// <summary>Built again at the next update, such as after a drag previewed its objects elsewhere.</summary>
            public bool Stale = true;

            public bool Visible;
            public int Pass;
        }

        /// <summary>
        /// The values something was built from, kept by value and by reference; describing them again tells whether one
        /// changed, without a hash that two different states could share.
        /// </summary>
        private sealed class Snapshot
        {
            public Dictionary<object, object> Identity;

            public Snapshot Copy(Dictionary<object, object> identity = null)
            {
                return new Snapshot
                {
                    references = (object[])references.Clone(), values = (double[])values.Clone(),
                    referenceCount = referenceCount, valueCount = valueCount, Identity = identity
                };
            }

            private object[] references = new object[16];
            private double[] values = new double[16];
            private int referenceCount = -1;
            private int valueCount;
            private int referenceAt;
            private int valueAt;
            private bool writing;
            private bool differs;

            /// <summary>Starts comparing with the kept values, or with <paramref name="write"/> keeping new ones.</summary>
            public void Begin(bool write)
            {
                writing = write;
                differs = !write && referenceCount < 0;
                referenceAt = 0;
                valueAt = 0;
            }

            public void Add(object reference)
            {
                if (reference != null && Identity != null && Identity.TryGetValue(reference, out var original))
                    reference = original;
                if (writing)
                {
                    if (referenceAt == references.Length)
                        Array.Resize(ref references, references.Length * 2);
                    references[referenceAt++] = reference;
                }
                else if (!differs)
                    differs = referenceAt >= referenceCount || !ReferenceEquals(references[referenceAt++], reference);
            }

            public void Add(double value)
            {
                if (writing)
                {
                    if (valueAt == values.Length)
                        Array.Resize(ref values, values.Length * 2);
                    values[valueAt++] = value;
                }
                else if (!differs)
                    differs = valueAt >= valueCount || values[valueAt++] != value;
            }

            /// <summary>After comparing, true when everything was the same; after writing, the new values are kept.</summary>
            public bool End()
            {
                if (!writing)
                    return !differs && referenceAt == referenceCount && valueAt == valueCount;
                if (referenceCount > referenceAt)
                    Array.Clear(references, referenceAt, referenceCount - referenceAt);
                referenceCount = referenceAt;
                valueCount = valueAt;
                writing = false;
                return true;
            }
        }

        private readonly Dictionary<OmsiTileSummary, TilePlacements> tilePlacements = new Dictionary<OmsiTileSummary, TilePlacements>();

        // Objects along splines by tile, laid out again only when splines or rows changed.
        private Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>> rowsByTile;
        private readonly HashSet<string> rowKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Snapshot rowRecords = new Snapshot();
        private bool recordsDirty = true;

        // Kinds uploaded and terrain read again since the last update; the tiles that wait for them are built again.
        private readonly HashSet<string> addedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> missingPlacementKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<long> changedGround = new HashSet<long>();

        private readonly Plane[] frustum = new Plane[6];
        private readonly HashSet<Segment> previewSegments = new HashSet<Segment>();
        private readonly Dictionary<OmsiObjectRecord, Matrix4x4> previewFrames = new Dictionary<OmsiObjectRecord, Matrix4x4>();
        private int placementRevision;
        private int placementTaskRevision;
        private Task<PlacementBuildResult> placementTask;
        private PlacementBuildInput placementInput;
        private CancellationTokenSource placementCancel;

        /// <summary>Builds the placements of a tile again at the next refresh, as after an edit of one of its objects.</summary>
        public void InvalidateTile(OmsiTileSummary tile)
        {
            if (tile != null && tilePlacements.TryGetValue(tile, out var placements))
            {
                placements.Stale = true;
                placementRevision++;
            }
        }

        private void ClearPlacements()
        {
            placementRevision++;
            placementCancel?.Cancel();
            placementCancel = null;
            placementTask = null;
            placementInput = null;
            previewSegments.Clear();
            previewFrames.Clear();
            tilePlacements.Clear();
            rowsByTile = null;
            rowKinds.Clear();
            rowFirsts = null;
            rowRecords = new Snapshot();
            recordsDirty = true;
            addedKinds.Clear();
            missingPlacementKinds.Clear();
            changedGround.Clear();
            instanceOf.Clear();
        }

        /// <summary>
        /// Instance matrices for every placement: position on the map, standing on the terrain unless absolute, turned
        /// clockwise by the heading as OMSI does. Only tiles that changed are built again. Unknown kinds, such as newly
        /// placed ones, are read first.
        /// </summary>
        // OMSI's scalar setters are internal to its assembly. Clone once per record rather than reflecting
        // each property; lists enumerated by workers are detached explicitly in CapturePlacementInput.
        private static readonly MethodInfo CloneRecordMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static T SnapshotRecord<T>(T record) where T : class
        {
            return record == null ? null : (T)CloneRecordMethod.Invoke(record, null);
        }

        private static void SetSnapshotList<T>(object target, string property, List<T> values)
        {
            target.GetType().GetField("<" + property + ">k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, values);
        }

        private sealed class PreviousPlacement
        {
            public Snapshot Records;
            public bool Stale;
            public bool Visible;
            public HashSet<long> GroundTiles;
            public HashSet<string> MissingKinds;
        }

        private sealed class PlacementBuildInput
        {
            public OmsiMapSummary Map;
            public Dictionary<long, OmsiTerrain> Terrains;
            public double TileSize;
            public double OriginX;
            public double OriginY;
            public TileVisibilityWindow Window;
            public bool LoadVisibleOnly;
            public Dictionary<object, object> Identity = new Dictionary<object, object>();
            public Dictionary<string, KindData> Kinds = new Dictionary<string, KindData>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Requested;
            public HashSet<string> Added;
            public HashSet<long> Ground;
            public bool CheckRecords;
            public Dictionary<OmsiTileSummary, PreviousPlacement> Previous = new Dictionary<OmsiTileSummary, PreviousPlacement>();
            public Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>> Rows;
            public Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>> Firsts;
            public Snapshot RowRecords;
            public HashSet<string> RowKinds;
            public OmsiSplineProfileCatalog RowProfiles;
        }

        private sealed class PlacementBuildResult
        {
            public PlacementBuildInput Input;
            public TilePlacements[] Built;
            public HashSet<string> Missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>> Rows;
            public Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>> Firsts;
            public Snapshot RowRecords;
            public HashSet<string> RowKinds;
            public OmsiSplineProfileCatalog RowProfiles;
        }

        private PlacementBuildInput CapturePlacementInput()
        {
            var input = new PlacementBuildInput
            {
                Map = SnapshotRecord(summary), TileSize = tileSize, OriginX = originX, OriginY = originY, Window = visibilityWindow,
                LoadVisibleOnly = LoadVisibleOnly,
                Requested = new HashSet<string>(requestedKinds, StringComparer.OrdinalIgnoreCase),
                Added = new HashSet<string>(addedKinds, StringComparer.OrdinalIgnoreCase), Ground = new HashSet<long>(changedGround),
                CheckRecords = recordsDirty || rowsByTile == null, RowKinds = new HashSet<string>(rowKinds, StringComparer.OrdinalIgnoreCase)
            };
            if (!string.IsNullOrEmpty(installationRoot))
            {
                rowProfiles = rowProfiles != null && rowProfilesRoot == installationRoot ? rowProfiles : new OmsiSplineProfileCatalog(installationRoot);
                rowProfilesRoot = installationRoot;
                input.RowProfiles = rowProfiles;
            }
            var copiedTiles = new List<OmsiTileSummary>(summary.Tiles.Count);
            input.Identity[input.Map] = summary;
            input.Rows = rowsByTile == null ? null : new Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>>();
            input.Firsts = new Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>>();
            foreach (var original in summary.Tiles)
            {
                var tile = SnapshotRecord(original);
                copiedTiles.Add(tile);
                input.Identity[tile] = original;
                List<T> CopyRecords<T>(List<T> records) where T : class
                {
                    var copies = new List<T>(records.Count);
                    foreach (var record in records)
                    {
                        var copy = SnapshotRecord(record);
                        input.Identity[copy] = record;
                        copies.Add(copy);
                    }
                    return copies;
                }
                SetSnapshotList(tile, nameof(tile.Objects), CopyRecords(original.Objects));
                SetSnapshotList(tile, nameof(tile.AttachedObjects), CopyRecords(original.AttachedObjects));
                SetSnapshotList(tile, nameof(tile.Splines), CopyRecords(original.Splines));
                SetSnapshotList(tile, nameof(tile.SplineAttachments), CopyRecords(original.SplineAttachments));
                if (tilePlacements.TryGetValue(original, out var previous))
                    input.Previous[tile] = new PreviousPlacement
                    {
                        Records = previous.Records.Copy(input.Identity), Stale = previous.Stale, Visible = previous.Visible,
                        GroundTiles = new HashSet<long>(previous.GroundTiles),
                        MissingKinds = new HashSet<string>(previous.MissingKinds, StringComparer.OrdinalIgnoreCase)
                    };
                if (rowsByTile != null && rowsByTile.TryGetValue(original, out var rows))
                    input.Rows[tile] = rows;
                if (rowFirsts != null && rowFirsts.TryGetValue(original, out var firsts))
                    input.Firsts[tile] = firsts;
            }
            SetSnapshotList(input.Map, nameof(summary.Tiles), copiedTiles);
            input.RowRecords = rowRecords.Copy(input.Identity);
            foreach (var pair in kinds)
            {
                var kind = pair.Value;
                input.Kinds[pair.Key] = new KindData
                {
                    AssetPath = kind.AssetPath, Model = kind.Model, ModelReady = kind.Mesh != null,
                    HasCrossInstances = kind.HasCrossInstances, Extent = kind.Mesh != null ? LocalBounds(kind) : default(Bounds?)
                };
            }
            input.Terrains = new Dictionary<long, OmsiTerrain>(terrains);
            return input;
        }

        private void UpdatePlacements()
        {
            if (placementTask == null)
            {
                placementInput = CapturePlacementInput();
                addedKinds.Clear();
                changedGround.Clear();
                recordsDirty = false;
                placementTaskRevision = placementRevision;
                placementCancel = new CancellationTokenSource();
                var input = placementInput;
                var token = placementCancel.Token;
                placementTask = Task.Run(() => BuildPlacements(input, token), token);
                return;
            }
            if (!placementTask.IsCompleted)
                return;
            var task = placementTask;
            var captured = placementInput;
            placementTask = null;
            placementInput = null;
            placementCancel.Dispose();
            placementCancel = null;
            if (task.IsFaulted)
                Debug.LogException(task.Exception);
            if (task.IsFaulted || task.IsCanceled || placementTaskRevision != placementRevision)
            {
                addedKinds.UnionWith(captured.Added);
                changedGround.UnionWith(captured.Ground);
                recordsDirty |= captured.CheckRecords;
                placementsDirty = true;
                return;
            }
            ApplyPlacements(task.Result);
        }

        private static PlacementBuildResult BuildPlacements(PlacementBuildInput input, CancellationToken token)
        {
            var rows = new PlacementBuilder(input, true);
            var rowsChanged = input.CheckRecords && rows.LayRows();
            var result = new PlacementBuildResult
            {
                Input = input, Built = new TilePlacements[input.Map.Tiles.Count], Rows = rows.rowsByTile,
                Firsts = rows.rowFirsts, RowRecords = rows.rowRecords, RowKinds = rows.rowKinds
            };
            var rebuildRows = rowsChanged || input.Added.Overlaps(rows.rowKinds);
            Parallel.For(0, input.Map.Tiles.Count, new ParallelOptions { CancellationToken = token }, index =>
            {
                var tile = input.Map.Tiles[index];
                rows.rowFirsts.TryGetValue(tile, out var firsts);
                if (!rebuildRows && input.Previous.TryGetValue(tile, out var previous) && !previous.Stale &&
                    !previous.GroundTiles.Overlaps(input.Ground) && !previous.MissingKinds.Overlaps(input.Added))
                {
                    if (!input.CheckRecords)
                        return;
                    previous.Records.Begin(false);
                    DescribeTile(previous.Records, tile, firsts);
                    if (previous.Records.End())
                        return;
                }
                var builder = new PlacementBuilder(input);
                var placements = new TilePlacements
                {
                    Tile = tile, Records = new Snapshot { Identity = input.Identity },
                    Visible = input.Previous.TryGetValue(tile, out var old) && old.Visible
                };
                builder.BuildTile(placements, firsts);
                placements.Records.Begin(true);
                DescribeTile(placements.Records, tile, firsts);
                placements.Records.End();
                placements.Records.Identity = null;
                if (rows.rowsByTile.TryGetValue(tile, out var laid))
                    builder.BuildRows(placements, laid);
                result.Built[index] = placements;
                lock (result.Missing)
                    result.Missing.UnionWith(builder.unrequestedKinds);
            });
            result.RowRecords.Identity = null;
            return result;
        }

        private void ApplyPlacements(PlacementBuildResult result)
        {
            var input = result.Input;
            var present = new HashSet<OmsiTileSummary>();
            foreach (var tile in input.Map.Tiles)
                present.Add((OmsiTileSummary)input.Identity[tile]);
            var removed = new List<OmsiTileSummary>();
            foreach (var pair in tilePlacements)
                if (!present.Contains(pair.Key))
                    removed.Add(pair.Key);
            foreach (var tile in removed)
            {
                var old = tilePlacements[tile];
                foreach (var record in old.Placed)
                    instanceOf.Remove(record);
                ClearPreviewSegments(old);
                tilePlacements.Remove(tile);
            }
            // Remove all old bindings first: a record can move from one changed tile to another.
            foreach (var built in result.Built)
                if (built != null && tilePlacements.TryGetValue((OmsiTileSummary)input.Identity[built.Tile], out var old))
                {
                    foreach (var record in old.Placed)
                        instanceOf.Remove(record);
                    ClearPreviewSegments(old);
                }
            foreach (var built in result.Built)
            {
                if (built == null)
                    continue;
                built.Tile = (OmsiTileSummary)input.Identity[built.Tile];
                foreach (var segment in built.Objects)
                    segment.Kind = kinds[segment.Kind.AssetPath];
                foreach (var segment in built.Rows)
                    segment.Kind = kinds[segment.Kind.AssetPath];
                foreach (var parent in built.AttachParents)
                    parent.Tile = built.Tile;
                built.Placed.Clear();
                foreach (var binding in built.Bindings)
                {
                    var record = (OmsiObjectRecord)input.Identity[binding.Key];
                    var place = binding.Value;
                    place.Tile = built.Tile;
                    place.Kind = place.Segment.Kind;
                    instanceOf[record] = place;
                    built.Placed.Add(record);
                }
                built.Bindings.Clear();
                tilePlacements[built.Tile] = built;
            }
            rowsByTile = new Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>>();
            foreach (var pair in result.Rows)
                rowsByTile[(OmsiTileSummary)input.Identity[pair.Key]] = pair.Value;
            rowFirsts = new Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>>();
            foreach (var pair in result.Firsts)
                rowFirsts[(OmsiTileSummary)input.Identity[pair.Key]] = pair.Value;
            rowRecords = result.RowRecords;
            rowKinds.Clear();
            rowKinds.UnionWith(result.RowKinds);
            RestorePlacementPreviews();
            Assemble();
            missingPlacementKinds.UnionWith(result.Missing);
        }

        private void LoadMissingPlacementKinds()
        {
            if (loading != null || pending != null || missingPlacementKinds.Count == 0 || summary == null || !objectsVisible || IsZoomedOutForObjects)
                return;
            // A preview or the streaming loader may have requested a kind after the placement snapshot.
            missingPlacementKinds.ExceptWith(requestedKinds);
            if (missingPlacementKinds.Count == 0)
                return;
            var missing = new List<string>(missingPlacementKinds);
            missingPlacementKinds.Clear();
            requestedKinds.UnionWith(missing);
            var root = installationRoot;
            var maxTex = ObjectLoadingSettings.NormalizeMaxTextureSize(MaxTextureSize);
            loadingGeneration = generation;
            loadingTotalKinds = missing.Count;
            loadingReadKinds = 0;
            loading = Task.Run(() =>
            {
                var data = new LoadData();
                ReadKinds(missing, root, data, maxTex, sharedTexturePaths, () => Interlocked.Increment(ref loadingReadKinds));
                return data;
            });
        }

        // A rebuild can change segment indices or move a record to another tile. Rebind by record, not by index.
        private void RestorePlacementPreviews()
        {
            List<OmsiObjectRecord> removed = null;
            foreach (var preview in previewFrames)
            {
                if (!instanceOf.TryGetValue(preview.Key, out var place) || place.Kind.Mesh == null)
                {
                    if (removed == null)
                        removed = new List<OmsiObjectRecord>();
                    removed.Add(preview.Key);
                }
                else if (place.Segment.Previews?.ContainsKey(place.Index) != true)
                    ApplyPlacementPreview(place, preview.Value);
            }
            if (removed != null)
                foreach (var item in removed)
                    previewFrames.Remove(item);
        }

        /// <summary>Everything a tile's object instances depend on besides terrain and kinds.</summary>
        private static void DescribeTile(Snapshot snapshot, OmsiTileSummary tile,
            List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>> firsts)
        {
            snapshot.Add(tile.X);
            snapshot.Add(tile.Y);
            snapshot.Add(tile.Objects.Count);
            foreach (var item in tile.Objects)
            {
                snapshot.Add(item);
                snapshot.Add(item.AssetPath);
                snapshot.Add(item.Id);
                snapshot.Add(item.LocalX);
                snapshot.Add(item.LocalY);
                snapshot.Add(item.Height);
                snapshot.Add(item.HeadingDegrees);
                snapshot.Add(item.PitchDegrees);
                snapshot.Add(item.BankDegrees);
            }
            snapshot.Add(tile.AttachedObjects.Count);
            foreach (var attached in tile.AttachedObjects)
            {
                snapshot.Add(attached);
                snapshot.Add(attached.AssetPath);
                snapshot.Add(attached.Id);
                snapshot.Add(attached.ParentId);
                snapshot.Add(attached.AttachPointIndex);
                snapshot.Add(attached.HeadingDegrees);
                snapshot.Add(attached.PitchDegrees);
                snapshot.Add(attached.BankDegrees);
            }
            snapshot.Add(firsts?.Count ?? 0);
            if (firsts == null)
                return;
            foreach (var first in firsts)
            {
                var placed = first.Value.Value;
                snapshot.Add(first.Key);
                snapshot.Add(first.Value.Key);
                snapshot.Add(placed.WorldX);
                snapshot.Add(placed.WorldY);
                snapshot.Add(placed.Height);
                snapshot.Add(placed.HeadingDegrees);
                snapshot.Add(placed.PitchDegrees);
                snapshot.Add(placed.BankDegrees);
            }
        }

        /// <summary>Everything the layout of rows along splines depends on: the splines and the row records of all tiles.</summary>
        private static void DescribeRows(Snapshot snapshot, OmsiMapSummary map)
        {
            snapshot.Add(map.Tiles.Count);
            foreach (var tile in map.Tiles)
            {
                snapshot.Add(tile);
                snapshot.Add(tile.X);
                snapshot.Add(tile.Y);
                snapshot.Add(tile.Splines.Count);
                foreach (var spline in tile.Splines)
                {
                    snapshot.Add(spline);
                    snapshot.Add(spline.Id);
                    snapshot.Add(spline.PreviousId);
                    snapshot.Add(spline.NextId);
                    snapshot.Add(spline.LocalX);
                    snapshot.Add(spline.LocalY);
                    snapshot.Add(spline.Height);
                    snapshot.Add(spline.EndHeight);
                    snapshot.Add(spline.GradientStartPercent);
                    snapshot.Add(spline.GradientEndPercent);
                    snapshot.Add(spline.CantStartPercent);
                    snapshot.Add(spline.CantEndPercent);
                    snapshot.Add(spline.HeadingDegrees);
                    snapshot.Add(spline.LengthMeters);
                    snapshot.Add(spline.RadiusMeters);
                    snapshot.Add(spline.IsSplineH ? 1 : 0);
                    snapshot.Add(spline.IsMirrored ? 1 : 0);
                    snapshot.Add(spline.ChainOffset ?? double.MinValue);
                }
                snapshot.Add(tile.SplineAttachments.Count);
                foreach (var row in tile.SplineAttachments)
                {
                    snapshot.Add(row);
                    snapshot.Add(row.AssetPath);
                    snapshot.Add(row.Id);
                    snapshot.Add(row.SplineIndex);
                    snapshot.Add(row.LateralOffset);
                    snapshot.Add(row.Height);
                    snapshot.Add(row.StartDistance);
                    snapshot.Add(row.HeadingDegrees);
                    snapshot.Add(row.Interval);
                    snapshot.Add(row.Range);
                    snapshot.Add(row.IsRepeater ? 1 : 0);
                    snapshot.Add(row.Tilt ? 1 : 0);
                }
            }
        }

        private OmsiSplineProfileCatalog rowProfiles;
        private string rowProfilesRoot;

        /// <summary>True when any tile in <paramref name="changedTiles"/> or an adjacent tile has spline attachments or laid rows.</summary>
        private bool HasAffectedSplineRows(IReadOnlyList<OmsiTileSummary> changedTiles)
        {
            for (var index = 0; index < changedTiles.Count; index++)
            {
                var tile = changedTiles[index];
                if (tile == null)
                    continue;
                if (tile.SplineAttachments.Count > 0)
                    return true;
                if (rowsByTile.TryGetValue(tile, out var rows) && rows.Count > 0)
                    return true;
            }

            foreach (var tile in summary.Tiles)
            {
                var hasRows = tile.SplineAttachments.Count > 0 || (rowsByTile.TryGetValue(tile, out var rows) && rows.Count > 0);
                if (!hasRows)
                    continue;
                for (var index = 0; index < changedTiles.Count; index++)
                {
                    var changed = changedTiles[index];
                    if (changed != null && Math.Abs(tile.X - changed.X) <= 1 && Math.Abs(tile.Y - changed.Y) <= 1)
                        return true;
                }
            }
            return false;
        }

        private void ClearPreviewSegments(TilePlacements placements)
        {
            if (previewSegments.Count == 0)
                return;
            foreach (var segment in placements.Objects)
                if (segment.Previews != null)
                    previewSegments.Remove(segment);
        }

        private sealed class PlacementBuilder
        {
            private readonly PlacementBuildInput input;
            private readonly OmsiMapSummary summary;
            private readonly double tileSize;
            private readonly double originX;
            private readonly double originY;
            private readonly TileVisibilityWindow visibilityWindow;
            private readonly Dictionary<string, KindData> kinds;
            private readonly HashSet<string> requestedKinds;
            private readonly Dictionary<string, KindData> kindOfText = new Dictionary<string, KindData>(StringComparer.Ordinal);
            public readonly HashSet<string> unrequestedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<KindData, Segment> segmentOf = new Dictionary<KindData, Segment>();
            private readonly Dictionary<int, KeyValuePair<Matrix4x4, OmsiObjectModel>> framesById = new Dictionary<int, KeyValuePair<Matrix4x4, OmsiObjectModel>>();
            public Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>> rowsByTile;
            public Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>> rowFirsts;
            public HashSet<string> rowKinds;
            public Snapshot rowRecords;

            public PlacementBuilder(PlacementBuildInput input, bool layoutRows = false)
            {
                this.input = input;
                summary = input.Map;
                tileSize = input.TileSize;
                originX = input.OriginX;
                originY = input.OriginY;
                visibilityWindow = input.Window;
                kinds = input.Kinds;
                requestedKinds = input.Requested;
                rowsByTile = input.Rows;
                rowFirsts = input.Firsts;
                rowKinds = layoutRows ? new HashSet<string>(input.RowKinds, StringComparer.OrdinalIgnoreCase) : input.RowKinds;
                rowRecords = input.RowRecords;
            }

            private Matrix4x4 PlacementFrame(OmsiObjectModel model, OmsiTileSummary tile, double localX, double localY, double height,
                double headingDegrees, double pitchDegrees, double bankDegrees)
            {
                var worldX = tile.X * tileSize + localX;
                var worldY = tile.Y * tileSize + localY;
                var tx = (int)Math.Floor(worldX / tileSize);
                var ty = (int)Math.Floor(worldY / tileSize);
                var ground = !model.HasAbsoluteHeight && input.Terrains.TryGetValue(TileKey(tx, ty), out var terrain)
                    ? terrain.HeightAt(worldX - tx * tileSize, worldY - ty * tileSize, tileSize) : 0.0;
                return Matrix4x4.TRS(new Vector3((float)(worldX - originX), (float)(ground + height), (float)(worldY - originY)),
                    Orientation(headingDegrees, pitchDegrees, bankDegrees), Vector3.one);
            }

            public void BuildRows(TilePlacements placements, List<KeyValuePair<string, OmsiPlacedAttachment>> rows)
            {
                segmentOf.Clear();
                var requestMissing = !input.LoadVisibleOnly && visibilityWindow.ContainsTile(placements.Tile.X, placements.Tile.Y);
                foreach (var row in rows)
                {
                    var kind = KindOf(row.Key, placements.MissingKinds, requestMissing);
                    if (kind == null || !kind.ModelReady)
                        continue;
                    var placed = row.Value;
                    var position = new Vector3((float)(placed.WorldX - originX), (float)placed.Height, (float)(placed.WorldY - originY));
                    Add(SegmentOf(placements, kind, true), Matrix4x4.TRS(position, RowOrientation(placed), Vector3.one));
                }
            }

            public bool LayRows()
            {
                if (rowsByTile != null)
                {
                    rowRecords.Begin(false);
                    DescribeRows(rowRecords, summary);
                    if (rowRecords.End())
                        return false;
                }
                rowsByTile = new Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>>();
                rowKinds.Clear();
                rowFirsts = new Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>>();
                // Rows stand on the road's surface, lifted by the cant within each spline type's half cant width.
                var profiles = input.RowProfiles;
                var layout = new OmsiSplineAttachmentLayout(summary, profiles == null ? (Func<OmsiSplineRecord, double?>)null
                    : spline => profiles.Get(spline.AssetPath)?.HalfCantWidth);
                foreach (var tile in summary.Tiles)
                    foreach (var row in tile.SplineAttachments)
                    {
                        var placedRow = layout.Place(tile, row);
                        if (placedRow.Count > 0)
                        {
                            rowKinds.Add(row.AssetPath);
                            if (!rowsByTile.TryGetValue(tile, out var rows))
                                rowsByTile[tile] = rows = new List<KeyValuePair<string, OmsiPlacedAttachment>>();
                            foreach (var placed in placedRow)
                                rows.Add(new KeyValuePair<string, OmsiPlacedAttachment>(row.AssetPath, placed));
                        }
                        // A continuation shares its row's ID: only the row's own record carries objects.
                        if (row.IsRepeater || placedRow.Count == 0)
                            continue;
                        if (!rowFirsts.TryGetValue(tile, out var firsts))
                            rowFirsts[tile] = firsts = new List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>();
                        firsts.Add(new KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>(row.Id,
                            new KeyValuePair<string, OmsiPlacedAttachment>(row.AssetPath, placedRow[0])));
                    }
                rowRecords.Begin(true);
                DescribeRows(rowRecords, summary);
                rowRecords.End();
                return true;
            }

            private KindData KindOf(string assetPath, HashSet<string> missingKinds, bool requestIfMissing = true)
            {
                if (!kindOfText.TryGetValue(assetPath, out var kind))
                {
                    kinds.TryGetValue(assetPath, out kind);
                    kindOfText[assetPath] = kind;
                }
                if (kind == null)
                {
                    if (requestIfMissing && !requestedKinds.Contains(assetPath))
                        unrequestedKinds.Add(assetPath);
                    missingKinds?.Add(assetPath);
                }
                return kind;
            }

            public void BuildTile(TilePlacements placements, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>> firsts)
            {
                var tile = placements.Tile;
                placements.Objects.Clear();
                placements.Placed.Clear();
                placements.AttachParents.Clear();
                placements.GroundTiles.Clear();
                placements.MissingKinds.Clear();
                placements.HasObjectBounds = false;
                placements.Stale = false;
                segmentOf.Clear();
                framesById.Clear();
                var requestMissing = !input.LoadVisibleOnly && visibilityWindow.ContainsTile(tile.X, tile.Y);
                foreach (var item in tile.Objects)
                {
                    var kind = KindOf(item.AssetPath, placements.MissingKinds, requestMissing);
                    if (kind == null || !kind.ModelReady)
                        continue;
                    var frame = PlacementFrame(kind.Model, tile, item.LocalX, item.LocalY, item.Height, item.HeadingDegrees,
                        item.PitchDegrees, item.BankDegrees);
                    if (!kind.Model.HasAbsoluteHeight)
                        placements.GroundTiles.Add(TileKey((int)Math.Floor((tile.X * tileSize + item.LocalX) / tileSize),
                            (int)Math.Floor((tile.Y * tileSize + item.LocalY) / tileSize)));
                    framesById[item.Id] = new KeyValuePair<Matrix4x4, OmsiObjectModel>(frame, kind.Model);
                    RememberAttachParent(placements, item.Id, item.AssetPath, frame, kind.Model);
                    var segment = SegmentOf(placements, kind, false);
                    placements.Bindings[item] = new Placement { Kind = kind, Segment = segment, Index = Add(segment, frame), Tile = tile, Frame = frame };
                    placements.Placed.Add(item);
                }

                // The first object of a row can carry objects too; until its kind is read the tile waits for it, as the
                // objects hanging on it are left out meanwhile.
                if (firsts != null)
                    foreach (var first in firsts)
                    {
                        var rowKind = KindOf(first.Value.Key, placements.MissingKinds, requestMissing);
                        if (rowKind == null || !rowKind.ModelReady)
                            continue;
                        var placed = first.Value.Value;
                        var position = new Vector3((float)(placed.WorldX - originX), (float)placed.Height, (float)(placed.WorldY - originY));
                        var frame = Matrix4x4.TRS(position, RowOrientation(placed), Vector3.one);
                        framesById[first.Key] = new KeyValuePair<Matrix4x4, OmsiObjectModel>(frame, rowKind.Model);
                        RememberAttachParent(placements, first.Key, first.Value.Key, frame, rowKind.Model);
                    }

                // Attached objects hang at a point of their parent, which comes earlier in the tile; in file order an
                // attached parent is placed before its children.
                foreach (var attached in tile.AttachedObjects)
                {
                    var kind = KindOf(attached.AssetPath, placements.MissingKinds, requestMissing);
                    if (!framesById.TryGetValue(attached.ParentId, out var parent) || attached.AttachPointIndex < 0 ||
                        attached.AttachPointIndex >= parent.Value.AttachPoints.Count || kind == null || !kind.ModelReady)
                        continue;
                    var frame = parent.Key * AttachMatrix(parent.Value.AttachPoints[attached.AttachPointIndex]) *
                                Matrix4x4.Rotate(Orientation(attached.HeadingDegrees, attached.PitchDegrees, attached.BankDegrees));
                    framesById[attached.Id] = new KeyValuePair<Matrix4x4, OmsiObjectModel>(frame, kind.Model);
                    RememberAttachParent(placements, attached.Id, attached.AssetPath, frame, kind.Model);
                    Add(SegmentOf(placements, kind, false), frame);
                }
            }

            private void RememberAttachParent(TilePlacements placements, int id, string assetPath, Matrix4x4 frame, OmsiObjectModel model)
            {
                if (model.AttachPoints.Count == 0)
                    return;
                placements.AttachParents.Add(new AttachParent { Tile = placements.Tile, Id = id, AssetPath = assetPath, Frame = frame, Model = model });
            }

            /// <summary>The segment of a kind in the tile being built; <see cref="segmentOf"/> holds those of this tile.</summary>
            private Segment SegmentOf(TilePlacements placements, KindData kind, bool row)
            {
                if (segmentOf.TryGetValue(kind, out var segment))
                    return segment;
                segment = new Segment { Kind = kind, Owner = placements, Row = row };
                (row ? placements.Rows : placements.Objects).Add(segment);
                segmentOf[kind] = segment;
                return segment;
            }

        }

        /// <summary>Adds an instance standing in this frame and returns its index in the segment.</summary>
        private static int Add(Segment segment, Matrix4x4 frame)
        {
            if (segment.Count == segment.Instances.Length)
            {
                var size = Math.Max(4, segment.Count * 2);
                Array.Resize(ref segment.Instances, size);
                if (segment.Kind.HasCrossInstances)
                    Array.Resize(ref segment.CrossInstances, size);
            }
            SetFromFrame(segment, segment.Count, frame);
            Grow(segment, PlacementBounds(segment.Kind, frame));
            return segment.Count++;
        }

        private static Bounds PlacementBounds(KindData kind, Matrix4x4 frame)
        {
            if (!kind.Extent.HasValue)
                kind.Extent = LocalBounds(kind);
            var extent = kind.Extent.Value;
            var size = extent.extents.magnitude * 2f;
            return new Bounds(frame.MultiplyPoint3x4(extent.center), new Vector3(size, size, size));
        }

        /// <summary>Widens the tile's box by one placement's bounds.</summary>
        private static void Grow(Segment segment, Bounds box)
        {
            var owner = segment.Owner;
            if (segment.Row)
            {
                if (owner.HasRowBounds)
                    owner.RowBounds.Encapsulate(box);
                else
                    owner.RowBounds = box;
                owner.HasRowBounds = true;
            }
            else
            {
                if (owner.HasObjectBounds)
                    owner.ObjectBounds.Encapsulate(box);
                else
                    owner.ObjectBounds = box;
                owner.HasObjectBounds = true;
            }
        }

        private static void SetFromFrame(Segment segment, int index, Matrix4x4 frame)
        {
            segment.Instances[index] = InstanceMatrix(segment.Kind.Model, frame);
            if (segment.Kind.HasCrossInstances)
                segment.CrossInstances[index] = CrossMatrix(segment.Kind.Model, frame);
        }

        /// <summary>Gives every kind its segments in map order: the tiles' objects first, then their rows.</summary>
        private void Assemble()
        {
            foreach (var kind in kinds.Values)
            {
                kind.Segments.Clear();
                kind.Dirty = true;
            }
            foreach (var tile in summary.Tiles)
                if (tilePlacements.TryGetValue(tile, out var placements))
                    foreach (var segment in placements.Objects)
                        segment.Kind.Segments.Add(segment);
            foreach (var tile in summary.Tiles)
                if (tilePlacements.TryGetValue(tile, out var placements))
                    foreach (var segment in placements.Rows)
                        segment.Kind.Segments.Add(segment);
        }

        /// <summary>Marks the kinds of tiles that became visible or hidden for this frame's camera and tile window.</summary>
        private void UpdateVisibility()
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsVisibility))
            {
                GeometryUtility.CalculateFrustumPlanes(targetCamera, frustum);
                foreach (var placements in tilePlacements.Values)
                {
                    var visible = visibilityWindow.ContainsTile(placements.Tile.X, placements.Tile.Y) &&
                                  ((placements.HasObjectBounds && GeometryUtility.TestPlanesAABB(frustum, placements.ObjectBounds)) ||
                                   (placements.HasRowBounds && GeometryUtility.TestPlanesAABB(frustum, placements.RowBounds)));
                    if (visible == placements.Visible)
                        continue;
                    placements.Visible = visible;
                    if (visible && placements.MissingKinds.Count > 0)
                    {
                        placements.Stale = true;
                        placementRevision++;
                        placementsDirty = true;
                    }
                    foreach (var segment in placements.Objects)
                        segment.Kind.Dirty = true;
                    foreach (var segment in placements.Rows)
                        segment.Kind.Dirty = true;
                }

                // Hidden tiles can stay hidden while individual previews enter or leave the camera's view.
                foreach (var segment in previewSegments)
                {
                    if (segment.Owner.Visible)
                        continue;
                    foreach (var preview in segment.Previews.Values)
                    {
                        var visible = GeometryUtility.TestPlanesAABB(frustum, preview.Bounds);
                        if (visible == preview.Visible)
                            continue;
                        preview.Visible = visible;
                        segment.Kind.Dirty = true;
                    }
                }
            }
        }

        /// <summary>Gathers visible tile instances and individual previews from hidden tiles, in placement order.</summary>
        private static void Gather(KindData kind)
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsGather))
            {
                kind.Dirty = false;
                var count = 0;
                foreach (var segment in kind.Segments)
                    count += segment.Owner.Visible ? segment.Count : (segment.Previews?.Count ?? 0);
                if (kind.Instances.Length < count)
                    kind.Instances = new Matrix4x4[count];
                if (kind.CrossMaterial != null && kind.CrossInstances.Length < count)
                    kind.CrossInstances = new Matrix4x4[count];
                var at = 0;
                foreach (var segment in kind.Segments)
                {
                    if (!segment.Owner.Visible)
                    {
                        if (segment.Previews != null)
                            foreach (var preview in segment.Previews)
                            {
                                if (!preview.Value.Visible)
                                    continue;
                                kind.Instances[at] = segment.Instances[preview.Key];
                                if (kind.CrossMaterial != null)
                                    kind.CrossInstances[at] = segment.CrossInstances[preview.Key];
                                at++;
                            }
                        continue;
                    }
                    Array.Copy(segment.Instances, 0, kind.Instances, at, segment.Count);
                    if (kind.CrossMaterial != null)
                        Array.Copy(segment.CrossInstances, 0, kind.CrossInstances, at, segment.Count);
                    at += segment.Count;
                }
                kind.InstanceCount = at;
            }
        }
    }
}
