using System;
using System.Collections.Generic;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>What inserting a road piece did, step by step in order, for one undo step; or what stopped it.</summary>
    public sealed class OmsiRoadPieceInsertionResult
    {
        internal OmsiRoadPieceInsertionResult()
        {
        }

        /// <summary>Each an <see cref="OmsiSplineChange"/> or an <see cref="OmsiObjectChange"/>; undo them in reverse order, as one step.</summary>
        public IReadOnlyList<object> Steps { get; internal set; } = new object[0];

        /// <summary>The placed piece, or null when nothing changed.</summary>
        public OmsiObjectRecord Piece { get; internal set; }

        /// <summary>The piece's object file, relative to the installation; null when it was not written.</summary>
        public string AssetPath { get; internal set; }

        /// <summary>The side road built from the port, or null.</summary>
        public OmsiSplineChange SideRoad { get; internal set; }

        /// <summary>References that stop cutting the main road, such as objects on it or timetables naming it.</summary>
        public IReadOnlyList<OmsiReference> Blockers { get; internal set; } = new OmsiReference[0];

        /// <summary>Why the piece was refused, such as a chrono variant or a height difference; null otherwise.</summary>
        public string Problem { get; internal set; }

        public List<string> Warnings { get; } = new List<string>();

        /// <summary>
        /// Objects of rows along the main road (trees, lamps) that went with the insertion (ADR 106, M1.8b): those within the piece, and those
        /// after it that no row could carry on (a row running against the road, or one that no longer reaches them on the road after the piece).
        /// For the status line.
        /// </summary>
        public int DroppedRowObjects { get; internal set; }

        /// <summary>Objects of rows after the piece that a new row on the road after it lays at their old place.</summary>
        public int MovedRowObjects { get; internal set; }

        public bool Succeeded => Piece != null;
    }

    /// <summary>What deleting a road piece and closing its main road did (ADR 106, M1.8b, point 3), or what stopped it (nothing changed then).</summary>
    public sealed class OmsiRoadPieceDeletionResult
    {
        internal OmsiRoadPieceDeletionResult()
        {
        }

        /// <summary>The deletion of the object, then the spline closing the main road; undo them in reverse order, as one step.</summary>
        public IReadOnlyList<object> Steps { get; internal set; } = new object[0];

        /// <summary>The spline that closes the main road where the piece was, or null when nothing changed.</summary>
        public OmsiSplineChange Replacement { get; internal set; }

        /// <summary>What still needs the piece, such as a timetable trip on one of its paths; nothing changed then.</summary>
        public IReadOnlyList<OmsiReference> Blockers { get; internal set; } = new OmsiReference[0];

        /// <summary>Why the piece was not deleted this way, such as a chrono variant or an object that is no road piece; null otherwise.</summary>
        public string Problem { get; internal set; }

        /// <summary>Such as an end of the main road that was no longer there to join.</summary>
        public List<string> Warnings { get; } = new List<string>();

        public bool Succeeded => Replacement != null;
    }

    /// <summary>What making a placed road piece again did, or what stopped it (nothing changed then).</summary>
    public sealed class OmsiRoadPieceRebuildResult
    {
        internal OmsiRoadPieceRebuildResult()
        {
        }

        /// <summary>The one step that gives the piece its new object file and renumbers rules, tracks and station links; null when stopped.</summary>
        public OmsiObjectChange Change { get; internal set; }

        public string AssetPath { get; internal set; }

        /// <summary>What was written for the piece made again (its .sco's bytes, how long each part took); null when stopped before.</summary>
        public OmsiGeneratedObjectWrite Written { get; internal set; }

        /// <summary>Why nothing changed: rules, tracks or station links on paths the piece no longer has, or a chrono variant.</summary>
        public List<string> Blockers { get; } = new List<string>();

        /// <summary>Rules removed with their paths, and similar notes.</summary>
        public List<string> Warnings { get; } = new List<string>();

        public bool Succeeded => Change != null;
    }

    public sealed partial class OmsiMapSession
    {
        /// <summary>
        /// Inserts a planned road piece (ADR 106, M1 step 7) as one undo step: cuts the main spline exactly at both ends of the piece, with no
        /// short leads, since the piece's ends lie on the cuts with the road's position, heading, height, gradient and cant; keeps the chain
        /// offset of the road after the piece, so its texture runs on; places the object at the end of its tile; and builds the side road from
        /// the port, leaving with its heading, height and gradient, to the end <paramref name="sideRoad"/> asks for. Every check, the side
        /// road's plan included, runs before anything changes; the piece's files are written to the installation
        /// (<see cref="OmsiGeneratedObjectStore.Write"/>) only after the cut, right before placing it.
        /// Refused with <see cref="OmsiRoadPieceInsertionResult.Problem"/>, and nothing changes, when the plan has a problem (such as a height
        /// difference from 3 m on), the side road cannot be planned, a chrono variant is edited, or the main spline comes from a chrono variant
        /// or is named by a chrono change. Timetables and other references naming the part to cut are returned as blockers. When a step
        /// fails, the steps before it are taken back, a piece folder written for it is removed, and the failure is thrown.
        /// M1.8b: the piece may reach across joints into the splines that run on seamlessly (<see cref="OmsiRoadPieceInsertionPlan.Segments"/>);
        /// rows along the road no longer block: objects before the piece stay, those within it go, those after it move to a new row on the road
        /// after the piece at their old place (<see cref="OmsiRoadPieceInsertionResult.DroppedRowObjects"/>, <see cref="OmsiRoadPieceInsertionResult.MovedRowObjects"/>).
        /// </summary>
        /// <param name="sideRoad">The side road's end, height mode and shape; a copy starts at the port, the request itself is not changed.</param>
        /// <param name="sideEndJoin">A free spline end the side road runs into, or null.</param>
        public OmsiRoadPieceInsertionResult InsertRoadPiece(OmsiMapSummary summary, OmsiRoadPieceInsertionPlan plan, string projectName, OmsiRoadRequest sideRoad,
            OmsiSplineEnd sideEndJoin = null, bool sideAlignsTerrain = false, IOmsiTerrainHeights terrain = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));
            if (sideRoad == null)
                throw new ArgumentNullException(nameof(sideRoad));
            RequireWorkspace();
            var result = new OmsiRoadPieceInsertionResult();
            result.Warnings.AddRange(plan.Warnings);
            if (!plan.CanInsert)
            {
                result.Problem = plan.Problem ?? "The road piece could not be built: " + string.Join(" ", plan.Model?.Errors ?? new List<string>());
                return result;
            }
            if (EditedVariant != null)
            {
                result.Problem = "Junctions are not made in a chrono variant: the road is built without one.";
                return result;
            }
            // Every spline the piece is planned across must still be as planned.
            var planned = plan.Segments != null && plan.Segments.Count > 0 ? plan.Segments : new[] { plan.Spline };
            OmsiSplineRecord spline = null;
            OmsiTileSummary tile = null;
            var current = new List<OmsiSplineRecord>();
            foreach (var segment in planned)
            {
                var found = Find(summary, segment.Id, out var foundTile);
                if (found == null)
                {
                    result.Problem = "Spline " + Int(segment.Id) + " is no longer in the map; plan the junction again.";
                    return result;
                }
                if (OriginOf(found) != null)
                {
                    result.Problem = "Road " + Int(found.Id) + " comes from a chrono variant; no junction is made on it.";
                    return result;
                }
                if (!SameGeometry(found, segment))
                {
                    result.Problem = "Spline " + Int(found.Id) + " changed since the junction was planned; plan it again.";
                    return result;
                }
                if (spline == null)
                {
                    spline = found;
                    tile = foundTile;
                }
                current.Add(found);
            }

            // Checked before anything is written: what names the splines (besides their neighbours and the rows along them) stops the cut.
            var blockers = new List<OmsiReference>();
            var references = BuildReferenceIndex();
            foreach (var segment in current)
            {
                foreach (var reference in references.To(segment.Id))
                {
                    if (reference.Kind == SplineNeighbourReference || IsRowReference(reference.Kind))
                        continue;
                    if (reference.Kind.IndexOf("chrono", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        result.Problem = "Road " + Int(segment.Id) + " is named by a chrono change (" + reference + "); no junction is made on it.";
                        return result;
                    }
                    blockers.Add(reference);
                }
            }
            if (blockers.Count > 0)
            {
                result.Blockers = blockers;
                return result;
            }
            if (current.Exists(segment => segment.AlignsTerrain && !ShapesTerrain(segment)))
            {
                result.Problem = "Roads of the original map with terrain alignment cannot be cut yet: their terrain would change.";
                return result;
            }
            var installation = InstallationRoot();
            if (installation == null)
            {
                result.Problem = "The OMSI installation that holds the map was not found; the piece cannot be written.";
                return result;
            }

            var chain = OmsiSplineChain.Around(summary, tile, spline, plan.CutEnd + 10.0);
            for (var index = 0; index < current.Count; index++)
            {
                var link = chain.Segments.Find(segment => ReferenceEquals(segment.Spline, current[index]));
                var expectedStart = index == 0 ? 0.0 : chain.Segments.Find(segment => ReferenceEquals(segment.Spline, current[index - 1]))?.End;
                if (link == null || link.Reversed || !expectedStart.HasValue || Math.Abs(link.Start - expectedStart.Value) > 1e-6)
                {
                    result.Problem = "The splines of road " + Int(spline.Id) + " are no longer joined as planned; plan the junction again.";
                    return result;
                }
            }
            // The road after the piece keeps the chain offset it had at the cut: that of the spline holding the cut plus the way into it.
            var holding = chain.At(plan.CutEnd);
            var expectedChain = holding.Spline.ChainOffset.HasValue ? holding.Spline.ChainOffset.Value + plan.CutEnd - holding.Start : (double?)null;
            chain.FrameAt(plan.CutEnd, out var cutEnd, out _, out _);
            // Rows along the road: those before the piece end there, those within it go, those after it move onto the road after it.
            var rows = PlanRowCut(summary, OmsiSplineChain.Around(summary, tile, spline, plan.CutEnd + RowReachMeters), plan.CutStart, plan.CutEnd);
            var rowBlockers = RowCutBlockers(rows, references);
            if (rowBlockers.Count > 0)
            {
                result.Blockers = rowBlockers;
                return result;
            }
            // The side road starts at the port, known from the plan, so it is planned before anything changes; the caller's request stays as it was.
            var request = sideRoad.Copy();
            request.StartX = plan.PortPosition.X;
            request.StartY = plan.PortPosition.Y;
            request.StartHeadingDegrees = plan.PortHeadingDegrees;
            request.StartHeight = plan.PortHeight;
            request.StartGradientPercent = plan.PortGradientPercent;
            var road = OmsiRoadPlanner.Plan(request, terrain);
            if (road.HasErrors || road.Pieces.Count == 0)
            {
                result.Problem = "The side road cannot be built from the junction: " + string.Join(" ", road.Issues.ConvertAll(issue => issue.Message));
                return result;
            }

            var steps = new List<object>();
            string assetPath = null;
            try
            {
                ApplyRowCut(summary, rows, steps);
                var cut = CutOut(summary, chain, plan.CutStart, plan.CutEnd, steps, true);
                if (cut != null)
                {
                    Revert(summary, steps);
                    result.Blockers = cut;
                    return result;
                }
                KeepChainAfterPiece(summary, cutEnd, expectedChain, steps);
                var notLaid = PlaceMovedRows(summary, rows, cutEnd, plan.CutEnd, steps);
                result.DroppedRowObjects = rows.Dropped + notLaid;
                foreach (var edit in rows.Edits)
                    result.MovedRowObjects += edit.MoveCount;
                result.MovedRowObjects -= notLaid;
                assetPath = OmsiGeneratedObjectStore.Write(installation, projectName, "Road piece " + Int(spline.Id), plan.Model.Generated);
                var placed = PlaceObject(summary, plan.ObjectTile, assetPath, plan.LocalX, plan.LocalY, plan.Height, plan.HeadingDegrees);
                steps.Add(placed);
                var side = CreateRoad(summary, road, plan.SideProfilePath, null, sideEndJoin, sideAlignsTerrain);
                steps.Add(side);
                foreach (var issue in road.Issues)
                    result.Warnings.Add(issue.Message);
                result.SideRoad = side;
                result.Steps = steps;
                result.Piece = placed.Record;
                result.AssetPath = assetPath;
                return result;
            }
            catch (Exception failure)
            {
                // The failure is thrown as it was; when taking back the steps before it fails too, both are reported together.
                RollBackAfter(failure, () =>
                {
                    Revert(summary, steps);
                    OmsiGeneratedObjectStore.Remove(installation, assetPath);
                });
                throw;
            }
        }

        /// <summary>
        /// Gives the road starting at the piece's end the chain offset it had there before the cut (the chain before plus the cut's distance),
        /// so its texture runs on from the piece's; rows along it move back by as much, so their objects stay. Null when nothing changes.
        /// </summary>
        private void KeepChainAfterPiece(OmsiMapSummary summary, OmsiMapPoint cutEnd, double? expected, List<object> steps)
        {
            if (!expected.HasValue)
                return;
            var start = OmsiSplineEnd.FindFree(summary, cutEnd.X, cutEnd.Y, 0.05);
            if (start == null || start.AtEnd || !start.Spline.ChainOffset.HasValue)
                return;
            var spline = start.Spline;
            var tile = start.Tile;
            var shift = expected.Value - spline.ChainOffset.Value;
            if (Math.Abs(shift) < 1e-4)
                return;
            var workspace = RequireWorkspace();
            var path = OmsiRelativePath.Normalize(tile.FileName);
            var before = workspace.ReadAllBytes(path);
            var file = OmsiRecordFile.Parse(before, OmsiTileRecordLayouts.Instance);
            var index = tile.Splines.IndexOf(spline);
            foreach (var view in OmsiTileRecords.Of<OmsiSplineView>(file))
                if (view.Id == spline.Id)
                    view.ChainOffset = expected.Value;
            foreach (var view in OmsiTileRecords.Of<OmsiSplineAttachmentView>(file))
                if (view.SplineIndex == index)
                    view.StartDistance += shift;
            var change = new OmsiSplineChange(OmsiSplineChangeKind.ChainOffsets);
            change.Files.Add(new OmsiObjectChange.FileState { RelativePath = path, Before = before, After = file.ToBytes() });
            change.Tiles.Add(tile);
            change.SplineIds.Add(spline.Id);
            WriteFiles(change.Files, false);
            // Added before the summary is brought up to date, so a failure there still takes the written file back.
            steps.Add(change);
            RefreshSplines(summary, change);
        }

        /// <summary>How far along the road rows are looked for that may reach the piece.</summary>
        private const double RowReachMeters = 1000.0;

        /// <summary>The timetable references that use a path of an object: a trip's track, a station link's path, a trip's stop.</summary>
        private static bool IsTimetablePathReference(string kind)
        {
            return kind == "track entry" || kind == "station link path" || kind == "trip stop";
        }

        /// <summary>
        /// Deletes a road piece and closes its main road again (ADR 106, M1.8b, point 3), as one undo step: the object goes as
        /// <see cref="DeleteObject"/> deletes it, and a new spline of the main road's profile takes its place, with the position, curve, heights,
        /// gradients, cant, skew, mirror and chain offset the piece's definition keeps of the road it was cut from, joined to the free road ends
        /// at the piece's start and end and appended to the end of its tile. The side road keeps its open end at the port. Every check runs
        /// before anything changes: a trip, station link or stop of a timetable on one of the piece's paths is a blocker, as is anything else
        /// that stops deleting the object. Refused with <see cref="OmsiRoadPieceDeletionResult.Problem"/> in a chrono variant, or when the
        /// object is no road piece or cannot be read; the caller can then delete it as an object.
        /// </summary>
        /// <param name="readFile">Reads a file by its path relative to the installation (the piece's .sco, the profiles); null when it is missing.</param>
        public OmsiRoadPieceDeletionResult DeleteRoadPiece(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, Func<string, byte[]> readFile)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (piece == null)
                throw new ArgumentNullException(nameof(piece));
            if (readFile == null)
                throw new ArgumentNullException(nameof(readFile));
            var workspace = RequireWorkspace();
            var result = new OmsiRoadPieceDeletionResult();
            if (EditedVariant != null)
            {
                result.Problem = "In a chrono variant the road is not closed again; the piece is deleted as an object.";
                return result;
            }
            var definition = OmsiRoadPieceEditing.Read(readFile(piece.AssetPath));
            if (definition == null)
            {
                result.Problem = "Object " + Int(piece.Id) + " is no road piece of OMSI MapWorks, or its file cannot be read.";
                return result;
            }
            var model = OmsiRoadPieceEditing.BuildStored(definition, readFile);
            if (model == null || !model.IsBuilt)
            {
                result.Problem = "The road of piece " + Int(piece.Id) + " cannot be told: " +
                                 (model == null ? "a profile is missing or the piece was made by a newer version." : string.Join(" ", model.Errors));
                return result;
            }

            // Timetables on the piece's paths stop it before anything is written.
            var references = BuildReferenceIndex();
            var blockers = new List<OmsiReference>();
            foreach (var reference in references.To(piece.Id))
                if (IsTimetablePathReference(reference.Kind))
                    blockers.Add(reference);
            if (blockers.Count > 0)
            {
                result.Blockers = blockers;
                return result;
            }

            // The road the piece was cut from, where the piece stands now: its frame maps the definition's road (from the piece's start, heading
            // north from the tile origin) onto the object's place and heading.
            var size = summary.TileSizeMeters;
            var frame = model.Layout.Frame;
            var road = OmsiRoadPieceEditing.MainSpline(definition);
            var turn = piece.HeadingDegrees - frame.OriginHeadingRadians * 180.0 / Math.PI;
            var radians = turn * Math.PI / 180.0;
            double ox = -frame.OriginTileX, oy = -frame.OriginTileY;
            var startX = tile.X * size + piece.LocalX + ox * Math.Cos(radians) + oy * Math.Sin(radians);
            var startY = tile.Y * size + piece.LocalY - ox * Math.Sin(radians) + oy * Math.Cos(radians);
            var lift = piece.Height - frame.OriginHeight;
            var target = TileAt(summary, startX, startY) ?? tile;
            road.LocalX = startX - target.X * size;
            road.LocalY = startY - target.Y * size;
            road.HeadingDegrees = Normalize360(turn);
            road.Height += lift;
            road.EndHeight += lift;
            OmsiMapGeometry.GetLocalFrameAt(road, road.LengthMeters, out var endLocal, out _);
            var end = OmsiMapGeometry.TileLocalToWorld(target.X, target.Y, endLocal.X, endLocal.Y, size);
            var startJoin = OmsiSplineEnd.FindFree(summary, startX, startY, OmsiRoadPieceEdit.PortToleranceMeters);
            if (startJoin != null && !startJoin.AtEnd)
                startJoin = null;
            var endJoin = OmsiSplineEnd.FindFree(summary, end.X, end.Y, OmsiRoadPieceEdit.PortToleranceMeters);
            if (endJoin != null && endJoin.AtEnd)
                endJoin = null;
            if (startJoin == null)
                result.Warnings.Add("No free end of the main road meets the piece's start; the new road starts open there.");
            if (endJoin == null)
                result.Warnings.Add("No free end of the main road meets the piece's end; the new road ends open there.");

            var steps = new List<object>();
            try
            {
                var deleted = DeleteObject(summary, tile, piece, references);
                if (!deleted.Succeeded)
                {
                    result.Blockers = deleted.Blockers;
                    return result;
                }
                steps.Add(deleted.Change);
                var aligns = startJoin != null && ShapesTerrain(startJoin.Spline) || endJoin != null && ShapesTerrain(endJoin.Spline);
                var closing = CloseRoad(summary, target, road, startJoin, endJoin, aligns, result.Warnings);
                steps.Add(closing);
                result.Replacement = closing;
                result.Steps = steps;
                return result;
            }
            catch (Exception failure)
            {
                RollBackAfter(failure, () => Revert(summary, steps));
                throw;
            }
        }

        /// <summary>
        /// Writes <paramref name="road"/> as a new spline at the end of <paramref name="tile"/> (tile-local place, heading, length, curve, heights,
        /// gradients, cant, skew, mirror and chain offset as the record says), joined to the free ends given, and keeps chains and terrain as
        /// <see cref="CreateRoad"/> does.
        /// </summary>
        private OmsiSplineChange CloseRoad(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord road, OmsiSplineEnd startJoin, OmsiSplineEnd endJoin,
            bool alignTerrain, List<string> warnings)
        {
            var workspace = RequireWorkspace();
            var files = new EditedFiles(workspace);
            var config = files.Config(GlobalConfigFileName);
            var tileFile = files.Tile(tile.FileName);
            if (tileFile.Version >= 0 && tileFile.Version < 11)
                throw new InvalidOperationException("Splines can only be added to tiles of version 11 or later; " + tile.FileName + " has version " +
                                                    tileFile.Version + ".");
            var hasSkew = tileFile.Version < 0 || tileFile.Version >= 14;
            // A [spline_h] exists from version 14; before, a plain spline takes the gradients and reaches the end height they give.
            var asSplineH = road.IsSplineH && hasSkew;
            if (road.IsSplineH && !asSplineH)
                warnings.Add("The road is closed with a plain spline; its end height may differ by up to " +
                             OmsiNumberFormat.Format(Math.Abs(road.EndHeight - road.Height - road.LengthMeters * (road.GradientStartPercent + road.GradientEndPercent) / 200.0)) +
                             " m.");
            ids = ids ?? OmsiIdAllocator.ForMap(workspace, GlobalConfigFileName);
            var id = ids.Allocate();
            var fields = new List<string>
            {
                "0", road.AssetPath.Trim(), OmsiNumberFormat.Format(id), OmsiNumberFormat.Format(startJoin?.Spline.Id ?? 0), OmsiNumberFormat.Format(endJoin?.Spline.Id ?? 0),
                OmsiNumberFormat.Format(road.LocalX), OmsiNumberFormat.Format(road.Height), OmsiNumberFormat.Format(road.LocalY),
                OmsiNumberFormat.Format(road.HeadingDegrees), OmsiNumberFormat.Format(road.LengthMeters), OmsiNumberFormat.Format(road.RadiusMeters),
                OmsiNumberFormat.Format(road.GradientStartPercent), OmsiNumberFormat.Format(road.GradientEndPercent)
            };
            if (asSplineH)
                fields.Add(OmsiNumberFormat.Format(road.EndHeight - road.Height));
            fields.Add(OmsiNumberFormat.Format(road.CantStartPercent));
            fields.Add(OmsiNumberFormat.Format(road.CantEndPercent));
            if (hasSkew)
            {
                fields.Add(OmsiNumberFormat.Format(road.SkewStart ?? 0.0));
                fields.Add(OmsiNumberFormat.Format(road.SkewEnd ?? 0.0));
            }
            fields.Add(OmsiNumberFormat.Format(road.ChainOffset ?? 0.0));
            if (road.IsMirrored)
                fields.Add("mirror");
            tileFile.InsertRecord(tileFile.Records.Count, tileFile.CreateRecord(asSplineH ? "spline_h" : "spline", fields));
            if (alignTerrain)
                tileFile.InsertRecord(tileFile.Records.Count, tileFile.CreateRecord("spline_terrain_align_2", new[] { "1" }));

            var tiles = new List<OmsiTileSummary> { tile };
            if (startJoin != null)
                Link(files, startJoin, id, tiles);
            if (endJoin != null)
                Link(files, endJoin, id, tiles);
            ids.ApplyTo(config);

            var change = new OmsiSplineChange(OmsiSplineChangeKind.Creation);
            change.SplineIds.Add(id);
            change.Tiles.AddRange(tiles);
            files.Collect(change.Files);
            var chains = Chains(summary);
            WriteFiles(change.Files, false);
            FinishSplineStep(summary, change, () =>
            {
                RefreshSplines(summary, change);
                // The closing spline keeps the piece's chain offset and the road after it the one it has, which its texture and rows count
                // from, though the chain now runs through: both count as unchanged for the chain pass; splines further on follow it as usual.
                var layout = new OmsiSplineAttachmentLayout(summary);
                var made = Find(summary, id, out var madeTile);
                if (made != null)
                    chains.Splines[id] = layout.ChainStartOf(madeTile, made);
                if (endJoin != null)
                {
                    var rear = Find(summary, endJoin.Spline.Id, out var rearTile);
                    if (rear != null)
                        chains.Splines[rear.Id] = layout.ChainStartOf(rearTile, rear);
                }
                KeepChains(summary, change, chains);
                ReshapeTerrain(summary, change);
            });
            summary.HighestBaseTileId = Math.Max(summary.HighestBaseTileId, id);
            summary.NextIdCode = ids.NextFreeId;
            return change;
        }

        private static bool SameGeometry(OmsiSplineRecord left, OmsiSplineRecord right)
        {
            return Math.Abs(left.LengthMeters - right.LengthMeters) < 1e-6 && Math.Abs(left.LocalX - right.LocalX) < 1e-6 &&
                   Math.Abs(left.LocalY - right.LocalY) < 1e-6 && Math.Abs(left.HeadingDegrees - right.HeadingDegrees) < 1e-6 &&
                   Math.Abs(left.RadiusMeters - right.RadiusMeters) < 1e-6 && Math.Abs(left.Height - right.Height) < 1e-6 &&
                   Math.Abs(left.EndHeight - right.EndHeight) < 1e-6 &&
                   string.Equals(left.AssetPath, right.AssetPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Puts a road piece made again (<paramref name="model"/>, built from the placed piece's definition with its path keys) in place of the
        /// placed one, as one undo step, and renumbers what names its paths (ADR 106, M1 step 6): the [rule] and [kill_rule] records after it,
        /// the [track_entry]s of every track (.ttr) and the [stnlink_entry]s of StnLinks.cfg, with the new path lengths and the tile-wide path
        /// numbers of later elements. Every file is checked first; when anything names a path the piece no longer has, or the piece's paths
        /// before had no keys while it has rules, nothing is written, the object files included, and the reasons come back as blockers.
        /// </summary>
        public OmsiRoadPieceRebuildResult RebuildRoadPiece(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, OmsiRoadPieceModel model,
            string projectName)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (piece == null)
                throw new ArgumentNullException(nameof(piece));
            if (model == null)
                throw new ArgumentNullException(nameof(model));
            if (!model.IsBuilt || model.Paths == null)
                throw new ArgumentException("The piece made again was not built: " + string.Join(" ", model.Errors), nameof(model));
            RequireWorkspace();
            var result = new OmsiRoadPieceRebuildResult();
            if (EditedVariant != null)
            {
                result.Blockers.Add("Road pieces are not made again in a chrono variant.");
                return result;
            }

            // All checks first.
            var check = CheckPieceRebuild(tile, piece, model);
            result.Blockers.AddRange(check.Blockers);
            result.Warnings.AddRange(check.Warnings);
            if (result.Blockers.Count > 0)
                return result;

            var installation = InstallationRoot();
            if (installation == null)
            {
                result.Blockers.Add("The OMSI installation that holds the map was not found; the piece cannot be written.");
                return result;
            }
            var change = ApplyPieceRebuild(installation, projectName, tile, piece, model, check, out var written);
            result.AssetPath = written.AssetPath;
            result.Written = written;
            result.Change = change;
            return result;
        }

        /// <summary>What making a placed piece again needs, checked before anything is written (<see cref="CheckPieceRebuild"/>).</summary>
        private sealed class PieceRebuildCheck
        {
            public string TilePath;
            public byte[] TileBefore;
            public OmsiPathRemapResult Rules;
            public readonly List<KeyValuePair<string, OmsiPathRemapResult>> Timetables = new List<KeyValuePair<string, OmsiPathRemapResult>>();
            public readonly List<string> Blockers = new List<string>();
            public readonly List<string> Warnings = new List<string>();
        }

        /// <summary>
        /// Checks every file that names the paths of a piece to be made again with <paramref name="model"/>: the [rule] records after it, the
        /// tracks (.ttr) and StnLinks.cfg, and works out their renumbered bytes. Nothing is written.
        /// </summary>
        private PieceRebuildCheck CheckPieceRebuild(OmsiTileSummary tile, OmsiObjectRecord piece, OmsiRoadPieceModel model)
        {
            var workspace = RequireWorkspace();
            var check = new PieceRebuildCheck();
            var mapping = model.Paths.Mapping;
            var lengths = model.Paths.Lengths;
            check.TilePath = OmsiRelativePath.Normalize(tile.FileName);
            check.TileBefore = workspace.ReadAllBytes(check.TilePath);
            var tileFile = OmsiRecordFile.Parse(check.TileBefore, OmsiTileRecordLayouts.Instance);
            var view = FindObject(tileFile, piece.Id, tile.FileName);
            var config = OmsiRecordFile.Parse(workspace.ReadAllBytes(GlobalConfigFileName), OmsiGlobalConfigLayouts.Instance);
            var tileIndex = TileIndexOf(config, check.TilePath);

            check.Rules = OmsiPathKeys.RemapRules(check.TileBefore, tileFile.Records.IndexOf(view.Record), mapping);
            check.Blockers.AddRange(check.Rules.Blockers);
            check.Warnings.AddRange(check.Rules.Warnings);
            int? numberBase = null;
            var count = AssetPathCount;
            if (count != null && OmsiTilePathNumbers.Of(tileFile, count).TryGetValue(piece.Id, out var first))
                numberBase = first;
            else
                check.Warnings.Add("The tile-wide path numbers in " + check.TilePath + " cannot be told; tracks keep the numbers of later elements.");
            var files = new List<string>(workspace.EnumerateFiles(TimetableFolder, "*.ttr", false));
            var links = TimetableFolder + "\\StnLinks.cfg";
            if (workspace.FileExists(links))
                files.Add(links);
            foreach (var file in files)
            {
                if (!workspace.FileExists(file))
                    continue;
                var remapped = OmsiPathKeys.RemapTimetable(workspace.ReadAllBytes(file), file, tileIndex, piece.Id, mapping, lengths, numberBase);
                check.Blockers.AddRange(remapped.Blockers);
                check.Warnings.AddRange(remapped.Warnings);
                if (remapped.Bytes != null)
                    check.Timetables.Add(new KeyValuePair<string, OmsiPathRemapResult>(file, remapped));
            }
            return check;
        }

        /// <summary>
        /// Writes the piece made again to a new folder and gives the placed object that file, its renumbered rules and the renumbered timetables,
        /// as one step written to the workspace. When the workspace cannot be written, the new folder is removed again and the failure thrown.
        /// </summary>
        /// <param name="pose">
        /// A new place for the object in its tile in the same step (ADR 106, G2: tile-local east, north, height, heading, pitch, bank), entry
        /// points on it following; null keeps it where it stands.
        /// </param>
        private OmsiObjectChange ApplyPieceRebuild(string installation, string projectName, OmsiTileSummary tile, OmsiObjectRecord piece, OmsiRoadPieceModel model,
            PieceRebuildCheck check, out OmsiGeneratedObjectWrite written, double[] pose = null)
        {
            // The textures the piece's former folder holds unchanged are linked, not copied (ADR 106, 15 December 2026).
            written = OmsiGeneratedObjectStore.WriteObject(installation, projectName, "Road piece " + Int(piece.Id), model.Generated, piece.AssetPath);
            var assetPath = written.AssetPath;
            OmsiObjectChange change;
            try
            {
                change = ReplacePieceFiles(tile, piece, assetPath, check.Rules.Bytes ?? check.TileBefore, check.TileBefore, check.TilePath, model.Paths.Mapping,
                    check.Timetables, pose);
            }
            catch (Exception failure)
            {
                // Nothing names the new folder once the files are back as they were; when putting them back failed too, the workspace may name it.
                if (HoldsRollBackFailure(failure))
                    throw;
                try
                {
                    OmsiGeneratedObjectStore.Remove(installation, assetPath);
                }
                catch (Exception removeFailure) when (removeFailure is IOException || removeFailure is UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(failure.Message + " The folder made for the piece could not be removed: " + removeFailure.Message,
                        new AggregateException(failure, removeFailure));
                }
                throw;
            }
            piece.AssetPath = assetPath;
            SetRules(piece, change.RulesAfter);
            if (change.PoseAfter != null)
                SetPose(piece, change.PoseAfter);
            return change;
        }

        /// <summary>
        /// Gives the piece its new object file in the tile and the remapped timetables, and a new place when <paramref name="pose"/> is given
        /// (with the entry points on it following in global.cfg, as a move by values does), as one step written to the workspace.
        /// </summary>
        private OmsiObjectChange ReplacePieceFiles(OmsiTileSummary tile, OmsiObjectRecord piece, string assetPath, byte[] tileBytes, byte[] tileBefore, string tilePath,
            OmsiPathKeyMapping mapping, List<KeyValuePair<string, OmsiPathRemapResult>> timetables, double[] pose)
        {
            var workspace = RequireWorkspace();
            var after = OmsiRecordFile.Parse(tileBytes, OmsiTileRecordLayouts.Instance);
            var view = FindObject(after, piece.Id, tile.FileName);
            view.AssetPath = assetPath;
            var listIndex = tile.Objects.IndexOf(piece);
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Replacement, tile, piece, listIndex < 0 ? tile.Objects.Count : listIndex)
            {
                AssetBefore = piece.AssetPath, AssetAfter = assetPath, RulesBefore = new List<OmsiPathRule>(piece.Rules), RulesAfter = new List<OmsiPathRule>()
            };
            foreach (var rule in piece.Rules)
            {
                var index = mapping.NewIndexOf(rule.PathIndex);
                if (index >= 0)
                    change.RulesAfter.Add(new OmsiPathRule(index, rule.Name, rule.Value, rule.Extra) { Kills = rule.Kills });
            }
            byte[] configBefore = null;
            OmsiRecordFile config = null;
            if (pose != null)
            {
                double oldX = view.X, oldY = view.Y, oldZ = view.Z, oldHeading = view.HeadingDegrees;
                view.X = pose[0];
                view.Y = pose[1];
                view.Z = pose[2];
                view.HeadingDegrees = pose[3];
                view.PitchDegrees = pose[4];
                view.BankDegrees = pose[5];
                change.PoseBefore = new[] { piece.LocalX, piece.LocalY, piece.Height, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees };
                change.PoseAfter = new[] { AsWritten(pose[0]), AsWritten(pose[1]), AsWritten(pose[2]), AsWritten(pose[3]), AsWritten(pose[4]), AsWritten(pose[5]) };
                // Entry points on the object follow it, as when it is moved by values (UpdateObjects).
                configBefore = workspace.ReadAllBytes(GlobalConfigFileName);
                config = OmsiRecordFile.Parse(configBefore, OmsiGlobalConfigLayouts.Instance);
                var followed = config.Records.Exists(record => string.Equals(record.Name, "entrypoints", StringComparison.OrdinalIgnoreCase)) &&
                               OmsiTileEditing.FollowEntryPoints(after, view, TileIndexOf(config, tilePath), config, oldX, oldY, oldZ, oldHeading) > 0;
                if (!followed)
                    config = null;
            }
            AddFile(change, tilePath, tileBefore, after.ToBytes());
            foreach (var pair in timetables)
                AddFile(change, pair.Key, workspace.ReadAllBytes(pair.Key), pair.Value.Bytes);
            if (config != null)
                AddFile(change, GlobalConfigFileName, configBefore, config.ToBytes());
            WriteFiles(change, false);
            return change;
        }
    }
}
