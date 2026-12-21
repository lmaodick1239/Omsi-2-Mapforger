using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OmsiMapEditor.OMSI
{
    /// <summary>A [splinehelper] of a road piece in the object's frame: x right, height, y forward, outward heading in degrees.</summary>
    public sealed class OmsiRoadPieceConnection
    {
        public string ProfilePath { get; internal set; }
        public double X { get; internal set; }
        public double Height { get; internal set; }
        public double Y { get; internal set; }
        public double HeadingDegrees { get; internal set; }
    }

    /// <summary>What <see cref="OmsiRoadPieceGenerator"/> made: the layout, the meshes in the object's frame and the object's files.</summary>
    public sealed class OmsiRoadPieceModel
    {
        public OmsiRoadPieceLayout Layout { get; internal set; }

        /// <summary>The marking frame of the piece as built, made once by <see cref="OmsiRoadPieceMarkingFrame.Shared"/>; the frame takes everything from the model once.</summary>
        internal OmsiRoadPieceMarkingFrame MarkingFrame { get; set; }

        /// <summary>The main road's section the piece draws, as a spline from s0 to s1 with the chain offset at s0.</summary>
        public OmsiSplineRecord MainSection { get; internal set; }

        /// <summary>Meshes in the object's frame (x right, height over the origin, y forward from the mouth point), one per texture.</summary>
        public List<OmsiGeneratedMesh> Meshes { get; } = new List<OmsiGeneratedMesh>();

        /// <summary>Connection points: the piece's start, its end and the port of the mouth, in this order.</summary>
        public List<OmsiRoadPieceConnection> Connections { get; } = new List<OmsiRoadPieceConnection>();

        /// <summary>The piece's paths with their keys and where the paths of the piece before went (M1 step 6).</summary>
        public OmsiRoadPiecePaths Paths { get; internal set; }

        /// <summary>The definition as written into the .sco: the one given, with the path keys in their new order.</summary>
        public OmsiRoadPieceDefinition Definition { get; internal set; }

        /// <summary>The mouth's carriageway as laid out: triangles of piece-local plan points (x0, y0, x1, y1, x2, y2), counter-clockwise.</summary>
        public List<double[]> MouthTriangles { get; } = new List<double[]>();

        /// <summary>The .sco text, the .x model and the textures to copy; null when the piece cannot be built.</summary>
        public OmsiGeneratedObject Generated { get; internal set; }

        public List<string> Warnings { get; } = new List<string>();

        /// <summary>
        /// Findings about the markings that are not warnings to the user: how many of their places got the carriageway's computed height
        /// because no surface of the piece is built under them below a kerb's top
        /// (<see cref="OmsiRoadPieceMarkingFrame.ComputedHeightPlaces"/>). Expected beyond the carriageway's edge; within it they point
        /// to a gap in the piece's surfaces.
        /// </summary>
        public List<string> MarkingFindings { get; } = new List<string>();

        public List<string> Errors { get; } = new List<string>();
        public bool IsBuilt => Errors.Count == 0 && Generated != null;

        /// <summary>The main and the side profile as their splines show them (mirrored as they say); the main one classified with the user's kinds.</summary>
        internal OmsiSplineProfile MainShown { get; set; }

        internal OmsiSplineProfile SideShown { get; set; }
        internal OmsiCrossSectionLayers MainLayers { get; set; }

        /// <summary>The mouth the piece was built with.</summary>
        internal OmsiRoadPieceMouth Mouth { get; set; }

        /// <summary>
        /// The main carriageway's texture as the mouth read it, by its index in <see cref="MainShown"/>, and which of its columns carry a
        /// marking (<see cref="OmsiMarkingFreeRange.MarkedColumns(string, byte[])"/>); -1 and null when the texture was not read. Lets
        /// <see cref="OmsiRoadPieceMarkings"/> tell an edge line painted into the texture without reading it again.
        /// </summary>
        internal int CarriagewayTexture { get; set; } = -1;

        internal bool[] CarriagewayMarks { get; set; }
    }

    /// <summary>
    /// Makes the object of a road piece with one mouth (ADR 106, M1 step 5) from its layout (<see cref="OmsiRoadPieceLayout"/>):
    /// the main road's section exactly as the spline draws it from s0 to s1 (all strips and textures, texture coordinates continuing
    /// the chain), with the layers on the mouth's side cut to the layout's shapes; the mouth's carriageway; the side road's arm in its
    /// cross-section up to the port; kerb faces and closed ends where heights differ; connection points at both ends and at the port;
    /// the piece's definition as free text in the .sco; its AI paths (<see cref="OmsiRoadPiecePaths"/>, step 6) in the order of their stable keys.
    /// Nothing is written to disk here; <see cref="OmsiGeneratedObjectStore.Write"/> does.
    /// </summary>
    public static class OmsiRoadPieceGenerator
    {
        /// <summary>The longest triangle edge of a surface the generator lays out itself, so it follows gradient and cant.</summary>
        public const double MaximumEdge = 2.0;

        /// <summary>Outline points closer than this to their neighbour are dropped before a surface is laid out.</summary>
        private const double MergeDistance = 0.01;

        /// <summary>How close a raised edge must lie to a kerb line to take the kerb's face instead of a face of its own.</summary>
        private const double KerbReach = 0.05;

        /// <summary>A layer this much above the carriageway stands on a kerb.</summary>
        private const double RaisedRise = OmsiCrossSectionLayers.KerbRise;

        /// <summary>
        /// How far the piece's surfaces reach past each of its ends and past the port, under the adjoining spline, so the two meshes overlap
        /// instead of meeting edge to edge (a raster crack shows between them otherwise). Connection points and paths stay at the ends.
        /// </summary>
        public const double EndOverlap = 0.015;

        /// <summary>How far the overlap sinks towards its far edge, so it lies under the adjoining spline instead of fighting it for depth.</summary>
        public const double EndOverlapDrop = 0.001;

        /// <summary>
        /// Classifies both profiles as the splines show them (main mirrored with its spline, side as the mouth says, with the
        /// user's kinds of the definition) and builds the piece.
        /// </summary>
        public static OmsiRoadPieceModel Build(OmsiRoadPieceDefinition definition, byte[] mainSli, byte[] sideSli, OmsiSplineRecord mainSpline,
            OmsiSplineRecord sideSpline = null, string friendlyName = null, ICollection<string> connections = null, Func<string, byte[]> readTexture = null,
            uint? wearSeed = null)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            if (mainSli == null)
                throw new ArgumentNullException(nameof(mainSli));
            if (sideSli == null)
                throw new ArgumentNullException(nameof(sideSli));
            if (mainSpline == null)
                throw new ArgumentNullException(nameof(mainSpline));
            if (definition.Mouths.Count == 0)
                throw new ArgumentException("The piece has no mouth.", nameof(definition));
            var mouth = definition.Mouths[0];
            var mainProfile = OmsiSplineProfile.Parse(mainSli, definition.ProfilePath ?? string.Empty);
            var sideProfile = OmsiSplineProfile.Parse(sideSli, mouth.ProfilePath ?? string.Empty);
            var mainLayers = OmsiCrossSectionLayers.Classify(mainProfile, OmsiRoadTypeStore.Read(mainSli), mainSpline.IsMirrored, definition.MainKinds);
            var sideLayers = OmsiCrossSectionLayers.Classify(sideProfile, OmsiRoadTypeStore.Read(sideSli), mouth.Mirrored, definition.SideKinds);
            return Build(definition, mainProfile, mainLayers, sideProfile, sideLayers, mainSpline, sideSpline, friendlyName, connections, readTexture, wearSeed);
        }

        /// <summary>
        /// Builds the piece. <paramref name="mainLayers"/> and <paramref name="sideLayers"/> are the profiles classified as the splines show
        /// them; <paramref name="connections"/> picks the turns between main and side road by lane connection key (<see cref="OmsiRoadPiecePaths.Build"/>),
        /// null makes all of them. The path keys of <paramref name="definition"/> are the order of the piece before; the model's
        /// <see cref="OmsiRoadPieceModel.Paths"/> says where its paths went. <paramref name="readTexture"/> reads a
        /// texture by its path relative to the installation (null when missing); with it the mouth repeats only the marking-free part of
        /// the carriageway's texture (<see cref="OmsiMarkingFreeRange"/>), without it the mouth lays the texture as the lanes do.
        /// </summary>
        public static OmsiRoadPieceModel Build(OmsiRoadPieceDefinition definition, OmsiSplineProfile mainProfile, OmsiCrossSectionLayers mainLayers,
            OmsiSplineProfile sideProfile, OmsiCrossSectionLayers sideLayers, OmsiSplineRecord mainSpline, OmsiSplineRecord sideSpline = null,
            string friendlyName = null, ICollection<string> connections = null, Func<string, byte[]> readTexture = null, uint? wearSeed = null)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            if (mainProfile == null)
                throw new ArgumentNullException(nameof(mainProfile));
            if (mainLayers == null)
                throw new ArgumentNullException(nameof(mainLayers));
            if (sideProfile == null)
                throw new ArgumentNullException(nameof(sideProfile));
            if (sideLayers == null)
                throw new ArgumentNullException(nameof(sideLayers));
            if (mainSpline == null)
                throw new ArgumentNullException(nameof(mainSpline));
            var model = new OmsiRoadPieceModel();
            if (definition.IsReadOnly)
            {
                model.Errors.Add("The piece was made by a newer version of OMSI MapWorks; it is not made again.");
                return model;
            }
            if (mainLayers.Mirrored != mainSpline.IsMirrored)
                model.Errors.Add("The main road's layers were classified " + (mainLayers.Mirrored ? "mirrored" : "unmirrored") + ", its spline is " +
                                 (mainSpline.IsMirrored ? "mirrored" : "not mirrored") + ".");
            if (definition.Mouths.Count > 0 && sideLayers.Mirrored != definition.Mouths[0].Mirrored)
                model.Errors.Add("The side road's layers were classified " + (sideLayers.Mirrored ? "mirrored" : "unmirrored") + ", the mouth says otherwise.");
            if (model.Errors.Count > 0)
                return model;
            var layout = LayOut(definition, mainProfile, mainLayers, sideProfile, sideLayers, mainSpline, sideSpline, out var mainShown);
            model.Layout = layout;
            model.MainShown = mainShown;
            model.SideShown = definition.Mouths.Count > 0 && definition.Mouths[0].Mirrored ? sideProfile.Mirrored() : sideProfile;
            model.MainLayers = mainLayers;
            model.Mouth = definition.Mouths.Count > 0 ? definition.Mouths[0] : null;
            model.Warnings.AddRange(layout.Warnings);
            model.Errors.AddRange(layout.Errors);
            if (!layout.IsBuilt)
                return model;
            var builder = new Builder(model, definition, mainProfile, mainLayers, sideProfile, sideLayers, mainSpline, sideSpline, readTexture);
            builder.Run();
            if (model.Errors.Count > 0)
                return model;
            // The markings lie on the surfaces just built; a piece without them is written as before, byte for byte.
            var markings = definition.Markings;
            if (markings.Lines.Count > 0 || markings.Areas.Count > 0 || markings.Arrows.Count > 0)
            {
                var markingFrame = new OmsiRoadPieceMarkingFrame(model);
                // The anchors on the carriageway's edges take the computed height; only the markings' own places are counted.
                markingFrame.ForgetComputedHeights();
                // They wear after the piece's seed (OmsiMarkingWear.SeedOf), the same each time the piece is made again.
                builder.AddMarkings(markingFrame, markings, wearSeed ?? OmsiMarkingWear.SeedOf(definition));
                if (markingFrame.ComputedHeightPlaces > 0)
                    model.MarkingFindings.Add(markingFrame.ComputedHeightPlaces.ToString(CultureInfo.InvariantCulture) +
                                              " places of the markings have no surface built under them below a kerb's top; they lie on the carriageway's computed height.");
            }
            var paths = OmsiRoadPiecePaths.Build(layout, definition, mainProfile, mainLayers, sideProfile, sideLayers, connections);
            model.Paths = paths;
            model.Warnings.AddRange(paths.Warnings);
            // The definition given stays as it is; the one written carries the new order of the path keys.
            var written = OmsiRoadPieceDefinition.Parse(definition.Write());
            written.PathKeys.Clear();
            written.PathKeys.AddRange(paths.Keys);
            model.Definition = written;
            model.Generated = builder.Write(friendlyName, written, paths.Paths);
            return model;
        }

        /// <summary>
        /// Only the layout of a piece (outline, corners, arm and port), exactly as <see cref="Build(OmsiRoadPieceDefinition, byte[], byte[], OmsiSplineRecord, OmsiSplineRecord, string, ICollection{string}, Func{string, byte[]}, uint?)"/>
        /// lays it out before it builds any mesh: for a preview while a handle is dragged (ADR 106, G1), where a full build is too slow.
        /// A read-only definition gets an error, as the full build gives it.
        /// </summary>
        public static OmsiRoadPieceLayout LayOut(OmsiRoadPieceDefinition definition, byte[] mainSli, byte[] sideSli, OmsiSplineRecord mainSpline,
            OmsiSplineRecord sideSpline = null)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            if (mainSli == null)
                throw new ArgumentNullException(nameof(mainSli));
            if (sideSli == null)
                throw new ArgumentNullException(nameof(sideSli));
            if (mainSpline == null)
                throw new ArgumentNullException(nameof(mainSpline));
            if (definition.Mouths.Count == 0)
                throw new ArgumentException("The piece has no mouth.", nameof(definition));
            if (definition.IsReadOnly)
            {
                var refused = new OmsiRoadPieceLayout();
                refused.Errors.Add("The piece was made by a newer version of OMSI MapWorks; it is not made again.");
                return refused;
            }
            var mouth = definition.Mouths[0];
            var mainProfile = OmsiSplineProfile.Parse(mainSli, definition.ProfilePath ?? string.Empty);
            var sideProfile = OmsiSplineProfile.Parse(sideSli, mouth.ProfilePath ?? string.Empty);
            var mainLayers = OmsiCrossSectionLayers.Classify(mainProfile, OmsiRoadTypeStore.Read(mainSli), mainSpline.IsMirrored, definition.MainKinds);
            var sideLayers = OmsiCrossSectionLayers.Classify(sideProfile, OmsiRoadTypeStore.Read(sideSli), mouth.Mirrored, definition.SideKinds);
            return LayOut(definition, mainProfile, mainLayers, sideProfile, sideLayers, mainSpline, sideSpline, out _);
        }

        private static OmsiRoadPieceLayout LayOut(OmsiRoadPieceDefinition definition, OmsiSplineProfile mainProfile, OmsiCrossSectionLayers mainLayers,
            OmsiSplineProfile sideProfile, OmsiCrossSectionLayers sideLayers, OmsiSplineRecord mainSpline, OmsiSplineRecord sideSpline, out OmsiSplineProfile mainShown)
        {
            var mainHalfCant = mainProfile.HalfCantWidth ?? OmsiSplineRecord.DefaultHalfCantWidth;
            var sideHalfCant = sideProfile.HalfCantWidth ?? OmsiSplineRecord.DefaultHalfCantWidth;
            // The layout takes a layer's height across it as the strips draw it (a crossing's sloped sidewalk, ADR 106 M1.9), as the model does.
            var shown = mainSpline.IsMirrored ? mainProfile.Mirrored() : mainProfile;
            var mainOwners = Builder.SurfaceOwners(shown, mainLayers, Builder.Owners(shown, mainLayers),
                definition.Mouths.Count > 0 ? definition.Mouths[0] : null);
            mainShown = shown;
            return OmsiRoadPieceLayout.Build(definition, mainLayers, sideLayers, mainSpline, sideSpline, mainHalfCant, sideHalfCant,
                (layer, t) => Builder.ProfileHeightOf(shown, mainOwners, layer, t));
        }

        /// <summary>
        /// The part of a spline from <paramref name="from"/> to <paramref name="to"/> metres as a spline of its own: same curve, height, gradient,
        /// cant and skew there, its chain offset moved on by <paramref name="from"/>, so it draws exactly what the spline draws there.
        /// </summary>
        public static OmsiSplineRecord Section(OmsiSplineRecord spline, double from, double to)
        {
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));
            if (!(to > from))
                throw new ArgumentOutOfRangeException(nameof(to), "The section must end after it starts.");
            OmsiMapGeometry.GetLocalFrameAt(spline, from, out var start, out var heading);
            var length = spline.LengthMeters;
            double? Skew(double distance)
            {
                if (!spline.SkewStart.HasValue && !spline.SkewEnd.HasValue)
                    return null;
                var share = length > 0.0 ? distance / length : 0.0;
                return (spline.SkewStart ?? 0.0) * (1.0 - share) + (spline.SkewEnd ?? 0.0) * share;
            }
            return new OmsiSplineRecord
            {
                AssetPath = spline.AssetPath, Id = spline.Id, PreviousId = from > 1e-9 ? spline.Id : spline.PreviousId,
                NextId = to < length - 1e-9 ? spline.Id : spline.NextId, LocalX = start.X, LocalY = start.Y, HeadingDegrees = heading * 180.0 / Math.PI,
                LengthMeters = to - from, RadiusMeters = spline.RadiusMeters, Height = spline.HeightAt(from), EndHeight = spline.HeightAt(to),
                GradientStartPercent = spline.GradientAtPercent(from), GradientEndPercent = spline.GradientAtPercent(to),
                CantStartPercent = spline.CantAtPercent(from), CantEndPercent = spline.CantAtPercent(to), SkewStart = Skew(from), SkewEnd = Skew(to),
                IsSplineH = spline.IsSplineH, IsMirrored = spline.IsMirrored, ChainOffset = (spline.ChainOffset ?? 0.0) + from,
                AlignsTerrain = spline.AlignsTerrain,
                // A scale-by-length texture spans the whole spline, not the section.
                ScaleLengthMeters = spline.ScaleLengthMeters ?? length, ScaleStartMeters = spline.ScaleStartMeters + from
            };
        }

        /// <summary>
        /// Whether a strip faces up and so gets an end lip: none of its segments is steeper than 45 degrees. Side faces such as a kerb
        /// or the pavement's outer face would stand out of the adjoining spline's face by the lip's drop and show a notch.
        /// </summary>
        internal static bool LipsOver(OmsiProfileStrip strip)
        {
            for (var index = 1; index < strip.Points.Count; index++)
            {
                var across = Math.Abs(strip.Points[index].X - strip.Points[index - 1].X);
                var up = Math.Abs(strip.Points[index].Height - strip.Points[index - 1].Height);
                if (up > across)
                    return false;
            }
            return strip.Points.Count > 1;
        }

        // ---- Builder ----

        /// <summary>How one layer's texture lies across and along it: u by t, v by s, as the layer's widest strip lays it.</summary>
        private sealed class Mapping
        {
            public int Texture = -1;
            public double X0, U0, UPerMeter, VPerMeter;
            public bool ScaleByLength;

            /// <summary>The texture index is the side profile's.</summary>
            public bool Side;

            /// <summary>Set for the fallback asphalt of the mouth: laid out in this texture instead of the profile's.</summary>
            public OmsiSplineTexture Own;

            public Mapping Copy() => (Mapping)MemberwiseClone();
        }

        private sealed class Builder
        {
            private readonly OmsiRoadPieceModel model;
            private readonly OmsiRoadPieceDefinition definition;
            private readonly OmsiSplineProfile mainProfile, sideProfile, mainShown, sideShown;
            private readonly OmsiCrossSectionLayers mainLayers, sideLayers;
            private readonly OmsiSplineRecord mainSpline, sideSpline;
            private readonly OmsiRoadPieceLayout layout;
            private readonly OmsiRoadPieceFrame frame;
            private readonly OmsiRoadPieceMouth mouth;
            private readonly double mainMirror, sideMirror, chain;

            private readonly List<OmsiGeneratedMesh> meshes = new List<OmsiGeneratedMesh>();
            private readonly Dictionary<string, OmsiGeneratedMesh> meshByKey = new Dictionary<string, OmsiGeneratedMesh>(StringComparer.OrdinalIgnoreCase);
            private readonly List<string> textures = new List<string>();
            private readonly List<List<OmsiPiecePoint>> kerbLines = new List<List<OmsiPiecePoint>>();

            public Builder(OmsiRoadPieceModel model, OmsiRoadPieceDefinition definition, OmsiSplineProfile mainProfile, OmsiCrossSectionLayers mainLayers,
                OmsiSplineProfile sideProfile, OmsiCrossSectionLayers sideLayers, OmsiSplineRecord mainSpline, OmsiSplineRecord sideSpline,
                Func<string, byte[]> readTexture)
            {
                this.readTexture = readTexture;
                this.model = model;
                this.definition = definition;
                this.mainProfile = mainProfile;
                this.sideProfile = sideProfile;
                this.mainLayers = mainLayers;
                this.sideLayers = sideLayers;
                this.mainSpline = mainSpline;
                this.sideSpline = sideSpline;
                layout = model.Layout;
                frame = layout.Frame;
                mouth = definition.Mouths[0];
                mainMirror = mainSpline.IsMirrored ? -1.0 : 1.0;
                sideMirror = mouth.Mirrored ? -1.0 : 1.0;
                mainShown = mainSpline.IsMirrored ? mainProfile.Mirrored() : mainProfile;
                sideShown = mouth.Mirrored ? sideProfile.Mirrored() : sideProfile;
                chain = mainSpline.ChainOffset ?? 0.0;
                mainOwners = Owners(mainShown, mainLayers);
                sideOwners = Owners(sideShown, sideLayers);
                mainSurfaceOwners = SurfaceOwners(mainShown, mainLayers, mainOwners, mouth);
            }

            private readonly int[] mainOwners, sideOwners;

            /// <summary>The main strips' owners for the heights of the layers (<see cref="SurfaceOwners"/>).</summary>
            private readonly int[] mainSurfaceOwners;
            private readonly Func<string, byte[]> readTexture;

            private List<OmsiCrossSectionLayer> MouthSide => mouth.Side == OmsiRoadPieceSide.Right ? mainLayers.RightSide : mainLayers.LeftSide;

            public void Run()
            {
                model.MainSection = Section(mainSpline, frame.StartDistance, frame.StartDistance + frame.Length);
                foreach (var shape in layout.Shapes)
                    if (shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.Kind == OmsiLayerKind.Kerb && shape.IsLine)
                        kerbLines.Add(shape.Points);
                MainSection();
                MouthSurface();
                ArmStrips();
                EndLip(true);
                EndLip(false);
                Connections();
            }

            // ---- Main road ----

            /// <summary>
            /// Strips of layers away from the mouth (and of the carriageway) run through as the spline draws them. Each layer on the mouth's
            /// side runs as the spline draws it from the piece's ends up to where its shape leaves its band; the rest of its shape is laid out.
            /// </summary>
            private void MainSection()
            {
                var owner = StripOwners();
                var mouthSide = new HashSet<int>();
                foreach (var layer in MouthSide)
                    mouthSide.Add(layer.Index);
                var length = frame.Length;
                var through = new HashSet<int>();
                for (var strip = 0; strip < mainProfile.Strips.Count; strip++)
                    if (owner[strip] < 0 || !mouthSide.Contains(owner[strip]))
                        through.Add(strip);
                // With edgeline=cut the profile's own edge line on the mouth's side stops where the corners leave the carriageway, so a
                // broken edge line can run across the mouth instead (ADR 106, markings at road pieces, E7).
                var cutEdgeLine = mouth.CutsEdgeLine == true;
                var edgeLineStrips = OmsiRoadPieceMarkings.EdgeLineStrips(mainShown, mainLayers, mouth.Side);
                var edgeLines = new HashSet<int>();
                if (cutEdgeLine)
                    foreach (var strip in edgeLineStrips)
                        if (through.Remove(strip))
                            edgeLines.Add(strip);
                Spline(0.0, length, through);
                double upStation = frame.MouthStation, downStation = frame.MouthStation;
                foreach (var corner in layout.Corners)
                    if (corner.Upstream)
                        upStation = Math.Max(0.0, Math.Min(length, corner.MainStation));
                    else
                        downStation = Math.Max(0.0, Math.Min(length, corner.MainStation));
                if (edgeLines.Count > 0)
                {
                    Spline(0.0, upStation, edgeLines);
                    Spline(downStation, length, edgeLines);
                }

                // An edge line whose middle lies on the carriageway's edge belongs to the layer beside it (a verge or shoulder at carriageway
                // height before a cycle path), which ends at the corners. The line does not: it runs across the mouth on the main road's
                // surface, or with edgeline=cut stops at the corners (ADR 106, decisions after the hand test E7/E8).
                var besideEdgeLines = new HashSet<int>();
                foreach (var layer in MouthSide)
                {
                    var strips = new HashSet<int>();
                    for (var strip = 0; strip < owner.Length; strip++)
                        if (owner[strip] == layer.Index)
                            strips.Add(strip);
                    var shapes = layout.Shapes.FindAll(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.LayerIndex == layer.Index &&
                                                                shape.Part != OmsiRoadPieceShapePart.SetbackGap);
                    var whole = shapes.Exists(shape => shape.Part == OmsiRoadPieceShapePart.Whole);
                    // A layer drawn whole draws its edge line whole as before, unless it is cut.
                    if (!whole || cutEdgeLine)
                        foreach (var strip in edgeLineStrips)
                            if (strips.Remove(strip))
                                besideEdgeLines.Add(strip);
                    if (whole)
                    {
                        Spline(0.0, length, strips);
                        continue;
                    }
                    double upCut = 0.0, downCut = length;
                    foreach (var shape in shapes)
                    {
                        var touchesStart = shape.Points.Exists(point => point.S < 1e-6);
                        var touchesEnd = shape.Points.Exists(point => point.S > length - 1e-6);
                        var cut = touchesStart ? Leaving(shape, true) : touchesEnd ? Leaving(shape, false) : (double?)null;
                        // A crossing's layer and kerb leave the spline where their transition begins.
                        if (cut.HasValue && InCrossing(layer))
                            cut = touchesStart ? Math.Min(cut.Value, layout.Crossing.TransitionFrom) : Math.Max(cut.Value, layout.Crossing.TransitionTo);
                        if (touchesStart && cut.HasValue)
                            upCut = Math.Max(upCut, cut.Value);
                        if (touchesEnd && cut.HasValue)
                            downCut = Math.Min(downCut, cut.Value);
                        MainShape(layer, shape, touchesStart ? cut : null, touchesEnd ? cut : null);
                    }
                    Spline(0.0, upCut, strips);
                    Spline(downCut, length, strips);
                }
                if (cutEdgeLine)
                {
                    Spline(0.0, upStation, besideEdgeLines);
                    Spline(downStation, length, besideEdgeLines);
                }
                else
                    Spline(0.0, length, besideEdgeLines);
                foreach (var shape in layout.Shapes)
                    if (shape.Part == OmsiRoadPieceShapePart.SetbackGap)
                    {
                        var neighbour = mainLayers.ByIndex(shape.LayerIndex);
                        if (neighbour != null)
                        {
                            Func<double, double, double, double, double> gapHeight = (x, y, s, t) => frame.SurfaceHeight(s, t) + ProfileHeight(neighbour, t);
                            Polygon(Lifted(shape.Points, gapHeight), MappingOf(neighbour, false), gapHeight, false, "gap");
                        }
                    }
            }

            private int[] StripOwners() => mainOwners;

            /// <summary>
            /// The main profile's height at <paramref name="t"/> across a layer, as its strips draw it there (the highest lying strip part
            /// that spans t), so layers with crossfall are cut and laid out at the spline's height. Where none spans t but a strip part ends
            /// less than an upright's width away (a sidewalk's band starts on its kerb's line, its first strip behind the kerb's slanted face),
            /// the nearest such end's height, so the band's edge lies at the kerb's top; else the layer's height.
            /// </summary>
            private double ProfileHeight(OmsiCrossSectionLayer layer, double t)
            {
                return ProfileHeightOf(mainShown, mainSurfaceOwners, layer, t);
            }

            /// <summary>
            /// The strips' owners (<see cref="Owners"/>) as the heights of the layers take them: without the edge line on the mouth's side
            /// where it belongs to a layer beside the carriageway (a verge or shoulder before a cycle path). The line lies on the surface,
            /// it is not the surface: counted, it would lift that layer's corner 2 cm to its own height, where the line now runs across
            /// the mouth (ADR 106, decisions after the hand test E7/E8). <paramref name="owners"/> itself when nothing is left out.
            /// </summary>
            internal static int[] SurfaceOwners(OmsiSplineProfile shown, OmsiCrossSectionLayers layers, int[] owners, OmsiRoadPieceMouth mouth)
            {
                if (mouth == null || layers == null)
                    return owners;
                var side = mouth.Side == OmsiRoadPieceSide.Right ? layers.RightSide : layers.LeftSide;
                int[] result = null;
                foreach (var strip in OmsiRoadPieceMarkings.EdgeLineStrips(shown, layers, mouth.Side))
                    if (owners[strip] >= 0 && side.Exists(layer => layer.Index == owners[strip]))
                    {
                        result = result ?? (int[])owners.Clone();
                        result[strip] = -1;
                    }
                return result ?? owners;
            }

            /// <summary>The same for a profile as the spline shows it and its strips' owners (<see cref="Owners"/>).</summary>
            internal static double ProfileHeightOf(OmsiSplineProfile shown, int[] owners, OmsiCrossSectionLayer layer, double t)
            {
                var best = double.NegativeInfinity;
                var near = double.NaN;
                var nearDistance = OmsiSplineSurface.MinimumWidth;
                for (var stripIndex = 0; stripIndex < owners.Length; stripIndex++)
                {
                    if (owners[stripIndex] != layer.Index)
                        continue;
                    var strip = shown.Strips[stripIndex];
                    for (var index = 0; index + 1 < strip.Points.Count; index++)
                    {
                        var a = strip.Points[index];
                        var b = strip.Points[index + 1];
                        var span = b.X - a.X;
                        if (Math.Abs(span) < OmsiSplineSurface.MinimumWidth)
                            continue;
                        var share = (t - a.X) / span;
                        if (share < -1e-6 || share > 1.0 + 1e-6)
                        {
                            foreach (var end in new[] { a, b })
                                if (Math.Abs(t - end.X) < nearDistance)
                                {
                                    nearDistance = Math.Abs(t - end.X);
                                    near = end.Height;
                                }
                            continue;
                        }
                        share = Math.Max(0.0, Math.Min(1.0, share));
                        best = Math.Max(best, a.Height + (b.Height - a.Height) * share);
                    }
                }
                if (!double.IsNegativeInfinity(best))
                    return best;
                return double.IsNaN(near) ? layer.Height : near;
            }

            /// <summary>The ring with every point's height taken from <paramref name="height"/>.</summary>
            private static List<OmsiPiecePoint> Lifted(List<OmsiPiecePoint> ring, Func<double, double, double, double, double> height)
            {
                var result = new List<OmsiPiecePoint>(ring.Count);
                foreach (var point in ring)
                    result.Add(new OmsiPiecePoint(point.S, point.T, point.X, point.Y, height(point.X, point.Y, point.S, point.T)));
                return result;
            }

            /// <summary>
            /// The layer each strip belongs to, by where its middle lies across the road: the narrowest layer there, among those that list the
            /// strip if any do (a layer lists every strip of its band, so lists overlap); -1 for a strip beside every layer.
            /// </summary>
            internal static int[] Owners(OmsiSplineProfile shown, OmsiCrossSectionLayers layers)
            {
                var owner = new int[shown.Strips.Count];
                for (var index = 0; index < owner.Length; index++)
                {
                    owner[index] = -1;
                    if (shown.Strips[index].Points.Count == 0)
                        continue;
                    double low = double.MaxValue, high = double.MinValue;
                    foreach (var point in shown.Strips[index].Points)
                    {
                        low = Math.Min(low, point.X);
                        high = Math.Max(high, point.X);
                    }
                    var middle = (low + high) * 0.5;
                    // A slanted kerb face (narrower than a strip can be, ADR 107) still belongs to the kerb line at its foot.
                    var reach = high - low < OmsiSplineSurface.MinimumWidth ? (high - low) * 0.5 + 1e-6 : 1e-6;
                    OmsiCrossSectionLayer best = null;
                    var listed = false;
                    foreach (var layer in layers.Layers)
                    {
                        if (middle < layer.Left - reach || middle > layer.Right + reach)
                            continue;
                        var lists = layer.Strips.Contains(index);
                        if (best == null || lists && !listed || lists == listed && layer.Width < best.Width)
                        {
                            best = layer;
                            listed = lists;
                        }
                    }
                    if (best != null)
                        owner[index] = best.Index;
                }
                return owner;
            }

            /// <summary>The strips that belong to a layer (see <see cref="Owners"/>).</summary>
            private IEnumerable<int> OwnedStrips(OmsiCrossSectionLayer layer, bool side)
            {
                var owner = side ? sideOwners : mainOwners;
                for (var index = 0; index < owner.Length; index++)
                    if (owner[index] == layer.Index)
                        yield return index;
            }

            /// <summary>
            /// Where a shape touching a piece end leaves its layer's plain band: the station of the first point, seen from that end, of an
            /// edge that neither runs along the band at one t nor lies across the piece's end. Null when it never leaves it.
            /// </summary>
            private double? Leaving(OmsiRoadPieceShape shape, bool fromStart)
            {
                var points = shape.Points;
                var length = frame.Length;
                double? best = null;
                var count = shape.IsLine ? points.Count - 1 : points.Count;
                for (var index = 0; index < count; index++)
                {
                    var a = points[index];
                    var b = points[(index + 1) % points.Count];
                    if (Math.Abs(a.T - b.T) < 1e-5)
                        continue;
                    var end = fromStart ? 0.0 : length;
                    if (Math.Abs(a.S - end) < 1e-6 && Math.Abs(b.S - end) < 1e-6)
                        continue;
                    foreach (var point in new[] { a, b })
                        if (!best.HasValue || (fromStart ? point.S < best.Value : point.S > best.Value))
                            best = point.S;
                }
                if (!best.HasValue)
                {
                    // A plain band all along: the spline draws it up to its far end.
                    var far = fromStart ? double.MinValue : double.MaxValue;
                    foreach (var point in points)
                        far = fromStart ? Math.Max(far, point.S) : Math.Min(far, point.S);
                    best = far;
                }
                if (best.Value <= 1e-6 || best.Value >= length - 1e-6)
                    return fromStart ? best.Value >= length - 1e-6 ? length : (double?)null : best.Value <= 1e-6 ? 0.0 : (double?)null;
                return best;
            }

            private bool InCrossing(OmsiCrossSectionLayer layer)
            {
                var crossing = layout.Crossing;
                return crossing != null && (layer.Index == crossing.LayerIndex || layer.Index == crossing.KerbIndex);
            }

            /// <summary>The part of a mouth-side layer's shape past its plain band, laid out with the layer's texture; kerbs as faces.</summary>
            private void MainShape(OmsiCrossSectionLayer layer, OmsiRoadPieceShape shape, double? upCut, double? downCut)
            {
                if (InCrossing(layer) && shape.Part != OmsiRoadPieceShapePart.SetbackGap)
                {
                    CrossingShape(layer, shape, upCut, downCut);
                    return;
                }
                var points = new List<OmsiPiecePoint>(shape.Points);
                Func<double, double, double, double, double> height;
                var planar = shape.Part == OmsiRoadPieceShapePart.RoundCorner;
                if (shape.Part == OmsiRoadPieceShapePart.RoundCorner)
                    height = null;
                else if (shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised)
                    height = (x, y, s, t) => layout.HeightAt(x, y, layout.MainRoadHeight, layout.SideRoadHeight);
                else
                {
                    // The layer's own crossfall (a crowned carriageway, a sidewalk sloping to the kerb), so the cut meets the spline-drawn part.
                    height = (x, y, s, t) => frame.SurfaceHeight(s, t) + ProfileHeight(layer, t);
                    if (!shape.IsLine)
                        points = Lifted(points, height);
                }
                if (shape.IsLine)
                {
                    if (upCut.HasValue)
                        points = CutLine(points, upCut.Value, true, height);
                    if (downCut.HasValue)
                        points = CutLine(points, downCut.Value, false, height);
                    if (points.Count >= 2 && layer.Kind == OmsiLayerKind.Kerb)
                        KerbFace(layer, points, shape.Lowered);
                    return;
                }
                if (upCut.HasValue)
                    points = Clip(points, point => point.S - upCut.Value, height);
                if (downCut.HasValue)
                    points = Clip(points, point => downCut.Value - point.S, height);
                if (points.Count < 3)
                    return;
                var laid = shape.Part == OmsiRoadPieceShapePart.RoundCorner ? CornerStrips(layer, shape, upCut ?? downCut) : StripParts(layer, points, height);
                if (!laid)
                    Polygon(points, MappingOf(layer, false), height, planar, "main");
                if (layer.Height > layout.MainRoadHeight + RaisedRise)
                    Skirts(layer, points, shape.Part == OmsiRoadPieceShapePart.AcrossMouth, upCut, downCut, layer.Height - layout.MainRoadHeight,
                        shape.Part == OmsiRoadPieceShapePart.RoundCorner);
            }

            /// <summary>
            /// A part of the crossing (ADR 106, M1.9) or of its kerb: heights lowered as the layout's crossing says, the kerb's face as tall
            /// as it stands there, the layer cut along its ramp's top and the transitions' ends so the triangles follow both; no faces down
            /// from the layer, which meets the mouth at its level beyond and the lowered kerb inside.
            /// </summary>
            private void CrossingShape(OmsiCrossSectionLayer layer, OmsiRoadPieceShape shape, double? upCut, double? downCut)
            {
                var crossing = layout.Crossing;
                Func<double, double, double, double, double> height = (x, y, s, t) => frame.SurfaceHeight(s, t) + ProfileHeight(layer, t) + crossing.Drop(s, t);
                var points = Lifted(shape.Points, height);
                // The lowering bends along s at these stations; edges and triangles get points there so they follow it exactly.
                var bends = new[] { crossing.TransitionFrom, crossing.LoweredFrom, crossing.LoweredTo, crossing.TransitionTo };
                if (shape.IsLine)
                {
                    if (upCut.HasValue)
                        points = CutLine(points, upCut.Value, true, height);
                    if (downCut.HasValue)
                        points = CutLine(points, downCut.Value, false, height);
                    points = WithStations(points, bends, height);
                    if (points.Count >= 2 && layer.Kind == OmsiLayerKind.Kerb)
                        KerbFace(layer, points, false, crossing);
                    return;
                }
                if (upCut.HasValue)
                    points = Clip(points, point => point.S - upCut.Value, height);
                if (downCut.HasValue)
                    points = Clip(points, point => downCut.Value - point.S, height);
                if (points.Count < 3)
                    return;
                var pieces = new List<List<OmsiPiecePoint>> { points };
                var rampTop = crossing.Sigma * crossing.InnerT + crossing.RampWidth;
                pieces = Split(pieces, point => crossing.Sigma * point.T - rampTop, height);
                foreach (var station in bends)
                    pieces = Split(pieces, point => point.S - station, height);
                foreach (var piece in pieces)
                    if (!StripParts(layer, piece, height, true))
                        Polygon(piece, MappingOf(layer, false), height, false, "main");
            }

            /// <summary>Each ring cut in two along the line where <paramref name="side"/> is zero; parts without area are left out.</summary>
            private List<List<OmsiPiecePoint>> Split(List<List<OmsiPiecePoint>> rings, Func<OmsiPiecePoint, double> side,
                Func<double, double, double, double, double> height)
            {
                var result = new List<List<OmsiPiecePoint>>();
                foreach (var ring in rings)
                    foreach (var part in new[] { Clip(ring, side, height), Clip(ring, point => -side(point), height) })
                        if (part.Count >= 3 && Math.Abs(OmsiRoadPieceLayout.SignedArea(part)) > 1e-6)
                            result.Add(part);
                return result;
            }

            /// <summary>One flat part of a profile strip (between two points side by side): its texture and both ends, nearer end first.</summary>
            private sealed class StripPart
            {
                public int Texture;
                public OmsiProfilePoint Near, Far;
                public double Key;
            }

            /// <summary>
            /// The flat strip parts of a layer (upright ones, a kerb's face, are left out), ordered by <paramref name="key"/> of their middle;
            /// each part's ends ordered the same way.
            /// </summary>
            private List<StripPart> StripPartsOf(OmsiCrossSectionLayer layer, bool side, Func<double, double> key)
            {
                var shown = side ? sideShown : mainShown;
                var parts = new List<StripPart>();
                foreach (var stripIndex in OwnedStrips(layer, side))
                {
                    var strip = shown.Strips[stripIndex];
                    if (strip.TextureIndex < 0 || strip.TextureIndex >= shown.Textures.Count)
                        continue;
                    for (var index = 0; index + 1 < strip.Points.Count; index++)
                    {
                        var a = strip.Points[index];
                        var b = strip.Points[index + 1];
                        if (Math.Abs(b.X - a.X) < OmsiSplineSurface.MinimumWidth)
                            continue;
                        var aNearer = key(a.X) <= key(b.X);
                        parts.Add(new StripPart { Texture = strip.TextureIndex, Near = aNearer ? a : b, Far = aNearer ? b : a, Key = key((a.X + b.X) * 0.5) });
                    }
                }
                parts.Sort((one, other) => one.Key.CompareTo(other.Key));
                return parts;
            }

            /// <summary>
            /// A main layer's shape beside the mouth cut at the borders of its strips (by t, exactly along the curve), each part laid out in its
            /// own strip's texture and u. False when the shape does not lie on the layer's band (set back) or the layer has no flat strip.
            /// </summary>
            private bool StripParts(OmsiCrossSectionLayer layer, List<OmsiPiecePoint> points, Func<double, double, double, double, double> height,
                bool partOnly = false)
            {
                var parts = StripPartsOf(layer, false, t => t);
                if (parts.Count < 2)
                    return false;
                double low = double.MaxValue, high = double.MinValue;
                foreach (var point in points)
                {
                    low = Math.Min(low, point.T);
                    high = Math.Max(high, point.T);
                }
                // A part of the layer's band (partOnly) may lie anywhere within it.
                if (partOnly ? low < layer.Left - 1e-3 || high > layer.Right + 1e-3 : Math.Abs(low - layer.Left) > 1e-3 || Math.Abs(high - layer.Right) > 1e-3)
                    return false;
                for (var index = 0; index < parts.Count; index++)
                {
                    var part = parts[index];
                    var piece = points;
                    // The outermost parts keep everything beyond them, so nothing of the shape is lost to rounding at its edges.
                    if (index > 0)
                        piece = Clip(piece, point => point.T - part.Near.X, height);
                    if (index + 1 < parts.Count)
                        piece = Clip(piece, point => part.Far.X - point.T, height);
                    if (piece.Count < 3 || Math.Abs(OmsiRoadPieceLayout.SignedArea(piece)) < 1e-6)
                        continue;
                    Polygon(piece, PartMapping(part, false), height, false, "main");
                }
                return true;
            }

            private Mapping PartMapping(StripPart part, bool side)
            {
                var shown = side ? sideShown : mainShown;
                return new Mapping
                {
                    Side = side, Texture = part.Texture, X0 = part.Near.X, U0 = part.Near.U, UPerMeter = (part.Far.U - part.Near.U) / (part.Far.X - part.Near.X),
                    VPerMeter = (part.Near.VPerMeter + part.Far.VPerMeter) * 0.5, ScaleByLength = shown.Textures[part.Texture].ScaleByLength
                };
            }

            /// <summary>
            /// A layer round a corner, strip by strip: each flat part of its strips a band parallel to the kerb line in its own texture, its u
            /// and its profile height, blending from the main road's strip at the corner's start into the side road's strip with the same place
            /// in the order outwards at the arm's start, where it lies exactly on that strip (place, height, u and v). Strips that do not pair
            /// up are spread over the side layer's width with a warning. False when the shape cannot be laid out so.
            /// </summary>
            private bool CornerStrips(OmsiCrossSectionLayer layer, OmsiRoadPieceShape shape, double? cut)
            {
                var partner = shape.Parallel != null && shape.Upstream.HasValue ? sideLayers.ByIndex(shape.PartnerLayerIndex) : null;
                if (partner == null)
                    return false;
                var up = shape.Upstream.Value;
                var sigma = mouth.Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                // Outwards from the kerb: away from the main carriageway, and away from the side carriageway on this corner's side.
                var mainParts = StripPartsOf(layer, false, t => sigma * t);
                var sideParts = StripPartsOf(partner, true, t => up ? sigma * t : -sigma * t);
                if (mainParts.Count == 0)
                    return false;
                var corner = up ? "upstream" : "downstream";
                var name = "Layer " + layer.Index.ToString(CultureInfo.InvariantCulture) + " (" + OmsiCrossSectionLayers.Word(layer.Kind) + ")";
                var paired = sideParts.Count == mainParts.Count;
                if (!paired)
                    model.Warnings.Add(name + " has " + mainParts.Count.ToString(CultureInfo.InvariantCulture) + " strip part(s), the side road's layer " +
                                       partner.Index.ToString(CultureInfo.InvariantCulture) + " has " + sideParts.Count.ToString(CultureInfo.InvariantCulture) +
                                       "; round the " + corner + " corner the main road's strips are spread over the side layer's width.");
                double mainLow = sigma * mainParts[0].Near.X, mainHigh = sigma * mainParts[mainParts.Count - 1].Far.X;
                double sideNearT = up ? Math.Min(sigma * partner.Left, sigma * partner.Right) : Math.Max(sigma * partner.Left, sigma * partner.Right);
                double sideFarT = up ? Math.Max(sigma * partner.Left, sigma * partner.Right) : Math.Min(sigma * partner.Left, sigma * partner.Right);
                var lines = 0;
                for (var index = 0; index < mainParts.Count; index++)
                {
                    var main = mainParts[index];
                    var side = paired ? sideParts[index] : null;
                    var texture = mainShown.Textures[main.Texture];
                    if (side != null && !string.Equals(texture.Path, sideShown.Textures[side.Texture].Path, StringComparison.OrdinalIgnoreCase))
                        model.Warnings.Add(name + " turns round the " + corner + " corner into a side road strip with another texture (" + Path.GetFileName(texture.Path) +
                                           " into " + Path.GetFileName(sideShown.Textures[side.Texture].Path) + "); the corner keeps " + Path.GetFileName(texture.Path) + ".");
                    // Where the part's ends lie across the side road, and with which height and u, at the arm's start.
                    double SideT(OmsiProfilePoint point)
                    {
                        var share = Math.Abs(mainHigh - mainLow) < 1e-9 ? 0.0 : (sigma * point.X - mainLow) / (mainHigh - mainLow);
                        return sigma * (sideNearT + (sideFarT - sideNearT) * share);
                    }
                    double nearT = side != null ? side.Near.X : SideT(main.Near), farT = side != null ? side.Far.X : SideT(main.Far);
                    double nearH = side != null ? side.Near.Height : partner.Height, farH = side != null ? side.Far.Height : partner.Height;
                    double nearU = side != null ? side.Near.U : main.Near.U, farU = side != null ? side.Far.U : main.Far.U;
                    var width = Math.Max(Math.Abs(main.Far.X - main.Near.X), Math.Abs(farT - nearT));
                    var count = Math.Max(1, (int)Math.Ceiling(width / MaximumEdge - 1e-9));
                    var mesh = MeshFor(texture, "main");
                    var vPerMeter = (main.Near.VPerMeter + main.Far.VPerMeter) * 0.5;
                    // v runs on from the main road along the kerb line and is moved over the corner onto the side road's v at the arm's start,
                    // by less than one repeat: the same whole number of repeats for every line of the part, so the part shows no seam.
                    double? repeats = null;
                    OmsiRoadPieceParallelLine previous = null;
                    double previousU0 = 0.0, previousU1 = 0.0, previousV1 = 0.0;
                    for (var step = 0; step <= count; step++)
                    {
                        var share = (double)step / count;
                        var line = Thinned(shape.Parallel(main.Near.X + (main.Far.X - main.Near.X) * share, nearT + (farT - nearT) * share,
                            main.Near.Height + (main.Far.Height - main.Near.Height) * share, nearH + (farH - nearH) * share));
                        if (line.Points.Count < 2)
                            return false;
                        lines++;
                        var u0 = main.Near.U + (main.Far.U - main.Near.U) * share;
                        var u1 = nearU + (farU - nearU) * share;
                        var mainEnd = MainV(texture, vPerMeter, line, 1.0);
                        var sideEnd = side != null
                            ? ArmV(sideShown.Textures[side.Texture], side.Near.VPerMeter, side.Far.VPerMeter,
                                side.Near.VPerMeter + (side.Far.VPerMeter - side.Near.VPerMeter) * share, layout.Arm.Start)
                            : mainEnd;
                        if (!repeats.HasValue)
                            repeats = Math.Round(sideEnd - mainEnd);
                        if (previous != null)
                            Band(mesh, texture, vPerMeter, previous, previousU0, previousU1, previousV1, line, u0, u1, sideEnd - mainEnd - repeats.Value);
                        previous = line;
                        previousU0 = u0;
                        previousU1 = u1;
                        previousV1 = sideEnd - mainEnd - repeats.Value;
                    }
                }
                if (cut.HasValue && lines > 0)
                {
                    // The spline draws the layer up to the cut; the bands begin at the corner's start (at a taper where the layer's outer
                    // edge leaves the main road), which must be the same station.
                    var start = shape.Parallel(mainParts[0].Near.X, sideNearT * sigma, layer.Height, partner.Height).Points[0].S;
                    if (Math.Abs(start - cut.Value) > 1e-3)
                        model.Warnings.Add(name + " round the " + corner + " corner starts at " + start.ToString("0.###", CultureInfo.InvariantCulture) + " m, the spline is cut at " +
                                           cut.Value.ToString("0.###", CultureInfo.InvariantCulture) + " m.");
                }
                return true;
            }

            /// <summary>
            /// The line without points closer than <see cref="MergeDistance"/> to the one before and without points within half of it of the
            /// chord through their neighbours (as <see cref="Pruned"/> does for rings), so the bands are not cut into slivers; both ends stay.
            /// </summary>
            private static OmsiRoadPieceParallelLine Thinned(OmsiRoadPieceParallelLine line)
            {
                var points = line.Points;
                var keep = new List<int>();
                for (var index = 0; index < points.Count; index++)
                {
                    if (keep.Count > 0 && index + 1 < points.Count)
                    {
                        var last = points[keep[keep.Count - 1]];
                        var point = points[index];
                        if ((point.X - last.X) * (point.X - last.X) + (point.Y - last.Y) * (point.Y - last.Y) < MergeDistance * MergeDistance)
                            continue;
                    }
                    keep.Add(index);
                }
                var changed = true;
                while (changed && keep.Count > 2)
                {
                    changed = false;
                    for (var at = 1; at + 1 < keep.Count; at++)
                    {
                        var a = points[keep[at - 1]];
                        var b = points[keep[at]];
                        var c = points[keep[at + 1]];
                        var cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                        var span = Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Y - a.Y) * (c.Y - a.Y));
                        var dot = (b.X - a.X) * (c.X - b.X) + (b.Y - a.Y) * (c.Y - b.Y);
                        if (span <= MaximumEdge && Math.Abs(cross) <= MergeDistance * 0.5 * span && dot >= 0.0 && Math.Abs(b.H - (a.H + c.H) * 0.5) < 0.02)
                        {
                            keep.RemoveAt(at);
                            changed = true;
                        }
                    }
                }
                var result = new OmsiRoadPieceParallelLine { KerbLength = line.KerbLength, KerbStart = line.KerbStart };
                foreach (var index in keep)
                {
                    result.Points.Add(points[index]);
                    result.Shares.Add(line.Shares[index]);
                }
                return result;
            }

            /// <summary>The v a laid-out surface of the main road has at a point of a corner line, by its station along the kerb line.</summary>
            private double MainV(OmsiSplineTexture texture, double vPerMeter, OmsiRoadPieceParallelLine line, double share)
            {
                // The kerb line runs from the corner's start towards the mouth on the upstream corner, away from it on the downstream one.
                // Before the start (a taper's mitre, share below 0) s is the point's station on the main road itself, as the spline's v there.
                var first = line.KerbStart ?? line.Points[0].S;
                var forward = mouth.Station >= first ? 1.0 : -1.0;
                var s = first + forward * share * line.KerbLength;
                if (texture.ScaleByLength)
                    return mainSpline.LengthShare(frame.StartDistance + s) * vPerMeter * mainMirror;
                var whole = Math.Floor(vPerMeter * (chain + frame.StartDistance) * mainMirror);
                return vPerMeter * (frame.StartDistance + s + chain) * mainMirror - whole;
            }

            /// <summary>
            /// Triangles between two corner lines, both from the corner's start to the arm's start, zipped by their share along the kerb line;
            /// u blends from the main to the side road's value of each line, v follows <see cref="MainV"/> moved by the line's shift.
            /// </summary>
            private void Band(OmsiGeneratedMesh mesh, OmsiSplineTexture texture, double vPerMeter, OmsiRoadPieceParallelLine a, double aMainU, double aSideU,
                double aShift, OmsiRoadPieceParallelLine b, double bMainU, double bSideU, double bShift)
            {
                int Add(OmsiRoadPieceParallelLine line, int index, double mainU, double sideU, double shift)
                {
                    var point = line.Points[index];
                    var blend = Smooth(line.Shares[index]);
                    var v = MainV(texture, vPerMeter, line, line.Shares[index]) + shift * blend;
                    Vertex(mesh, point.X, point.Y, point.H, mainU + (sideU - mainU) * blend, v);
                    return mesh.Positions.Count / 3 - 1;
                }

                var aFirst = mesh.Positions.Count / 3;
                for (var index = 0; index < a.Points.Count; index++)
                    Add(a, index, aMainU, aSideU, aShift);
                var bFirst = mesh.Positions.Count / 3;
                for (var index = 0; index < b.Points.Count; index++)
                    Add(b, index, bMainU, bSideU, bShift);
                void Triangle(int p, int q, int r)
                {
                    double X(int vertex) => mesh.Positions[vertex * 3];
                    double Y(int vertex) => mesh.Positions[vertex * 3 + 2];
                    var cross = (X(q) - X(p)) * (Y(r) - Y(p)) - (Y(q) - Y(p)) * (X(r) - X(p));
                    if (Math.Abs(cross) < 2e-5)
                        return;
                    // Counter-clockwise in plan faces down in the model's frame; written the other way round, as Polygon does.
                    mesh.Triangles.AddRange(cross > 0.0 ? new[] { p, r, q } : new[] { p, q, r });
                }

                int i = 0, j = 0;
                while (i + 1 < a.Points.Count || j + 1 < b.Points.Count)
                {
                    var advanceA = j + 1 >= b.Points.Count || i + 1 < a.Points.Count && a.Shares[i + 1] <= b.Shares[j + 1];
                    if (advanceA)
                    {
                        Triangle(aFirst + i, bFirst + j, aFirst + i + 1);
                        i++;
                    }
                    else
                    {
                        Triangle(aFirst + i, bFirst + j, bFirst + j + 1);
                        j++;
                    }
                }
            }

            private static double Smooth(double share)
            {
                share = Math.Max(0.0, Math.Min(1.0, share));
                return share * share * (3.0 - 2.0 * share);
            }

            // ---- Mouth ----

            /// <summary>The mouth's carriageway, cut where layers run across it, in the main carriageway's texture.</summary>
            private void MouthSurface()
            {
                var surface = layout.MouthSurface;
                if (surface == null)
                    return;
                var pieces = new List<List<OmsiPiecePoint>> { new List<OmsiPiecePoint>(surface.Points) };
                Func<double, double, double, double, double> height = (x, y, s, t) => layout.SurfaceAt(x, y);
                foreach (var across in layout.Shapes)
                {
                    if (across.Part != OmsiRoadPieceShapePart.AcrossMouth || across.IsLine)
                        continue;
                    double low = double.MaxValue, high = double.MinValue;
                    foreach (var point in across.Points)
                    {
                        low = Math.Min(low, point.T);
                        high = Math.Max(high, point.T);
                    }
                    var next = new List<List<OmsiPiecePoint>>();
                    foreach (var piece in pieces)
                    {
                        // The layer's edges follow the bend, so the cuts do as well; a chord would leave a lens open on one side.
                        var below = Clip(piece, point => low - point.T, height, true, true);
                        var above = Clip(piece, point => point.T - high, height, true, true);
                        if (below.Count >= 3 && Math.Abs(OmsiRoadPieceLayout.SignedArea(below)) > 1e-6)
                            next.Add(below);
                        if (above.Count >= 3 && Math.Abs(OmsiRoadPieceLayout.SignedArea(above)) > 1e-6)
                            next.Add(above);
                    }
                    pieces = next;
                }
                // The ramp down from a crossing ends on a line of its own, so the triangles follow it.
                var crossing = layout.Crossing;
                if (crossing != null && crossing.OuterRampWidth > 1e-6)
                {
                    var rampEnd = crossing.Sigma * crossing.OuterT + crossing.OuterRampWidth;
                    pieces = Split(pieces, point => crossing.Sigma * point.T - rampEnd, height);
                }
                var road = Carriageway(mainLayers);
                var mapping = MappingOf(road, false);
                if (mapping.Texture < 0)
                    return;
                if (readTexture == null || Math.Abs(mapping.UPerMeter) < 1e-9)
                {
                    foreach (var piece in pieces)
                        Polygon(piece, mapping, height, true, "mouth", model.MouthTriangles);
                    return;
                }
                var texture = mainShown.Textures[mapping.Texture];
                if (!CleanRange(road, mapping, texture, out var from, out var to))
                {
                    var asphalt = Read(OmsiRoadTypeWriter.AsphaltTexture);
                    if (asphalt == null)
                    {
                        model.Warnings.Add("The carriageway's texture " + Path.GetFileName(texture.Path) + " has no part without markings, and " +
                                           OmsiRoadTypeWriter.AsphaltTexture + " is missing; the mouth repeats the markings.");
                        foreach (var piece in pieces)
                            Polygon(piece, mapping, height, true, "mouth", model.MouthTriangles);
                        return;
                    }
                    model.Warnings.Add("The carriageway's texture " + Path.GetFileName(texture.Path) + " has no part without markings; the mouth is laid in " +
                                       Path.GetFileName(OmsiRoadTypeWriter.AsphaltTexture) + ".");
                    var plain = mapping.Copy();
                    plain.Own = new OmsiSplineTexture { Path = OmsiRoadTypeWriter.AsphaltTexture };
                    plain.ScaleByLength = false;
                    foreach (var piece in pieces)
                        Polygon(piece, plain, height, true, "mouth", model.MouthTriangles);
                    return;
                }
                // Planar u runs with x alone, so the mouth is cut into bands across x, each as wide as the clean range, and each band takes
                // the clean range: the texture repeats there at its own scale, and no band reaches a marking.
                var span = to - from;
                double ToX(double u) => (u - mapping.U0) / mapping.UPerMeter + mapping.X0 - frame.OriginT;
                double URaw(double x) => mapping.U0 + (x + frame.OriginT - mapping.X0) * mapping.UPerMeter;
                foreach (var piece in pieces)
                {
                    double low = double.MaxValue, high = double.MinValue;
                    foreach (var point in piece)
                    {
                        var u = URaw(point.X);
                        low = Math.Min(low, u);
                        high = Math.Max(high, u);
                    }
                    var firstBand = (int)Math.Floor((low - from) / span + 1e-9);
                    var lastBand = (int)Math.Floor((high - from) / span - 1e-9);
                    for (var band = firstBand; band <= lastBand; band++)
                    {
                        double xa = ToX(from + band * span), xb = ToX(from + (band + 1) * span);
                        double xLow = Math.Min(xa, xb), xHigh = Math.Max(xa, xb);
                        var part = Clip(piece, point => point.X - xLow, height, false);
                        part = Clip(part, point => xHigh - point.X, height, false);
                        if (part.Count < 3 || Math.Abs(OmsiRoadPieceLayout.SignedArea(part)) < 1e-6)
                            continue;
                        var shifted = mapping.Copy();
                        shifted.U0 = mapping.U0 - band * span;
                        Polygon(part, shifted, height, true, "mouth", model.MouthTriangles);
                    }
                }
            }

            private byte[] Read(string path)
            {
                try
                {
                    return readTexture(path);
                }
                catch (IOException)
                {
                    return null;
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
            }

            /// <summary>
            /// The marking-free u-range of the carriageway's texture within the range its strips lay over the road (see
            /// <see cref="OmsiMarkingFreeRange"/>); false when the texture cannot be read or has none.
            /// </summary>
            private bool CleanRange(OmsiCrossSectionLayer road, Mapping mapping, OmsiSplineTexture texture, out double from, out double to)
            {
                from = to = 0.0;
                double low = double.MaxValue, high = double.MinValue;
                foreach (var stripIndex in OwnedStrips(road, false))
                {
                    var strip = mainShown.Strips[stripIndex];
                    if (strip.TextureIndex != mapping.Texture)
                        continue;
                    foreach (var point in strip.Points)
                    {
                        low = Math.Min(low, point.U);
                        high = Math.Max(high, point.U);
                    }
                }
                if (!(high > low))
                    return false;
                var bytes = Read(texture.Path);
                if (bytes == null)
                    return false;
                // The analysis is kept per texture, so noting it for the markings costs nothing more.
                model.CarriagewayTexture = mapping.Texture;
                model.CarriagewayMarks = OmsiMarkingFreeRange.MarkedColumns(texture.Path, bytes);
                return OmsiMarkingFreeRange.TryFind(texture.Path, bytes, low, high, out from, out to);
            }

            private static OmsiCrossSectionLayer Carriageway(OmsiCrossSectionLayers layers)
            {
                OmsiCrossSectionLayer road = null;
                foreach (var layer in layers.Layers)
                    if (layer.Kind == OmsiLayerKind.Carriageway && (road == null || layer.Width > road.Width))
                        road = layer;
                return road;
            }

            // ---- Arm ----

            /// <summary>The side profile's strips from the arm's start to the port, texture coordinates running on into the side spline.</summary>
            private void ArmStrips()
            {
                var arm = layout.Arm;
                var count = Math.Max(1, OmsiRoadPieceLayout.StepCount((arm.Length - arm.Start) / OmsiRoadPieceLayout.Step - 1e-9));
                for (var stripIndex = 0; stripIndex < sideShown.Strips.Count; stripIndex++)
                {
                    var strip = sideShown.Strips[stripIndex];
                    if (strip.TextureIndex < 0 || strip.TextureIndex >= sideShown.Textures.Count)
                        continue;
                    var texture = sideShown.Textures[strip.TextureIndex];
                    for (var index = 0; index + 1 < strip.Points.Count; index++)
                    {
                        var left = strip.Points[index];
                        var right = strip.Points[index + 1];
                        if (Math.Abs(right.X - left.X) < OmsiSplineSurface.MinimumWidth && Math.Abs(right.Height - left.Height) < OmsiSplineSurface.MinimumWidth)
                            continue;
                        var mesh = MeshFor(texture, "arm");
                        var first = mesh.Positions.Count / 3;
                        // One row more past the port (EndOverlap), carried on from the port's row and sinking, under the side spline.
                        for (var step = 0; step <= count + 1; step++)
                        {
                            var lip = step > count;
                            var distance = lip ? arm.Length + EndOverlap : arm.Start + (arm.Length - arm.Start) * step / count;
                            foreach (var point in new[] { left, right })
                            {
                                ArmPoint(lip ? arm.Length : distance, point.X, out var x, out var y);
                                var h = layout.HeightAt(x, y, layout.BaseHeight + point.Height - layout.SideRoadHeight, point.Height);
                                if (lip)
                                {
                                    x += arm.DirectionX * EndOverlap;
                                    y += arm.DirectionY * EndOverlap;
                                    h += PortGradient() * EndOverlap - EndOverlapDrop;
                                }
                                Vertex(mesh, x, y, h, point.U, ArmV(texture, left.VPerMeter, right.VPerMeter, point.VPerMeter, distance));
                            }
                        }
                        for (var step = 0; step <= count; step++)
                        {
                            var a = first + step * 2;
                            mesh.Triangles.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
                        }
                    }
                }
                UnpartneredSideLayers();
            }

            /// <summary>
            /// The v the arm gives a strip point (v per metre <paramref name="vPerMeter"/>, of a strip part whose ends have
            /// <paramref name="leftVPerMeter"/> and <paramref name="rightVPerMeter"/>) at a distance along the arm's axis: running on into
            /// the side spline at the port.
            /// </summary>
            private double ArmV(OmsiSplineTexture texture, double leftVPerMeter, double rightVPerMeter, double vPerMeter, double distance)
            {
                var arm = layout.Arm;
                var offset = sideSpline?.ChainOffset ?? 0.0;
                if (texture.ScaleByLength)
                {
                    // A scale-by-length texture reaches 0 at the port where the side spline starts; the arm runs on before it at the same scale.
                    var scaleLength = sideSpline != null && sideSpline.LengthMeters > 1e-6 ? sideSpline.LengthMeters : Math.Max(arm.Length - arm.Start, 1e-6);
                    return (distance - arm.Length) / scaleLength * vPerMeter * sideMirror;
                }
                var whole = leftVPerMeter == rightVPerMeter ? Math.Floor(leftVPerMeter * offset * sideMirror) : 0.0;
                return vPerMeter * (distance - arm.Length + offset) * sideMirror - whole;
            }

            /// <summary>The side road's rise per metre where it leaves the port (without a side spline the one the arm hands on).</summary>
            private double PortGradient() => (sideSpline == null ? layout.Arm.PortGradientPercent : sideSpline.GradientAtPercent(0.0)) / 100.0;

            /// <summary>Piece-local plan point of the arm at a distance along its axis and t right of the side road.</summary>
            private void ArmPoint(double distance, double t, out double x, out double y)
            {
                var arm = layout.Arm;
                x = distance * arm.DirectionX + t * arm.DirectionY;
                y = distance * arm.DirectionY - t * arm.DirectionX;
            }

            /// <summary>
            /// Side road layers beside its carriageway that no main layer turns into round a corner begin at the arm's start; a raised one
            /// gets a closed face there, and every one a warning.
            /// </summary>
            private void UnpartneredSideLayers()
            {
                var arm = layout.Arm;
                var sigma = mouth.Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                foreach (var layer in sideLayers.Layers)
                {
                    if (layer.Side == OmsiLayerSide.Centre || layer.Width < 1e-6)
                        continue;
                    // In the canonical plan the side road's right lies on the upstream corner when the mouth is on the right.
                    var upstream = (layer.Side == OmsiLayerSide.Right) == (sigma > 0);
                    var partner = layout.Shapes.Exists(shape => shape.Part == OmsiRoadPieceShapePart.RoundCorner && shape.Upstream == upstream &&
                                                                shape.Kind == layer.Kind);
                    if (partner)
                        continue;
                    model.Warnings.Add("Side road layer " + layer.Index.ToString(CultureInfo.InvariantCulture) + " (" + OmsiCrossSectionLayers.Word(layer.Kind) +
                                       ") has no partner on the main road; it starts at the arm's start" +
                                       (layer.Height > layout.SideRoadHeight + RaisedRise ? " with a closed end." : "."));
                    if (!(layer.Height > layout.SideRoadHeight + RaisedRise))
                        continue;
                    var mapping = MappingOf(layer, true);
                    if (mapping.Texture < 0)
                        continue;
                    var mesh = MeshFor(sideShown.Textures[mapping.Texture], "arm");
                    var drop = layer.Height - layout.SideRoadHeight;
                    var corners = new List<double[]>();
                    foreach (var t in new[] { layer.Left, layer.Right })
                    {
                        ArmPoint(arm.Start, t, out var x, out var y);
                        var top = layout.HeightAt(x, y, layout.BaseHeight + layer.Height - layout.SideRoadHeight, layer.Height);
                        corners.Add(new[] { x, y, top, mapping.U0 + (t - mapping.X0) * mapping.UPerMeter });
                    }
                    Wall(mesh, corners[0][0], corners[0][1], corners[0][2], corners[1][0], corners[1][1], corners[1][2], drop, corners[0][3], corners[1][3], 0.0, drop);
                }
            }

            // ---- Kerbs and faces ----

            /// <summary>
            /// A kerb's face along its line round a corner, as tall as the kerb's upright strip (a lip where lowered). With a
            /// <paramref name="crossing"/> the line's heights are already lowered by its <see cref="OmsiRoadPieceCrossing.Drop"/> and the face
            /// runs from the kerb's top down to what lies in front of it, showing the top of the kerb's texture at its scale: the kerb's own
            /// foot outside the corners (a verge or parking strip, which may lie above the carriageway), the mouth's surface at the
            /// carriageway's level between them. Where nothing is left of the face no triangle is made.
            /// </summary>
            private void KerbFace(OmsiCrossSectionLayer layer, List<OmsiPiecePoint> line, bool lowered, OmsiRoadPieceCrossing crossing = null)
            {
                if (!UprightStrip(layer, false, out var texture, out var low, out var high, out var uLow, out var uHigh, out var vPerMeter))
                    return;
                var mesh = MeshFor(mainShown.Textures[texture], "kerb");
                var full = high - low;
                var drop = lowered ? Math.Min(OmsiCrossSectionLayers.KerbRise, full) : full;
                var top = high - layer.Height;
                // Between the corners the mouth lies in front of the kerb at the carriageway's level, below a foot raised over it.
                var belowFoot = Math.Max(0.0, low - layout.MainRoadHeight);
                var along = 0.0;
                double UAt(double face) => full > 1e-9 ? uHigh + (uLow - uHigh) * Math.Min(face, full) / full : uLow;
                for (var index = 0; index + 1 < line.Count; index++)
                {
                    var a = line[index];
                    var b = line[index + 1];
                    var step = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    if (step < 1e-6)
                        continue;
                    if (crossing == null)
                        QuadWall(mesh, a.X, a.Y, a.H + top, b.X, b.Y, b.H + top, drop, uHigh, uLow, along * vPerMeter, (along + step) * vPerMeter);
                    else
                    {
                        var middle = (a.S + b.S) * 0.5;
                        var mouthInFront = middle > crossing.LoweredFrom && middle < crossing.LoweredTo ? belowFoot : 0.0;
                        var dropA = Math.Max(0.0, full + crossing.Drop(a.S, a.T) + mouthInFront);
                        var dropB = Math.Max(0.0, full + crossing.Drop(b.S, b.T) + mouthInFront);
                        const double none = 1e-6;
                        if (dropA > none || dropB > none)
                        {
                            var first = mesh.Positions.Count / 3;
                            Vertex(mesh, a.X, a.Y, a.H + top, uHigh, along * vPerMeter);
                            Vertex(mesh, a.X, a.Y, a.H + top - dropA, UAt(dropA), along * vPerMeter);
                            Vertex(mesh, b.X, b.Y, b.H + top, uHigh, (along + step) * vPerMeter);
                            Vertex(mesh, b.X, b.Y, b.H + top - dropB, UAt(dropB), (along + step) * vPerMeter);
                            // A face that runs out at one end is a single triangle; the other would have no area.
                            if (dropA > none)
                                mesh.Triangles.AddRange(new[] { first, first + 1, first + 2 });
                            if (dropB > none)
                                mesh.Triangles.AddRange(new[] { first + 2, first + 1, first + 3 });
                        }
                    }
                    along += step;
                }
            }

            /// <summary>
            /// Faces down from a raised layer's edges where it does not lie on its band or a kerb line: its end at a corner, its sides across
            /// the mouth. The faces take the mouth side's kerb strip, else the layer's own texture. With <paramref name="besideArm"/> (a layer
            /// round a corner) the edge on the arm's start gets none: the side road's layer goes on there at the same height.
            /// </summary>
            private void Skirts(OmsiCrossSectionLayer layer, List<OmsiPiecePoint> ring, bool allEdges, double? upCut, double? downCut, double drop,
                bool besideArm = false)
            {
                var arm = layout.Arm;
                bool OnArmStart(OmsiPiecePoint point) => Math.Abs(point.X * arm.DirectionX + point.Y * arm.DirectionY - arm.Start) < 1e-4;
                var kerb = MouthSide.Find(other => other.Kind == OmsiLayerKind.Kerb);
                int texture;
                double uLow, uHigh, vPerMeter;
                if (kerb == null || !UprightStrip(kerb, false, out texture, out _, out _, out uLow, out uHigh, out vPerMeter))
                {
                    var mapping = MappingOf(layer, false);
                    texture = mapping.Texture;
                    uLow = uHigh = mapping.U0;
                    vPerMeter = mapping.VPerMeter;
                }
                if (texture < 0)
                    return;
                var mesh = MeshFor(mainShown.Textures[texture], "kerb");
                for (var index = 0; index < ring.Count; index++)
                {
                    var a = ring[index];
                    var b = ring[(index + 1) % ring.Count];
                    if (!allEdges && Math.Abs(a.T - b.T) < 1e-5)
                        continue;
                    if (upCut.HasValue && Math.Abs(a.S - upCut.Value) < 1e-6 && Math.Abs(b.S - upCut.Value) < 1e-6)
                        continue;
                    if (downCut.HasValue && Math.Abs(a.S - downCut.Value) < 1e-6 && Math.Abs(b.S - downCut.Value) < 1e-6)
                        continue;
                    if (Math.Abs(a.S) < 1e-6 && Math.Abs(b.S) < 1e-6 || Math.Abs(a.S - frame.Length) < 1e-6 && Math.Abs(b.S - frame.Length) < 1e-6)
                        continue;
                    if (NearKerb(a) && NearKerb(b))
                        continue;
                    if (besideArm && OnArmStart(a) && OnArmStart(b))
                        continue;
                    var step = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    if (step < 1e-6)
                        continue;
                    Wall(mesh, a.X, a.Y, a.H, b.X, b.Y, b.H, drop, uHigh, uLow, 0.0, step * vPerMeter);
                }
            }

            private bool NearKerb(OmsiPiecePoint point)
            {
                foreach (var line in kerbLines)
                    for (var index = 0; index + 1 < line.Count; index++)
                        if (SegmentDistance(point.X, point.Y, line[index], line[index + 1]) < KerbReach)
                            return true;
                return false;
            }

            private static double SegmentDistance(double x, double y, OmsiPiecePoint a, OmsiPiecePoint b)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y;
                var square = dx * dx + dy * dy;
                var share = square < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a.X) * dx + (y - a.Y) * dy) / square));
                double px = a.X + dx * share - x, py = a.Y + dy * share - y;
                return Math.Sqrt(px * px + py * py);
            }

            /// <summary>A layer's upright strip (a kerb face): its texture, heights and u at bottom and top.</summary>
            private bool UprightStrip(OmsiCrossSectionLayer layer, bool side, out int texture, out double low, out double high,
                out double uLow, out double uHigh, out double vPerMeter)
            {
                var shown = side ? sideShown : mainShown;
                texture = -1;
                low = high = uLow = uHigh = vPerMeter = 0.0;
                var best = 0.0;
                foreach (var stripIndex in OwnedStrips(layer, side))
                {
                    if (stripIndex < 0 || stripIndex >= shown.Strips.Count)
                        continue;
                    var strip = shown.Strips[stripIndex];
                    for (var index = 0; index + 1 < strip.Points.Count; index++)
                    {
                        var a = strip.Points[index];
                        var b = strip.Points[index + 1];
                        var rise = Math.Abs(b.Height - a.Height);
                        if (Math.Abs(b.X - a.X) >= OmsiSplineSurface.MinimumWidth || rise <= best)
                            continue;
                        best = rise;
                        texture = strip.TextureIndex;
                        var bottom = a.Height < b.Height ? a : b;
                        var top = a.Height < b.Height ? b : a;
                        low = bottom.Height;
                        high = top.Height;
                        uLow = bottom.U;
                        uHigh = top.U;
                        vPerMeter = (a.VPerMeter + b.VPerMeter) * 0.5;
                    }
                }
                return texture >= 0 && texture < shown.Textures.Count;
            }

            /// <summary>A face down from a top edge, seen from both sides.</summary>
            private void Wall(OmsiGeneratedMesh mesh, double ax, double ay, double ah, double bx, double by, double bh, double drop, double uTop, double uBottom,
                double vA, double vB)
            {
                QuadWall(mesh, ax, ay, ah, bx, by, bh, drop, uTop, uBottom, vA, vB);
                var first = mesh.Positions.Count / 3 - 4;
                mesh.Triangles.AddRange(new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3 });
            }

            /// <summary>One face down from a top edge a→b; its front faces right of a→b.</summary>
            private void QuadWall(OmsiGeneratedMesh mesh, double ax, double ay, double ah, double bx, double by, double bh, double drop, double uTop, double uBottom,
                double vA, double vB)
            {
                var first = mesh.Positions.Count / 3;
                Vertex(mesh, ax, ay, ah, uTop, vA);
                Vertex(mesh, ax, ay, ah - drop, uBottom, vA);
                Vertex(mesh, bx, by, bh, uTop, vB);
                Vertex(mesh, bx, by, bh - drop, uBottom, vB);
                mesh.Triangles.AddRange(new[] { first, first + 1, first + 2, first + 2, first + 1, first + 3 });
            }

            // ---- Spline parts ----

            /// <summary>The main spline's strips <paramref name="strips"/> from piece station <paramref name="from"/> to <paramref name="to"/>, as the spline draws them.</summary>
            private void Spline(double from, double to, HashSet<int> strips)
            {
                if (to - from < 0.01 || strips.Count == 0)
                    return;
                var section = Section(mainSpline, frame.StartDistance + from, frame.StartDistance + to);
                Surfaces(section, mainProfile.WithStrips(strips.Contains));
            }

            /// <summary>
            /// A short straight lip of all the main road's strips beyond one end of the piece (<see cref="EndOverlap"/>), in the cross-section,
            /// gradient, cant and skew there, its texture coordinates running on: it slips under the adjoining spline, sinking by
            /// <see cref="EndOverlapDrop"/> towards its far edge, so no crack opens between the two meshes. Its near edge is the piece's end.
            /// </summary>
            private void EndLip(bool atStart)
            {
                var distance = frame.StartDistance + (atStart ? 0.0 : frame.Length);
                OmsiMapGeometry.GetLocalFrameAt(mainSpline, distance, out var end, out var heading);
                var headingDegrees = heading * 180.0 / Math.PI;
                var height = mainSpline.HeightAt(distance);
                var gradient = mainSpline.GradientAtPercent(distance);
                var cant = mainSpline.CantAtPercent(distance);
                double? skew = null;
                if (mainSpline.SkewStart.HasValue || mainSpline.SkewEnd.HasValue)
                {
                    var share = mainSpline.LengthMeters > 0.0 ? distance / mainSpline.LengthMeters : 0.0;
                    skew = (mainSpline.SkewStart ?? 0.0) * (1.0 - share) + (mainSpline.SkewEnd ?? 0.0) * share;
                }
                double startX = end.X, startY = end.Y;
                if (atStart)
                {
                    // The lip's start lies the overlap back along the road: walk a straight line from the end the other way.
                    var back = new OmsiSplineRecord { LocalX = end.X, LocalY = end.Y, HeadingDegrees = headingDegrees + 180.0, LengthMeters = EndOverlap };
                    OmsiMapGeometry.GetLocalFrameAt(back, EndOverlap, out var behind, out _);
                    startX = behind.X;
                    startY = behind.Y;
                }
                var from = atStart ? distance - EndOverlap : distance;
                var climb = gradient / 100.0 * EndOverlap;
                var lip = new OmsiSplineRecord
                {
                    AssetPath = mainSpline.AssetPath, Id = mainSpline.Id, LocalX = startX, LocalY = startY, HeadingDegrees = headingDegrees,
                    LengthMeters = EndOverlap, RadiusMeters = 0.0,
                    Height = atStart ? height - climb - EndOverlapDrop : height, EndHeight = atStart ? height : height + climb - EndOverlapDrop,
                    GradientStartPercent = gradient, GradientEndPercent = gradient, CantStartPercent = cant, CantEndPercent = cant, SkewStart = skew, SkewEnd = skew,
                    IsSplineH = true, IsMirrored = mainSpline.IsMirrored, ChainOffset = chain + from, AlignsTerrain = mainSpline.AlignsTerrain,
                    ScaleLengthMeters = mainSpline.ScaleLengthMeters ?? mainSpline.LengthMeters, ScaleStartMeters = mainSpline.ScaleStartMeters + from
                };
                Surfaces(lip, mainProfile.WithStrips(index => LipsOver(mainProfile.Strips[index])));
            }

            /// <summary>The surfaces of a spline in the main road's tile, moved into the piece's frame.</summary>
            private void Surfaces(OmsiSplineRecord section, OmsiSplineProfile profile)
            {
                foreach (var surface in OmsiSplineSurface.Build(section, profile, true))
                {
                    var mesh = MeshFor(profile.Textures[surface.TextureIndex], "main");
                    var first = mesh.Positions.Count / 3;
                    for (var index = 0; index < surface.VertexCount; index++)
                    {
                        Local(surface.Positions[index * 3], surface.Positions[index * 3 + 2], out var x, out var y);
                        Vertex(mesh, x, y, surface.Positions[index * 3 + 1] - frame.OriginHeight, surface.Uvs[index * 2], surface.Uvs[index * 2 + 1]);
                    }
                    foreach (var vertex in surface.Triangles)
                        mesh.Triangles.Add(first + vertex);
                }
            }

            /// <summary>Piece-local plan point of a point in the main spline's tile.</summary>
            private void Local(double tileX, double tileY, out double x, out double y)
            {
                double dx = tileX - frame.OriginTileX, dy = tileY - frame.OriginTileY;
                double sin = Math.Sin(frame.OriginHeadingRadians), cos = Math.Cos(frame.OriginHeadingRadians);
                x = dx * cos - dy * sin;
                y = dx * sin + dy * cos;
            }

            // ---- Polygons ----

            /// <summary>How a layer's widest strip lays its texture: u by t, v by s.</summary>
            /// <param name="side">The layer is the side road's (in <c>sideShown</c>), not the main road's; told, not guessed from the
            /// profile, since both roads may share one profile.</param>
            private Mapping MappingOf(OmsiCrossSectionLayer layer, bool side)
            {
                var shown = side ? sideShown : mainShown;
                var mapping = new Mapping { Side = side };
                if (layer == null)
                    return mapping;
                var best = -1.0;
                foreach (var stripIndex in OwnedStrips(layer, side))
                {
                    if (stripIndex < 0 || stripIndex >= shown.Strips.Count)
                        continue;
                    var strip = shown.Strips[stripIndex];
                    if (strip.TextureIndex < 0 || strip.TextureIndex >= shown.Textures.Count)
                        continue;
                    if (layer.TextureIndex >= 0 && strip.TextureIndex != layer.TextureIndex && best >= 0.0)
                        continue;
                    for (var index = 0; index + 1 < strip.Points.Count; index++)
                    {
                        var a = strip.Points[index];
                        var b = strip.Points[index + 1];
                        var width = Math.Abs(b.X - a.X);
                        var preferred = layer.TextureIndex < 0 || strip.TextureIndex == layer.TextureIndex;
                        if (width < OmsiSplineSurface.MinimumWidth || (width <= best && !(preferred && mapping.Texture != layer.TextureIndex)))
                            continue;
                        best = width;
                        mapping.Texture = strip.TextureIndex;
                        mapping.X0 = a.X;
                        mapping.U0 = a.U;
                        mapping.UPerMeter = (b.U - a.U) / (b.X - a.X);
                        mapping.VPerMeter = (a.VPerMeter + b.VPerMeter) * 0.5;
                        mapping.ScaleByLength = shown.Textures[strip.TextureIndex].ScaleByLength;
                    }
                }
                return mapping;
            }

            /// <summary>
            /// A ring laid out as triangles of at most <see cref="MaximumEdge"/>, facing up, in a layer's texture: u by t and v by s as the
            /// spline lays it (<paramref name="planar"/>: by the piece-local plan, which runs on past the corners), heights from
            /// <paramref name="height"/> (x, y, s, t), or in proportion along edges without one.
            /// </summary>
            private void Polygon(List<OmsiPiecePoint> ring, Mapping mapping, Func<double, double, double, double, double> height, bool planar, string part,
                List<double[]> plan = null)
            {
                if (mapping.Texture < 0)
                    return;
                var points = Pruned(ring);
                if (points.Count < 3)
                    return;
                if (OmsiRoadPieceLayout.SignedArea(points) < 0.0)
                    points.Reverse();
                var triangles = OmsiRoadPieceLayout.Triangulate(points);
                if (triangles.Count < points.Count - 2)
                    model.Warnings.Add("A " + part + " surface could not be laid out whole (" + triangles.Count.ToString(CultureInfo.InvariantCulture) + " of " +
                                       (points.Count - 2).ToString(CultureInfo.InvariantCulture) + " triangles).");
                var list = new List<int[]>();
                foreach (var triangle in triangles)
                {
                    var a = points[triangle[0]];
                    var b = points[triangle[1]];
                    var c = points[triangle[2]];
                    var cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                    // Slivers left where an outline runs nearly straight carry nothing to see.
                    if (Math.Abs(cross) < 2e-5)
                        continue;
                    list.Add(cross > 0.0 ? new[] { triangle[0], triangle[1], triangle[2] } : new[] { triangle[0], triangle[2], triangle[1] });
                }
                Refine(points, list, height);
                var shown = mapping.Side ? sideShown : mainShown;
                var texture = mapping.Own ?? shown.Textures[mapping.Texture];
                var mesh = MeshFor(texture, part);
                var first = mesh.Positions.Count / 3;
                var startV = mapping.VPerMeter * (chain + frame.StartDistance) * mainMirror;
                var whole = mapping.ScaleByLength ? 0.0 : Math.Floor(startV);
                foreach (var point in points)
                {
                    double s = point.S, t = point.T;
                    if (planar)
                    {
                        s = point.Y + frame.MouthStation;
                        t = point.X + frame.OriginT;
                    }
                    var u = mapping.U0 + (t - mapping.X0) * mapping.UPerMeter;
                    var v = mapping.ScaleByLength ? mainSpline.LengthShare(frame.StartDistance + s) * mapping.VPerMeter * mainMirror
                        : mapping.VPerMeter * (frame.StartDistance + s + chain) * mainMirror - whole;
                    Vertex(mesh, point.X, point.Y, point.H, u, v);
                }
                // Counter-clockwise in plan (x right, y forward) faces down in the model's frame; the faces are written the other way round.
                list.RemoveAll(triangle =>
                {
                    var a = points[triangle[0]];
                    var b = points[triangle[1]];
                    var c = points[triangle[2]];
                    return Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) < 2e-5;
                });
                foreach (var triangle in list)
                {
                    mesh.Triangles.AddRange(new[] { first + triangle[0], first + triangle[2], first + triangle[1] });
                    plan?.Add(new[]
                    {
                        points[triangle[0]].X, points[triangle[0]].Y, points[triangle[1]].X, points[triangle[1]].Y, points[triangle[2]].X, points[triangle[2]].Y
                    });
                }
            }

            /// <summary>The ring without points close to the one before and without points within half a centimetre of the line through their neighbours.</summary>
            private static List<OmsiPiecePoint> Pruned(List<OmsiPiecePoint> ring)
            {
                var points = new List<OmsiPiecePoint>();
                // Points closer than a centimetre to the one before make slivers; the first of them stays.
                bool Close(OmsiPiecePoint a, OmsiPiecePoint b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) < MergeDistance * MergeDistance;
                foreach (var point in ring)
                    if (points.Count == 0 || !Close(points[points.Count - 1], point))
                        points.Add(point);
                while (points.Count > 3 && Close(points[0], points[points.Count - 1]))
                    points.RemoveAt(points.Count - 1);
                var changed = true;
                while (changed && points.Count > 3)
                {
                    changed = false;
                    for (var index = 0; index < points.Count && points.Count > 3; index++)
                    {
                        var a = points[(index + points.Count - 1) % points.Count];
                        var b = points[index];
                        var c = points[(index + 1) % points.Count];
                        var cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                        var span = Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Y - a.Y) * (c.Y - a.Y));
                        var dot = (b.X - a.X) * (c.X - b.X) + (b.Y - a.Y) * (c.Y - b.Y);
                        if (Math.Abs(cross) <= MergeDistance * 0.5 * Math.Max(span, 1e-9) && dot >= 0.0 && Math.Abs(b.H - (a.H + c.H) * 0.5) < 0.02)
                        {
                            points.RemoveAt(index);
                            changed = true;
                            index--;
                        }
                    }
                }
                return points;
            }

            /// <summary>
            /// Splits the longest edge of the whole triangulation in both its triangles until no edge is longer than <see cref="MaximumEdge"/>;
            /// the triangulation stays conforming, so neighbouring triangles share every point.
            /// </summary>
            private void Refine(List<OmsiPiecePoint> points, List<int[]> triangles, Func<double, double, double, double, double> height)
            {
                OmsiPiecePoint Middle(OmsiPiecePoint pa, OmsiPiecePoint pb)
                {
                    double x = (pa.X + pb.X) * 0.5, y = (pa.Y + pb.Y) * 0.5;
                    frame.ToCurve(x, y, out var s, out var t);
                    var h = height != null ? height(x, y, s, t) : (pa.H + pb.H) * 0.5;
                    return new OmsiPiecePoint(s, t, x, y, h);
                }

                if (!OmsiEdgeRefinement.Refine(points, triangles, MaximumEdge * MaximumEdge, Middle, 200000))
                    throw new InvalidOperationException("A surface of the road piece could not be refined.");
            }

            /// <summary>
            /// The part of a ring where <paramref name="side"/> is not negative (Sutherland–Hodgman); new points lie on the edges, heights from
            /// <paramref name="height"/> where given. With <paramref name="curved"/> the cut points lie on the curve coordinate exactly; with
            /// <paramref name="alongCurve"/> as well the new edge between them (where the ring leaves the kept side and comes back) follows the
            /// curve too, in points <see cref="OmsiRoadPieceLayout.Step"/> apart, instead of running straight across a bend. That needs a
            /// <paramref name="side"/> linear in s and t, such as a line of constant t.
            /// </summary>
            private List<OmsiPiecePoint> Clip(List<OmsiPiecePoint> ring, Func<OmsiPiecePoint, double> side, Func<double, double, double, double, double> height,
                bool curved = true, bool alongCurve = false)
            {
                var result = new List<OmsiPiecePoint>();
                var exits = alongCurve ? new List<int>() : null;
                for (var index = 0; index < ring.Count; index++)
                {
                    var a = ring[index];
                    var b = ring[(index + 1) % ring.Count];
                    var da = side(a);
                    var db = side(b);
                    if (da >= 0.0)
                        result.Add(a);
                    if (da >= 0.0 != db >= 0.0 && Math.Abs(da - db) > 1e-12)
                    {
                        if (exits != null && da >= 0.0)
                            exits.Add(result.Count);
                        result.Add(Between(a, b, da / (da - db), height, curved));
                    }
                }
                if (exits == null || exits.Count == 0 || result.Count < 3)
                    return result;
                var followed = new List<OmsiPiecePoint>(result.Count);
                var exit = 0;
                for (var index = 0; index < result.Count; index++)
                {
                    followed.Add(result[index]);
                    if (exit < exits.Count && exits[exit] == index)
                    {
                        exit++;
                        AlongCurve(result[index], result[(index + 1) % result.Count], side, height, followed);
                    }
                }
                return followed;
            }

            /// <summary>
            /// Adds the points between two points of a cut, without either, along the straight line between them in curve coordinates, so
            /// the edge follows the bend; nothing where that line is straight in plan as well (on a straight piece, or across a bend). Their
            /// heights are taken a millimetre into the kept side across t: where the surface steps on the cut, such as at the foot of a
            /// lowered kerb, the edge keeps the height of its own side.
            /// </summary>
            private void AlongCurve(OmsiPiecePoint from, OmsiPiecePoint to, Func<OmsiPiecePoint, double> side,
                Func<double, double, double, double, double> height, List<OmsiPiecePoint> into)
            {
                var count = OmsiRoadPieceLayout.StepCount(Math.Abs(to.S - from.S) / OmsiRoadPieceLayout.Step - 1e-9);
                if (count < 2)
                    return;
                frame.ToLocal((from.S + to.S) * 0.5, (from.T + to.T) * 0.5, out var middleX, out var middleY);
                var bulge = Math.Sqrt(Math.Pow(middleX - (from.X + to.X) * 0.5, 2) + Math.Pow(middleY - (from.Y + to.Y) * 0.5, 2));
                if (bulge < MergeDistance * 0.1)
                    return;
                const double inside = MergeDistance * 0.1;
                for (var step = 1; step < count; step++)
                {
                    var share = (double)step / count;
                    var s = from.S + (to.S - from.S) * share;
                    var t = from.T + (to.T - from.T) * share;
                    frame.ToLocal(s, t, out var x, out var y);
                    var kept = t;
                    if (side(new OmsiPiecePoint(s, t + inside, x, y, 0.0)) > 0.0)
                        kept = t + inside;
                    else if (side(new OmsiPiecePoint(s, t - inside, x, y, 0.0)) > 0.0)
                        kept = t - inside;
                    double h;
                    if (height == null)
                        h = from.H + (to.H - from.H) * share;
                    else
                    {
                        frame.ToLocal(s, kept, out var keptX, out var keptY);
                        h = height(keptX, keptY, s, kept);
                    }
                    into.Add(new OmsiPiecePoint(s, t, x, y, h));
                }
            }

            private OmsiPiecePoint Between(OmsiPiecePoint a, OmsiPiecePoint b, double share, Func<double, double, double, double, double> height, bool curved)
            {
                var s = a.S + (b.S - a.S) * share;
                var t = a.T + (b.T - a.T) * share;
                double x, y;
                if (curved)
                    frame.ToLocal(s, t, out x, out y);
                else
                {
                    x = a.X + (b.X - a.X) * share;
                    y = a.Y + (b.Y - a.Y) * share;
                }
                var h = height != null ? height(x, y, s, t) : a.H + (b.H - a.H) * share;
                return new OmsiPiecePoint(s, t, x, y, h);
            }

            /// <summary>The part of a line from (<paramref name="fromStart"/>) or up to a station.</summary>
            private List<OmsiPiecePoint> CutLine(List<OmsiPiecePoint> line, double station, bool fromStart, Func<double, double, double, double, double> height)
            {
                var result = new List<OmsiPiecePoint>();
                for (var index = 0; index < line.Count; index++)
                {
                    var point = line[index];
                    var keep = fromStart ? point.S >= station - 1e-9 : point.S <= station + 1e-9;
                    if (index > 0)
                    {
                        var previous = line[index - 1];
                        var keptBefore = fromStart ? previous.S >= station - 1e-9 : previous.S <= station + 1e-9;
                        if (keep != keptBefore && Math.Abs(point.S - previous.S) > 1e-12)
                            result.Add(Between(previous, point, (station - previous.S) / (point.S - previous.S), height, true));
                    }
                    if (keep)
                        result.Add(point);
                }
                return result;
            }

            /// <summary>The line with a point added at each of <paramref name="stations"/> it passes between two of its points.</summary>
            private List<OmsiPiecePoint> WithStations(List<OmsiPiecePoint> line, IReadOnlyList<double> stations, Func<double, double, double, double, double> height)
            {
                var result = new List<OmsiPiecePoint>();
                for (var index = 0; index < line.Count; index++)
                {
                    if (index > 0)
                    {
                        var previous = line[index - 1];
                        var point = line[index];
                        var low = Math.Min(previous.S, point.S);
                        var high = Math.Max(previous.S, point.S);
                        var inside = new List<double>();
                        foreach (var station in stations)
                            if (station > low + 1e-6 && station < high - 1e-6)
                                inside.Add(station);
                        inside.Sort();
                        if (point.S < previous.S)
                            inside.Reverse();
                        foreach (var station in inside)
                            result.Add(Between(previous, point, (station - previous.S) / (point.S - previous.S), height, true));
                    }
                    result.Add(line[index]);
                }
                return result;
            }

            // ---- Meshes ----

            private OmsiGeneratedMesh MeshFor(OmsiSplineTexture texture, string part)
            {
                var key = texture.Path + "|" + (texture.UsesAlpha ? "alpha" : "solid");
                if (meshByKey.TryGetValue(key, out var mesh))
                    return mesh;
                mesh = new OmsiGeneratedMesh { Texture = TextureName(texture.Path), UsesAlpha = texture.UsesAlpha };
                meshByKey.Add(key, mesh);
                meshes.Add(mesh);
                return mesh;
            }

            /// <summary>
            /// The file name a texture gets in the object's folder: its own, or with <c>_2</c>, <c>_3</c> ... when a texture of the same
            /// name (or the same name before the extension, which its .dds shares) from another folder has it already.
            /// </summary>
            private string TextureName(string path)
            {
                if (textureNames.TryGetValue(path, out var known))
                    return known;
                var name = Path.GetFileName(path);
                var stem = Path.GetFileNameWithoutExtension(name);
                var extension = Path.GetExtension(name);
                var candidate = name;
                for (var number = 2; usedStems.Contains(Path.GetFileNameWithoutExtension(candidate)); number++)
                    candidate = stem + "_" + number.ToString(CultureInfo.InvariantCulture) + extension;
                usedStems.Add(Path.GetFileNameWithoutExtension(candidate));
                textureNames.Add(path, candidate);
                textures.Add(path);
                return candidate;
            }

            private readonly Dictionary<string, string> textureNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> usedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            private static void Vertex(OmsiGeneratedMesh mesh, double x, double y, double height, double u, double v)
            {
                // The model's frame: x right, y up, z forward.
                mesh.Positions.Add(x);
                mesh.Positions.Add(height);
                mesh.Positions.Add(y);
                mesh.Uvs.Add(u);
                mesh.Uvs.Add(v);
            }

            // ---- Connections and files ----

            private void Connections()
            {
                var radius = frame.Radius;
                double HeadingAt(double s) => radius == 0.0 ? 0.0 : (s - frame.MouthStation) / radius;
                foreach (var end in new[] { 0.0, frame.Length })
                {
                    frame.ToLocal(end, 0.0, out var x, out var y);
                    var heading = HeadingAt(end) * 180.0 / Math.PI + (end == 0.0 ? 180.0 : 0.0);
                    model.Connections.Add(new OmsiRoadPieceConnection
                    {
                        ProfilePath = definition.ProfilePath, X = x, Y = y, Height = mainSpline.HeightAt(frame.StartDistance + end) - frame.OriginHeight,
                        HeadingDegrees = Normalize(heading)
                    });
                }
                var arm = layout.Arm;
                model.Connections.Add(new OmsiRoadPieceConnection
                {
                    ProfilePath = mouth.ProfilePath, X = arm.Port.X, Y = arm.Port.Y, Height = arm.Port.H,
                    HeadingDegrees = Normalize(Math.Atan2(arm.DirectionX, arm.DirectionY) * 180.0 / Math.PI)
                });
                model.Meshes.AddRange(meshes);
            }

            private static double Normalize(double degrees)
            {
                var result = degrees % 360.0;
                if (result < 0.0)
                    result += 360.0;
                return Math.Abs(result - 360.0) < 1e-9 ? 0.0 : result;
            }

            /// <summary>
            /// Adds the markings of a set as meshes after the piece's own, on the surface of the frame, with worn textures of their own
            /// after <paramref name="wearSeed"/> written into the object's folder (as a star junction has them), laid on the ground
            /// (<see cref="OmsiMarkingWear.MapUvs"/>). A profile texture of the same name, such as the road
            /// builder's own marking texture, keeps its name; the markings' file then takes the next free one (<c>_2</c>, ...).
            /// </summary>
            public void AddMarkings(IOmsiMarkingFrame markingFrame, OmsiMarkingSet set, uint wearSeed)
            {
                var added = new List<OmsiGeneratedMesh>();
                OmsiJunctionMarkings.AddMeshes(markingFrame, set, added);
                foreach (var mesh in added)
                {
                    var name = mesh.Texture;
                    OmsiMarkingWear.MapUvs(mesh);
                    if (!ownFiles.TryGetValue(name, out var file))
                    {
                        var stem = Path.GetFileNameWithoutExtension(name);
                        var extension = Path.GetExtension(name);
                        file = name;
                        for (var number = 2; usedStems.Contains(Path.GetFileNameWithoutExtension(file)); number++)
                            file = stem + "_" + number.ToString(CultureInfo.InvariantCulture) + extension;
                        usedStems.Add(Path.GetFileNameWithoutExtension(file));
                        ownFiles.Add(name, file);
                        ownFileBytes.Add(file, OmsiJunctionMarkings.MarkingBitmap(name, wearSeed));
                    }
                    mesh.Texture = file;
                    meshes.Add(mesh);
                    model.Meshes.Add(mesh);
                }
            }

            /// <summary>The textures of the markings by the name the markings give them, and the files they are written to.</summary>
            private readonly Dictionary<string, string> ownFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            private readonly Dictionary<string, byte[]> ownFileBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            public OmsiGeneratedObject Write(string friendlyName, OmsiRoadPieceDefinition written, IEnumerable<OmsiJunctionPath> paths)
            {
                var generated = new OmsiGeneratedObject { Model = OmsiXWriter.Write(meshes) };
                generated.Textures.AddRange(textures);
                foreach (var path in textures)
                    if (!string.Equals(textureNames[path], Path.GetFileName(path), StringComparison.Ordinal))
                        generated.TextureNames.Add(path, textureNames[path]);
                foreach (var pair in ownFileBytes)
                    generated.Files["texture\\" + pair.Key] = pair.Value;
                var sco = new StringBuilder();
                sco.Append("Made by OMSI MapWorks: a road piece in the profile ").Append((definition.ProfilePath ?? string.Empty).Trim())
                    .Append(" with one mouth.\r\n");
                sco.Append(written.Write());
                sco.Append("\r\n");
                Block(sco, "friendlyname", string.IsNullOrWhiteSpace(friendlyName) ? "Road piece" : friendlyName.Trim());
                Block(sco, "groups", "1", "Mapforge");
                Block(sco, "rendertype", "surface");
                Block(sco, "fixed");
                Block(sco, "surface");
                foreach (var connection in model.Connections)
                    Block(sco, "splinehelper", (connection.ProfilePath ?? string.Empty).Trim(), OmsiXWriter.Number(connection.X),
                        OmsiXWriter.Number(connection.Height), OmsiXWriter.Number(connection.Y), OmsiXWriter.Number(connection.HeadingDegrees), "0", "0");
                if (paths != null)
                    foreach (var path in paths)
                    {
                        Block(sco, "path", OmsiXWriter.Number(path.X), OmsiXWriter.Number(path.Y), OmsiXWriter.Number(path.Height),
                            OmsiXWriter.Number(path.HeadingDegrees), OmsiXWriter.Number(path.RadiusMeters), OmsiXWriter.Number(path.LengthMeters),
                            OmsiXWriter.Number(path.GradientStart), OmsiXWriter.Number(path.GradientEnd), path.Kind.ToString(CultureInfo.InvariantCulture),
                            OmsiXWriter.Number(path.Width), path.Direction.ToString(CultureInfo.InvariantCulture), path.Blinker.ToString(CultureInfo.InvariantCulture));
                        if (path.Kind == OmsiSplineCategories.RailLane)
                            Block(sco, "rail_enh", OmsiRoadTypeWriter.StreetTrack);
                    }
                Block(sco, "mesh", "model.x");
                // One material per texture: a texture whose alpha cuts it is drawn in two passes ([matl_alpha] 1).
                var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var mesh in meshes)
                {
                    seen.TryGetValue(mesh.Texture ?? string.Empty, out var place);
                    seen[mesh.Texture ?? string.Empty] = place + 1;
                    if (!mesh.UsesAlpha)
                        continue;
                    Block(sco, "matl", mesh.Texture, place.ToString(CultureInfo.InvariantCulture));
                    Block(sco, "matl_alpha", "1");
                }
                Block(sco, "collision_mesh", "model.x");
                generated.Sco = sco.ToString();
                return generated;
            }

            private static void Block(StringBuilder text, string name, params string[] lines)
            {
                text.Append('[').Append(name).Append("]\r\n");
                foreach (var line in lines)
                    text.Append(line).Append("\r\n");
                text.Append("\r\n");
            }
        }
    }
}
