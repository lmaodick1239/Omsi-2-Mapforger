using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The AI paths of a road piece (ADR 106, M1 step 6): the path network runs from the main road through the piece on to the main road and
    /// between main road and side road both ways; lanes end exactly where the splines' lanes start; keys keep their indices when the piece is
    /// made again; rules, tracks and station links follow the new indices or block.
    /// </summary>
    public sealed class OmsiRoadPiecePathsTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        /// <summary>A piece set into a map: the main spline cut before and after it, the piece object, the side spline at its port.</summary>
        private sealed class World
        {
            public OmsiRoadPieceDefinition Definition;
            public OmsiRoadPieceModel Model;
            public OmsiSplineRecord Before, After, Side;
            public OmsiObjectRecord Piece;
            public OmsiSceneryObject Scenery;
            public OmsiSplineProfile MainProfile, SideProfile;
            public List<OmsiMapPath> Paths;
            public OmsiPathNetwork Network;

            public IEnumerable<OmsiMapPath> Of(int element) => Paths.Where(path => path.ElementId == element);
        }

        private const int BeforeId = 1, AfterId = 2, SideId = 3, PieceId = 9;

        private static World Make(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline, ICollection<string> connections = null)
        {
            return Make(Sli(main), Sli(side), definition, spline, connections);
        }

        private static World MakeFrom(byte[] mainSli, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline)
        {
            return Make(mainSli, Sli(OmsiRoadPieceLayoutTests.WideSide), definition, spline, null);
        }

        private static World Make(byte[] mainSli, byte[] sideSli, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline, ICollection<string> connections)
        {
            spline.AssetPath = MainPath;
            // The side spline starts at the port; with it the arm may ramp to it and move the port, so it is placed again until it stays.
            OmsiSplineRecord sideSpline = null;
            OmsiRoadPieceModel model = null;
            for (var round = 0; round < 5; round++)
            {
                model = OmsiRoadPieceGenerator.Build(definition, mainSli, sideSli, spline, sideSpline, "Test piece", connections);
                Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
                var arm = model.Layout.Arm;
                if (sideSpline != null && Math.Abs(sideSpline.LocalX - arm.PortTileX) < 1e-6 && Math.Abs(sideSpline.LocalY - arm.PortTileY) < 1e-6)
                    break;
                sideSpline = new OmsiSplineRecord
                {
                    AssetPath = SidePath, Id = SideId, LocalX = arm.PortTileX, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI,
                    Height = arm.PortHeight, LengthMeters = 40, GradientStartPercent = arm.PortGradientPercent, GradientEndPercent = arm.PortGradientPercent,
                    CantStartPercent = arm.PortCantPercent, CantEndPercent = arm.PortCantPercent, IsMirrored = definition.Mouths[0].Mirrored
                };
            }
            var world = new World
            {
                Definition = definition, Model = model, Side = sideSpline, MainProfile = OmsiSplineProfile.Parse(mainSli, MainPath),
                SideProfile = OmsiSplineProfile.Parse(sideSli, SidePath),
                Scenery = OmsiSceneryObject.Parse(OmsiTextFile.Encode(model.Generated.Sco, OmsiTextEncoding.Windows1252))
            };
            world.Before = OmsiRoadPieceGenerator.Section(spline, 0.0, definition.StartStation);
            world.Before.Id = BeforeId;
            world.After = OmsiRoadPieceGenerator.Section(spline, definition.EndStation, spline.LengthMeters);
            world.After.Id = AfterId;
            var frame = model.Layout.Frame;
            world.Piece = new OmsiObjectRecord
            {
                AssetPath = @"Sceneryobjects\Test\piece.sco", Id = PieceId, LocalX = frame.OriginTileX, LocalY = frame.OriginTileY, Height = frame.OriginHeight,
                HeadingDegrees = frame.OriginHeadingRadians * 180.0 / Math.PI
            };
            var tile = new OmsiTileSummary { X = 0, Y = 0, IsAvailable = true };
            tile.Splines.Add(world.Before);
            tile.Splines.Add(world.After);
            tile.Splines.Add(sideSpline);
            tile.Objects.Add(world.Piece);
            var summary = new OmsiMapSummary();
            summary.Tiles.Add(tile);
            world.Paths = OmsiMapPaths.OfTile(summary, tile, asset => world.Scenery,
                asset => string.Equals(asset, MainPath, StringComparison.OrdinalIgnoreCase) ? world.MainProfile : world.SideProfile);
            OmsiMapPaths.FindOpenEnds(world.Paths);
            world.Network = OmsiPathNetwork.Build(world.Paths);
            return world;
        }

        private static World Street(OmsiRoadPieceSide side = OmsiRoadPieceSide.Right, double angle = 90, double radius = 0, double upstreamRadius = 8,
            bool mirrored = false)
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 140, 80, side, angle);
            definition.Mouths[0].Upstream.Radius = upstreamRadius;
            var spline = OmsiRoadPieceLayoutTests.Spline(180, radius, 3, 5, 2.5, 1.5);
            spline.IsMirrored = mirrored;
            return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.WideSide, definition, spline);
        }

        /// <summary>The piece made again from its own .sco with other turns (null: all of them).</summary>
        private static OmsiRoadPieceModel Again(OmsiRoadPieceModel model, ICollection<string> connections, Action<OmsiRoadPieceDefinition> change = null)
        {
            var definition = OmsiRoadPieceDefinition.Parse(model.Generated.Sco);
            change?.Invoke(definition);
            var spline = OmsiRoadPieceLayoutTests.Spline(180, 0, 3, 5, 2.5, 1.5);
            spline.AssetPath = MainPath;
            var again = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.Street), Sli(OmsiRoadPieceLayoutTests.WideSide), spline, null,
                "Test piece", connections);
            Assert.IsTrue(again.IsBuilt, string.Join(Environment.NewLine, again.Errors));
            return again;
        }

        private static bool IsMainLaneKey(string key)
        {
            return !key.Contains(">") && (key.StartsWith("0.0.", StringComparison.Ordinal) || key.StartsWith("f0.0.", StringComparison.Ordinal));
        }

        private static HashSet<OmsiLane> Reach(World world, OmsiLane from)
        {
            var seen = new HashSet<OmsiLane> { from };
            var queue = new Queue<OmsiLane>();
            queue.Enqueue(from);
            while (queue.Count > 0)
                foreach (var next in world.Network.NextOf(queue.Dequeue()))
                    if (seen.Add(next))
                        queue.Enqueue(next);
            return seen;
        }

        private static List<OmsiLane> LanesOf(World world, int element, bool? forward = null)
        {
            return world.Network.Lanes.Where(lane => lane.Path.ElementId == element && (!forward.HasValue || lane.Forward == forward.Value)).ToList();
        }

        private static IEnumerable<World> Worlds()
        {
            yield return Street();
            yield return Street(OmsiRoadPieceSide.Left);
            yield return Street(OmsiRoadPieceSide.Right, 60, 150);
            yield return Street(OmsiRoadPieceSide.Left, 120, -150);
            yield return Street(OmsiRoadPieceSide.Right, 90, 0, 8, true);
            yield return Street(OmsiRoadPieceSide.Left, 70, -150, 8, true);
        }

        [Test]
        public void TheNetworkRunsThroughThePieceAndIntoAndOutOfTheSideRoad()
        {
            foreach (var world in Worlds())
            {
                var label = world.Definition.Mouths[0].Side + " " + world.Definition.Mouths[0].AngleDegrees + (world.Before.IsMirrored ? " mirrored" : string.Empty);
                // Main road through the piece both ways.
                var beforeOut = world.Network.Lanes.Where(lane => lane.Path.ElementId == BeforeId && lane.Path.Kind == 0 && lane.Path.Direction == 0).ToList();
                var afterBack = world.Network.Lanes.Where(lane => lane.Path.ElementId == AfterId && lane.Path.Kind == 0 && lane.Path.Direction == 1).ToList();
                Assert.IsNotEmpty(beforeOut, label);
                Assert.IsNotEmpty(afterBack, label);
                var sideOut = world.Network.Lanes.Where(lane => lane.Path.ElementId == SideId && lane.Forward).ToList();
                var sideIn = world.Network.Lanes.Where(lane => lane.Path.ElementId == SideId && !lane.Forward).ToList();
                Assert.IsNotEmpty(sideOut, label);
                Assert.IsNotEmpty(sideIn, label);
                foreach (var lane in beforeOut)
                {
                    var reached = Reach(world, lane);
                    Assert.IsTrue(reached.Any(other => other.Path.ElementId == AfterId), label + ": main road on through the piece");
                    Assert.IsTrue(reached.Any(other => sideOut.Contains(other)), label + ": from the main road into the side road");
                }
                foreach (var lane in afterBack)
                {
                    var reached = Reach(world, lane);
                    Assert.IsTrue(reached.Any(other => other.Path.ElementId == BeforeId), label + ": main road back through the piece");
                    Assert.IsTrue(reached.Any(other => sideOut.Contains(other)), label + ": the other way into the side road");
                }
                foreach (var lane in sideIn)
                {
                    var reached = Reach(world, lane);
                    Assert.IsTrue(reached.Any(other => other.Path.ElementId == AfterId && other.Path.Direction == 0), label + ": out of the side road one way");
                    Assert.IsTrue(reached.Any(other => other.Path.ElementId == BeforeId && other.Path.Direction == 1), label + ": out of the side road the other way");
                }
                // Inside the piece no path ends unjoined: every end meets a path of the piece or a spline's lane.
                foreach (var path in world.Of(PieceId))
                {
                    var key = world.Model.Paths.Keys[path.PathIndex];
                    Assert.IsFalse(path.OpenStart, label + ": " + key + " starts open");
                    Assert.IsFalse(path.OpenEnd, label + ": " + key + " ends open");
                }
            }
        }

        [Test]
        public void LanesMeetTheSplinesLanesExactly()
        {
            foreach (var world in Worlds())
            {
                var label = world.Definition.Mouths[0].Side + " " + world.Definition.Mouths[0].AngleDegrees;
                var ends = new List<KeyValuePair<OmsiMapPoint, OmsiMapPath>>();
                foreach (var path in world.Of(PieceId))
                {
                    ends.Add(new KeyValuePair<OmsiMapPoint, OmsiMapPath>(path.Points[0], path));
                    ends.Add(new KeyValuePair<OmsiMapPoint, OmsiMapPath>(path.Points[path.Points.Length - 1], path));
                }
                // Each spline lane's end at the piece: the end of the main road before it, the start after it, the side road's start at the port.
                var count = 0;
                foreach (var spline in world.Paths.Where(path => path.OnSpline))
                {
                    var last = spline.ElementId == BeforeId;
                    var point = last ? spline.Points[spline.Points.Length - 1] : spline.Points[0];
                    var height = last ? spline.EndHeight : spline.StartHeight;
                    var best = ends.Where(end => end.Value.Kind == spline.Kind).OrderBy(end => Distance(end.Key, point)).First();
                    var key = world.Model.Paths.Keys[best.Value.PathIndex];
                    Assert.Less(Distance(best.Key, point), 0.05, label + " " + key);
                    var path = best.Value;
                    var atStart = Distance(path.Points[0], best.Key) < 1e-9;
                    Assert.AreEqual(height, atStart ? path.StartHeight : path.EndHeight, 0.05, label + " " + key);
                    // Both run in line through the shared point, by their exact tangents (pedestrian paths may meet at an angle).
                    var record = spline.ElementId == BeforeId ? world.Before : spline.ElementId == AfterId ? world.After : world.Side;
                    OmsiMapGeometry.GetLocalFrameAt(record, last ? record.LengthMeters : 0.0, out _, out var tangent);
                    var made = world.Model.Paths.Paths[path.PathIndex];
                    var local = atStart ? made.HeadingDegrees
                        : made.RadiusMeters == 0.0 ? made.HeadingDegrees : made.HeadingDegrees + made.LengthMeters / made.RadiusMeters * 180.0 / Math.PI;
                    var turn = Math.Abs(OmsiRoadPlanner.Normalize(local + world.Piece.HeadingDegrees - tangent * 180.0 / Math.PI));
                    if (spline.Kind != 1)
                        Assert.Less(Math.Min(turn, 180.0 - turn), 1.0, label + " " + key);
                    count++;
                }
                Assert.AreEqual(world.MainProfile.Lanes.Count * 2 + world.SideProfile.Lanes.Count, count, label);
            }
        }

        private static double Distance(OmsiMapPoint a, OmsiMapPoint b)
        {
            return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        }

        [Test]
        public void TurnsHaveIndicatorsAndPiecesAreCutAtMostTwice()
        {
            var world = Street();
            var paths = world.Model.Paths;
            // Right-hand traffic, the mouth on the right: the lane along the spline turns right into it, the lane against it turns left.
            var keys = paths.Keys;
            var right = keys.Where(key => key.StartsWith("0.0.", StringComparison.Ordinal) && key.Contains(">0.2.")).ToList();
            var left = keys.Where(key => key.StartsWith("0.1.", StringComparison.Ordinal) && key.Contains(">0.2.")).ToList();
            Assert.IsNotEmpty(right);
            Assert.IsNotEmpty(left);
            Assert.IsTrue(right.All(key => paths[key].Blinker == 3), string.Join(" ", right));
            Assert.IsTrue(left.All(key => paths[key].Blinker == 2), string.Join(" ", left));
            // Each turn is two arcs.
            foreach (var key in keys.Where(key => key.Contains(">") && !key.StartsWith("f", StringComparison.Ordinal)))
                Assert.IsTrue(key.EndsWith(".0", StringComparison.Ordinal) || key.EndsWith(".1", StringComparison.Ordinal), key);
            // Main lanes: at most three parts.
            foreach (var lane in Enumerable.Range(0, world.MainProfile.Lanes.Count))
                Assert.LessOrEqual(keys.Count(key => key.StartsWith("0.0." + lane + ".", StringComparison.Ordinal) && !key.Contains(">")), 3);
            CollectionAssert.AllItemsAreUnique(keys);
        }

        [Test]
        public void PathsFollowTheRoadsGradientAndCant()
        {
            var world = Street(OmsiRoadPieceSide.Right, 90, 150);
            foreach (var path in world.Model.Paths.Paths)
            {
                Assert.IsFalse(double.IsNaN(path.GradientStart) || double.IsNaN(path.GradientEnd));
                Assert.Less(Math.Abs(path.GradientStart), 0.2);
            }
            // The main lanes climb with the spline: 3 to 5 %.
            var lane = world.Model.Paths.Keys.First(key => key.StartsWith("0.0.", StringComparison.Ordinal) && !key.Contains(">"));
            Assert.Greater(Math.Abs(world.Model.Paths[lane].GradientStart), 0.02);
        }

        [Test]
        public void MakingThePieceAgainWithAnotherCornerKeepsTheIndices()
        {
            var first = Street();
            var definition = OmsiRoadPieceDefinition.Parse(first.Model.Generated.Sco);
            CollectionAssert.AreEqual(first.Model.Paths.Keys, definition.PathKeys);
            definition.Mouths[0].Upstream.Radius = 12;
            definition.Mouths[0].Downstream.Radius = 5;
            var spline = OmsiRoadPieceLayoutTests.Spline(180, 0, 3, 5, 2.5, 1.5);
            spline.AssetPath = MainPath;
            var again = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.Street), Sli(OmsiRoadPieceLayoutTests.WideSide), spline, first.Side,
                "Test piece");
            Assert.IsTrue(again.IsBuilt, string.Join(Environment.NewLine, again.Errors));
            Assert.IsTrue(again.Paths.Mapping.KeepsIndices);
            CollectionAssert.AreEqual(first.Model.Paths.Keys, again.Paths.Keys);
            Assert.IsEmpty(again.Paths.Mapping.Removed);
            Assert.IsEmpty(again.Paths.Mapping.Added);
            // The corner moved, so the paths round it are not the same.
            Assert.AreNotEqual(first.Model.Generated.Sco, again.Generated.Sco);
        }

        [Test]
        public void AKeyThatGoesMovesTheLaterPathsUpAndNewKeysComeLast()
        {
            var first = Street();
            var keys = first.Model.Paths.Keys;
            // Only the right turn of lane 2 into the side road's lane 2 and its way back are kept, the rest of the turns go.
            var all = keys.Where(key => key.Contains(">") && !key.StartsWith("f", StringComparison.Ordinal)).Select(key => key.Substring(0, key.LastIndexOf('.'))).Distinct().ToList();
            var kept = all.Take(2).Select(way => way.Replace("0.", string.Empty)).ToList();
            var definition = OmsiRoadPieceDefinition.Parse(first.Model.Generated.Sco);
            var spline = OmsiRoadPieceLayoutTests.Spline(180, 0, 3, 5, 2.5, 1.5);
            spline.AssetPath = MainPath;
            var again = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.Street), Sli(OmsiRoadPieceLayoutTests.WideSide), spline, first.Side,
                "Test piece", new HashSet<string>(kept));
            Assert.IsTrue(again.IsBuilt, string.Join(Environment.NewLine, again.Errors));
            var mapping = again.Paths.Mapping;
            Assert.IsNotEmpty(mapping.Removed);
            Assert.IsFalse(mapping.KeepsIndices);
            for (var index = 0; index < keys.Count; index++)
            {
                var now = mapping.NewIndexOf(index);
                if (mapping.Removed.Contains(keys[index]))
                    Assert.AreEqual(-1, now);
                else
                    Assert.AreEqual(keys[index], again.Paths.Keys[now]);
            }
            // The kept paths keep their order.
            var order = keys.Where(key => !mapping.Removed.Contains(key)).ToList();
            CollectionAssert.AreEqual(order, again.Paths.Keys.Take(order.Count).ToList());
        }

        [Test]
        public void TheSameDefinitionMakesTheSameFile()
        {
            var first = Street(OmsiRoadPieceSide.Left, 70, -150);
            var second = Street(OmsiRoadPieceSide.Left, 70, -150);
            Assert.AreEqual(first.Model.Generated.Sco, second.Model.Generated.Sco);
            // Made again from its own .sco, the piece writes the same file.
            var definition = OmsiRoadPieceDefinition.Parse(first.Model.Generated.Sco);
            var spline = OmsiRoadPieceLayoutTests.Spline(180, -150, 3, 5, 2.5, 1.5);
            spline.AssetPath = MainPath;
            var again = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.Street), Sli(OmsiRoadPieceLayoutTests.WideSide), spline, first.Side,
                "Test piece");
            Assert.AreEqual(first.Model.Generated.Sco, again.Generated.Sco);
        }

        [Test]
        public void TurnsAcrossARaisedMedianAreNotMade()
        {
            const string divided = "walk 2.5 | drive 3.25 back | median 2 | drive 3.25 | walk 2.5";
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 100, 60, OmsiRoadPieceSide.Right, 90);
            var world = Make(divided, OmsiRoadPieceLayoutTests.WideSide, definition, OmsiRoadPieceLayoutTests.Spline(140));
            var keys = world.Model.Paths.Keys;
            Assert.IsTrue(keys.Any(key => key.StartsWith("0.0.", StringComparison.Ordinal) && key.Contains(">0.2.")), "right turns are made");
            Assert.IsFalse(keys.Any(key => key.StartsWith("0.1.", StringComparison.Ordinal) && key.Contains(">0.2.")), "no left turn in");
            Assert.IsFalse(keys.Any(key => key.StartsWith("0.2.", StringComparison.Ordinal) && key.Contains(">0.0.")), "no left turn out");
            Assert.IsTrue(world.Model.Warnings.Any(warning => warning.Contains("raised median")), string.Join(Environment.NewLine, world.Model.Warnings));
        }

        [Test]
        public void FootpathsGoRoundTheCornersOrEndThereWithAWarning()
        {
            var world = Street();
            Assert.IsTrue(world.Model.Paths.Keys.Any(key => key.StartsWith("f0.0.", StringComparison.Ordinal) && key.Contains(">0.2.")), "round the upstream corner");
            Assert.IsTrue(world.Model.Paths.Keys.Any(key => key.StartsWith("f0.2.", StringComparison.Ordinal) && key.Contains(">0.1.")), "round the downstream corner");
            // A side road without sidewalks: the main road's sidewalk ends at both corners, with warnings.
            var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Left, 60);
            var narrow = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.NarrowSide, definition, OmsiRoadPieceLayoutTests.Spline(100));
            Assert.IsFalse(narrow.Model.Paths.Keys.Any(key => key.StartsWith("f", StringComparison.Ordinal) && key.Contains(">")));
            var warnings = narrow.Model.Warnings.Where(warning => warning.StartsWith("The footpath", StringComparison.Ordinal) && warning.Contains("ends at the")).ToList();
            Assert.AreEqual(2, warnings.Count, string.Join(Environment.NewLine, narrow.Model.Warnings));
            // The parts before and after a corner the layer ends at have their own keys (3 and 5), not those of a lane that runs on (0 to 2).
            Assert.IsTrue(narrow.Model.Paths.Keys.Contains("f0.0.0.3") && narrow.Model.Paths.Keys.Contains("f0.0.0.5"), string.Join(" ", narrow.Model.Paths.Keys));
            Assert.IsFalse(narrow.Model.Paths.Keys.Contains("f0.0.0.0"));
        }

        private static World SidewalkAcross(double setback)
        {
            // The street's right sidewalk runs on across the mouth (the A1 cycle path has no [path] in its .sli, so a sidewalk stands in).
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 140, 80, OmsiRoadPieceSide.Right, 90);
            var sidewalk = OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.Street).RightSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross, setback);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross, setback);
            return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.WideSide, definition, OmsiRoadPieceLayoutTests.Spline(180));
        }

        [Test]
        public void ALayerAcrossTheMouthRunsOnInFixedParts()
        {
            var plain = SidewalkAcross(0.0);
            var lane = plain.MainProfile.Lanes.FindLastIndex(item => item.Kind == 1);
            var prefix = "f0.0." + lane + ".";
            // Without a setback the lane runs on like a main lane, cut at both corners.
            var parts = plain.Model.Paths.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            CollectionAssert.AreEquivalent(new[] { prefix + "0", prefix + "1", prefix + "2" }, parts, string.Join(" ", plain.Model.Paths.Keys));
            Assert.AreEqual(plain.Definition.Length, parts.Sum(key => plain.Model.Paths[key].LengthMeters), 1e-6);
            // With a setback: arcs before, between and after, four pieces through each S-bend; keys of their own, so none of the plain ones stays.
            var set = SidewalkAcross(2.0);
            var setParts = set.Model.Paths.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var expected = new List<string> { prefix + "6", prefix + "7", prefix + "8" };
            for (var piece = 0; piece < OmsiRoadPiecePaths.BendPieces; piece++)
            {
                expected.Add(prefix + (10 + piece));
                expected.Add(prefix + (20 + piece));
            }
            CollectionAssert.AreEquivalent(expected, setParts, string.Join(" ", set.Model.Paths.Keys));
            foreach (var world in new[] { plain, set })
                foreach (var path in world.Of(PieceId))
                {
                    var key = world.Model.Paths.Keys[path.PathIndex];
                    Assert.IsFalse(path.OpenStart || path.OpenEnd, key + " is open");
                }
            // Made again with the setback, the plain piece's sidewalk keys go (and count as gone), the rest stays.
            var definition = OmsiRoadPieceDefinition.Parse(plain.Model.Generated.Sco);
            var sidewalk = OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.Street).RightSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross, 2.0);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross, 2.0);
            var spline = OmsiRoadPieceLayoutTests.Spline(180);
            spline.AssetPath = MainPath;
            var again = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.Street), Sli(OmsiRoadPieceLayoutTests.WideSide), spline, plain.Side,
                "Test piece");
            Assert.IsTrue(again.IsBuilt, string.Join(Environment.NewLine, again.Errors));
            // Without setback the sidewalk is a crossing (M1.9) and the arcs of the turns over it are cut at its lines, as k.c0, k.c1 …; with
            // setback it is not, so exactly those pieces go and their arcs come back whole under their own keys. Turn arcs not cut keep
            // their keys (their geometry moves with the corners, which start at the carriageway's edge now).
            var mapping = again.Paths.Mapping;
            CollectionAssert.AreEquivalent(parts, mapping.Removed.Where(key => !key.Contains(">")));
            var pieces = plain.Model.Paths.Keys.Where(key => key.Contains(">") && key.Contains(".c")).ToList();
            Assert.IsNotEmpty(pieces, "the turns over the crossing are cut");
            CollectionAssert.AreEquivalent(pieces, mapping.Removed.Where(key => key.Contains(">")));
            var arcs = pieces.Select(key => key.Substring(0, key.LastIndexOf(".c", StringComparison.Ordinal))).Distinct().ToList();
            CollectionAssert.AreEquivalent(arcs, mapping.Added.Where(key => key.Contains(">")));
            foreach (var key in plain.Model.Paths.Keys.Where(key => key.Contains(">") && !key.Contains(".c")))
                Assert.IsNotNull(again.Paths[key], key + " is kept");
        }

        /// <summary>The verge street with its sidewalk running across a shared-surface side road: a crossing (ADR 106, M1.9).</summary>
        /// <param name="across">False: the sidewalk does what it does by default (it ends at the corners), so there is no crossing.</param>
        private static World Driveway(byte[] mainSli = null, bool across = true)
        {
            var main = mainSli ?? Sli(OmsiRoadPieceGeneratorTests.VergeStreet);
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 80, 40, OmsiRoadPieceSide.Right, 90);
            if (across)
                SetSidewalkAcross(definition, main, 0.0);
            return Make(main, Sli(OmsiRoadPieceLayoutTests.SharedSurface), definition, OmsiRoadPieceLayoutTests.Spline(120, 0, 2, 2), null);
        }

        /// <summary>The right sidewalk of <paramref name="main"/> runs on across the mouth, set back by <paramref name="setback"/>.</summary>
        private static void SetSidewalkAcross(OmsiRoadPieceDefinition definition, byte[] main, double setback)
        {
            var sidewalk = OmsiCrossSectionLayers.Classify(main, MainPath).RightSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross, setback);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross, setback);
        }

        /// <summary>The driveway made again from its own .sco (its keys as they were), changed by <paramref name="change"/>.</summary>
        private static OmsiRoadPieceModel DrivewayAgain(World before, byte[] mainSli, Action<OmsiRoadPieceDefinition> change)
        {
            var definition = OmsiRoadPieceDefinition.Parse(before.Model.Generated.Sco);
            change(definition);
            var spline = OmsiRoadPieceLayoutTests.Spline(120, 0, 2, 2);
            spline.AssetPath = MainPath;
            var again = OmsiRoadPieceGenerator.Build(definition, mainSli ?? Sli(OmsiRoadPieceGeneratorTests.VergeStreet), Sli(OmsiRoadPieceLayoutTests.SharedSurface),
                spline, before.Side, "Test piece");
            Assert.IsTrue(again.IsBuilt, string.Join(Environment.NewLine, again.Errors));
            return again;
        }

        [Test]
        public void ATurnCutAtACrossingIsGoneForAPieceBuiltBeforeAndBlocksItsTimetable()
        {
            var now = Driveway();
            Assert.IsNotNull(now.Model.Layout.Crossing);
            var keys = now.Model.Paths.Keys;
            var pieces = keys.Where(key => key.Contains(".c")).ToList();
            Assert.IsNotEmpty(pieces, string.Join(" ", keys));
            // A cut arc's pieces are keyed k.c0, k.c1 … in a row, and k itself is not made.
            string ArcOf(string key) => key.Substring(0, key.LastIndexOf(".c", StringComparison.Ordinal));
            foreach (var arc in pieces.Select(ArcOf).Distinct())
            {
                Assert.IsFalse(keys.Contains(arc), arc);
                var count = pieces.Count(key => ArcOf(key) == arc);
                Assert.Greater(count, 1, arc);
                for (var piece = 0; piece < count; piece++)
                    Assert.IsTrue(keys.Contains(OmsiPathKeys.CrossingPart(arc, piece)), arc + " piece " + piece);
            }
            // The piece as it was built before crossings: every cut arc under its own key, in its place.
            var definition = OmsiRoadPieceDefinition.Parse(now.Model.Generated.Sco);
            var old = new List<string>();
            foreach (var key in keys)
            {
                var plain = key.Contains(".c") ? ArcOf(key) : key;
                if (!old.Contains(plain))
                    old.Add(plain);
            }
            definition.PathKeys.Clear();
            definition.PathKeys.AddRange(old);
            var spline = OmsiRoadPieceLayoutTests.Spline(120, 0, 2, 2);
            spline.AssetPath = MainPath;
            var again = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceGeneratorTests.VergeStreet), Sli(OmsiRoadPieceLayoutTests.SharedSurface), spline,
                now.Side, "Test piece");
            Assert.IsTrue(again.IsBuilt, string.Join(Environment.NewLine, again.Errors));
            var mapping = again.Paths.Mapping;
            var cut = pieces.Select(ArcOf).Distinct().ToList();
            CollectionAssert.AreEquivalent(cut, mapping.Removed);
            CollectionAssert.AreEquivalent(pieces, mapping.Added);
            // A key a piece without the crossing has as well names the same stretch there: the crossing cuts arcs, it does not move them.
            var plainPiece = Driveway(across: false);
            Assert.IsNull(plainPiece.Model.Layout.Crossing);
            var shared = keys.Where(key => plainPiece.Model.Paths.Keys.Contains(key)).ToList();
            Assert.Greater(shared.Count, 4, string.Join(" ", shared));
            Assert.IsTrue(shared.Any(key => key.Contains(">")), "turns not over the crossing are kept: " + string.Join(" ", shared));
            var differing = new List<string>();
            foreach (var key in shared)
            {
                var with = now.Model.Paths[key];
                var without = plainPiece.Model.Paths[key];
                if (Math.Abs(with.X - without.X) > 1e-9 || Math.Abs(with.Y - without.Y) > 1e-9 || Math.Abs(with.HeadingDegrees - without.HeadingDegrees) > 1e-9 ||
                    Math.Abs(with.RadiusMeters - without.RadiusMeters) > 1e-9 || Math.Abs(with.LengthMeters - without.LengthMeters) > 1e-9 ||
                    Math.Abs(with.Height - without.Height) > 1e-9 || Math.Abs(with.GradientStart - without.GradientStart) > 1e-9 ||
                    Math.Abs(with.GradientEnd - without.GradientEnd) > 1e-9)
                    differing.Add(key);
            }
            Assert.IsEmpty(differing, "keys naming another stretch with the crossing than without");
            // A timetable that drove a cut arc stops the change; one on a kept path follows it.
            var gone = old.IndexOf(cut[0]);
            var blocked = OmsiPathKeys.RemapTimetable(Track(new[] { PieceId, gone, 0, gone }), "a.ttr", 0, PieceId, mapping, again.Paths.Lengths);
            Assert.AreEqual(1, blocked.Blockers.Count);
            StringAssert.Contains(cut[0], blocked.Blockers[0]);
            Assert.IsNull(blocked.Bytes);
            var kept = old.IndexOf(old.First(key => !cut.Contains(key) && key.Contains(">")));
            var follows = OmsiPathKeys.RemapTimetable(Track(new[] { PieceId, kept, 0, kept }), "a.ttr", 0, PieceId, mapping, again.Paths.Lengths);
            Assert.IsEmpty(follows.Blockers);
            // A rule on a cut arc moves to the first piece of the same turn, as for any stretch that is gone while its lane is not.
            Assert.AreEqual(again.Paths.Keys.IndexOf(OmsiPathKeys.CrossingPart(cut[0], 0)), mapping.SameLaneIndexOf(gone));
        }

        private static int Place(IReadOnlyList<string> keys, string key)
        {
            return keys.ToList().IndexOf(key);
        }

        /// <summary>A tile with the piece (element 9) and one [rule] with a speed limit on each of <paramref name="paths"/>, 30, 31 … km/h.</summary>
        private static byte[] RuleTile(params int[] paths)
        {
            var text = "[object]\r\n0\r\npiece.sco\r\n9\r\n1\r\n2\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n";
            for (var index = 0; index < paths.Length; index++)
                text += "[rule]\r\n" + paths[index] + "\r\nspeedlimit\r\n" + (30 + index) + "\r\n0\r\n\r\n";
            return Encoding.UTF8.GetBytes(text);
        }

        [Test]
        public void ARuleOnAPieceOfACutTurnStaysOnTheTurnWhenTheCrossingGoes()
        {
            var now = Driveway();
            Assert.IsNotNull(now.Model.Layout.Crossing);
            // Set back, the sidewalk is no crossing any more: the turns over it come back whole under their own keys.
            var again = DrivewayAgain(now, null, definition => SetSidewalkAcross(definition, Sli(OmsiRoadPieceGeneratorTests.VergeStreet), 1.0));
            Assert.IsNull(again.Layout.Crossing);
            var mapping = again.Paths.Mapping;
            var checkedPieces = 0;
            foreach (var key in now.Model.Paths.Keys.Where(key => key.Contains(">")))
            {
                if (OmsiPathKeys.CrossingPieceOf(key, out var whole) < 0)
                    continue;
                var place = again.Paths.Keys.IndexOf(whole);
                Assert.GreaterOrEqual(place, 0, whole + " is made whole again");
                Assert.AreEqual(place, mapping.SameLaneIndexOf(Place(mapping.OldKeys, key)), key);
                checkedPieces++;
            }
            Assert.Greater(checkedPieces, 2);
            // A speed limit on the second piece of a cut turn stays on that turn, not on another of the same arm's lane or the first new path.
            var second = now.Model.Paths.Keys.First(key => key.Contains(">") && key.EndsWith(".c1", StringComparison.Ordinal));
            OmsiPathKeys.CrossingPieceOf(second, out var turn);
            var result = OmsiPathKeys.RemapRules(RuleTile(Place(mapping.OldKeys, second)), 0, mapping);
            Assert.IsEmpty(result.Blockers);
            Assert.AreEqual(1, result.Changed);
            Assert.AreEqual(1, result.Warnings.Count, string.Join("\n", result.Warnings));
            StringAssert.Contains("is moved to path " + again.Paths.Keys.IndexOf(turn) + " (" + turn + ")", result.Warnings[0]);
            StringAssert.Contains("[rule]\r\n" + again.Paths.Keys.IndexOf(turn) + "\r\nspeedlimit\r\n30", Encoding.UTF8.GetString(result.Bytes));
        }

        [Test]
        public void ARuleOnACutPathStaysOnItsOwnPathWhetherTheCutComesOrGoes()
        {
            const string first = "0.0.1>0.2.0.0", next = "0.0.1>0.2.0.1", footpath = "f0.0.3.1";
            string Part(string key, int piece) => OmsiPathKeys.CrossingPart(key, piece);
            // The cut is gone: each piece goes to its whole path, a turn's and a footpath's.
            var whole = OmsiPathKeys.Order(new[] { Part(first, 0), Part(first, 1), Part(first, 2), Part(footpath, 0), Part(footpath, 1), "0.0.0.1" },
                new[] { "0.0.0.1", first, footpath });
            CollectionAssert.AreEqual(new[] { "0.0.0.1", first, footpath }, whole.Keys);
            for (var old = 0; old < 3; old++)
                Assert.AreEqual(1, whole.SameLaneIndexOf(old), whole.OldKeys[old]);
            Assert.AreEqual(2, whole.SameLaneIndexOf(3));
            Assert.AreEqual(2, whole.SameLaneIndexOf(4));
            var rules = OmsiPathKeys.RemapRules(RuleTile(1, 4, 5), 0, whole);
            Assert.IsEmpty(rules.Blockers);
            var after = Encoding.UTF8.GetString(rules.Bytes);
            StringAssert.Contains("[rule]\r\n1\r\nspeedlimit\r\n30", after, "the turn's second piece is the turn again");
            StringAssert.Contains("[rule]\r\n2\r\nspeedlimit\r\n31", after, "the footpath's second piece is the footpath again");
            StringAssert.Contains("[rule]\r\n0\r\nspeedlimit\r\n32", after, "the kept lane follows its key");
            StringAssert.DoesNotContain("removed", string.Join("\n", rules.Warnings));
            // Both turns of a lane are cut now: each goes to its own first piece, not to the first piece of the lane's first turn.
            var cut = OmsiPathKeys.Order(new[] { first, next, "f0.0.3.0", footpath },
                new[] { Part(first, 0), Part(first, 1), Part(next, 0), Part(next, 1), "f0.0.3.0", Part(footpath, 0), Part(footpath, 1) });
            Assert.AreEqual(Place(cut.Keys, Part(first, 0)), cut.SameLaneIndexOf(0));
            Assert.AreEqual(Place(cut.Keys, Part(next, 0)), cut.SameLaneIndexOf(1));
            Assert.AreEqual(Place(cut.Keys, Part(footpath, 0)), cut.SameLaneIndexOf(3));
            var moved = Encoding.UTF8.GetString(OmsiPathKeys.RemapRules(RuleTile(1, 3), 0, cut).Bytes);
            StringAssert.Contains("[rule]\r\n" + Place(cut.Keys, Part(next, 0)) + "\r\nspeedlimit\r\n30", moved, "the second turn keeps its rule");
            StringAssert.Contains("[rule]\r\n" + Place(cut.Keys, Part(footpath, 0)) + "\r\nspeedlimit\r\n31", moved);
            // Cut into fewer pieces: a piece that is gone goes to the first piece of its own path, not to a piece with its number on another
            // path; a piece whose number is still there keeps its key.
            var fewer = OmsiPathKeys.Order(new[] { Part(first, 0), Part(first, 1), Part(first, 2), Part(next, 2) },
                new[] { Part(next, 0), Part(next, 1), Part(next, 2), Part(first, 0), Part(first, 1) });
            CollectionAssert.Contains(fewer.Removed, Part(first, 2));
            Assert.AreEqual(Place(fewer.Keys, Part(first, 0)), fewer.SameLaneIndexOf(2));
            Assert.AreNotEqual(Place(fewer.Keys, Part(next, 2)), fewer.SameLaneIndexOf(2));
            Assert.AreEqual(Place(fewer.Keys, Part(next, 2)), fewer.NewIndexOf(3));
            var fewerRules = OmsiPathKeys.RemapRules(RuleTile(2), 0, fewer);
            Assert.IsEmpty(fewerRules.Blockers);
            StringAssert.Contains("[rule]\r\n" + Place(fewer.Keys, Part(first, 0)) + "\r\nspeedlimit\r\n30", Encoding.UTF8.GetString(fewerRules.Bytes));
            // Keys that are no pieces of a cut.
            Assert.AreEqual(-1, OmsiPathKeys.CrossingPieceOf(first, out var none));
            Assert.IsNull(none);
            Assert.AreEqual(-1, OmsiPathKeys.CrossingPieceOf("0.0.1.c", out _));
            Assert.AreEqual(12, OmsiPathKeys.CrossingPieceOf(Part(footpath, 12), out var cutPath));
            Assert.AreEqual(footpath, cutPath);
        }

        [Test]
        public void ARuleOnAPieceWhosePathIsGoneWithAllItsPiecesMovesToTheLane()
        {
            const string lane = "f0.0.3.";
            string Part(string key, int piece) => OmsiPathKeys.CrossingPart(key, piece);
            // Part 1 of the footpath was cut; now it is gone with all its pieces, while part 0 stays and a new part 2 is made.
            var mapping = OmsiPathKeys.Order(new[] { lane + "0", Part(lane + "1", 0), Part(lane + "1", 1) }, new[] { lane + "0", lane + "2" });
            CollectionAssert.AreEqual(new[] { lane + "0", lane + "2" }, mapping.Keys);
            Assert.AreEqual(1, mapping.SameLaneIndexOf(1), "the new part of the lane comes first");
            Assert.AreEqual(1, mapping.SameLaneIndexOf(2));
            var result = OmsiPathKeys.RemapRules(RuleTile(2), 0, mapping);
            Assert.IsEmpty(result.Blockers);
            Assert.AreEqual(1, result.Warnings.Count, string.Join("\n", result.Warnings));
            StringAssert.Contains("is moved to path 1 (" + lane + "2)", result.Warnings[0]);
            StringAssert.DoesNotContain("removed", result.Warnings[0]);
            StringAssert.Contains("[rule]\r\n1\r\nspeedlimit\r\n30", Encoding.UTF8.GetString(result.Bytes));
        }

        [Test]
        public void AFootpathOnACrossingsRampFollowsItInPiecesOfItsOwn()
        {
            // The verge street's sidewalk paths moved to 0.25 m from the kerb, onto the ramp up from the lowered kerb.
            var text = OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(OmsiRoadPieceGeneratorTests.VergeStreet)).Sli;
            Assert.IsTrue(text.Contains("[path]\r\n1\r\n5.750\r\n"), "the right sidewalk's path is in the profile");
            text = text.Replace("[path]\r\n1\r\n5.750\r\n", "[path]\r\n1\r\n5.000\r\n");
            var world = Driveway(OmsiTextFile.Encode(text, OmsiTextEncoding.Windows1252));
            var layout = world.Model.Layout;
            var crossing = layout.Crossing;
            Assert.IsNotNull(crossing);
            Assert.Less(5.0 - crossing.InnerT, crossing.RampWidth, "the path lies on the ramp");
            var lane = world.MainProfile.Lanes.FindIndex(item => item.Kind == 1 && Math.Abs(item.X - 5.0) < 1e-6);
            Assert.GreaterOrEqual(lane, 0);
            var prefix = "f0.0." + lane + ".";
            var keys = world.Model.Paths.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            // Part 1 between the corners holds the lowered stretch and is cut; parts that are not cut keep their keys.
            Assert.IsFalse(keys.Contains(prefix + "1"), string.Join(" ", keys));
            Assert.IsTrue(keys.Contains(OmsiPathKeys.CrossingPart(prefix + "1", 0)) && keys.Contains(OmsiPathKeys.CrossingPart(prefix + "1", 1)), string.Join(" ", keys));
            Assert.AreEqual(world.Definition.Length, keys.Sum(key => world.Model.Paths[key].LengthMeters), 1e-6);
            var frame = layout.Frame;
            var lowest = 0.0;
            foreach (var key in keys)
            {
                var path = world.Model.Paths[key];
                var record = new OmsiSplineRecord
                {
                    LocalX = path.X, LocalY = path.Y, HeadingDegrees = path.HeadingDegrees, RadiusMeters = path.RadiusMeters, LengthMeters = path.LengthMeters,
                    Height = path.Height, GradientStartPercent = path.GradientStart * 100.0, GradientEndPercent = path.GradientEnd * 100.0
                };
                for (var step = 0; step <= 10; step++)
                {
                    var along = path.LengthMeters * step / 10.0;
                    OmsiMapGeometry.GetLocalFrameAt(record, along, out var point, out _);
                    frame.ToCurve(point.X, point.Y, out var s, out var t);
                    var drop = crossing.Drop(s, t);
                    lowest = Math.Min(lowest, drop);
                    Assert.AreEqual(frame.SurfaceHeight(s, t) + world.MainProfile.Lanes[lane].Height + drop, record.HeightAt(along), 0.005,
                        key + " at s " + s.ToString("0.00"));
                }
            }
            Assert.Less(lowest, -0.05, "the path runs down the ramp");
        }

        // ---- Keys and remapping ----

        [Test]
        public void TheOrderKeepsOldKeysAtTheirPlacesAndAppendsNewOnes()
        {
            var mapping = OmsiPathKeys.Order(new[] { "a", "b", "c" }, new[] { "c", "d", "a" });
            CollectionAssert.AreEqual(new[] { "a", "c", "d" }, mapping.Keys);
            Assert.AreEqual(0, mapping.NewIndexOf(0));
            Assert.AreEqual(-1, mapping.NewIndexOf(1));
            Assert.AreEqual(1, mapping.NewIndexOf(2));
            Assert.AreEqual(-1, mapping.NewIndexOf(3));
            CollectionAssert.AreEqual(new[] { "b" }, mapping.Removed);
            CollectionAssert.AreEqual(new[] { "d" }, mapping.Added);
            Assert.IsTrue(OmsiPathKeys.Order(new[] { "a", "b" }, new[] { "b", "a" }).KeepsIndices);
            Assert.Throws<ArgumentException>(() => OmsiPathKeys.Order(null, new[] { "a", "a" }));
            Assert.Throws<ArgumentException>(() => OmsiPathKeys.Order(null, new[] { "a b" }));
            Assert.AreEqual("f0.0.3.2", OmsiPathKeys.Lane(1, 0, 0, 3, 2));
            Assert.AreEqual("0.1.2>0.2.1.0", OmsiPathKeys.Turn(0, 0, 1, 2, 2, 1, 0));
        }

        private static OmsiRecordFile TileFile(out OmsiRecord piece)
        {
            var text = "[version]\r\n14\r\n\r\n" +
                       "[object]\r\n0\r\nSceneryobjects\\Test\\piece.sco\r\n9\r\n10\r\n20\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n" +
                       "[rule]\r\n0\r\npriority\r\n64\r\n0\r\n\r\n" +
                       "[rule]\r\n1\r\nspeedlimit\r\n30\r\n0\r\n\r\n" +
                       "[kill_rule]\r\n2\r\ntrafficdensity\r\n0.5\r\n0\r\n\r\n" +
                       "[varparent]\r\n4\r\n\r\n" +
                       "[object]\r\n0\r\nSceneryobjects\\Test\\other.sco\r\n10\r\n50\r\n20\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n" +
                       "[rule]\r\n1\r\nspeedlimit\r\n50\r\n0\r\n\r\n";
            var file = OmsiRecordFile.Parse(Encoding.UTF8.GetBytes(text), OmsiTileRecordLayouts.Instance);
            piece = file.Records.First(record => record.Name == "object");
            return file;
        }

        [Test]
        public void RulesFollowTheirPathsOrGoWithAWarning()
        {
            var file = TileFile(out var piece);
            var before = Encoding.UTF8.GetString(file.ToBytes());
            var mapping = OmsiPathKeys.Order(new[] { "a", "b", "c" }, new[] { "c", "d", "a" });
            var result = OmsiPathKeys.RemapRules(file, piece, mapping);
            Assert.AreEqual(2, result.Changed);
            Assert.AreEqual(1, result.Warnings.Count);
            Assert.IsEmpty(result.Blockers);
            StringAssert.Contains("(b)", result.Warnings[0]);
            // The file given stays as it was; the new one comes back as bytes, for the caller to write after its checks.
            Assert.AreEqual(before, Encoding.UTF8.GetString(file.ToBytes()));
            var after = Encoding.UTF8.GetString(result.Bytes);
            var expected = before.Replace("[rule]\r\n1\r\nspeedlimit\r\n30\r\n0\r\n\r\n", string.Empty).Replace("[kill_rule]\r\n2\r\n", "[kill_rule]\r\n1\r\n");
            Assert.AreEqual(expected, after);
            // The other object's rule after it is untouched.
            StringAssert.Contains("[rule]\r\n1\r\nspeedlimit\r\n50", after);
            // Kept indices change nothing.
            var same = TileFile(out var samePiece);
            var unchanged = OmsiPathKeys.RemapRules(same, samePiece, OmsiPathKeys.Order(new[] { "a", "b", "c" }, new[] { "a", "b", "c", "d" }));
            Assert.AreEqual(0, unchanged.Changed);
            Assert.IsNull(unchanged.Bytes);
            Assert.AreEqual(before, Encoding.UTF8.GetString(same.ToBytes()));
        }

        [Test]
        public void ARuleOfAStretchThatIsGoneMovesToTheFirstNewStretchOfItsLaneAndOnlyAGoneLaneRemovesIt()
        {
            var mapping = OmsiPathKeys.Order(new[] { "0.2.0.0", "0.2.0.1", "0.2.1.0" }, new[] { "0.2.0.1", "0.2.0.104", "0.2.0.105" });
            var tile = "[object]\r\n0\r\npiece.sco\r\n9\r\n1\r\n2\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n" +
                       "[rule]\r\n0\r\nspeedlimit\r\n30\r\n0\r\n\r\n[rule]\r\n1\r\nspeedlimit\r\n40\r\n0\r\n\r\n[rule]\r\n2\r\nspeedlimit\r\n50\r\n0\r\n\r\n";
            var result = OmsiPathKeys.RemapRules(Encoding.UTF8.GetBytes(tile), 0, mapping);
            Assert.IsEmpty(result.Blockers);
            Assert.AreEqual(3, result.Changed);
            var after = Encoding.UTF8.GetString(result.Bytes);
            StringAssert.Contains("[rule]\r\n1\r\nspeedlimit\r\n30", after, "path 0.2.0.0 went to the first new stretch of lane 0.2.0, 0.2.0.104");
            StringAssert.Contains("[rule]\r\n0\r\nspeedlimit\r\n40", after, "the kept stretch follows its key");
            StringAssert.DoesNotContain("speedlimit\r\n50", after, "its whole lane is gone");
            Assert.AreEqual(2, result.Warnings.Count, string.Join("\n", result.Warnings));
            StringAssert.Contains("moved to path 1 (0.2.0.104)", result.Warnings[0]);
        }

        [Test]
        public void RulesOfAPieceWithoutOldKeysBlockInsteadOfGoing()
        {
            // A piece whose .sco had no keys: nothing says which path a rule meant, so the rules must not all be dropped.
            var file = TileFile(out var piece);
            var before = Encoding.UTF8.GetString(file.ToBytes());
            var result = OmsiPathKeys.RemapRules(file, piece, OmsiPathKeys.Order(new string[0], new[] { "a", "b", "c" }));
            Assert.AreEqual(1, result.Blockers.Count, string.Join(Environment.NewLine, result.Warnings));
            Assert.IsNull(result.Bytes);
            Assert.AreEqual(0, result.Changed);
            Assert.AreEqual(before, Encoding.UTF8.GetString(file.ToBytes()));
            // The other object has rules too, but it is not the element; an element without rules has nothing to block.
            var other = file.Records.Last(record => record.Name == "object");
            var plain = OmsiPathKeys.RemapRules(Encoding.UTF8.GetBytes(before.Substring(0, before.LastIndexOf("[rule]", StringComparison.Ordinal))),
                file.Records.IndexOf(other), OmsiPathKeys.Order(new string[0], new[] { "a" }));
            Assert.IsEmpty(plain.Blockers);
            Assert.IsNull(plain.Bytes);
        }

        private static byte[] Track(params int[][] entries)
        {
            return TrackOf(entries.Select(entry => "12.5000000000").ToArray(), entries);
        }

        private static byte[] TrackOf(string[] lengths, params int[][] entries)
        {
            var text = new StringBuilder("-----------------------\r\nTime Table Track File\r\n-----------------------\r\n\r\n");
            for (var index = 0; index < entries.Length; index++)
                text.Append("   ").Append(index).Append(":\r\n[track_entry]\r\n").Append(entries[index][0]).Append("\r\n").Append(entries[index][1]).Append("\r\n")
                    .Append(entries[index][2]).Append("\r\n").Append(entries[index][3]).Append("\r\n").Append(lengths[index]).Append("\r\n0\r\n\r\n");
            return Encoding.UTF8.GetBytes(text.ToString());
        }

        private static double[] Lengths(OmsiPathKeyMapping mapping, double length)
        {
            return Enumerable.Repeat(length, mapping.Keys.Count).ToArray();
        }

        [Test]
        public void TracksFollowTheNewIndicesAndBlockWhenTheirPathIsGone()
        {
            var mapping = OmsiPathKeys.Order(new[] { "a", "b", "c" }, new[] { "a", "c", "d", "e" });
            // Piece 9 has its first path at 5 in tile 3; element 11 after it starts at 8.
            var track = Track(new[] { 9, 2, 3, 7 }, new[] { 11, 0, 3, 8 }, new[] { 9, 0, 4, 0 }, new[] { 4, 1, 3, 1 });
            var result = OmsiPathKeys.RemapTimetable(track, @"TTData\Line1.ttr", 3, 9, mapping, Lengths(mapping, 12.5), 5);
            Assert.IsEmpty(result.Blockers);
            Assert.AreEqual(2, result.Changed);
            var expected = Encoding.UTF8.GetString(Track(new[] { 9, 1, 3, 6 }, new[] { 11, 0, 3, 9 }, new[] { 9, 0, 4, 0 }, new[] { 4, 1, 3, 1 }));
            Assert.AreEqual(expected, Encoding.UTF8.GetString(result.Bytes));
            // Without the base only the piece's own numbers move.
            var plain = OmsiPathKeys.RemapTimetable(track, @"TTData\Line1.ttr", 3, 9, mapping, Lengths(mapping, 12.5));
            Assert.AreEqual(Encoding.UTF8.GetString(Track(new[] { 9, 1, 3, 6 }, new[] { 11, 0, 3, 8 }, new[] { 9, 0, 4, 0 }, new[] { 4, 1, 3, 1 })),
                Encoding.UTF8.GetString(plain.Bytes));
            // A track on the path that goes blocks, and nothing changes.
            var blocked = OmsiPathKeys.RemapTimetable(Track(new[] { 9, 1, 3, 6 }, new[] { 9, 2, 3, 7 }), @"TTData\Line1.ttr", 3, 9, mapping, Lengths(mapping, 12.5), 5);
            Assert.AreEqual(1, blocked.Blockers.Count);
            StringAssert.Contains("(b)", blocked.Blockers[0]);
            Assert.IsNull(blocked.Bytes);
            // A file that does not name the piece comes back unchanged.
            Assert.IsNull(OmsiPathKeys.RemapTimetable(Track(new[] { 4, 1, 3, 1 }), @"TTData\Line1.ttr", 3, 9, mapping, Lengths(mapping, 12.5)).Bytes);
            Assert.IsNull(OmsiPathKeys.RemapTimetable(track, @"TTData\Line1.ttp", 3, 9, mapping, Lengths(mapping, 12.5)).Bytes);
        }

        [Test]
        public void RemappingKeepsTheBlanksAroundEachValue()
        {
            // ADR 008: only the number changes; blanks before and after it and the line ending stay.
            var mapping = OmsiPathKeys.Order(new[] { "a", "b", "c" }, new[] { "a", "c" });
            var track = "[track_entry]\r\n9\r\n 2 \r\n3\r\n\t7\r\n  12.5  \n0\r\n\r\n";
            var result = OmsiPathKeys.RemapTimetable(Encoding.UTF8.GetBytes(track), "a.ttr", 3, 9, mapping, new[] { 12.5, 20.0 }, 5);
            Assert.IsEmpty(result.Blockers);
            Assert.AreEqual("[track_entry]\r\n9\r\n 1 \r\n3\r\n\t6\r\n  " + OmsiNumberFormat.Format(20.0) + "  \n0\r\n\r\n", Encoding.UTF8.GetString(result.Bytes));
            var tile = "[object]\r\n0\r\npiece.sco\r\n9\r\n1\r\n2\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n[rule]\r\n 2\t\r\nspeedlimit\r\n30\r\n0\r\n\r\n";
            var rules = OmsiPathKeys.RemapRules(Encoding.UTF8.GetBytes(tile), 0, mapping);
            Assert.AreEqual(1, rules.Changed);
            StringAssert.Contains("[rule]\r\n 1\t\r\nspeedlimit", Encoding.UTF8.GetString(rules.Bytes));
        }

        [Test]
        public void StationLinksFollowTheNewIndices()
        {
            var mapping = OmsiPathKeys.Order(new[] { "a", "b", "c" }, new[] { "c", "a" });
            var text = "[stnlink]\r\n120.5\r\n100\r\n200\r\n1\r\n2\r\n0.5\r\n0.5\r\n0\r\n1\r\n\r\n" +
                       "[stnlink_entry]\r\n9\r\n2\r\n3\r\n40.0\r\n\r\n[stnlink_entry]\r\n9\r\n0\r\n3\r\n40.0\r\n\r\n";
            var result = OmsiPathKeys.RemapTimetable(Encoding.UTF8.GetBytes(text), @"TTData\StnLinks.cfg", 3, 9, mapping, Lengths(mapping, 40.0));
            Assert.IsEmpty(result.Blockers);
            // The order keeps a before c, so c moves from 2 to 1 and a stays at 0.
            Assert.AreEqual(1, result.Changed);
            var after = Encoding.UTF8.GetString(result.Bytes);
            Assert.AreEqual("[stnlink]\r\n120.5\r\n100\r\n200\r\n1\r\n2\r\n0.5\r\n0.5\r\n0\r\n1\r\n\r\n" +
                            "[stnlink_entry]\r\n9\r\n1\r\n3\r\n40.0\r\n\r\n[stnlink_entry]\r\n9\r\n0\r\n3\r\n40.0\r\n\r\n", after);
            // A new length is written as OMSI writes numbers.
            var longer = OmsiPathKeys.RemapTimetable(Encoding.UTF8.GetBytes(text), @"TTData\StnLinks.cfg", 3, 9, mapping, new[] { 40.0, 41.25 });
            StringAssert.Contains("[stnlink_entry]\r\n9\r\n1\r\n3\r\n41.25\r\n", Encoding.UTF8.GetString(longer.Bytes));
            Assert.Throws<ArgumentException>(() => OmsiPathKeys.RemapTimetable(Encoding.UTF8.GetBytes(text), @"TTData\StnLinks.cfg", 3, 9, mapping, new[] { 40.0 }));
        }

        [Test]
        public void AStationLinkOnAPathThatGoesBlocks()
        {
            var mapping = OmsiPathKeys.Order(new[] { "a", "b", "c" }, new[] { "c", "a" });
            var text = "[stnlink]\r\n120.5\r\n100\r\n200\r\n1\r\n2\r\n0.5\r\n0.5\r\n0\r\n1\r\n\r\n" +
                       "[stnlink_entry]\r\n9\r\n2\r\n3\r\n40.0\r\n\r\n[stnlink_entry]\r\n9\r\n1\r\n3\r\n40.0\r\n\r\n";
            var result = OmsiPathKeys.RemapTimetable(Encoding.UTF8.GetBytes(text), @"TTData\StnLinks.cfg", 3, 9, mapping, Lengths(mapping, 40.0));
            Assert.AreEqual(1, result.Blockers.Count);
            StringAssert.Contains("StnLinks.cfg", result.Blockers[0]);
            StringAssert.Contains("(b)", result.Blockers[0]);
            Assert.IsNull(result.Bytes);
            Assert.AreEqual(0, result.Changed);
        }

        [Test]
        public void ATimetableOnATurnThatGoesBlocksTheNewPiece()
        {
            var first = Street();
            var keys = first.Model.Paths.Keys;
            var turn = keys.First(key => key.StartsWith("0.0.", StringComparison.Ordinal) && key.Contains(">0.2."));
            var kept = keys.Last(key => key.StartsWith("0.2.", StringComparison.Ordinal) && !key.Contains(">"));
            var definition = OmsiRoadPieceDefinition.Parse(first.Model.Generated.Sco);
            var spline = OmsiRoadPieceLayoutTests.Spline(180, 0, 3, 5, 2.5, 1.5);
            spline.AssetPath = MainPath;
            // No turns at all any more.
            var again = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.Street), Sli(OmsiRoadPieceLayoutTests.WideSide), spline, first.Side,
                "Test piece", new HashSet<string>());
            Assert.IsTrue(again.IsBuilt);
            var mapping = again.Paths.Mapping;
            var lengths = again.Paths.Lengths;
            var onTurn = OmsiPathKeys.RemapTimetable(Track(new[] { PieceId, keys.IndexOf(turn), 0, keys.IndexOf(turn) }), "a.ttr", 0, PieceId, mapping, lengths);
            Assert.AreEqual(1, onTurn.Blockers.Count);
            var onArm = OmsiPathKeys.RemapTimetable(Track(new[] { PieceId, keys.IndexOf(kept), 0, keys.IndexOf(kept) }), "a.ttr", 0, PieceId, mapping, lengths);
            Assert.IsEmpty(onArm.Blockers);
            // Turns come after the lanes and the lanes are cut alike with or without them, so dropping every turn moves no lane.
            var now = again.Paths.Keys.IndexOf(kept);
            Assert.AreEqual(keys.IndexOf(kept), now);
            Assert.AreEqual(Encoding.UTF8.GetString(TrackOf(new[] { OmsiNumberFormat.Format(lengths[now]) }, new[] { PieceId, now, 0, now })),
                Encoding.UTF8.GetString(onArm.Bytes));
        }

        [Test]
        public void PickingTurnsDoesNotChangeWhatTheMainLanesKeysName()
        {
            var first = Street();
            // Made first without any turn, then with all of them: the main road's lanes have the same keys and the same stretches.
            var bare = Again(first.Model, new HashSet<string>());
            Assert.IsFalse(bare.Paths.Keys.Any(key => key.Contains(">") && !key.StartsWith("f", StringComparison.Ordinal)), string.Join(" ", bare.Paths.Keys));
            var turning = Again(bare, null);
            Assert.IsTrue(turning.Paths.Keys.Any(key => key.Contains(">") && !key.StartsWith("f", StringComparison.Ordinal)));
            var bareMain = bare.Paths.Keys.Where(IsMainLaneKey).ToList();
            var turningMain = turning.Paths.Keys.Where(IsMainLaneKey).ToList();
            Assert.IsNotEmpty(bareMain);
            CollectionAssert.AreEquivalent(bareMain, turningMain);
            foreach (var key in bareMain)
            {
                Assert.AreEqual(bare.Paths[key].LengthMeters, turning.Paths[key].LengthMeters, 1e-9, key);
                Assert.AreEqual(bare.Paths[key].X, turning.Paths[key].X, 1e-9, key);
                Assert.AreEqual(bare.Paths[key].Y, turning.Paths[key].Y, 1e-9, key);
            }
            // A track on the first part of a carriageway lane stays valid and keeps its path and length.
            var lane = bareMain.First(key => key.StartsWith("0.0.", StringComparison.Ordinal) && key.EndsWith(".0", StringComparison.Ordinal));
            var index = bare.Paths.Keys.IndexOf(lane);
            var mapping = turning.Paths.Mapping;
            Assert.IsEmpty(mapping.Removed);
            var track = TrackOf(new[] { OmsiNumberFormat.Format(bare.Paths[lane].LengthMeters) }, new[] { PieceId, index, 0, index });
            var result = OmsiPathKeys.RemapTimetable(track, "a.ttr", 0, PieceId, mapping, turning.Paths.Lengths);
            Assert.IsEmpty(result.Blockers);
            Assert.AreEqual(index, mapping.NewIndexOf(index));
            Assert.IsNull(result.Bytes, "nothing to change");
            // And back to no turns: only the turns go.
            var back = Again(turning, new HashSet<string>());
            Assert.IsTrue(back.Paths.Mapping.Removed.All(key => key.Contains(">")), string.Join(" ", back.Paths.Mapping.Removed));
        }

        [Test]
        public void AChangedCornerGivesATrackOnATurnItsNewLength()
        {
            var first = Street();
            var keys = first.Model.Paths.Keys;
            var turn = keys.First(key => key.StartsWith("0.0.", StringComparison.Ordinal) && key.Contains(">0.2.") && key.EndsWith(".0", StringComparison.Ordinal));
            var index = keys.IndexOf(turn);
            var oldLength = first.Model.Paths[turn].LengthMeters;
            var again = Again(first.Model, null, definition =>
            {
                definition.Mouths[0].Upstream.Radius = 14;
                definition.Mouths[0].Downstream.Radius = 14;
            });
            var mapping = again.Paths.Mapping;
            var now = mapping.NewIndexOf(index);
            Assert.GreaterOrEqual(now, 0);
            var newLength = again.Paths[turn].LengthMeters;
            Assert.Greater(Math.Abs(newLength - oldLength), 0.01, "the turn's length changed with the corner");
            var track = TrackOf(new[] { OmsiNumberFormat.Format(oldLength) }, new[] { PieceId, index, 0, index });
            var result = OmsiPathKeys.RemapTimetable(track, "a.ttr", 0, PieceId, mapping, again.Paths.Lengths);
            Assert.IsEmpty(result.Blockers);
            Assert.AreEqual(Encoding.UTF8.GetString(TrackOf(new[] { OmsiNumberFormat.Format(newLength) }, new[] { PieceId, now, 0, now })),
                Encoding.UTF8.GetString(result.Bytes));
        }

        [Test]
        public void ALaneUsedBothWaysRunsThroughThePieceBothWays()
        {
            // A one-lane main road used both ways: no turns into it, but the network goes on through the piece in both directions.
            var text = OmsiRoadTypeWriter.Write(OmsiRoadType.Parse("walk 2.5 | drive 5 | walk 2.5")).Sli;
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var changed = 0;
            for (var index = 0; index + 5 < lines.Length; index++)
                if (lines[index].Trim() == "[path]" && lines[index + 1].Trim() == "0")
                {
                    lines[index + 5] = "2";
                    changed++;
                }
            Assert.AreEqual(1, changed, text);
            var main = OmsiTextFile.Encode(string.Join("\r\n", lines), OmsiTextEncoding.Windows1252);
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 140, 80, OmsiRoadPieceSide.Right, 90);
            var spline = OmsiRoadPieceLayoutTests.Spline(180);
            spline.AssetPath = MainPath;
            var model = OmsiRoadPieceGenerator.Build(definition, main, Sli(OmsiRoadPieceLayoutTests.WideSide), spline, null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            Assert.IsTrue(model.Warnings.Any(warning => warning.Contains("both ways")), string.Join(Environment.NewLine, model.Warnings));
            var lane = OmsiSplineProfile.Parse(main, MainPath).Lanes.FindIndex(item => item.Kind == 0);
            foreach (var part in new[] { 0, 1, 2 })
                Assert.AreEqual(2, model.Paths["0.0." + lane + "." + part].Direction, "part " + part);
            var world = MakeFrom(main, definition, spline);
            var throughOut = LanesOf(world, BeforeId, true).Where(item => item.Path.Kind == 0).ToList();
            var throughBack = LanesOf(world, AfterId, false).Where(item => item.Path.Kind == 0).ToList();
            Assert.IsNotEmpty(throughOut);
            Assert.IsNotEmpty(throughBack);
            Assert.IsTrue(throughOut.All(item => Reach(world, item).Any(other => other.Path.ElementId == AfterId)), "on through the piece");
            Assert.IsTrue(throughBack.All(item => Reach(world, item).Any(other => other.Path.ElementId == BeforeId)), "back through the piece");
        }

        // ---- The path network's checks ----

        [Test]
        public void EndsTooFarApartInHeightOrOfAnotherKindDoNotJoin()
        {
            OmsiMapPath Path(int kind, double x0, double x1, double h0, double h1) => new OmsiMapPath
            {
                Kind = kind, Direction = 0, Points = new[] { new OmsiMapPoint(x0, 0), new OmsiMapPoint(x1, 0) }, StartHeight = h0, EndHeight = h1, LengthMeters = Math.Abs(x1 - x0)
            };

            var low = Path(0, 0, 10, 0, 0);
            var bridge = Path(0, 10, 20, 3.5, 3.5);
            var near = Path(0, 10, 20, 2.9, 2.9);
            var walk = Path(1, 10, 20, 0, 0);
            var network = OmsiPathNetwork.Build(new[] { low, bridge, near, walk });
            var lane = network.Lanes.Single(item => item.Path == low);
            CollectionAssert.AreEqual(new[] { near }, network.NextOf(lane).Select(item => item.Path).ToList());
            var paths = new List<OmsiMapPath> { Path(0, 0, 10, 0, 0), Path(0, 10, 20, 3.5, 3.5) };
            OmsiMapPaths.FindOpenEnds(paths);
            Assert.IsTrue(paths[0].OpenEnd);
            Assert.IsTrue(paths[1].OpenStart);
            var walks = new List<OmsiMapPath> { Path(1, 0, 10, 0, 0), Path(1, 10, 20, 0, 1) };
            OmsiMapPaths.FindOpenEnds(walks);
            Assert.IsFalse(walks[0].OpenEnd);
        }

        [Test]
        public void ObjectPathsCarryTheirGradients()
        {
            var sco = OmsiSceneryObject.Parse(Encoding.UTF8.GetBytes("[path]\r\n0\r\n0\r\n1\r\n0\r\n0\r\n20\r\n0.04\r\n0.02\r\n0\r\n3\r\n0\r\n0\r\n"));
            var path = sco.Paths.Single();
            Assert.AreEqual(0.04, path.GradientStart, 1e-12);
            Assert.AreEqual(0.02, path.GradientEnd, 1e-12);
            Assert.AreEqual(1.6, path.EndHeight, 1e-12);
        }
    }
}
