using System;
using System.Collections.Generic;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>One end of a placed spline, where a new road can join it.</summary>
    public sealed class OmsiSplineEnd
    {
        public OmsiSplineEnd(OmsiTileSummary tile, OmsiSplineRecord spline, bool atEnd)
        {
            Tile = tile ?? throw new ArgumentNullException(nameof(tile));
            Spline = spline ?? throw new ArgumentNullException(nameof(spline));
            AtEnd = atEnd;
        }

        public OmsiTileSummary Tile { get; }
        public OmsiSplineRecord Spline { get; }

        /// <summary>True for the end of the spline, false for its start.</summary>
        public bool AtEnd { get; }

        /// <summary>True when no spline is connected here by ID.</summary>
        public bool IsFree => (AtEnd ? Spline.NextId : Spline.PreviousId) == 0;

        public double Height => AtEnd ? Spline.EndHeight : Spline.Height;

        /// <summary>The gradient a road continuing from this end starts with, in percent: onwards at the end, backwards at the start.</summary>
        public double OutwardGradientPercent => AtEnd ? Spline.GradientAtPercent(Spline.LengthMeters) : -Spline.GradientAtPercent(0.0);

        /// <summary>The world position of this end.</summary>
        public OmsiMapPoint Position(double tileSizeMeters)
        {
            return OmsiMapGeometry.GetSplineEndpoint(Tile, Spline, tileSizeMeters, AtEnd);
        }

        /// <summary>The heading a road continuing from this end leaves with: onwards at the end, backwards at the start.</summary>
        public double OutwardHeadingDegrees
        {
            get
            {
                if (!AtEnd)
                    return Spline.HeadingDegrees + 180.0;
                OmsiMapGeometry.GetLocalFrameAt(Spline, Spline.LengthMeters, out _, out var heading);
                return heading * 180.0 / Math.PI;
            }
        }

        /// <summary>The nearest end without a connected spline within <paramref name="maximumDistance"/> metres, or null.</summary>
        public static OmsiSplineEnd FindFree(OmsiMapSummary summary, double worldX, double worldY, double maximumDistance)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            OmsiSplineEnd best = null;
            var bestDistance = maximumDistance;
            foreach (var tile in summary.Tiles)
            {
                foreach (var spline in tile.Splines)
                {
                    for (var end = 0; end < 2; end++)
                    {
                        var candidate = new OmsiSplineEnd(tile, spline, end == 1);
                        if (!candidate.IsFree)
                            continue;
                        var position = candidate.Position(summary.TileSizeMeters);
                        var distance = Math.Sqrt((position.X - worldX) * (position.X - worldX) + (position.Y - worldY) * (position.Y - worldY));
                        if (distance <= bestDistance)
                        {
                            bestDistance = distance;
                            best = candidate;
                        }
                    }
                }
            }
            return best;
        }
    }

    public enum OmsiSplineChangeKind
    {
        Creation,
        Deletion,

        /// <summary>The terrain was fitted to splines, or no longer is.</summary>
        TerrainAlignment,

        /// <summary>Splines got a new position, shape or heights.</summary>
        Geometry,

        /// <summary>A spline was split in two at a point along it.</summary>
        Split,

        /// <summary>Stored chain offsets were set to where the splines' chains put them.</summary>
        ChainOffsets,

        /// <summary>The [rule] records of splines' paths changed, such as speed limits or a lane kept for buses.</summary>
        Rules,

        /// <summary>Splines got another profile in an edited chrono variant: a [typ] command (ADR 065).</summary>
        Retype,

        /// <summary>A spline was taken away in an edited chrono variant: a [delete] command, the neighbours untouched (ADR 065).</summary>
        VariantDeletion
    }

    /// <summary>A spline whose stored chain offset is not where its chain puts it.</summary>
    public sealed class OmsiChainOffsetFinding
    {
        public OmsiTileSummary Tile { get; internal set; }
        public OmsiSplineRecord Spline { get; internal set; }

        /// <summary>The length of the chain before the spline.</summary>
        public double ChainStart { get; internal set; }
    }

    /// <summary>
    /// Created or deleted splines, with the bytes of every file before and after, so undo and redo restore exactly what
    /// the change wrote, including the neighbour IDs of joined splines.
    /// </summary>
    public sealed class OmsiSplineChange
    {
        internal OmsiSplineChange(OmsiSplineChangeKind kind)
        {
            Kind = kind;
        }

        public OmsiSplineChangeKind Kind { get; }

        /// <summary>IDs of the splines created or deleted.</summary>
        public List<int> SplineIds { get; } = new List<int>();

        /// <summary>True while the change is in effect, false after it was undone.</summary>
        public bool IsApplied { get; internal set; } = true;

        /// <summary>The tiles whose splines changed, to draw again.</summary>
        public List<OmsiTileSummary> Tiles { get; } = new List<OmsiTileSummary>();

        /// <summary>The tiles whose terrain was fitted again by the last apply, undo or redo, to draw again.</summary>
        public List<OmsiTileSummary> TerrainTiles { get; } = new List<OmsiTileSummary>();

        /// <summary>True when the change adds, removes or alters a terrain-aligned road built here, so apply, undo and redo refit terrain.</summary>
        public bool AffectsTerrain { get; internal set; }

        internal List<OmsiObjectChange.FileState> Files { get; } = new List<OmsiObjectChange.FileState>();

        /// <summary>
        /// In an edited chrono variant, the records a change replaced by copies; undo and redo swap them instead of reading
        /// the base map's tile again (ADR 064). Empty for other changes.
        /// </summary>
        internal List<OmsiSplineSwap> Swaps { get; } = new List<OmsiSplineSwap>();

        /// <summary>Spline and row lists of tiles from which a spline was taken in an edited variant, for undo and redo.</summary>
        internal List<OmsiSplineListSwap> ListSwaps { get; } = new List<OmsiSplineListSwap>();

        /// <summary>
        /// True for a change made in an edited chrono variant: undo and redo then swap the records in the tiles and do not read the
        /// base map's tile again or fit the terrain.
        /// </summary>
        internal bool InVariant { get; set; }

        /// <summary>For a deletion in a variant: how many rows of objects along the spline went with it.</summary>
        public int RemovedRowCount { get; internal set; }

        /// <summary>For a deletion in a variant: what else names the spline, such as timetables and later variants' selections.</summary>
        public List<OmsiReference> References { get; } = new List<OmsiReference>();

        /// <summary>Things to tell the user after the change, such as rules that name paths of the old profile.</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>The text of every tile file the change wrote, before and after, such as to see what undoing or redoing it brings back.</summary>
        public IEnumerable<string> TileTexts()
        {
            return OmsiObjectChange.FileState.MapTexts(Files);
        }

        /// <summary>The object files of the rows along roads that the change swaps in and out of tiles of an edited chrono variant.</summary>
        public List<string> AssetPaths()
        {
            var paths = new List<string>();
            void AddRows(List<OmsiSplineAttachmentRecord> rows)
            {
                if (rows == null)
                    return;
                foreach (var row in rows)
                    if (!string.IsNullOrEmpty(row?.AssetPath))
                        paths.Add(row.AssetPath);
            }
            foreach (var swap in ListSwaps)
            {
                AddRows(swap.RowsBefore);
                AddRows(swap.RowsAfter);
            }
            return paths;
        }
    }

    /// <summary>Outcome of deleting a spline: the change, or the references that prevented it.</summary>
    public sealed class OmsiSplineChangeResult
    {
        internal OmsiSplineChangeResult(OmsiSplineChange change, IReadOnlyList<OmsiReference> blockers)
        {
            Change = change;
            Blockers = blockers;
        }

        public OmsiSplineChange Change { get; }
        public IReadOnlyList<OmsiReference> Blockers { get; }
        public bool Succeeded => Change != null;
    }

    /// <summary>An editor-placed junction that the terrain is fitted to, and where it lies (<see cref="OmsiMapSession.JunctionTerrainPlaces"/>).</summary>
    public sealed class OmsiJunctionTerrainPlace
    {
        internal OmsiJunctionTerrainPlace(int id, string assetPath, double worldX, double worldY, string state)
        {
            Id = id;
            AssetPath = assetPath;
            WorldX = worldX;
            WorldY = worldY;
            State = state;
        }

        public int Id { get; }
        public string AssetPath { get; }

        /// <summary>Where its origin lies, in map metres east and north.</summary>
        public double WorldX { get; }

        public double WorldY { get; }

        /// <summary>Its file, tile, place and orientation as text; a change of it calls for fitting the terrain again.</summary>
        public string State { get; }
    }

    public sealed partial class OmsiMapSession
    {
        /// <summary>The kind of reference a spline's neighbours hold to it; deleting the spline opens those ends instead.</summary>
        private const string SplineNeighbourReference = "spline neighbour";

        /// <summary>True for the references a row of objects along a spline holds to it (<see cref="OmsiReferenceIndex"/>).</summary>
        private static bool IsRowReference(string kind)
        {
            return kind == "attachment on spline" || kind == "repeated attachment on spline";
        }

        // Splines with IDs from here on were built in this editor; only their terrain alignment is computed here.
        private int? firstNewId;
        private OmsiSplineProfileCatalog shapeProfiles;
        private OmsiJunctionCatalog shapeJunctions;
        private OmsiObjectOutlineCatalog shapeOutlines;

        /// <summary>How the terrain is fitted to roads built with terrain alignment.</summary>
        public OmsiTerrainShapeSettings TerrainShape { get; } = new OmsiTerrainShapeSettings();

        /// <summary>
        /// Builds a planned road as new splines of the profile <paramref name="assetPath"/>: each piece at the end of the
        /// tile its start lies in, with new map-wide IDs, the pieces linked to each other and to the joined splines by
        /// their neighbour IDs, and [NextIDCode] raised. Existing indices do not change.
        /// </summary>
        /// <param name="startJoin">A free spline end the road starts from, or null.</param>
        /// <param name="endJoin">A free spline end the road runs into, or null.</param>
        /// <param name="alignTerrain">
        /// Marks the splines with [spline_terrain_align_2] 1, as OMSI's editor marks roads it fitted the terrain to, and fits
        /// the terrain around them; the original terrain stays in the original map.
        /// </param>
        public OmsiSplineChange CreateRoad(OmsiMapSummary summary, OmsiRoadPlan plan, string assetPath, OmsiSplineEnd startJoin, OmsiSplineEnd endJoin,
            bool alignTerrain = false)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));
            if (string.IsNullOrWhiteSpace(assetPath))
                throw new ArgumentException("A spline profile (.sli) is required.", nameof(assetPath));
            if (plan.HasErrors || plan.Pieces.Count == 0)
                throw new InvalidOperationException("The road cannot be built: " +
                                                    (plan.Issues.Find(issue => issue.Severity == OmsiRoadIssueSeverity.Error)?.Message ?? "it has no pieces."));
            if (startJoin != null && !startJoin.IsFree || endJoin != null && !endJoin.IsFree)
                throw new InvalidOperationException("A spline end the road joins is already connected.");
            if (startJoin != null && endJoin != null && ReferenceEquals(startJoin.Spline, endJoin.Spline) && startJoin.AtEnd == endJoin.AtEnd)
                throw new InvalidOperationException("A road cannot start and end at the same spline end.");

            var workspace = RequireWorkspace();
            var files = new EditedFiles(workspace);
            var config = files.Config(GlobalConfigFileName);
            ids = ids ?? OmsiIdAllocator.FromSummary(summary, workspace, GlobalConfigFileName);

            var tiles = new List<OmsiTileSummary>();
            var pieceIds = new List<int>();
            foreach (var piece in plan.Pieces)
            {
                var tile = TileAt(summary, piece.StartX, piece.StartY);
                if (tile == null)
                    throw new InvalidOperationException("Part of the road starts outside the map's tiles.");
                if (!tiles.Contains(tile))
                    tiles.Add(tile);
                var tileFile = files.Tile(tile.FileName);
                if (tileFile.Version >= 0 && tileFile.Version < 11)
                    throw new InvalidOperationException("Splines can only be added to tiles of version 11 or later; " + tile.FileName + " has version " +
                                                        tileFile.Version + ".");
                pieceIds.Add(ids.Allocate());
            }

            for (var index = 0; index < plan.Pieces.Count; index++)
            {
                var piece = plan.Pieces[index];
                var tile = TileAt(summary, piece.StartX, piece.StartY);
                var tileFile = files.Tile(tile.FileName);
                var previous = index > 0 ? pieceIds[index - 1] : startJoin?.Spline.Id ?? 0;
                var next = index + 1 < pieceIds.Count ? pieceIds[index + 1] : endJoin?.Spline.Id ?? 0;
                var fields = new List<string>
                {
                    "0", assetPath.Trim(), OmsiNumberFormat.Format(pieceIds[index]), OmsiNumberFormat.Format(previous), OmsiNumberFormat.Format(next),
                    OmsiNumberFormat.Format(piece.StartX - tile.X * summary.TileSizeMeters), OmsiNumberFormat.Format(piece.StartHeight),
                    OmsiNumberFormat.Format(piece.StartY - tile.Y * summary.TileSizeMeters), OmsiNumberFormat.Format(piece.HeadingDegrees),
                    OmsiNumberFormat.Format(piece.LengthMeters), OmsiNumberFormat.Format(piece.RadiusMeters),
                    OmsiNumberFormat.Format(piece.GradientStartPercent), OmsiNumberFormat.Format(piece.GradientEndPercent), "0", "0"
                };
                // Version 14 adds the skew at start and end before the chain offset, which the chain pass writes afterwards.
                if (tileFile.Version < 0 || tileFile.Version >= 14)
                    fields.AddRange(new[] { "0", "0" });
                fields.Add("0");
                tileFile.InsertRecord(tileFile.Records.Count, tileFile.CreateRecord("spline", fields));
                if (alignTerrain)
                    tileFile.InsertRecord(tileFile.Records.Count, tileFile.CreateRecord("spline_terrain_align_2", new[] { "1" }));
            }

            if (startJoin != null)
                Link(files, startJoin, pieceIds[0], tiles);
            if (endJoin != null)
                Link(files, endJoin, pieceIds[pieceIds.Count - 1], tiles);
            ids.ApplyTo(config);

            var change = new OmsiSplineChange(OmsiSplineChangeKind.Creation);
            change.SplineIds.AddRange(pieceIds);
            change.Tiles.AddRange(tiles);
            change.AffectsTerrain = alignTerrain;
            var seedIds = new List<int>(pieceIds);
            if (startJoin != null)
                seedIds.Add(startJoin.Spline.Id);
            if (endJoin != null)
                seedIds.Add(endJoin.Spline.Id);
            files.Collect(change.Files);
            var chains = ChainsFor(summary, seedIds);
            WriteFiles(change.Files, false);
            FinishSplineStep(summary, change, () =>
            {
                RefreshSplines(summary, change);
                KeepChains(summary, change, chains, seedIds);
                if (change.AffectsTerrain)
                    ReshapeTerrain(summary, change);
            });
            summary.HighestBaseTileId = Math.Max(summary.HighestBaseTileId, pieceIds[pieceIds.Count - 1]);
            summary.NextIdCode = ids.NextFreeId;
            return change;
        }

        /// <summary>
        /// Deletes a spline with the rules that follow it. Splines joined to it keep their place and get an open end.
        /// Nothing changes while objects ride on it or timetables or chrono changes name it; those references are returned.
        /// </summary>
        /// <param name="references">An index of the current files; null builds one.</param>
        public OmsiSplineChangeResult DeleteSpline(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline,
            OmsiReferenceIndex references = null)
        {
            return DeleteSpline(summary, tile, spline, references, false);
        }

        /// <param name="rowsMoved">
        /// True when the caller has already taken the rows along the road off the part that goes (a road piece, ADR 106 M1.8b): rows on the
        /// spline do not block then; a row still anchored on it is a fault and throws.
        /// </param>
        internal OmsiSplineChangeResult DeleteSpline(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline, OmsiReferenceIndex references,
            bool rowsMoved)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));

            var workspace = RequireWorkspace();
            references = references ?? GetReferenceIndex();
            var blockers = new List<OmsiReference>();
            var neighbourFiles = new List<string>();
            foreach (var reference in references.To(spline.Id))
            {
                if (reference.Kind == SplineNeighbourReference)
                {
                    if (!neighbourFiles.Contains(reference.File))
                        neighbourFiles.Add(reference.File);
                }
                else if (!(rowsMoved && IsRowReference(reference.Kind)))
                    blockers.Add(reference);
            }
            if (blockers.Count > 0)
                return new OmsiSplineChangeResult(null, blockers);

            var files = new EditedFiles(workspace);
            var config = files.Config(GlobalConfigFileName);
            var tilePath = OmsiRelativePath.Normalize(tile.FileName);
            var tileFile = files.Tile(tile.FileName);
            OmsiSplineView view = null;
            var splineIndex = -1;
            var counted = 0;
            foreach (var candidate in OmsiTileRecords.Of<OmsiSplineView>(tileFile))
            {
                if (candidate.Id == spline.Id)
                {
                    view = candidate;
                    splineIndex = counted;
                }
                counted++;
            }
            if (view == null)
                throw new InvalidOperationException("Spline " + spline.Id + " was not found in " + tile.FileName + ".");
            if (rowsMoved && new List<OmsiSplineAttachmentView>(OmsiTileRecords.Of<OmsiSplineAttachmentView>(tileFile)).Exists(row => row.SplineIndex == splineIndex))
                throw new InvalidOperationException("A row of objects is still anchored on spline " + spline.Id + ", which is to be deleted.");

            var change = new OmsiSplineChange(OmsiSplineChangeKind.Deletion);
            change.SplineIds.Add(spline.Id);
            change.Tiles.Add(tile);
            var seedIds = new List<int> { spline.Id };
            if (spline.PreviousId != 0)
                seedIds.Add(spline.PreviousId);
            if (spline.NextId != 0)
                seedIds.Add(spline.NextId);
            foreach (var file in neighbourFiles)
            {
                var updated = false;
                foreach (var neighbour in OmsiTileRecords.Of<OmsiSplineView>(files.Tile(file)))
                {
                    if (neighbour.Id == spline.Id)
                        continue;
                    if (neighbour.PreviousId == spline.Id)
                    {
                        neighbour.PreviousId = 0;
                        seedIds.Add(neighbour.Id);
                        updated = true;
                    }
                    if (neighbour.NextId == spline.Id)
                    {
                        neighbour.NextId = 0;
                        seedIds.Add(neighbour.Id);
                        updated = true;
                    }
                }
                if (updated)
                {
                    var neighbourTile = summary.Tiles.Find(candidate => SamePath(candidate.FileName, file));
                    if (neighbourTile != null && !change.Tiles.Contains(neighbourTile))
                        change.Tiles.Add(neighbourTile);
                }
            }

            var result = OmsiTileEditing.RemoveWithBlockers(tileFile, view, TileIndexOf(config, tilePath), config, blockers);
            if (!result.Removed)
                return new OmsiSplineChangeResult(null, result.Blockers);

            // The terrain around the deleted spline returns to what the other roads leave of the original.
            var shaped = ShapesTerrain(spline);
            change.AffectsTerrain = shaped;
            files.Collect(change.Files);
            var chains = ChainsFor(summary, seedIds);
            WriteFiles(change.Files, false);
            FinishSplineStep(summary, change, () =>
            {
                RefreshSplines(summary, change);
                KeepChains(summary, change, chains, seedIds);
                if (change.AffectsTerrain)
                    ReshapeTerrain(summary, change);
            });
            return new OmsiSplineChangeResult(change, new OmsiReference[0]);
        }

        /// <summary>
        /// Splits a spline in two at <paramref name="distance"/> metres along it. The spline keeps its ID, its start and
        /// every field and ends there; a new spline appended to the tile that holds the point carries on to the old end with
        /// the same profile, curve, gradients, cant and terrain alignment, so the road looks as before. The neighbour at the
        /// old end is joined to the new spline. Nothing changes while objects ride on the spline or timetables or chrono
        /// changes name it, since their distances along it would no longer fit; those references are returned.
        /// </summary>
        public OmsiSplineChangeResult SplitSpline(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline, double distance,
            OmsiReferenceIndex references = null)
        {
            return SplitSpline(summary, tile, spline, distance, references, false);
        }

        /// <param name="rowsMoved">
        /// True when the caller has already left only rows on the spline that end before <paramref name="distance"/> (a road piece, ADR 106
        /// M1.8b): they keep the spline's ID, start and index, so they do not block.
        /// </param>
        internal OmsiSplineChangeResult SplitSpline(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline, double distance,
            OmsiReferenceIndex references, bool rowsMoved)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));
            if (!(distance >= OmsiRoadPlanner.MinimumLength && distance <= spline.LengthMeters - OmsiRoadPlanner.MinimumLength))
                throw new InvalidOperationException("A spline can only be split at least " + OmsiNumberFormat.Format(OmsiRoadPlanner.MinimumLength) +
                                                    " m from its ends.");
            if (spline.AlignsTerrain && !ShapesTerrain(spline))
                throw new InvalidOperationException("Splines of the original map with terrain alignment cannot be split: the new part would fit the terrain " +
                                                    "as a road built here, and the original map's roads keep their terrain.");

            var workspace = RequireWorkspace();
            references = references ?? GetReferenceIndex();
            var blockers = new List<OmsiReference>();
            var neighbourFiles = new List<string>();
            foreach (var reference in references.To(spline.Id))
            {
                if (reference.Kind == SplineNeighbourReference)
                {
                    if (!neighbourFiles.Contains(reference.File))
                        neighbourFiles.Add(reference.File);
                }
                else if (!(rowsMoved && IsRowReference(reference.Kind)))
                    blockers.Add(reference);
            }
            if (blockers.Count > 0)
                return new OmsiSplineChangeResult(null, blockers);

            var size = summary.TileSizeMeters;
            var files = new EditedFiles(workspace);
            var config = files.Config(GlobalConfigFileName);
            var tileFile = files.Tile(tile.FileName);
            OmsiSplineView first = null;
            foreach (var candidate in OmsiTileRecords.Of<OmsiSplineView>(tileFile))
                if (candidate.Id == spline.Id)
                    first = candidate;
            if (first == null)
                throw new InvalidOperationException("Spline " + spline.Id + " was not found in " + tile.FileName + ".");

            // The point, heading, height, gradient and cant where the spline is split.
            var length = spline.LengthMeters;
            OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var local, out var headingRadians);
            var world = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, local.X, local.Y, size);
            var target = TileAt(summary, world.X, world.Y) ?? tile;
            var targetFile = files.Tile(target.FileName);
            if (targetFile.Version >= 0 && targetFile.Version < 11)
                throw new InvalidOperationException("Splines can only be added to tiles of version 11 or later; " + target.FileName + " has version " +
                                                    targetFile.Version + ".");
            var cantStart = first.CantStart;
            var cantEnd = first.CantEnd;
            var cant = cantStart + (cantEnd - cantStart) * distance / length;
            var skewEnd = first.SkewEnd;
            var oldEnd = new OmsiSplineEnd(tile, spline, true).Position(size);
            var oldNext = spline.NextId;

            ids = ids ?? OmsiIdAllocator.FromSummary(summary, workspace, GlobalConfigFileName);
            var newId = ids.Allocate();

            // The second part: a copy of the record, so profile, mirror and every unknown field stay, then its own values.
            var copy = targetFile.CreateRecord(first.Record.Name, FieldsOf(first.Record));
            targetFile.InsertRecord(targetFile.Records.Count, copy);
            var second = (OmsiSplineView)OmsiTileRecords.Create(targetFile, copy);
            var alignment = FollowingAlignment(tileFile, first.Record);
            if (alignment != null)
                targetFile.InsertRecord(targetFile.Records.Count, targetFile.CreateRecord(alignment.Name, FieldsOf(alignment)));
            second.Id = newId;
            second.PreviousId = spline.Id;
            second.NextId = oldNext;
            second.X = world.X - target.X * size;
            second.Y = world.Y - target.Y * size;
            second.Height = spline.HeightAt(distance);
            second.HeadingDegrees = Normalize360(headingRadians * 180.0 / Math.PI);
            second.LengthMeters = length - distance;
            second.GradientStartPercent = spline.GradientAtPercent(distance);
            second.GradientEndPercent = spline.GradientAtPercent(length);
            second.CantStart = cant;
            second.CantEnd = cantEnd;
            if (skewEnd.HasValue)
                second.SkewStart = 0.0;
            if (second.IsSplineH)
                second.HeightDifference = spline.HeightAt(length) - spline.HeightAt(distance);

            // The first part ends at the point. Its gradients take the evenly spread correction of a [spline_h] in.
            var startGradient = spline.GradientAtPercent(0.0);
            var splitGradient = spline.GradientAtPercent(distance);
            var splitHeight = spline.HeightAt(distance);
            first.LengthMeters = distance;
            first.GradientStartPercent = startGradient;
            first.GradientEndPercent = splitGradient;
            first.NextId = newId;
            first.CantEnd = cant;
            if (skewEnd.HasValue)
                first.SkewEnd = 0.0;
            if (first.IsSplineH)
                first.HeightDifference = splitHeight - spline.Height;

            var change = new OmsiSplineChange(OmsiSplineChangeKind.Split);
            change.SplineIds.Add(spline.Id);
            change.SplineIds.Add(newId);
            change.Tiles.Add(tile);
            if (!change.Tiles.Contains(target))
                change.Tiles.Add(target);

            // The neighbour at the old end now meets the new spline, at whichever of its ends lies there.
            if (oldNext != 0)
                foreach (var file in neighbourFiles)
                {
                    var neighbourTile = summary.Tiles.Find(candidate => SamePath(candidate.FileName, file));
                    foreach (var neighbour in OmsiTileRecords.Of<OmsiSplineView>(files.Tile(file)))
                    {
                        if (neighbour.Id != oldNext || ReferenceEquals(neighbour.Record, first.Record))
                            continue;
                        var record = neighbourTile?.Splines.Find(candidate => candidate.Id == oldNext);
                        var startNear = record == null || Distance(new OmsiSplineEnd(neighbourTile, record, false).Position(size), oldEnd) <=
                                        Distance(new OmsiSplineEnd(neighbourTile, record, true).Position(size), oldEnd);
                        if (neighbour.PreviousId == spline.Id && (startNear || neighbour.NextId != spline.Id))
                            neighbour.PreviousId = newId;
                        else if (neighbour.NextId == spline.Id)
                            neighbour.NextId = newId;
                        if (neighbourTile != null && !change.Tiles.Contains(neighbourTile))
                            change.Tiles.Add(neighbourTile);
                    }
                }
            ids.ApplyTo(config);

            var shaped = ShapesTerrain(spline);
            change.AffectsTerrain = shaped;
            var seedIds = new List<int> { spline.Id, newId };
            if (spline.PreviousId != 0)
                seedIds.Add(spline.PreviousId);
            if (oldNext != 0)
                seedIds.Add(oldNext);
            files.Collect(change.Files);
            var chains = ChainsFor(summary, seedIds);
            WriteFiles(change.Files, false);
            FinishSplineStep(summary, change, () =>
            {
                RefreshSplines(summary, change);
                KeepChains(summary, change, chains, seedIds);
                if (change.AffectsTerrain)
                    ReshapeTerrain(summary, change);
            });
            summary.HighestBaseTileId = Math.Max(summary.HighestBaseTileId, newId);
            summary.NextIdCode = ids.NextFreeId;
            return new OmsiSplineChangeResult(change, new OmsiReference[0]);
        }

        /// <summary>The [spline_terrain_align] record right after a spline, past its rules, or null.</summary>
        private static OmsiRecord FollowingAlignment(OmsiRecordFile file, OmsiRecord spline)
        {
            for (var index = file.Records.IndexOf(spline) + 1; index < file.Records.Count; index++)
            {
                var name = file.Records[index].Name;
                if (IsAlignment(name))
                    return file.Records[index];
                if (!IsModifier(name))
                    return null;
            }
            return null;
        }

        private static List<string> FieldsOf(OmsiRecord record)
        {
            var fields = new List<string>(record.Fields.Count);
            for (var index = 0; index < record.Fields.Count; index++)
                fields.Add(record.GetField(index));
            return fields;
        }

        private static double Normalize360(double degrees)
        {
            return (degrees % 360.0 + 360.0) % 360.0;
        }

        private static double Distance(OmsiMapPoint a, OmsiMapPoint b)
        {
            return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        }

        /// <summary>
        /// Writes new geometry into placed splines: position, heading, length, radius, start height and gradients, keeping
        /// every other field, their IDs and the rows along them. The splines stay in their tiles. The terrain fitted to
        /// roads built here follows.
        /// </summary>
        public OmsiSplineChange UpdateSplines(OmsiMapSummary summary, IEnumerable<OmsiSplineGeometry> geometries)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (geometries == null)
                throw new ArgumentNullException(nameof(geometries));
            var files = new EditedFiles(RequireWorkspace());
            var change = new OmsiSplineChange(OmsiSplineChangeKind.Geometry);
            foreach (var geometry in geometries)
            {
                if (!(geometry.LengthMeters >= OmsiRoadPlanner.MinimumLength) || double.IsNaN(geometry.LocalX) || double.IsNaN(geometry.LocalY) ||
                    double.IsNaN(geometry.Height) || double.IsNaN(geometry.HeadingDegrees) || double.IsNaN(geometry.RadiusMeters) ||
                    double.IsInfinity(geometry.LengthMeters))
                    throw new ArgumentException("Spline " + geometry.Spline.Id + " would get invalid geometry.", nameof(geometries));
                OmsiSplineView view = null;
                foreach (var candidate in OmsiTileRecords.Of<OmsiSplineView>(files.Tile(geometry.Tile.FileName)))
                    if (candidate.Id == geometry.Spline.Id)
                        view = candidate;
                if (view == null)
                    throw new InvalidOperationException("Spline " + geometry.Spline.Id + " was not found in " + geometry.Tile.FileName + ".");
                view.X = geometry.LocalX;
                view.Y = geometry.LocalY;
                view.Height = geometry.Height;
                view.HeadingDegrees = geometry.HeadingDegrees;
                view.LengthMeters = geometry.LengthMeters;
                view.RadiusMeters = geometry.RadiusMeters;
                view.GradientStartPercent = geometry.GradientStartPercent;
                view.GradientEndPercent = geometry.GradientEndPercent;
                if (view.IsSplineH)
                    view.HeightDifference = geometry.LengthMeters * (geometry.GradientStartPercent + geometry.GradientEndPercent) / 200.0;
                change.SplineIds.Add(geometry.Spline.Id);
                if (ShapesTerrain(geometry.Spline))
                    change.AffectsTerrain = true;
                if (!change.Tiles.Contains(geometry.Tile))
                    change.Tiles.Add(geometry.Tile);
            }
            if (change.SplineIds.Count == 0)
                return null;
            files.Collect(change.Files);
            var chains = ChainsFor(summary, change.SplineIds);
            WriteFiles(change.Files, false);
            FinishSplineStep(summary, change, () =>
            {
                RefreshSplines(summary, change);
                KeepChains(summary, change, chains, change.SplineIds);
                if (change.AffectsTerrain)
                    ReshapeTerrain(summary, change);
            });
            return change;
        }

        /// <summary>
        /// Writes a planned joint move (<see cref="OmsiSplineEditing.PlanJointMove"/>): splits each spline that becomes two
        /// arcs, then writes the new geometry of every spline and part. Returns the changes in the order they were made, for
        /// undo from the last; when a spline cannot be split, as objects ride on it, nothing stays changed and the
        /// references are returned in <paramref name="blockers"/>.
        /// </summary>
        public List<OmsiSplineChange> ApplyJointMove(OmsiMapSummary summary, OmsiJointMove move, out IReadOnlyList<OmsiReference> blockers)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (move == null)
                throw new ArgumentNullException(nameof(move));
            blockers = new OmsiReference[0];
            var size = summary.TileSizeMeters;
            var changes = new List<OmsiSplineChange>();
            var geometries = new List<OmsiSplineGeometry>();
            try
            {
                foreach (var geometry in move.Splines)
                {
                    if (!geometry.SplitOff)
                    {
                        geometries.Add(geometry);
                        continue;
                    }
                    // Each change reads the splines again, so the spline is found anew by its ID.
                    var tile = summary.Tiles.Find(candidate => candidate.Splines.Exists(spline => spline.Id == geometry.Spline.Id));
                    var record = tile?.Splines.Find(spline => spline.Id == geometry.Spline.Id);
                    if (record == null)
                        throw new InvalidOperationException("Spline " + geometry.Spline.Id + " was not found to split.");
                    var result = SplitSpline(summary, tile, record, record.LengthMeters / 2.0);
                    if (!result.Succeeded)
                    {
                        blockers = result.Blockers;
                        UndoAll(summary, changes);
                        return null;
                    }
                    changes.Add(result.Change);
                    var newId = result.Change.SplineIds[result.Change.SplineIds.Count - 1];
                    var newTile = summary.Tiles.Find(candidate => candidate.Splines.Exists(spline => spline.Id == newId));
                    var newRecord = newTile.Splines.Find(spline => spline.Id == newId);
                    geometries.Add(new OmsiSplineGeometry
                    {
                        Tile = newTile, Spline = newRecord,
                        LocalX = geometry.LocalX + (geometry.Tile.X - newTile.X) * size, LocalY = geometry.LocalY + (geometry.Tile.Y - newTile.Y) * size,
                        Height = geometry.Height, HeadingDegrees = geometry.HeadingDegrees, LengthMeters = geometry.LengthMeters,
                        RadiusMeters = geometry.RadiusMeters, GradientStartPercent = geometry.GradientStartPercent, GradientEndPercent = geometry.GradientEndPercent
                    });
                }
                var update = UpdateSplines(summary, geometries);
                if (update != null)
                    changes.Add(update);
                return changes;
            }
            catch (Exception failure)
            {
                // The failure is thrown as it was; when taking back the earlier changes fails too, both are reported together.
                RollBackAfter(failure, () => UndoAll(summary, changes));
                throw;
            }
        }

        /// <summary>
        /// Brings the summary, the chains and the terrain up to date after the files of a new spline step were written. When that fails,
        /// the step is taken back (<see cref="Undo(OmsiMapSummary, OmsiSplineChange)"/>): <paramref name="change"/> holds every file
        /// written so far, as the chain and terrain passes write all or nothing. The failure is thrown as it was; when taking the step back
        /// fails too, <see cref="OmsiRollBackFailedException"/> reports both.
        /// </summary>
        private void FinishSplineStep(OmsiMapSummary summary, OmsiSplineChange change, Action finish)
        {
            try
            {
                finish();
            }
            catch (Exception failure)
            {
                RollBackAfter(failure, () => Undo(summary, change));
                throw;
            }
        }

        /// <summary>Undoes the changes, the last first; each leaves the list once undone, so a second call goes on where a failed one stopped.</summary>
        private void UndoAll(OmsiMapSummary summary, List<OmsiSplineChange> changes)
        {
            for (var index = changes.Count - 1; index >= 0; index--)
            {
                Undo(summary, changes[index]);
                changes.RemoveAt(index);
            }
        }

        // Splines explicitly aligned with "Terrain to spline" in this session, in order (last wins over preexisting nearby splines on subsequent reshapes).
        private readonly List<int> terrainPrioritySplines = new List<int>();

        /// <summary>True when <paramref name="spline"/> is hooked to terrain alignment (either via [spline_terrain_align] or "Terrain to spline").</summary>
        public bool IsTerrainHooked(OmsiSplineRecord spline)
        {
            return spline != null && (spline.AlignsTerrain || terrainPrioritySplines.Contains(spline.Id));
        }

        /// <summary>
        /// Unhooks <paramref name="spline"/> from terrain alignment while keeping the terrain at its current height:
        /// removes it from the session's priority-spline list, bakes the current terrain around it into the shaped base,
        /// and strips any [spline_terrain_align] / [spline_terrain_align_2] records. Returns an undoable spline change
        /// when tile/terrain files were edited, or null when only the in-memory priority hook was cleared (check <paramref name="unhooked"/>).
        /// </summary>
        public OmsiSplineChange UnhookSplineTerrain(OmsiMapSummary summary, OmsiTileSummary splineTile, OmsiSplineRecord spline, out bool unhooked)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (splineTile == null)
                throw new ArgumentNullException(nameof(splineTile));
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));
            var removedPriority = terrainPrioritySplines.Remove(spline.Id);
            if (!spline.AlignsTerrain)
            {
                unhooked = removedPriority;
                return null;
            }
            var workspace = RequireWorkspace();
            var files = new EditedFiles(workspace);
            var tileFile = files.Tile(splineTile.FileName);
            var position = tileFile.Records.FindIndex(record =>
                (record.Name.Equals("spline", StringComparison.OrdinalIgnoreCase) || record.Name.Equals("spline_h", StringComparison.OrdinalIgnoreCase)) &&
                record.TryGetInt(2, out var id) && id == spline.Id);
            if (position < 0)
                throw new InvalidOperationException("Spline " + spline.Id + " was not found in " + splineTile.FileName + ".");

            var removedRecord = false;
            var index = position + 1;
            while (index < tileFile.Records.Count && (IsAlignment(tileFile.Records[index].Name) || IsModifier(tileFile.Records[index].Name)))
            {
                if (IsAlignment(tileFile.Records[index].Name))
                {
                    tileFile.RemoveRecord(tileFile.Records[index]);
                    removedRecord = true;
                }
                else
                    index++;
            }
            if (!removedRecord)
            {
                unhooked = removedPriority;
                return null;
            }

            var change = new OmsiSplineChange(OmsiSplineChangeKind.TerrainAlignment) { AffectsTerrain = false };
            change.SplineIds.Add(spline.Id);
            change.Tiles.Add(splineTile);
            files.Collect(change.Files);

            // Bake current terrain heights around the spline into ShapedTerrainPath so future reshapes keep the height.
            var size = summary.TileSizeMeters;
            var profile = ShapeCatalogs().Get(spline.AssetPath);
            var road = new OmsiShapedRoad(splineTile, spline, profile, size);
            var reach = TerrainShape.MaximumReachMeters + TerrainShape.ShoulderMeters + 30.0;
            foreach (var tile in summary.Tiles)
            {
                if (!tile.IsAvailable)
                    continue;
                var west = tile.X * size;
                var south = tile.Y * size;
                if (road.MaxX + road.HalfWidth + reach < west || road.MinX - road.HalfWidth - reach > west + size ||
                    road.MaxY + road.HalfWidth + reach < south || road.MinY - road.HalfWidth - reach > south + size)
                    continue;
                var terrainPath = OmsiRelativePath.Normalize(tile.FileName) + ".terrain";
                if (!workspace.FileExists(terrainPath))
                    continue;
                var current = workspace.ReadAllBytes(terrainPath);
                var shapedPath = ShapedTerrainPath(terrainPath);
                var shapedBefore = workspace.IsModified(shapedPath) ? workspace.ReadAllBytes(shapedPath) : null;
                if (shapedBefore != null && SameBytes(shapedBefore, current))
                    continue;
                change.Files.Add(new OmsiObjectChange.FileState { RelativePath = shapedPath, Before = shapedBefore, After = current });
            }

            var chains = ChainsFor(summary, change.SplineIds);
            WriteFiles(change.Files, false);
            FinishSplineStep(summary, change, () =>
            {
                RefreshSplines(summary, change);
                KeepChains(summary, change, chains, change.SplineIds);
            });
            unhooked = true;
            return change;
        }

        /// <summary>
        /// Directly shapes the terrain around any spline (original or newly built), overriding preexisting terrain-to-spline
        /// shaping of other nearby splines so the selected spline takes over. One undoable terrain step, or null when nothing changed.
        /// </summary>
        public OmsiTerrainChange FitTerrainToSpline(OmsiMapSummary summary, OmsiTileSummary splineTile, OmsiSplineRecord spline)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (splineTile == null)
                throw new ArgumentNullException(nameof(splineTile));
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));
            var workspace = RequireWorkspace();
            var size = summary.TileSizeMeters;
            var profile = ShapeCatalogs().Get(spline.AssetPath);
            var startPort = PortAt(summary, new OmsiSplineEnd(splineTile, spline, false));
            var endPort = PortAt(summary, new OmsiSplineEnd(splineTile, spline, true));
            var road = new OmsiShapedRoad(splineTile, spline, profile, size) { StartsAtObject = startPort != null, EndsAtObject = endPort != null };
            var reach = TerrainShape.MaximumReachMeters + TerrainShape.ShoulderMeters + 30.0;
            var change = new OmsiTerrainChange { DirectTerrain = true };
            foreach (var tile in summary.Tiles)
            {
                if (!tile.IsAvailable)
                    continue;
                var west = tile.X * size;
                var south = tile.Y * size;
                if (road.MaxX + road.HalfWidth + reach < west || road.MinX - road.HalfWidth - reach > west + size ||
                    road.MaxY + road.HalfWidth + reach < south || road.MinY - road.HalfWidth - reach > south + size)
                    continue;
                var terrainPath = OmsiRelativePath.Normalize(tile.FileName) + ".terrain";
                if (!workspace.FileExists(terrainPath))
                    continue;
                var current = workspace.ReadAllBytes(terrainPath);
                var heights = OmsiTerrain.Parse(current).CopyHeights();
                if (OmsiTerrainShaping.Shape(heights, tile.X, tile.Y, size, new[] { road }, TerrainShape) == 0)
                    continue;
                var after = OmsiTerrain.Encode(heights);
                if (SameBytes(current, after))
                    continue;
                var shapedPath = ShapedTerrainPath(terrainPath);
                var shapedBefore = workspace.IsModified(shapedPath) ? workspace.ReadAllBytes(shapedPath) : null;
                change.Files.Add(new OmsiObjectChange.FileState { RelativePath = shapedPath, Before = shapedBefore, After = after });
                change.Files.Add(new OmsiObjectChange.FileState { RelativePath = terrainPath, Before = current, After = after });
                change.Tiles.Add(tile);
            }
            if (change.Files.Count == 0)
                return null;
            ApplyFiles(change.Files, false);
            ReadWaterOf(change.Tiles);
            terrainPrioritySplines.Remove(spline.Id);
            terrainPrioritySplines.Add(spline.Id);
            return change;
        }

        /// <summary>
        /// Fits the terrain to splines built in this editor, or stops fitting it: adds or removes [spline_terrain_align_2]
        /// after each of them and computes the terrain around them anew. Splines of the original map are left as they are.
        /// </summary>
        /// <returns>The change, or null when no spline needed a change.</returns>
        public OmsiSplineChange SetTerrainAlignment(OmsiMapSummary summary, IEnumerable<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> splines, bool align)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (splines == null)
                throw new ArgumentNullException(nameof(splines));
            var workspace = RequireWorkspace();
            var files = new EditedFiles(workspace);
            var change = new OmsiSplineChange(OmsiSplineChangeKind.TerrainAlignment);
            foreach (var pair in splines)
            {
                if (pair.Value.Id < FirstNewId() || pair.Value.AlignsTerrain == align)
                    continue;
                var tileFile = files.Tile(pair.Key.FileName);
                var position = tileFile.Records.FindIndex(record =>
                    (record.Name.Equals("spline", StringComparison.OrdinalIgnoreCase) || record.Name.Equals("spline_h", StringComparison.OrdinalIgnoreCase)) &&
                    record.TryGetInt(2, out var id) && id == pair.Value.Id);
                if (position < 0)
                    throw new InvalidOperationException("Spline " + pair.Value.Id + " was not found in " + pair.Key.FileName + ".");
                if (align)
                    tileFile.InsertRecord(position + 1, tileFile.CreateRecord("spline_terrain_align_2", new[] { "1" }));
                else
                {
                    // The alignment records among the records that belong to the spline, such as its rules.
                    var index = position + 1;
                    while (index < tileFile.Records.Count && (IsAlignment(tileFile.Records[index].Name) || IsModifier(tileFile.Records[index].Name)))
                    {
                        if (IsAlignment(tileFile.Records[index].Name))
                            tileFile.RemoveRecord(tileFile.Records[index]);
                        else
                            index++;
                    }
                }
                change.SplineIds.Add(pair.Value.Id);
                if (!change.Tiles.Contains(pair.Key))
                    change.Tiles.Add(pair.Key);
            }
            if (change.SplineIds.Count == 0)
                return null;
            change.AffectsTerrain = true;
            files.Collect(change.Files);
            var chains = ChainsFor(summary, change.SplineIds);
            WriteFiles(change.Files, false);
            FinishSplineStep(summary, change, () =>
            {
                RefreshSplines(summary, change);
                KeepChains(summary, change, chains, change.SplineIds);
                if (change.AffectsTerrain)
                    ReshapeTerrain(summary, change);
            });
            return change;
        }

        private static bool IsAlignment(string name)
        {
            return name.Equals("spline_terrain_align", StringComparison.OrdinalIgnoreCase) || name.Equals("spline_terrain_align_2", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Records that belong to the element before them, such as rules.</summary>
        private static bool IsModifier(string name)
        {
            return name.Equals("rule", StringComparison.OrdinalIgnoreCase) || name.Equals("kill_rule", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("varparent", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The road a spline belongs to: it and the splines joined to it by neighbour IDs, in both directions, as far as
        /// they were built in this editor.
        /// </summary>
        public List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> BuiltRoadOf(OmsiMapSummary summary, OmsiSplineRecord spline)
        {
            var byId = new Dictionary<int, KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
            foreach (var tile in summary.Tiles)
                foreach (var candidate in tile.Splines)
                    byId[candidate.Id] = new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(tile, candidate);
            var result = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
            var seen = new HashSet<int>();
            var pending = new Stack<int>();
            pending.Push(spline.Id);
            while (pending.Count > 0)
            {
                var id = pending.Pop();
                if (!seen.Add(id) || id < FirstNewId() || !byId.TryGetValue(id, out var pair))
                    continue;
                result.Add(pair);
                if (pair.Value.PreviousId != 0)
                    pending.Push(pair.Value.PreviousId);
                if (pair.Value.NextId != 0)
                    pending.Push(pair.Value.NextId);
            }
            return result;
        }

        /// <summary>
        /// Fits the terrain anew around every road built here with terrain alignment, such as after the way of fitting
        /// changed. The original terrain stays in the original map.
        /// </summary>
        /// <returns>The tiles whose terrain changed.</returns>
        public List<OmsiTileSummary> RefitAllTerrain(OmsiMapSummary summary)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            var change = new OmsiSplineChange(OmsiSplineChangeKind.TerrainAlignment);
            foreach (var tile in summary.Tiles)
                if (tile.Splines.Exists(ShapesTerrain))
                    change.Tiles.Add(tile);
            ReshapeTerrain(summary, change);
            return new List<OmsiTileSummary>(change.TerrainTiles);
        }

        /// <summary>Computes the terrain of a tile and its neighbours anew from the roads the map has now.</summary>
        private void RefitTerrainAround(OmsiMapSummary summary, OmsiTileSummary tile)
        {
            var change = new OmsiSplineChange(OmsiSplineChangeKind.TerrainAlignment);
            change.Tiles.Add(tile);
            ReshapeTerrain(summary, change);
        }

        /// <summary>True for splines built in this editor, whose terrain alignment can be switched.</summary>
        public bool IsBuiltHere(OmsiSplineRecord spline)
        {
            return spline != null && Workspace != null && spline.Id >= FirstNewId();
        }

        /// <summary>Takes back created or deleted splines; fails without writing when a file was changed since.</summary>
        public void Undo(OmsiMapSummary summary, OmsiSplineChange change)
        {
            if (change == null)
                throw new ArgumentNullException(nameof(change));
            if (!change.IsApplied)
                throw new OmsiStepRefusedException("The change has already been undone.");
            if (change.InVariant)
            {
                ApplyFiles(change.Files, true);
                change.IsApplied = false;
                SwapSplines(change, false);
                ApplySplineLists(summary, change, false);
                return;
            }
            WriteFiles(change.Files, true);
            change.IsApplied = false;
            RefreshSplines(summary, change);
            if (change.AffectsTerrain)
                ReshapeTerrain(summary, change);
            else
                change.TerrainTiles.Clear();
        }

        /// <summary>Applies undone spline changes again.</summary>
        public void Redo(OmsiMapSummary summary, OmsiSplineChange change)
        {
            if (change == null)
                throw new ArgumentNullException(nameof(change));
            if (change.IsApplied)
                throw new OmsiStepRefusedException("The change is already applied.");
            if (change.InVariant)
            {
                ReplayFiles(change.Files, false);
                change.IsApplied = true;
                SwapSplines(change, true);
                ApplySplineLists(summary, change, true);
                return;
            }
            ReplayFiles(change.Files, false);
            change.IsApplied = true;
            RefreshSplines(summary, change);
            if (change.AffectsTerrain)
                ReshapeTerrain(summary, change);
            else
                change.TerrainTiles.Clear();
        }

        /// <summary>True for splines built in this editor with terrain alignment; their terrain is computed here.</summary>
        public bool ShapesTerrain(OmsiSplineRecord spline)
        {
            return spline != null && spline.AlignsTerrain && spline.Id >= FirstNewId();
        }

        /// <summary>
        /// The first ID the original map does not use: splines from here on were built in this editor. In a map made here everything
        /// but its entry point was built in this editor, also what an earlier export put into the folder (ADR 083).
        /// </summary>
        private int FirstNewId()
        {
            if (!firstNewId.HasValue)
            {
                var task = firstNewIdTask;
                if (task != null && task.IsFaulted)
                {
                    // The early read failed: report it once, drop it and read again here, so the next call does not throw the same error forever.
                    Console.Error.WriteLine("Reading the first new ID in the background failed: " + task.Exception?.GetBaseException());
                    firstNewIdTask = task = null;
                }
                firstNewId = task != null ? task.GetAwaiter().GetResult() : ReadFirstNewId(RequireWorkspace().RootPath, GlobalConfigFileName);
            }
            return firstNewId.Value;
        }

        private sealed class IdBoundarySnapshot
        {
            public bool ConfigModified;
            public int NextIdCode;
            public int HighestUnmodifiedId;
            public List<string> TilesToRead;
            public Dictionary<string, int> UnmodifiedTileMaxIds;
            public HashSet<string> ModifiedFiles;
        }

        private static int ReadFirstNewId(string rootPath, string globalConfigFileName)
        {
            return OmsiNewMap.IsMadeHere(rootPath) ? OmsiNewMap.FirstBuiltId : OmsiIdAllocator.ForMap(new OmsiFolderSource(rootPath), globalConfigFileName).NextFreeId;
        }

        private static int ReadFirstNewId(string rootPath, string globalConfigFileName, IdBoundarySnapshot snapshot)
        {
            if (OmsiNewMap.IsMadeHere(rootPath))
                return OmsiNewMap.FirstBuiltId;

            var source = new OmsiFolderSource(rootPath);
            var tilesToRead = new List<string>();
            var highestId = snapshot.HighestUnmodifiedId;
            int nextIdCode;

            if (!snapshot.ConfigModified)
            {
                nextIdCode = snapshot.NextIdCode;
                if (snapshot.TilesToRead != null)
                    tilesToRead.AddRange(snapshot.TilesToRead);
            }
            else
            {
                var tileFiles = new List<string>();
                OmsiIdAllocator.ReadGlobalConfig(source, globalConfigFileName, out nextIdCode, tileFiles);
                foreach (var tileFile in tileFiles)
                {
                    if (!OmsiIdAllocator.TryNormalizeRelativePath(tileFile, out var relative))
                        continue;
                    if (!snapshot.ModifiedFiles.Contains(relative) &&
                        snapshot.UnmodifiedTileMaxIds.TryGetValue(relative, out var tileMax))
                        highestId = Math.Max(highestId, tileMax);
                    else
                        tilesToRead.Add(relative);
                }
            }

            tilesToRead.AddRange(source.EnumerateFiles("Chrono", "tile_*.map", true));
            var readIds = new List<int>();
            OmsiIdAllocator.AddTileIds(source, tilesToRead, readIds);
            highestId = OmsiIdAllocator.MaxId(readIds, highestId);
            return Math.Max(Math.Max(nextIdCode, highestId + 1), 1);
        }

        private static IdBoundarySnapshot SnapshotIdBoundary(OmsiMapWorkspace workspace, string globalConfigFileName, OmsiMapSummary summary)
        {
            var modified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in workspace.ModifiedFiles())
                if (OmsiIdAllocator.TryNormalizeRelativePath(file, out var relative))
                    modified.Add(relative);

            var normalizedConfig = OmsiRelativePath.Normalize(globalConfigFileName);
            var configModified = modified.Contains(normalizedConfig);
            if (!configModified && !HasModifiedTile(summary, modified))
            {
                return new IdBoundarySnapshot
                {
                    NextIdCode = summary.NextIdCode ?? 0,
                    HighestUnmodifiedId = summary.HighestBaseTileId
                };
            }

            if (!configModified)
            {
                var highestUnmodified = 0;
                var tilesToRead = new List<string>();
                var scratchIds = new List<int>();
                foreach (var tile in summary.Tiles)
                {
                    if (!OmsiIdAllocator.TryNormalizeRelativePath(tile.FileName, out var relative))
                        continue;
                    if (!modified.Contains(relative) && tile.IsAvailable)
                    {
                        scratchIds.Clear();
                        OmsiIdAllocator.AddSummaryTileIds(tile, scratchIds);
                        highestUnmodified = OmsiIdAllocator.MaxId(scratchIds, highestUnmodified);
                    }
                    else
                    {
                        tilesToRead.Add(relative);
                    }
                }
                return new IdBoundarySnapshot
                {
                    NextIdCode = summary.NextIdCode ?? 0,
                    HighestUnmodifiedId = highestUnmodified,
                    TilesToRead = tilesToRead
                };
            }

            var unmodifiedByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var ids = new List<int>();
            foreach (var tile in summary.Tiles)
            {
                if (!OmsiIdAllocator.TryNormalizeRelativePath(tile.FileName, out var relative) ||
                    modified.Contains(relative) || !tile.IsAvailable || unmodifiedByPath.ContainsKey(relative))
                    continue;
                ids.Clear();
                OmsiIdAllocator.AddSummaryTileIds(tile, ids);
                unmodifiedByPath.Add(relative, OmsiIdAllocator.MaxId(ids));
            }
            return new IdBoundarySnapshot
            {
                ConfigModified = true,
                UnmodifiedTileMaxIds = unmodifiedByPath,
                ModifiedFiles = modified
            };
        }

        private static bool HasModifiedTile(OmsiMapSummary summary, HashSet<string> modifiedFiles)
        {
            if (modifiedFiles.Count == 0)
                return false;
            foreach (var tile in summary.Tiles)
                if (OmsiIdAllocator.TryNormalizeRelativePath(tile.FileName, out var relative) && modifiedFiles.Contains(relative))
                    return true;
            return false;
        }

        private System.Threading.Tasks.Task<int> firstNewIdTask;

        /// <summary>For tests: replaces the early read of the ID boundary.</summary>
        internal void SetIdBoundaryTask(System.Threading.Tasks.Task<int> task)
        {
            firstNewId = null;
            firstNewIdTask = task;
        }

        /// <summary>
        /// Starts reading the first ID the original map does not use on a worker thread. Without it the first spline selected in a session
        /// read every tile of the original map (about half a second on Berlin-Spandau) to tell built-here splines from original ones; the
        /// original map never changes, so the answer can be had early. When <paramref name="summary"/> is given, its relevant values are
        /// snapshotted synchronously so unmodified base tiles are reused without re-parsing or racing main-thread edits. Nothing happens
        /// without a workspace or when it is known already.
        /// </summary>
        public void WarmUpIdBoundary(OmsiMapSummary summary = null)
        {
            if (firstNewId.HasValue || firstNewIdTask != null || Workspace == null)
                return;
            var root = Workspace.RootPath;
            var name = GlobalConfigFileName;
            if (summary == null)
            {
                firstNewIdTask = System.Threading.Tasks.Task.Run(() => ReadFirstNewId(root, name));
                return;
            }

            var snapshot = SnapshotIdBoundary(Workspace, name, summary);
            firstNewIdTask = System.Threading.Tasks.Task.Run(() => ReadFirstNewId(root, name, snapshot));
        }

        /// <summary>
        /// Computes and caches the first ID the original map does not use synchronously on the caller's thread. Intended for
        /// callers already running on a worker thread (such as background map opening), so no nested background task is left
        /// racing with the first spline edit. Nothing happens without a workspace or when the boundary is known already.
        /// </summary>
        public void WarmUpIdBoundarySync(OmsiMapSummary summary = null)
        {
            if (firstNewId.HasValue || Workspace == null)
                return;
            if (firstNewIdTask != null)
            {
                FirstNewId();
                return;
            }
            var root = Workspace.RootPath;
            var name = GlobalConfigFileName;
            if (summary == null)
            {
                firstNewId = ReadFirstNewId(root, name);
                return;
            }

            var snapshot = SnapshotIdBoundary(Workspace, name, summary);
            firstNewId = ReadFirstNewId(root, name, snapshot);
        }

        /// <summary>
        /// Fits the terrain of the changed tiles and their neighbours anew: the terrain of each tile as shaped by hand, or
        /// else the original, fitted to every road built here with terrain alignment that reaches it. The result replaces the workspace copy, which
        /// disappears again when it equals the original. Records the tiles whose terrain changed in the change.
        /// </summary>
        private void ReshapeTerrain(OmsiMapSummary summary, OmsiSplineChange change)
        {
            change.TerrainTiles.Clear();
            ReshapeTerrainOf(summary, change.Tiles, change.TerrainTiles);
        }

        /// <summary>
        /// Fits the ground of tiles and their neighbours to the roads anew, from the ground shaped by hand or else the
        /// original map's (ADR 022, ADR 040); the tiles whose ground changed are added to <paramref name="reshaped"/>. Writes all or
        /// nothing (<see cref="ApplyFiles"/>), and returns the files written, before and after.
        /// </summary>
        private List<OmsiObjectChange.FileState> ReshapeTerrainOf(OmsiMapSummary summary, IEnumerable<OmsiTileSummary> changedTiles, List<OmsiTileSummary> reshaped)
        {
            var centres = new List<KeyValuePair<int, int>>();
            foreach (var changed in changedTiles)
                centres.Add(new KeyValuePair<int, int>(changed.X, changed.Y));
            return ReshapeTerrainAround(summary, centres, reshaped);
        }

        /// <summary>
        /// Like <see cref="ReshapeTerrainOf"/> for the tiles at and around tile coordinates, east and north, whether a tile lies there or not.
        /// </summary>
        private List<OmsiObjectChange.FileState> ReshapeTerrainAround(OmsiMapSummary summary, IEnumerable<KeyValuePair<int, int>> centres, List<OmsiTileSummary> reshaped)
        {
            var written = new List<OmsiObjectChange.FileState>();
            if (summary == null)
                return written;
            var targets = new List<OmsiTileSummary>();
            foreach (var centre in centres)
                foreach (var tile in summary.Tiles)
                    if (Math.Abs(tile.X - centre.Key) <= 1 && Math.Abs(tile.Y - centre.Value) <= 1 && tile.IsAvailable && tile.HasTerrain && !targets.Contains(tile))
                        targets.Add(tile);
            if (targets.Count == 0)
                return written;

            var minTileX = targets[0].X;
            var maxTileX = targets[0].X;
            var minTileY = targets[0].Y;
            var maxTileY = targets[0].Y;
            for (var index = 1; index < targets.Count; index++)
            {
                var target = targets[index];
                if (target.X < minTileX)
                    minTileX = target.X;
                if (target.X > maxTileX)
                    maxTileX = target.X;
                if (target.Y < minTileY)
                    minTileY = target.Y;
                if (target.Y > maxTileY)
                    maxTileY = target.Y;
            }

            var workspace = RequireWorkspace();
            var size = summary.TileSizeMeters;
            var reach = TerrainShape.MaximumReachMeters + TerrainShape.ShoulderMeters + 30.0;
            var roads = new List<OmsiShapedRoad>();
            var junctions = new List<OmsiShapedJunction>();
            // The connection points of each tile's objects, found once for every road end looking there.
            var tilePorts = new Dictionary<OmsiTileSummary, List<OmsiJunctionPort>>();
            foreach (var tile in summary.Tiles)
            {
                if (tile.X < minTileX - 2 || tile.X > maxTileX + 2 || tile.Y < minTileY - 2 || tile.Y > maxTileY + 2)
                    continue;
                foreach (var spline in tile.Splines)
                {
                    if (!ShapesTerrain(spline))
                        continue;
                    var profile = ShapeCatalogs().Get(spline.AssetPath);
                    if (profile == null || profile.RightEdge - profile.LeftEdge <= 0.0)
                        continue;
                    var startPort = PortAt(summary, new OmsiSplineEnd(tile, spline, false), tilePorts);
                    var endPort = PortAt(summary, new OmsiSplineEnd(tile, spline, true), tilePorts);
                    roads.Add(new OmsiShapedRoad(tile, spline, profile, size) { StartsAtObject = startPort != null, EndsAtObject = endPort != null });
                    foreach (var port in new[] { startPort, endPort })
                        if (port != null && port.Object.Id >= FirstNewId() && !junctions.Exists(junction => ReferenceEquals(junction.Object, port.Object)))
                        {
                            var junction = ShapedJunction(port.Tile, port.Object, size);
                            if (junction != null)
                                junctions.Add(junction);
                        }
                }
            }
            roads.Sort((left, right) => left.Spline.Id.CompareTo(right.Spline.Id));
            junctions.Sort((left, right) => left.Object.Id.CompareTo(right.Object.Id));

            var shapedTiles = new List<OmsiTileSummary>();
            var fitted = new List<KeyValuePair<OmsiTileSummary, byte[]>>();
            foreach (var tile in targets)
            {
                var path = OmsiRelativePath.Normalize(tile.FileName) + ".terrain";
                var original = ShapedTerrainBytes(path);
                if (original == null)
                    continue;
                var heights = OmsiTerrain.Parse(original).CopyHeights();
                var west = tile.X * size;
                var south = tile.Y * size;
                var nearby = roads.FindAll(road => road.MaxX + road.HalfWidth + reach >= west && road.MinX - road.HalfWidth - reach <= west + size &&
                                                   road.MaxY + road.HalfWidth + reach >= south && road.MinY - road.HalfWidth - reach <= south + size);
                var nearbyJunctions = junctions.FindAll(junction => junction.OriginX + junction.Reach + reach >= west && junction.OriginX - junction.Reach - reach <= west + size &&
                                                                    junction.OriginY + junction.Reach + reach >= south && junction.OriginY - junction.Reach - reach <= south + size);
                OmsiTerrainShaping.Shape(heights, tile.X, tile.Y, size, nearby, TerrainShape, nearbyJunctions);
                if (terrainPrioritySplines.Count > 0)
                {
                    foreach (var priorityId in terrainPrioritySplines)
                    {
                        OmsiTileSummary ownerTile = null;
                        OmsiSplineRecord prioritySpline = null;
                        foreach (var candidateTile in summary.Tiles)
                        {
                            var found = candidateTile.Splines.Find(s => s.Id == priorityId);
                            if (found != null)
                            {
                                ownerTile = candidateTile;
                                prioritySpline = found;
                                break;
                            }
                        }
                        if (prioritySpline == null)
                            continue;
                        var priorityRoad = new OmsiShapedRoad(ownerTile, prioritySpline, ShapeCatalogs().Get(prioritySpline.AssetPath), size);
                        if (priorityRoad.MaxX + priorityRoad.HalfWidth + reach < west || priorityRoad.MinX - priorityRoad.HalfWidth - reach > west + size ||
                            priorityRoad.MaxY + priorityRoad.HalfWidth + reach < south || priorityRoad.MinY - priorityRoad.HalfWidth - reach > south + size)
                            continue;
                        OmsiTerrainShaping.Shape(heights, tile.X, tile.Y, size, new[] { priorityRoad }, TerrainShape);
                    }
                }
                var bytes = OmsiTerrain.Encode(heights);
                fitted.Add(new KeyValuePair<OmsiTileSummary, byte[]>(tile, bytes));
                var current = workspace.ReadAllBytes(path);
                if (SameBytes(bytes, current))
                    continue;
                written.Add(new OmsiObjectChange.FileState { RelativePath = path, Before = current, After = bytes });
                shapedTiles.Add(tile);
            }
            ApplyFiles(written, false);
            // The lowest and highest point the inspector shows follow the ground fitted, also of a tile whose file an undo just wrote back.
            foreach (var pair in fitted)
                if (OmsiMapReader.TryReadTerrainRange(pair.Value, out var minHeight, out var maxHeight))
                {
                    pair.Key.TerrainMinHeight = minHeight;
                    pair.Key.TerrainMaxHeight = maxHeight;
                }
            reshaped.AddRange(shapedTiles);
            return written;
        }

        /// <summary>The spline profiles of the installation, with the connection points and outlines of its objects alongside.</summary>
        private OmsiSplineProfileCatalog ShapeCatalogs()
        {
            if (shapeProfiles == null || shapeJunctions == null || shapeOutlines == null)
            {
                var installation = OmsiObjectOutlineCatalog.InstallationRootOfMap(Path.GetDirectoryName(Path.GetFullPath(GlobalConfigPath)));
                if (shapeProfiles == null)
                    shapeProfiles = new OmsiSplineProfileCatalog(installation);
                if (shapeJunctions == null)
                    shapeJunctions = new OmsiJunctionCatalog(installation);
                if (shapeOutlines == null)
                    shapeOutlines = new OmsiObjectOutlineCatalog(installation);
            }
            return shapeProfiles;
        }

        /// <summary>Replaces the spline profile catalog with an instance shared across subsystems.</summary>
        public void SetSharedSplineProfiles(OmsiSplineProfileCatalog catalog)
        {
            shapeProfiles = catalog;
        }

        /// <summary>Reads the spline profiles again when next needed, such as after a road type was changed (ADR 049).</summary>
        public void ForgetProfiles()
        {
            shapeProfiles?.Clear();
        }

        /// <summary>Invalidates one cached spline profile so it is read again when next needed.</summary>
        public void ForgetProfile(string assetPath)
        {
            shapeProfiles?.Invalidate(assetPath);
        }

        /// <summary>
        /// A junction object to fit the terrain to: its footprint and the highest kerb among the profiles it suggests at its
        /// connection points; null when its model gives no footprint.
        /// </summary>
        private OmsiShapedJunction ShapedJunction(OmsiTileSummary tile, OmsiObjectRecord item, double tileSize)
        {
            var outline = shapeOutlines.Get(item.AssetPath);
            if (outline.Contours.Count == 0)
                return null;
            var edge = 0.0;
            foreach (var helper in shapeJunctions.Helpers(item.AssetPath))
            {
                var profile = shapeProfiles.Get(helper.SplinePath);
                if (profile != null)
                    edge = Math.Max(edge, helper.Height + profile.EdgeHeight);
            }
            return new OmsiShapedJunction(tile, item, outline.Contours, edge, tileSize, shapeOutlines.Surface(item.AssetPath));
        }

        /// <summary>
        /// Where the editor-placed junction objects lie that roads built here with terrain alignment join, as text: when it
        /// changes, such as after a junction was moved, placed or deleted, the terrain has to be fitted again.
        /// </summary>
        public string JunctionTerrainState(OmsiMapSummary summary)
        {
            var text = new System.Text.StringBuilder();
            foreach (var place in JunctionTerrainPlaces(summary))
                text.Append(place.State);
            return text.ToString();
        }

        /// <summary>
        /// The editor-placed junction objects of <see cref="JunctionTerrainState"/>, one by one, with where they lie, to compare with an
        /// earlier list in <see cref="RefitTerrainAtJunctions"/>.
        /// </summary>
        public IReadOnlyList<OmsiJunctionTerrainPlace> JunctionTerrainPlaces(OmsiMapSummary summary)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            var places = new List<OmsiJunctionTerrainPlace>();
            if (Workspace == null)
                return places;
            var size = summary.TileSizeMeters;
            foreach (var tile in summary.Tiles)
                foreach (var item in tile.Objects)
                {
                    if (item.Id < FirstNewId())
                        continue;
                    ShapeCatalogs();
                    if (shapeJunctions.Helpers(item.AssetPath).Count == 0)
                        continue;
                    // The file as well: a junction made again changes its shape in place.
                    var text = new System.Text.StringBuilder();
                    text.Append(item.Id).Append(' ').Append(item.AssetPath).Append(' ').Append(tile.X).Append(' ').Append(tile.Y).Append(' ')
                        .Append(OmsiNumberFormat.Format(item.LocalX)).Append(' ').Append(OmsiNumberFormat.Format(item.LocalY)).Append(' ')
                        .Append(OmsiNumberFormat.Format(item.Height)).Append(' ').Append(OmsiNumberFormat.Format(item.HeadingDegrees)).Append(' ')
                        .Append(OmsiNumberFormat.Format(item.PitchDegrees)).Append(' ').Append(OmsiNumberFormat.Format(item.BankDegrees)).Append(';');
                    var world = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, item.LocalX, item.LocalY, size);
                    places.Add(new OmsiJunctionTerrainPlace(item.Id, item.AssetPath, world.X, world.Y, text.ToString()));
                }
            return places;
        }

        /// <summary>
        /// Fits the terrain anew where editor-placed junctions moved, appeared or went between two lists of
        /// <see cref="JunctionTerrainPlaces"/>: around where each such junction lay and lies now, and around junctions that may share a
        /// connection point with it. Each tile is fitted from the whole map's roads and junctions, as <see cref="RefitAllTerrain"/> fits it,
        /// and a junction reaches less than a tile from where it lies, so the tiles left alone would come out as they are: the result is
        /// that of a full fit, as long as the terrain was fitted to <paramref name="before"/>. Without <paramref name="before"/>, with an
        /// ID listed twice, or with a junction or road reaching a tile or further, the whole map is fitted instead.
        /// </summary>
        /// <returns>The tiles whose terrain changed.</returns>
        public List<OmsiTileSummary> RefitTerrainAtJunctions(OmsiMapSummary summary, IReadOnlyList<OmsiJunctionTerrainPlace> before,
            IReadOnlyList<OmsiJunctionTerrainPlace> after)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (after == null)
                throw new ArgumentNullException(nameof(after));
            var centres = before == null ? null : JunctionRefitCentres(summary, before, after);
            if (centres == null)
                return RefitAllTerrain(summary);
            var reshaped = new List<OmsiTileSummary>();
            if (centres.Count > 0)
                ReshapeTerrainAround(summary, centres, reshaped);
            return reshaped;
        }

        /// <summary>
        /// The tile coordinates to fit the terrain around for <see cref="RefitTerrainAtJunctions"/>, or null when only a full fit is sure
        /// to give the same terrain.
        /// </summary>
        private List<KeyValuePair<int, int>> JunctionRefitCentres(OmsiMapSummary summary, IReadOnlyList<OmsiJunctionTerrainPlace> before,
            IReadOnlyList<OmsiJunctionTerrainPlace> after)
        {
            var earlier = new Dictionary<int, OmsiJunctionTerrainPlace>();
            foreach (var place in before)
                if (!earlier.ContainsKey(place.Id))
                    earlier.Add(place.Id, place);
                else
                    return null;
            var now = new Dictionary<int, OmsiJunctionTerrainPlace>();
            foreach (var place in after)
                if (!now.ContainsKey(place.Id))
                    now.Add(place.Id, place);
                else
                    return null;
            var changed = new List<OmsiJunctionTerrainPlace>();
            foreach (var place in before)
                if (!now.TryGetValue(place.Id, out var current) || current.State != place.State)
                    changed.Add(place);
            foreach (var place in after)
                if (!earlier.TryGetValue(place.Id, out var previous) || previous.State != place.State)
                    changed.Add(place);
            var centres = new List<KeyValuePair<int, int>>();
            if (changed.Count == 0)
                return centres;

            ShapeCatalogs();
            var size = summary.TileSizeMeters;
            var tolerance = new OmsiJunctionTolerances().PositionMeters;
            // A road joined to a junction changes the terrain near its end when the junction comes or goes: beyond the end, and under and
            // beside the road a shoulder before it (OmsiTerrainShaping.Locate).
            var shoulder = Math.Max(TerrainShape.ShoulderMeters, size / (OmsiTerrain.Resolution - 1) * Math.Sqrt(2.0));
            var widest = 0.0;
            foreach (var tile in summary.Tiles)
                foreach (var spline in tile.Splines)
                {
                    if (!ShapesTerrain(spline))
                        continue;
                    var profile = ShapeCatalogs().Get(spline.AssetPath);
                    if (profile != null)
                        widest = Math.Max(widest, Math.Max(-profile.LeftEdge, profile.RightEdge));
                }
            var roadEnd = widest + TerrainShape.MaximumReachMeters + shoulder;

            // Junctions whose connection points may meet one that changed: a road end on both is joined to the first one found, so the
            // other may come into the fit or leave it. Each point may lie a tolerance off the road end.
            // Each file is looked up once: the catalogue compares paths ignoring case, which is slow on Mono for every pair of places.
            var portReaches = new Dictionary<string, double>(StringComparer.Ordinal);
            double PortReachOf(OmsiJunctionTerrainPlace place)
            {
                var path = place.AssetPath ?? string.Empty;
                if (!portReaches.TryGetValue(path, out var known))
                {
                    known = PortReach(path);
                    portReaches.Add(path, known);
                }
                return known;
            }

            // The list keeps the order the places were found in, which the tiles are fitted in; the set answers whether one is in it.
            var affected = new List<OmsiJunctionTerrainPlace>(changed);
            var inAffected = new HashSet<OmsiJunctionTerrainPlace>(changed);
            var everyPlace = new List<OmsiJunctionTerrainPlace>(before);
            everyPlace.AddRange(after);
            foreach (var place in changed)
            {
                var reachOfPlace = PortReachOf(place);
                foreach (var other in everyPlace)
                {
                    if (inAffected.Contains(other))
                        continue;
                    var dx = other.WorldX - place.WorldX;
                    var dy = other.WorldY - place.WorldY;
                    var meet = reachOfPlace + PortReachOf(other) + 2.0 * tolerance;
                    if (dx * dx + dy * dy <= meet * meet)
                    {
                        affected.Add(other);
                        inAffected.Add(other);
                    }
                }
            }

            foreach (var place in affected)
            {
                // The footprint reaches its corners and slopes beyond them; roads joined at its points reach from there.
                var footprint = 0.0;
                foreach (var contour in shapeOutlines.Get(place.AssetPath).Contours)
                    foreach (var point in contour)
                        footprint = Math.Max(footprint, Math.Sqrt(point.X * point.X + point.Y * point.Y));
                var reach = Math.Max(footprint + TerrainShape.MaximumReachMeters, PortReachOf(place) + tolerance + roadEnd);
                // Within a tile of the junction, every place lies in the tiles at and around its own.
                if (!(reach < size))
                    return null;
                var centre = new KeyValuePair<int, int>((int)Math.Floor(place.WorldX / size), (int)Math.Floor(place.WorldY / size));
                if (!centres.Contains(centre))
                    centres.Add(centre);
            }
            return centres;
        }

        /// <summary>How far from its origin the furthest connection point of an object lies, in any turn of it.</summary>
        private double PortReach(string assetPath)
        {
            ShapeCatalogs();
            var reach = 0.0;
            foreach (var helper in shapeJunctions.Helpers(assetPath))
                reach = Math.Max(reach, Math.Sqrt(helper.X * helper.X + helper.Y * helper.Y + helper.Height * helper.Height));
            return reach;
        }

        /// <summary>The connection point of a placed object, such as a junction, that a spline end lies on (ADR 024); or null.</summary>
        private OmsiJunctionPort PortAt(OmsiMapSummary summary, OmsiSplineEnd end)
        {
            return PortAt(summary, end, null);
        }

        /// <summary>
        /// <see cref="PortAt(OmsiMapSummary, OmsiSplineEnd)"/> with the points of each tile's objects, in their order, kept in
        /// <paramref name="tilePorts"/> for the next end; without it they are found anew.
        /// </summary>
        private OmsiJunctionPort PortAt(OmsiMapSummary summary, OmsiSplineEnd end, Dictionary<OmsiTileSummary, List<OmsiJunctionPort>> tilePorts)
        {
            ShapeCatalogs();
            var size = summary.TileSizeMeters;
            var position = end.Position(size);
            var tileX = (int)Math.Floor(position.X / size);
            var tileY = (int)Math.Floor(position.Y / size);
            var tolerance = new OmsiJunctionTolerances().PositionMeters;
            foreach (var tile in summary.Tiles)
            {
                if (Math.Abs(tile.X - tileX) > 1 || Math.Abs(tile.Y - tileY) > 1)
                    continue;
                List<OmsiJunctionPort> ports = null;
                if (tilePorts != null && !tilePorts.TryGetValue(tile, out ports))
                {
                    ports = new List<OmsiJunctionPort>();
                    foreach (var item in tile.Objects)
                        ports.AddRange(shapeJunctions.Ports(tile, item, size));
                    tilePorts.Add(tile, ports);
                }
                foreach (var port in ports ?? PortsOf(tile, size))
                {
                    var dx = port.Position.X - position.X;
                    var dy = port.Position.Y - position.Y;
                    if (dx * dx + dy * dy <= tolerance * tolerance)
                        return port;
                }
            }
            return null;
        }

        /// <summary>The connection points of a tile's objects in their order, found one object at a time as they are asked for.</summary>
        private IEnumerable<OmsiJunctionPort> PortsOf(OmsiTileSummary tile, double size)
        {
            foreach (var item in tile.Objects)
                foreach (var port in shapeJunctions.Ports(tile, item, size))
                    yield return port;
        }

        private static void Link(EditedFiles files, OmsiSplineEnd join, int newId, List<OmsiTileSummary> tiles)
        {
            foreach (var view in OmsiTileRecords.Of<OmsiSplineView>(files.Tile(join.Tile.FileName)))
            {
                if (view.Id != join.Spline.Id)
                    continue;
                if (join.AtEnd)
                    view.NextId = newId;
                else
                    view.PreviousId = newId;
                if (!tiles.Contains(join.Tile))
                    tiles.Add(join.Tile);
                return;
            }
            throw new InvalidOperationException("Spline " + join.Spline.Id + " was not found in " + join.Tile.FileName + ".");
        }

        /// <summary>The available tile whose square holds a world position, or null.</summary>
        private static OmsiTileSummary TileAt(OmsiMapSummary summary, double worldX, double worldY)
        {
            var x = (int)Math.Floor(worldX / summary.TileSizeMeters);
            var y = (int)Math.Floor(worldY / summary.TileSizeMeters);
            return summary.Tiles.Find(tile => tile.X == x && tile.Y == y && tile.IsAvailable);
        }

        /// <summary>
        /// The splines whose stored chain offset differs by more than a centimetre from the length of the chain before them,
        /// such as roads built by earlier versions of this editor, which wrote 0. openOMSI counts rows along them and runs
        /// their textures from the stored value.
        /// </summary>
        public static List<OmsiChainOffsetFinding> StaleChainOffsets(OmsiMapSummary summary)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            var result = new List<OmsiChainOffsetFinding>();
            var layout = new OmsiSplineAttachmentLayout(summary);
            foreach (var tile in summary.Tiles)
                foreach (var spline in tile.Splines)
                {
                    if (!spline.ChainOffset.HasValue)
                        continue;
                    var start = layout.ChainStartOf(tile, spline);
                    if (Math.Abs(spline.ChainOffset.Value - start) > 0.01)
                        result.Add(new OmsiChainOffsetFinding { Tile = tile, Spline = spline, ChainStart = start });
                }
            return result;
        }

        /// <summary>
        /// Stores in every spline the length of the chain before it where the stored value differs, and moves the rows
        /// along those splines by as much, so openOMSI lays their objects where it laid them before. Null when every
        /// stored value is right.
        /// </summary>
        public OmsiSplineChange StoreChainOffsets(OmsiMapSummary summary)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            var before = Chains(summary);
            // Unlike after an edit, every spline counts, not only those whose chain changed.
            before.Splines.Clear();
            var change = new OmsiSplineChange(OmsiSplineChangeKind.ChainOffsets);
            KeepChains(summary, change, before);
            return change.Files.Count > 0 ? change : null;
        }

        /// <summary>What a change of splines is compared with afterwards: where each spline begins along its chain, and where each row counts from.</summary>
        private sealed class ChainState
        {
            public readonly Dictionary<int, double> Splines = new Dictionary<int, double>();
            public readonly Dictionary<string, double> Rows = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>A row record by its tile, ID, kind and the spline it names, which stay while spline indices shift.</summary>
        private static string RowKey(OmsiTileSummary tile, OmsiSplineAttachmentRecord row)
        {
            return OmsiRelativePath.Normalize(tile.FileName) + "|" + row.Id + "|" + (row.IsRepeater ? "r" : "m") + "|" + tile.Splines[row.SplineIndex].Id;
        }

        private static ChainState Chains(OmsiMapSummary summary)
        {
            return ChainsFor(summary, null);
        }

        /// <summary>
        /// Walks only the connected spline components reachable from <paramref name="seedSplineIds"/> via
        /// <see cref="OmsiSplineRecord.PreviousId"/>, <see cref="OmsiSplineRecord.NextId"/>, and reverse-neighbour links.
        /// </summary>
        private static List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> CollectAffectedChainSplines(OmsiMapSummary summary, IEnumerable<int> seedSplineIds)
        {
            var result = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
            var seen = new HashSet<int>();
            var pending = new Queue<int>();
            foreach (var id in seedSplineIds)
                if (id != 0 && seen.Add(id))
                    pending.Enqueue(id);
            if (pending.Count == 0)
                return result;

            var byId = new Dictionary<int, KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
            var namedBy = new Dictionary<int, List<int>>();
            foreach (var tile in summary.Tiles)
            {
                foreach (var spline in tile.Splines)
                {
                    byId[spline.Id] = new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(tile, spline);
                    if (spline.PreviousId != 0)
                    {
                        if (!namedBy.TryGetValue(spline.PreviousId, out var list))
                            namedBy[spline.PreviousId] = list = new List<int>();
                        list.Add(spline.Id);
                    }
                    if (spline.NextId != 0)
                    {
                        if (!namedBy.TryGetValue(spline.NextId, out var list))
                            namedBy[spline.NextId] = list = new List<int>();
                        list.Add(spline.Id);
                    }
                }
            }

            while (pending.Count > 0)
            {
                var id = pending.Dequeue();
                if (byId.TryGetValue(id, out var pair))
                {
                    result.Add(pair);
                    if (pair.Value.PreviousId != 0 && seen.Add(pair.Value.PreviousId))
                        pending.Enqueue(pair.Value.PreviousId);
                    if (pair.Value.NextId != 0 && seen.Add(pair.Value.NextId))
                        pending.Enqueue(pair.Value.NextId);
                }
                if (namedBy.TryGetValue(id, out var naming))
                {
                    foreach (var other in naming)
                        if (other != 0 && seen.Add(other))
                            pending.Enqueue(other);
                }
            }
            return result;
        }

        private static ChainState ChainsFor(OmsiMapSummary summary, IEnumerable<int> seedSplineIds)
        {
            var state = new ChainState();
            if (summary == null)
                return state;
            if (seedSplineIds == null)
            {
                var fullLayout = new OmsiSplineAttachmentLayout(summary);
                foreach (var tile in summary.Tiles)
                {
                    foreach (var spline in tile.Splines)
                        state.Splines[spline.Id] = fullLayout.ChainStartOf(tile, spline);
                    foreach (var row in tile.SplineAttachments)
                        if (row.SplineIndex >= 0 && row.SplineIndex < tile.Splines.Count)
                            state.Rows[RowKey(tile, row)] = fullLayout.ChainOffsetOf(tile, tile.Splines[row.SplineIndex]);
                }
                return state;
            }

            var affected = CollectAffectedChainSplines(summary, seedSplineIds);
            if (affected.Count == 0)
                return state;
            var layout = new OmsiSplineAttachmentLayout(summary);
            var affectedTiles = new HashSet<OmsiTileSummary>();
            var affectedIds = new HashSet<int>();
            foreach (var pair in affected)
            {
                state.Splines[pair.Value.Id] = layout.ChainStartOf(pair.Key, pair.Value);
                affectedTiles.Add(pair.Key);
                affectedIds.Add(pair.Value.Id);
            }
            foreach (var tile in affectedTiles)
                foreach (var row in tile.SplineAttachments)
                    if (row.SplineIndex >= 0 && row.SplineIndex < tile.Splines.Count)
                    {
                        var anchor = tile.Splines[row.SplineIndex];
                        if (affectedIds.Contains(anchor.Id))
                            state.Rows[RowKey(tile, row)] = layout.ChainOffsetOf(tile, anchor);
                    }
            return state;
        }

        /// <summary>
        /// Keeps chains and rows right after a change of splines. Every new spline, and every spline whose chain now begins
        /// elsewhere before it, gets its distance from the chain's beginning as its stored chain offset, as OMSI's editor
        /// writes it; offsets of chains the change left alone stay as they are. Rows count their start from their spline's
        /// stored offset, so where that moved, such as for a road built on at its start, a piece deleted or a junction
        /// cutting it, the row's start distance moves by as much and its objects stay where they stood. All of it joins
        /// the same change.
        /// </summary>
        private void KeepChains(OmsiMapSummary summary, OmsiSplineChange change, ChainState before, IEnumerable<int> seedSplineIds = null)
        {
            if (summary == null)
                return;
            List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> affected = null;
            HashSet<OmsiTileSummary> affectedTiles = null;
            if (seedSplineIds != null)
            {
                var combinedSeeds = new HashSet<int>();
                foreach (var id in seedSplineIds)
                    if (id != 0)
                        combinedSeeds.Add(id);
                foreach (var id in before.Splines.Keys)
                    if (id != 0)
                        combinedSeeds.Add(id);
                affected = CollectAffectedChainSplines(summary, combinedSeeds);
                if (affected.Count == 0)
                    return;
                affectedTiles = new HashSet<OmsiTileSummary>();
                foreach (var pair in affected)
                    affectedTiles.Add(pair.Key);
            }

            var layout = new OmsiSplineAttachmentLayout(summary);
            var workspace = RequireWorkspace();
            var edited = new Dictionary<string, OmsiRecordFile>(StringComparer.OrdinalIgnoreCase);
            var tiles = new List<OmsiTileSummary>();
            OmsiRecordFile Edit(OmsiTileSummary tile)
            {
                var path = OmsiRelativePath.Normalize(tile.FileName);
                if (!edited.TryGetValue(path, out var file))
                {
                    file = OmsiRecordFile.Parse(workspace.ReadAllBytes(path), OmsiTileRecordLayouts.Instance);
                    edited[path] = file;
                    tiles.Add(tile);
                }
                return file;
            }

            var written = new Dictionary<OmsiSplineRecord, double>();
            if (affected != null)
            {
                foreach (var pair in affected)
                {
                    var tile = pair.Key;
                    var spline = pair.Value;
                    if (!spline.ChainOffset.HasValue)
                        continue;
                    var now = layout.ChainStartOf(tile, spline);
                    if (before.Splines.TryGetValue(spline.Id, out var was) && Math.Abs(was - now) < 1e-4 || Math.Abs(spline.ChainOffset.Value - now) < 1e-4)
                        continue;
                    foreach (var view in OmsiTileRecords.Of<OmsiSplineView>(Edit(tile)))
                        if (view.Id == spline.Id)
                            view.ChainOffset = now;
                    written[spline] = now;
                }
            }
            else
            {
                foreach (var tile in summary.Tiles)
                    foreach (var spline in tile.Splines)
                    {
                        if (!spline.ChainOffset.HasValue)
                            continue;
                        var now = layout.ChainStartOf(tile, spline);
                        if (before.Splines.TryGetValue(spline.Id, out var was) && Math.Abs(was - now) < 1e-4 || Math.Abs(spline.ChainOffset.Value - now) < 1e-4)
                            continue;
                        foreach (var view in OmsiTileRecords.Of<OmsiSplineView>(Edit(tile)))
                            if (view.Id == spline.Id)
                                view.ChainOffset = now;
                        written[spline] = now;
                    }
            }

            IEnumerable<OmsiTileSummary> rowTiles = affectedTiles != null ? (IEnumerable<OmsiTileSummary>)affectedTiles : summary.Tiles;
            foreach (var tile in rowTiles)
                foreach (var row in tile.SplineAttachments)
                {
                    if (row.SplineIndex < 0 || row.SplineIndex >= tile.Splines.Count || !before.Rows.TryGetValue(RowKey(tile, row), out var was))
                        continue;
                    var anchor = tile.Splines[row.SplineIndex];
                    var now = written.TryGetValue(anchor, out var offset) ? offset : layout.ChainOffsetOf(tile, anchor);
                    if (Math.Abs(now - was) < 1e-4)
                        continue;
                    foreach (var view in OmsiTileRecords.Of<OmsiSplineAttachmentView>(Edit(tile)))
                        if (view.Id == row.Id && view.IsRepeater == row.IsRepeater && view.SplineIndex == row.SplineIndex)
                            view.StartDistance += now - was;
                }

            if (edited.Count == 0)
                return;
            // All or nothing, and the step's files learn of it only once written, so on a failure they still say what the files hold.
            var states = new List<OmsiObjectChange.FileState>();
            foreach (var pair in edited)
                states.Add(new OmsiObjectChange.FileState { RelativePath = pair.Key, Before = workspace.ReadAllBytes(pair.Key), After = pair.Value.ToBytes() });
            ApplyFiles(states, false);
            foreach (var applied in states)
            {
                var state = change.Files.Find(file => string.Equals(file.RelativePath, applied.RelativePath, StringComparison.OrdinalIgnoreCase));
                if (state != null)
                    state.After = applied.After;
                else
                    change.Files.Add(applied);
            }
            foreach (var tile in tiles)
                if (!change.Tiles.Contains(tile))
                    change.Tiles.Add(tile);
            RefreshSplines(summary, change);
        }

        /// <summary>Reads the splines and rows along them of the changed tiles again from the workspace.</summary>
        private void RefreshSplines(OmsiMapSummary summary, OmsiSplineChange change)
        {
            var workspace = RequireWorkspace();
            foreach (var tile in change.Tiles)
            {
                var fresh = OmsiMapReader.ReadAddedElements(workspace, OmsiRelativePath.Normalize(tile.FileName), tile);
                if (summary != null)
                {
                    summary.SplineCount += fresh.Splines.Count - tile.Splines.Count;
                    summary.AttachmentCount += fresh.SplineAttachments.Count - tile.SplineAttachments.Count;
                }
                tile.AttachmentCount += fresh.SplineAttachments.Count - tile.SplineAttachments.Count;
                tile.Splines.Clear();
                tile.Splines.AddRange(fresh.Splines);
                tile.SplineAttachments.Clear();
                tile.SplineAttachments.AddRange(fresh.SplineAttachments);
                tile.SplineCount = tile.Splines.Count;
            }
        }

        /// <summary>
        /// Writes the files of a road step all or none, as every other step does (<see cref="ApplyFiles"/>): refused with
        /// <see cref="OmsiStepRefusedException"/> before anything is written when a file is no longer as the step left it, a missing or
        /// deleted file included; a failed write puts back what was written, and <see cref="OmsiRollBackFailedException"/> says when that failed too.
        /// </summary>
        private void WriteFiles(List<OmsiObjectChange.FileState> files, bool undo)
        {
            ApplyFiles(files, undo);
        }

        /// <summary>Tile files and global.cfg read once for an edit, with their bytes before it.</summary>
        private sealed class EditedFiles
        {
            private readonly OmsiMapWorkspace workspace;
            private readonly Dictionary<string, OmsiRecordFile> files = new Dictionary<string, OmsiRecordFile>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, byte[]> before = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            private readonly List<string> order = new List<string>();

            public EditedFiles(OmsiMapWorkspace workspace)
            {
                this.workspace = workspace;
            }

            public OmsiRecordFile Tile(string fileName)
            {
                return Get(OmsiRelativePath.Normalize(fileName), OmsiTileRecordLayouts.Instance);
            }

            public OmsiRecordFile Config(string fileName)
            {
                return Get(fileName, OmsiGlobalConfigLayouts.Instance);
            }

            private OmsiRecordFile Get(string relativePath, IOmsiRecordLayouts layouts)
            {
                if (files.TryGetValue(relativePath, out var file))
                    return file;
                var bytes = workspace.ReadAllBytes(relativePath);
                file = OmsiRecordFile.Parse(bytes, layouts);
                files.Add(relativePath, file);
                before.Add(relativePath, bytes);
                order.Add(relativePath);
                return file;
            }

            /// <summary>Every file whose bytes the edit changed, before and after.</summary>
            public void Collect(List<OmsiObjectChange.FileState> states)
            {
                foreach (var path in order)
                {
                    var after = files[path].ToBytes();
                    if (!SameBytes(before[path], after))
                        states.Add(new OmsiObjectChange.FileState { RelativePath = path, Before = before[path], After = after });
                }
            }
        }
    }
}
