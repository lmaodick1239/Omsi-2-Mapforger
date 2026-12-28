using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OmsiMapEditor.OMSI
{
    /// <summary>What a lateral layer of a road's cross-section is (ADR 106, M1).</summary>
    public enum OmsiLayerKind
    {
        Carriageway,
        Kerb,
        Sidewalk,
        CyclePath,
        Verge,
        Hedge,
        Median,
        Shoulder,
        Parking,
        Rail,

        /// <summary>An upright part such as a wall or fence that is no hedge.</summary>
        Upright,
        Other
    }

    /// <summary>What a layer of the main road does where a side road joins it (ADR 106, M1).</summary>
    public enum OmsiLayerBehaviour
    {
        /// <summary>The layer stops where the corner begins.</summary>
        EndsAtCorner,

        /// <summary>The layer runs on across the mouth, set back from the main road by <see cref="OmsiCrossSectionLayer.Setback"/>.</summary>
        ContinuesAcross,

        /// <summary>The layer turns round the corner into the side road.</summary>
        FollowsCorner
    }

    /// <summary>Where a layer's kind comes from.</summary>
    public enum OmsiLayerSource
    {
        /// <summary>From the lanes of a road type the road builder wrote into the .sli: exact.</summary>
        RoadType,

        /// <summary>Inferred from heights, paths, widths and texture names.</summary>
        Inferred,

        /// <summary>Chosen by the user.</summary>
        User
    }

    public enum OmsiLayerConfidence
    {
        Low,
        Medium,
        High
    }

    /// <summary>Where a layer lies: left or right of the carriageway, or within it (carriageway, median, the kerbs of a median).</summary>
    public enum OmsiLayerSide
    {
        Left,
        Centre,
        Right
    }

    /// <summary>One lateral band of a cross-section.</summary>
    public sealed class OmsiCrossSectionLayer
    {
        /// <summary>
        /// The layer's number from left to right in the profile as written, before any mirroring; user overrides refer to it.
        /// </summary>
        public int Index { get; internal set; }

        public OmsiLayerKind Kind { get; internal set; }
        public OmsiLayerSide Side { get; internal set; }

        /// <summary>Left and right edge in metres right of the spline, as the spline shows the profile (mirrored if it is). Equal for a kerb face.</summary>
        public double Left { get; internal set; }

        public double Right { get; internal set; }
        public double Width => Right - Left;

        /// <summary>Height of the layer's top in metres over the spline.</summary>
        public double Height { get; internal set; }

        /// <summary>The profile texture on the layer; -1 for none found.</summary>
        public int TextureIndex { get; internal set; } = -1;

        /// <summary>The texture's path as the profile names it; null for none.</summary>
        public string Texture { get; internal set; }

        /// <summary>The strips of the profile that make the layer.</summary>
        public List<int> Strips { get; } = new List<int>();

        public OmsiLayerSource Source { get; internal set; }
        public OmsiLayerConfidence Confidence { get; internal set; }
        public OmsiLayerBehaviour Behaviour { get; internal set; }

        /// <summary>For <see cref="OmsiLayerBehaviour.ContinuesAcross"/>: metres the layer moves back from the main road over the mouth.</summary>
        public double Setback { get; internal set; }

        /// <summary>Whether the user chose the behaviour.</summary>
        public bool BehaviourByUser { get; internal set; }

        /// <summary>Why the layer's kind or behaviour may be wrong; null when nothing is in doubt.</summary>
        public string Warning { get; internal set; }

    }

    /// <summary>
    /// The choices of the user for the layers of one profile, by layer index: a kind, a behaviour or both. Written as
    /// <c>3=cycle 4=sidewalk 4=follow 5=across:1.5</c>, words for kinds and behaviours are distinct, so one index may
    /// appear twice. Kept by the road piece (<c>MapWorks piece layer kinds:</c>, <c>MapWorks piece layers</c>).
    /// </summary>
    public sealed class OmsiLayerOverrides
    {
        public Dictionary<int, OmsiLayerKind> Kinds { get; } = new Dictionary<int, OmsiLayerKind>();
        public Dictionary<int, OmsiLayerBehaviour> Behaviours { get; } = new Dictionary<int, OmsiLayerBehaviour>();
        public Dictionary<int, double> Setbacks { get; } = new Dictionary<int, double>();

        /// <summary>Layer indexes run from 0 to one below this, in overrides and in the road piece's lines alike.</summary>
        public const int IndexLimit = 64;

        public bool IsEmpty => Kinds.Count == 0 && Behaviours.Count == 0;

        /// <exception cref="ArgumentOutOfRangeException">The index lies outside 0 to <see cref="IndexLimit"/> - 1.</exception>
        public void SetBehaviour(int index, OmsiLayerBehaviour behaviour, double setback = 0.0)
        {
            CheckIndex(index);
            Behaviours[index] = behaviour;
            if (behaviour == OmsiLayerBehaviour.ContinuesAcross)
                Setbacks[index] = setback;
            else
                Setbacks.Remove(index);
        }

        /// <exception cref="ArgumentOutOfRangeException">The index lies outside 0 to <see cref="IndexLimit"/> - 1.</exception>
        public void SetKind(int index, OmsiLayerKind kind)
        {
            CheckIndex(index);
            Kinds[index] = kind;
        }

        public static bool IsValidIndex(int index)
        {
            return index >= 0 && index < IndexLimit;
        }

        internal static void CheckIndex(int index)
        {
            if (!IsValidIndex(index))
                throw new ArgumentOutOfRangeException(nameof(index), index,
                    "The layer index " + index.ToString(CultureInfo.InvariantCulture) + " lies outside 0 to " +
                    (IndexLimit - 1).ToString(CultureInfo.InvariantCulture) + ".");
        }

        /// <exception cref="FormatException">A token is no <c>index=word</c>, names no known kind or behaviour, or a setback is not a number.</exception>
        public static OmsiLayerOverrides Parse(string text)
        {
            var result = new OmsiLayerOverrides();
            if (string.IsNullOrWhiteSpace(text))
                return result;
            foreach (var token in text.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = token.IndexOf('=');
                if (equals <= 0 || !int.TryParse(token.Substring(0, equals), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index < 0)
                    throw new FormatException("\"" + token + "\" is no layer override; write index=kind or index=behaviour.");
                if (!IsValidIndex(index))
                    throw new FormatException("\"" + token + "\": the layer index lies outside 0 to " + (IndexLimit - 1).ToString(CultureInfo.InvariantCulture) + ".");
                var word = token.Substring(equals + 1);
                if (OmsiCrossSectionLayers.TryKind(word, out var kind))
                {
                    result.Kinds[index] = kind;
                    continue;
                }
                var colon = word.IndexOf(':');
                var name = colon >= 0 ? word.Substring(0, colon) : word;
                if (!OmsiCrossSectionLayers.TryBehaviour(name, out var behaviour))
                    throw new FormatException("\"" + word + "\" is no layer kind or behaviour.");
                var setback = 0.0;
                if (colon >= 0)
                {
                    if (behaviour != OmsiLayerBehaviour.ContinuesAcross ||
                        !double.TryParse(word.Substring(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out setback) || setback < 0.0)
                        throw new FormatException("\"" + word + "\" has no valid setback.");
                }
                result.SetBehaviour(index, behaviour, setback);
            }
            return result;
        }

        public override string ToString()
        {
            var indexes = new SortedSet<int>(Kinds.Keys);
            indexes.UnionWith(Behaviours.Keys);
            var parts = new List<string>();
            foreach (var index in indexes)
            {
                var prefix = index.ToString(CultureInfo.InvariantCulture) + "=";
                if (Kinds.TryGetValue(index, out var kind))
                    parts.Add(prefix + OmsiCrossSectionLayers.Word(kind));
                if (Behaviours.TryGetValue(index, out var behaviour))
                {
                    var word = prefix + OmsiCrossSectionLayers.Word(behaviour);
                    if (behaviour == OmsiLayerBehaviour.ContinuesAcross && Setbacks.TryGetValue(index, out var setback) && setback > 0.0)
                        word += ":" + OmsiNumberFormat.Format(setback);
                    parts.Add(word);
                }
            }
            return string.Join(" ", parts);
        }
    }

    /// <summary>
    /// The cross-section of a spline profile split into lateral layers (ADR 106, M1): from the road builder's lanes where
    /// the .sli holds a road type, else inferred from heights, paths, widths and texture names, and last the user's choices.
    /// </summary>
    public sealed class OmsiCrossSectionLayers
    {
        /// <summary>A rise of more than this is a kerb; less, such as a gutter or camber, stays at the same level.</summary>
        public const double KerbRise = 0.03;

        /// <summary>An upright part reaching more than this high is a wall, fence or hedge, not a kerb.</summary>
        public const double UprightRise = 0.3;

        /// <summary>A level band narrower than this is a detail of its neighbours, not a layer.</summary>
        public const double DetailWidth = 0.3;

        /// <summary>A level surface higher than this over another is a roof, such as of a tunnel, not the ground.</summary>
        public const double RoofHeight = 2.0;

        /// <summary>All layers from left to right as the spline shows them.</summary>
        public List<OmsiCrossSectionLayer> Layers { get; } = new List<OmsiCrossSectionLayer>();

        /// <summary>The layers left of the carriageway, from the carriageway outwards.</summary>
        public List<OmsiCrossSectionLayer> LeftSide { get; } = new List<OmsiCrossSectionLayer>();

        /// <summary>The layers right of the carriageway, from the carriageway outwards.</summary>
        public List<OmsiCrossSectionLayer> RightSide { get; } = new List<OmsiCrossSectionLayer>();

        /// <summary>Doubts about the whole classification, such as an override for a layer that does not exist.</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Where the kinds came from before overrides: <see cref="OmsiLayerSource.RoadType"/> or <see cref="OmsiLayerSource.Inferred"/>.</summary>
        public OmsiLayerSource Source { get; private set; }

        public bool Mirrored { get; private set; }

        public OmsiCrossSectionLayer ByIndex(int index)
        {
            return Layers.Find(layer => layer.Index == index);
        }

        /// <summary>The side list for the side of the spline (-1 left, 1 right).</summary>
        public List<OmsiCrossSectionLayer> SideOf(int side)
        {
            return side < 0 ? LeftSide : RightSide;
        }

        /// <summary>Classifies a .sli as read from disk: its road type line, if any, is used first.</summary>
        public static OmsiCrossSectionLayers Classify(byte[] sli, string assetPath, bool mirrored = false, OmsiLayerOverrides overrides = null)
        {
            if (sli == null)
                throw new ArgumentNullException(nameof(sli));
            return Classify(OmsiSplineProfile.Parse(sli, assetPath), OmsiRoadTypeStore.Read(sli), mirrored, overrides);
        }

        /// <summary>
        /// Classifies a profile as the spline shows it, mirrored or not; <paramref name="roadType"/> is the road type the .sli
        /// holds, or null.
        /// </summary>
        public static OmsiCrossSectionLayers Classify(OmsiSplineProfile profile, OmsiRoadType roadType, bool mirrored = false, OmsiLayerOverrides overrides = null)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));
            var result = new OmsiCrossSectionLayers { Mirrored = mirrored };
            var bands = Bands(profile);
            List<OmsiCrossSectionLayer> layers = null;
            if (roadType != null && roadType.Lanes.Count > 0)
            {
                var width = profile.RightEdge - profile.LeftEdge;
                if (Math.Abs(width - roadType.Width) <= 0.1)
                {
                    layers = FromRoadType(profile, roadType, bands);
                    result.Source = OmsiLayerSource.RoadType;
                }
                else
                    result.Warnings.Add("The road type in the profile is " + OmsiNumberFormat.Format(roadType.Width) + " m wide, its strips " +
                                        OmsiNumberFormat.Format(width) + " m; the layers are inferred.");
            }
            if (layers == null)
            {
                layers = Infer(profile, bands);
                result.Source = OmsiLayerSource.Inferred;
            }
            for (var index = 0; index < layers.Count; index++)
            {
                layers[index].Index = index;
                ApplyDefaultBehaviour(layers[index]);
            }
            if (mirrored)
            {
                layers.Reverse();
                foreach (var layer in layers)
                {
                    var left = -layer.Right;
                    layer.Right = -layer.Left;
                    layer.Left = left;
                    layer.Side = layer.Side == OmsiLayerSide.Left ? OmsiLayerSide.Right : layer.Side == OmsiLayerSide.Right ? OmsiLayerSide.Left : OmsiLayerSide.Centre;
                }
            }
            result.Layers.AddRange(layers);
            if (overrides != null)
                result.Apply(overrides);
            result.Collect();
            return result;
        }

        private void Apply(OmsiLayerOverrides overrides)
        {
            foreach (var pair in overrides.Kinds)
            {
                var layer = ByIndex(pair.Key);
                if (layer == null)
                {
                    Warnings.Add("The profile has no layer " + pair.Key.ToString(CultureInfo.InvariantCulture) + " for the chosen kind.");
                    continue;
                }
                layer.Kind = pair.Value;
                layer.Source = OmsiLayerSource.User;
                layer.Confidence = OmsiLayerConfidence.High;
                layer.Warning = null;
                ApplyDefaultBehaviour(layer);
            }
            foreach (var pair in overrides.Behaviours)
            {
                var layer = ByIndex(pair.Key);
                if (layer == null)
                {
                    Warnings.Add("The profile has no layer " + pair.Key.ToString(CultureInfo.InvariantCulture) + " for the chosen behaviour.");
                    continue;
                }
                layer.Behaviour = pair.Value;
                layer.Setback = overrides.Setbacks.TryGetValue(pair.Key, out var setback) ? setback : 0.0;
                layer.BehaviourByUser = true;
                layer.Warning = null;
            }
        }

        private void Collect()
        {
            for (var index = Layers.Count - 1; index >= 0; index--)
                if (Layers[index].Side == OmsiLayerSide.Left)
                    LeftSide.Add(Layers[index]);
            foreach (var layer in Layers)
                if (layer.Side == OmsiLayerSide.Right)
                    RightSide.Add(layer);
        }

        /// <summary>
        /// The behaviour at a mouth the project owner chose for a kind (27.11.2026): verges and hedges end at the corner,
        /// cycle paths cross the mouth, sidewalks and kerbs follow the corner; others get a safe default and a warning.
        /// A layer of low confidence ends at the corner.
        /// </summary>
        public static OmsiLayerBehaviour DefaultBehaviour(OmsiLayerKind kind)
        {
            switch (kind)
            {
                case OmsiLayerKind.Sidewalk:
                case OmsiLayerKind.Kerb:
                    return OmsiLayerBehaviour.FollowsCorner;
                case OmsiLayerKind.CyclePath:
                case OmsiLayerKind.Carriageway:
                case OmsiLayerKind.Rail:
                    return OmsiLayerBehaviour.ContinuesAcross;
                default:
                    return OmsiLayerBehaviour.EndsAtCorner;
            }
        }

        private static void ApplyDefaultBehaviour(OmsiCrossSectionLayer layer)
        {
            layer.BehaviourByUser = false;
            layer.Setback = 0.0;
            string warning = null;
            if (layer.Confidence == OmsiLayerConfidence.Low)
            {
                layer.Behaviour = OmsiLayerBehaviour.EndsAtCorner;
                warning = "The kind of this layer is uncertain; it ends at the corner. Choose its kind if it is wrong.";
            }
            else
            {
                layer.Behaviour = DefaultBehaviour(layer.Kind);
                switch (layer.Kind)
                {
                    case OmsiLayerKind.Median:
                        warning = "A median is cut by the mouth.";
                        break;
                    case OmsiLayerKind.Shoulder:
                    case OmsiLayerKind.Parking:
                    case OmsiLayerKind.Upright:
                    case OmsiLayerKind.Other:
                        if (layer.Side != OmsiLayerSide.Centre)
                            warning = "This layer ends at the corner; check that this suits it.";
                        break;
                    case OmsiLayerKind.Rail:
                        if (layer.Side != OmsiLayerSide.Centre)
                            warning = "A track beside the road crosses the mouth.";
                        break;
                }
            }
            if (warning != null || layer.Warning == null || layer.Source == OmsiLayerSource.User)
                layer.Warning = warning ?? layer.Warning;
        }

        // ---- Road type ----

        private static List<OmsiCrossSectionLayer> FromRoadType(OmsiSplineProfile profile, OmsiRoadType type, List<Band> bands)
        {
            var layers = new List<OmsiCrossSectionLayer>();
            var edges = new double[type.Lanes.Count + 1];
            edges[0] = -type.Width / 2.0;
            for (var index = 0; index < type.Lanes.Count; index++)
                edges[index + 1] = edges[index] + type.Lanes[index].Width;
            int first = -1, last = -1;
            for (var index = 0; index < type.Lanes.Count; index++)
                if (IsCarriageway(type.Lanes[index]))
                {
                    if (first < 0)
                        first = index;
                    last = index;
                }

            OmsiCrossSectionLayer current = null;
            for (var index = 0; index < type.Lanes.Count; index++)
            {
                var lane = type.Lanes[index];
                var side = first < 0 ? (edges[index] + edges[index + 1] < 0.0 ? OmsiLayerSide.Left : OmsiLayerSide.Right)
                    : index < first ? OmsiLayerSide.Left : index > last ? OmsiLayerSide.Right : OmsiLayerSide.Centre;
                var height = lane.Raised ? OmsiRoadTypeWriter.RaisedHeight : OmsiRoadTypeWriter.RoadHeight;
                if (type.KerbOn(index, -1))
                {
                    layers.Add(Kerb(profile, bands, edges[index], OmsiRoadTypeWriter.RoadHeight, height, side, OmsiLayerSource.RoadType));
                    current = null;
                }
                var kind = KindOf(lane);
                // Lanes of the carriageway next to each other make one layer, as they do on the ground.
                if (kind == OmsiLayerKind.Carriageway && current != null && current.Kind == OmsiLayerKind.Carriageway && Math.Abs(current.Right - edges[index]) < 1e-6)
                {
                    current.Right = edges[index + 1];
                    AddStrips(current, bands, edges[index], edges[index + 1]);
                }
                else
                {
                    current = new OmsiCrossSectionLayer
                    {
                        Kind = kind, Side = side, Left = edges[index], Right = edges[index + 1], Height = height,
                        Source = OmsiLayerSource.RoadType, Confidence = OmsiLayerConfidence.High
                    };
                    var band = BandAt(bands, (edges[index] + edges[index + 1]) / 2.0);
                    if (band != null)
                    {
                        current.TextureIndex = band.Texture;
                        current.Texture = TexturePath(profile, band.Texture);
                    }
                    AddStrips(current, bands, edges[index], edges[index + 1]);
                    layers.Add(current);
                }
                if (type.KerbOn(index, 1))
                {
                    layers.Add(Kerb(profile, bands, edges[index + 1], OmsiRoadTypeWriter.RoadHeight, height, side, OmsiLayerSource.RoadType));
                    current = null;
                }
            }
            return layers;
        }

        private static bool IsCarriageway(OmsiRoadLane lane)
        {
            return lane.Kind == OmsiRoadLaneKind.Driving || lane.Kind == OmsiRoadLaneKind.Bus || lane.Kind == OmsiRoadLaneKind.Tram && lane.Shared;
        }

        private static OmsiLayerKind KindOf(OmsiRoadLane lane)
        {
            switch (lane.Kind)
            {
                case OmsiRoadLaneKind.Sidewalk: return OmsiLayerKind.Sidewalk;
                case OmsiRoadLaneKind.Median: return OmsiLayerKind.Median;
                case OmsiRoadLaneKind.Bike: return OmsiLayerKind.CyclePath;
                case OmsiRoadLaneKind.Parking: return OmsiLayerKind.Parking;
                case OmsiRoadLaneKind.Tram: return lane.Shared ? OmsiLayerKind.Carriageway : OmsiLayerKind.Rail;
                case OmsiRoadLaneKind.Shoulder:
                    // A shoulder holding a row of hedge objects is a hedge, one of walls or fences an upright part (which warns at
                    // the corner, as UprightLayer's does); else a verge (design 2.4). Wall words go first: "hedge" words include them.
                    if (string.IsNullOrEmpty(lane.RowObject))
                        return OmsiLayerKind.Verge;
                    if (Matches(lane.RowObject, WallWords))
                        return OmsiLayerKind.Upright;
                    return Matches(lane.RowObject, HedgeWords) ? OmsiLayerKind.Hedge : OmsiLayerKind.Verge;
                default: return OmsiLayerKind.Carriageway;
            }
        }

        private static OmsiCrossSectionLayer Kerb(OmsiSplineProfile profile, List<Band> bands, double x, double low, double high, OmsiLayerSide side, OmsiLayerSource source)
        {
            var layer = new OmsiCrossSectionLayer
            {
                Kind = OmsiLayerKind.Kerb, Side = side, Left = x, Right = x, Height = high, Source = source, Confidence = OmsiLayerConfidence.High
            };
            foreach (var upright in UprightsNear(bands, x))
            {
                layer.TextureIndex = upright.Texture;
                layer.Texture = TexturePath(profile, upright.Texture);
                if (!layer.Strips.Contains(upright.Strip))
                    layer.Strips.Add(upright.Strip);
            }
            return layer;
        }

        // ---- Inference ----

        private static List<OmsiCrossSectionLayer> Infer(OmsiSplineProfile profile, List<Band> bands)
        {
            var layers = new List<OmsiCrossSectionLayer>();
            var levels = bands.FindAll(band => !band.Upright);
            if (levels.Count == 0)
                return layers;
            // Narrow details such as rail heads, kerb tops and gutter edges make no layer of their own; they belong to the kerb or neighbour beside them.
            var details = levels.FindAll(band => band.Width < DetailWidth && !profile.Lanes.Exists(lane => band.Contains(lane.X)));
            if (details.Count < levels.Count)
                levels.RemoveAll(details.Contains);
            else
                details.Clear();

            // The carriageway: the bands under lanes for vehicles; without them under rail lanes; without those the band through the spline.
            var vehicle = profile.Lanes.FindAll(lane => lane.Kind == 0);
            var rails = profile.Lanes.FindAll(lane => lane.Kind == OmsiSplineCategories.RailLane);
            var seeds = new List<int>();
            var seedKind = OmsiLayerKind.Carriageway;
            var seedConfidence = OmsiLayerConfidence.High;
            var seedLanes = vehicle.Count > 0 ? vehicle : rails;
            if (vehicle.Count == 0 && rails.Count > 0)
                seedKind = OmsiLayerKind.Rail;
            foreach (var lane in seedLanes)
            {
                var at = levels.IndexOf(BandAt(levels, lane.X));
                if (at >= 0 && !seeds.Contains(at))
                    seeds.Add(at);
            }
            if (seeds.Count == 0)
            {
                var nearest = 0;
                for (var index = 1; index < levels.Count; index++)
                    if (Distance(levels[index], 0.0) < Distance(levels[nearest], 0.0))
                        nearest = index;
                seeds.Add(nearest);
                var walk = profile.Lanes.Exists(lane => lane.Kind == 1 && levels[nearest].Contains(lane.X));
                seedKind = walk ? OmsiLayerKind.Sidewalk : OmsiLayerKind.Carriageway;
                seedConfidence = walk ? OmsiLayerConfidence.High : OmsiLayerConfidence.Low;
            }
            seeds.Sort();
            var nearestSeed = seeds[0];
            foreach (var seed in seeds)
                if (Distance(levels[seed], 0.0) < Distance(levels[nearestSeed], 0.0))
                    nearestSeed = seed;
            var baseHeight = levels[nearestSeed].Height;

            int from = seeds[0], to = seeds[seeds.Count - 1];
            var kinds = new OmsiLayerKind?[levels.Count];
            var confidence = new OmsiLayerConfidence[levels.Count];
            for (var index = from; index <= to; index++)
            {
                var band = levels[index];
                if (seeds.Contains(index) || Step(levels[index - 1], band) <= KerbRise && Step(band, levels[index + 1]) <= KerbRise)
                {
                    kinds[index] = seedKind;
                    confidence[index] = seedConfidence;
                }
                else
                {
                    // A raised band between the carriageways is a median.
                    kinds[index] = OmsiLayerKind.Median;
                    confidence[index] = OmsiLayerConfidence.High;
                }
            }
            // The carriageway reaches on over level bands at its height beside it, such as gutters, unless their name says otherwise.
            if (seedKind == OmsiLayerKind.Carriageway)
            {
                while (from > 0 && Joins(levels[from - 1], levels[from], baseHeight, profile))
                {
                    from--;
                    kinds[from] = seedKind;
                    confidence[from] = seedConfidence;
                }
                while (to + 1 < levels.Count && Joins(levels[to + 1], levels[to], baseHeight, profile))
                {
                    to++;
                    kinds[to] = seedKind;
                    confidence[to] = seedConfidence;
                }
            }

            for (var index = from - 1; index >= 0; index--)
                Guess(profile, levels, index, index + 1, from, baseHeight, kinds, confidence);
            for (var index = to + 1; index < levels.Count; index++)
                Guess(profile, levels, index, index - 1, to, baseHeight, kinds, confidence);

            // Layers from left to right: level bands, merged where neighbours share a kind of the carriageway, with kerbs and uprights between.
            OmsiCrossSectionLayer previous = null;
            Band previousBand = null;
            for (var index = 0; index < levels.Count; index++)
            {
                var band = levels[index];
                var side = index < from ? OmsiLayerSide.Left : index > to ? OmsiLayerSide.Right : OmsiLayerSide.Centre;
                if (previousBand != null)
                {
                    var rise = Step(previousBand, band);
                    var gap = band.Left - previousBand.Right;
                    var bothRail = kinds[index] == OmsiLayerKind.Rail && kinds[index - 1] == OmsiLayerKind.Rail;
                    if (rise > KerbRise && !bothRail)
                    {
                        var x = (band.Left + previousBand.Right) / 2.0;
                        var low = Math.Min(band.HeightLeft, previousBand.HeightRight);
                        var high = Math.Max(band.HeightLeft, previousBand.HeightRight);
                        var kerbSide = index - 1 < from ? OmsiLayerSide.Left : index > to ? OmsiLayerSide.Right : OmsiLayerSide.Centre;
                        var kerb = Kerb(profile, bands, x, low, high, kerbSide, OmsiLayerSource.Inferred);
                        kerb.Left = previousBand.Right;
                        kerb.Right = Math.Max(previousBand.Right, band.Left);
                        foreach (var detail in details)
                            if (detail.Left >= kerb.Left - 1e-6 && detail.Right <= kerb.Right + 1e-6)
                                foreach (var strip in detail.Strips)
                                    if (!kerb.Strips.Contains(strip))
                                        kerb.Strips.Add(strip);
                        if (high - low > UprightRise)
                        {
                            kerb.Kind = OmsiLayerKind.Upright;
                            kerb.Confidence = OmsiLayerConfidence.Low;
                        }
                        layers.Add(kerb);
                        previous = kerb;
                    }
                    else if (gap > 0.5 && !bothRail)
                        previous = null;
                }
                foreach (var upright in bands)
                    if (upright.Upright && upright.Rise > UprightRise && upright.X > (previousBand?.Right ?? double.MinValue) - 1e-6 && upright.X < band.Left - 1e-6 &&
                        !(previousBand != null && Step(previousBand, band) > KerbRise))
                        layers.Add(UprightLayer(profile, upright, index - 1 < from ? OmsiLayerSide.Left : index > to ? OmsiLayerSide.Right : OmsiLayerSide.Centre));

                var kind = kinds[index] ?? OmsiLayerKind.Other;
                if (previous != null && previous.Kind == kind && previous.Kind != OmsiLayerKind.Kerb && previous.Kind != OmsiLayerKind.Upright &&
                    previous.Side == side && (kind == OmsiLayerKind.Rail || previousBand != null && Step(previousBand, band) <= KerbRise && band.Left - previous.Right < 0.5))
                {
                    previous.Right = band.Right;
                    previous.Height = Math.Max(previous.Height, band.Height);
                    foreach (var strip in band.Strips)
                        if (!previous.Strips.Contains(strip))
                            previous.Strips.Add(strip);
                    if (confidence[index] < previous.Confidence)
                        previous.Confidence = confidence[index];
                }
                else
                {
                    previous = new OmsiCrossSectionLayer
                    {
                        Kind = kind, Side = side, Left = band.Left, Right = band.Right, Height = band.Height, TextureIndex = band.Texture,
                        Texture = TexturePath(profile, band.Texture), Source = OmsiLayerSource.Inferred, Confidence = confidence[index]
                    };
                    previous.Strips.AddRange(band.Strips);
                    layers.Add(previous);
                }
                previousBand = band;
            }
            // Walls, fences and hedges outside the last band.
            foreach (var upright in bands)
                if (upright.Upright && upright.Rise > UprightRise && upright.X >= levels[levels.Count - 1].Right - 1e-6)
                    layers.Add(UprightLayer(profile, upright, OmsiLayerSide.Right));
            var leftEdge = levels[0].Left;
            var outerLeft = new List<OmsiCrossSectionLayer>();
            foreach (var upright in bands)
                if (upright.Upright && upright.Rise > UprightRise && upright.X <= leftEdge + 1e-6)
                    outerLeft.Add(UprightLayer(profile, upright, OmsiLayerSide.Left));
            layers.InsertRange(0, outerLeft);
            // The carriageway's texture is that under the vehicle lane nearest the spline.
            foreach (var layer in layers)
                if (layer.Kind == seedKind && layer.Side == OmsiLayerSide.Centre && layer.Left <= levels[nearestSeed].Left + 1e-6 && layer.Right >= levels[nearestSeed].Right - 1e-6)
                {
                    layer.TextureIndex = levels[nearestSeed].Texture;
                    layer.Texture = TexturePath(profile, layer.TextureIndex);
                    layer.Height = levels[nearestSeed].Height;
                }
            return layers;
        }

        private static OmsiCrossSectionLayer UprightLayer(OmsiSplineProfile profile, Band upright, OmsiLayerSide side)
        {
            var hedge = upright.Alpha || Matches(TexturePath(profile, upright.Texture), HedgeWords) && !Matches(TexturePath(profile, upright.Texture), WallWords);
            var layer = new OmsiCrossSectionLayer
            {
                Kind = hedge ? OmsiLayerKind.Hedge : OmsiLayerKind.Upright, Side = side, Left = upright.X, Right = upright.X, Height = upright.Height,
                TextureIndex = upright.Texture, Texture = TexturePath(profile, upright.Texture), Source = OmsiLayerSource.Inferred,
                Confidence = OmsiLayerConfidence.Medium
            };
            layer.Strips.Add(upright.Strip);
            return layer;
        }

        private static bool Joins(Band band, Band neighbour, double baseHeight, OmsiSplineProfile profile)
        {
            if (Math.Abs(band.Height - baseHeight) > 0.15 || band.Left - neighbour.Right > 0.05 && neighbour.Left - band.Right > 0.05 ||
                (band.Left < neighbour.Left ? Step(band, neighbour) : Step(neighbour, band)) > KerbRise)
                return false;
            if (profile.Lanes.Exists(lane => lane.Kind == OmsiSplineCategories.RailLane && band.Contains(lane.X)))
                return false;
            var name = TexturePath(profile, band.Texture);
            return !band.Alpha && !Matches(name, CycleWords) && !Matches(name, GrassWords) && !Matches(name, RailWords) && !Matches(name, HedgeWords);
        }

        /// <summary>Guesses the kind of a level band outside the carriageway from its paths, height, texture name and place.</summary>
        private static void Guess(OmsiSplineProfile profile, List<Band> levels, int index, int inner, int edge, double baseHeight,
            OmsiLayerKind?[] kinds, OmsiLayerConfidence[] confidence)
        {
            var band = levels[index];
            var name = TexturePath(profile, band.Texture);
            var rise = band.Height - baseHeight;
            var walkLane = profile.Lanes.Exists(lane => lane.Kind == 1 && band.Contains(lane.X));
            var railLane = profile.Lanes.Exists(lane => lane.Kind == OmsiSplineCategories.RailLane && band.Contains(lane.X));
            var innerKind = kinds[inner];
            OmsiLayerKind kind;
            OmsiLayerConfidence sure;
            if (railLane)
            {
                kind = OmsiLayerKind.Rail;
                sure = OmsiLayerConfidence.High;
            }
            else if (walkLane)
            {
                kind = Matches(name, CycleWords) ? OmsiLayerKind.CyclePath : OmsiLayerKind.Sidewalk;
                sure = kind == OmsiLayerKind.Sidewalk ? OmsiLayerConfidence.High : OmsiLayerConfidence.Medium;
            }
            else if (band.Alpha)
            {
                kind = OmsiLayerKind.Other;
                sure = OmsiLayerConfidence.Low;
            }
            else if (Matches(name, CycleWords))
            {
                kind = OmsiLayerKind.CyclePath;
                sure = band.Width >= 0.8 && band.Width <= 3.5 ? OmsiLayerConfidence.Medium : OmsiLayerConfidence.Low;
            }
            else if (Matches(name, WallWords))
            {
                kind = OmsiLayerKind.Upright;
                sure = OmsiLayerConfidence.Medium;
            }
            else if (Matches(name, HedgeWords))
            {
                kind = OmsiLayerKind.Hedge;
                sure = OmsiLayerConfidence.Medium;
            }
            else if (Matches(name, GrassWords))
            {
                kind = OmsiLayerKind.Verge;
                sure = OmsiLayerConfidence.Medium;
            }
            else if (Matches(name, WalkWords))
            {
                kind = OmsiLayerKind.Sidewalk;
                sure = OmsiLayerConfidence.Medium;
            }
            else if (Matches(name, RailWords))
            {
                kind = OmsiLayerKind.Rail;
                sure = OmsiLayerConfidence.Medium;
            }
            else if (Matches(name, KerbWords) && band.Width <= 0.5)
            {
                kind = OmsiLayerKind.Kerb;
                sure = OmsiLayerConfidence.Medium;
            }
            else if (rise > KerbRise && (inner == edge || innerKind == OmsiLayerKind.Kerb) && band.Width >= 0.8)
            {
                // The first raised band beside the carriageway is most likely the sidewalk.
                kind = OmsiLayerKind.Sidewalk;
                sure = OmsiLayerConfidence.Medium;
            }
            else if (innerKind.HasValue && Math.Abs(band.Height - levels[inner].Height) <= KerbRise && innerKind != OmsiLayerKind.Carriageway &&
                     TexturePath(profile, levels[inner].Texture) == name)
            {
                kind = innerKind.Value;
                sure = OmsiLayerConfidence.Low;
            }
            else if (Math.Abs(rise) <= KerbRise)
            {
                kind = OmsiLayerKind.Shoulder;
                sure = OmsiLayerConfidence.Low;
            }
            else
            {
                kind = OmsiLayerKind.Other;
                sure = OmsiLayerConfidence.Low;
            }
            kinds[index] = kind;
            confidence[index] = sure;
        }

        // ---- Bands of the profile ----

        private sealed class Band
        {
            public bool Upright;
            public double Left, Right, Height;

            /// <summary>Heights at the left and right edge of a level band.</summary>
            public double HeightLeft, HeightRight;
            public int Texture = -1;
            public bool Alpha;
            public List<int> Strips = new List<int>();

            // Upright parts only.
            public double X, Rise;
            public int Strip = -1;

            public double Width => Right - Left;

            public bool Contains(double x)
            {
                return x >= Left - 0.01 && x <= Right + 0.01;
            }
        }

        private struct Segment
        {
            public double X0, X1, H0, H1;
            public int Texture, Strip;
            public bool Alpha;

            public double HeightAt(double x)
            {
                return X1 - X0 < 1e-9 ? Math.Max(H0, H1) : H0 + (H1 - H0) * (x - X0) / (X1 - X0);
            }
        }

        /// <summary>
        /// The level bands of the profile as seen from above, left to right (the top surface, wide strips before overlays
        /// such as road markings), and its upright parts (steeper than 45°).
        /// </summary>
        private static List<Band> Bands(OmsiSplineProfile profile)
        {
            var level = new List<Segment>();
            var uprights = new List<Band>();
            for (var stripIndex = 0; stripIndex < profile.Strips.Count; stripIndex++)
            {
                var strip = profile.Strips[stripIndex];
                var alpha = strip.TextureIndex >= 0 && strip.TextureIndex < profile.Textures.Count && profile.Textures[strip.TextureIndex].UsesAlpha;
                for (var index = 0; index + 1 < strip.Points.Count; index++)
                {
                    var a = strip.Points[index];
                    var b = strip.Points[index + 1];
                    var dx = Math.Abs(b.X - a.X);
                    var dh = Math.Abs(b.Height - a.Height);
                    if (dx < OmsiSplineSurface.MinimumWidth || dh > KerbRise && dh > dx)
                    {
                        if (dh >= OmsiSplineSurface.MinimumWidth)
                            uprights.Add(new Band
                            {
                                Upright = true, X = (a.X + b.X) / 2.0, Left = Math.Min(a.X, b.X), Right = Math.Max(a.X, b.X), Height = Math.Max(a.Height, b.Height),
                                Rise = dh, Texture = strip.TextureIndex, Alpha = alpha, Strip = stripIndex
                            });
                        continue;
                    }
                    level.Add(a.X <= b.X
                        ? new Segment { X0 = a.X, X1 = b.X, H0 = a.Height, H1 = b.Height, Texture = strip.TextureIndex, Strip = stripIndex, Alpha = alpha }
                        : new Segment { X0 = b.X, X1 = a.X, H0 = b.Height, H1 = a.Height, Texture = strip.TextureIndex, Strip = stripIndex, Alpha = alpha });
                }
            }

            var stops = new List<double>();
            foreach (var segment in level)
            {
                stops.Add(segment.X0);
                stops.Add(segment.X1);
            }
            stops.Sort();
            var bands = new List<Band>();
            for (var index = 0; index + 1 < stops.Count; index++)
            {
                var x0 = stops[index];
                var x1 = stops[index + 1];
                if (x1 - x0 < 1e-4)
                    continue;
                var middle = (x0 + x1) / 2.0;
                Segment? best = null;
                var top = double.MinValue;
                // Roofs of tunnels and galleries are no ground: the top is the highest surface below them where there is one.
                var ground = level.Exists(segment => segment.X0 <= middle && segment.X1 >= middle && segment.HeightAt(middle) <= RoofHeight);
                foreach (var segment in level)
                    if (segment.X0 <= middle && segment.X1 >= middle && (!ground || segment.HeightAt(middle) <= RoofHeight))
                        top = Math.Max(top, segment.HeightAt(middle));
                if (top == double.MinValue)
                    continue;
                // Of the segments at the top, an opaque one before one with alpha, a wide one before an overlay.
                foreach (var segment in level)
                {
                    if (!(segment.X0 <= middle && segment.X1 >= middle) || segment.HeightAt(middle) < top - 0.05 || segment.HeightAt(middle) > top + 1e-9)
                        continue;
                    if (best == null || best.Value.Alpha && !segment.Alpha ||
                        best.Value.Alpha == segment.Alpha && segment.X1 - segment.X0 > best.Value.X1 - best.Value.X0)
                        best = segment;
                }
                var chosen = best.Value;
                var height = (chosen.HeightAt(x0) + chosen.HeightAt(x1)) / 2.0;
                var last = bands.Count > 0 ? bands[bands.Count - 1] : null;
                if (last != null && last.Texture == chosen.Texture && last.Alpha == chosen.Alpha && x0 - last.Right < OmsiSplineSurface.MinimumWidth &&
                    Math.Abs(last.HeightRight - chosen.HeightAt(x0)) <= KerbRise)
                {
                    var total = last.Width + (x1 - x0);
                    last.Height = (last.Height * last.Width + height * (x1 - x0)) / total;
                    last.Right = x1;
                    last.HeightRight = chosen.HeightAt(x1);
                    if (!last.Strips.Contains(chosen.Strip))
                        last.Strips.Add(chosen.Strip);
                }
                else
                {
                    var band = new Band
                    {
                        Left = x0, Right = x1, Height = height, HeightLeft = chosen.HeightAt(x0), HeightRight = chosen.HeightAt(x1), Texture = chosen.Texture,
                        Alpha = chosen.Alpha
                    };
                    band.Strips.Add(chosen.Strip);
                    bands.Add(band);
                }
            }
            bands.AddRange(uprights);
            return bands;
        }

        /// <summary>The jump in height from a level band to the next on its right.</summary>
        private static double Step(Band left, Band right)
        {
            return Math.Abs(right.HeightLeft - left.HeightRight);
        }

        private static Band BandAt(List<Band> bands, double x)
        {
            Band best = null;
            foreach (var band in bands)
                if (!band.Upright && band.Contains(x) && (best == null || Distance(band, x) < Distance(best, x)))
                    best = band;
            return best;
        }

        private static IEnumerable<Band> UprightsNear(List<Band> bands, double x)
        {
            foreach (var band in bands)
                if (band.Upright && Math.Abs(band.X - x) <= 0.1)
                    yield return band;
        }

        private static void AddStrips(OmsiCrossSectionLayer layer, List<Band> bands, double left, double right)
        {
            foreach (var band in bands)
                if (!band.Upright && band.Right > left + 1e-6 && band.Left < right - 1e-6)
                    foreach (var strip in band.Strips)
                        if (!layer.Strips.Contains(strip))
                            layer.Strips.Add(strip);
        }

        private static double Distance(Band band, double x)
        {
            return x < band.Left ? band.Left - x : x > band.Right ? x - band.Right : 0.0;
        }

        private static string TexturePath(OmsiSplineProfile profile, int texture)
        {
            return texture >= 0 && texture < profile.Textures.Count ? profile.Textures[texture].Path : null;
        }

        // ---- Texture names ----

        private static readonly string[] CycleWords = { "radweg", "fahrrad", "bike", "cycl", "_rad", "rad_" };
        private static readonly string[] WalkWords = { "geh", "fussweg", "fusweg", "fußweg", "pflaster", "walk", "pave", "side", "trottoir", "platten" };
        private static readonly string[] GrassWords = { "gras", "rasen", "wiese", "gruen", "grün", "green", "verge", "lawn" };
        private static readonly string[] HedgeWords = { "hecke", "hedge", "busch", "bush", "zaun", "fence", "mauer", "wall" };
        private static readonly string[] WallWords = { "mauer", "wall", "zaun", "fence" };
        private static readonly string[] RailWords = { "gleis", "schiene", "schotter", "ballast", "rail", "track" };
        private static readonly string[] KerbWords = { "kerb", "curb", "bord" };

        private static bool Matches(string path, string[] words)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            var name = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            foreach (var word in words)
                if (name.IndexOf(word, StringComparison.Ordinal) >= 0)
                    return true;
            return false;
        }

        // ---- Words ----

        public static string Word(OmsiLayerKind kind)
        {
            switch (kind)
            {
                case OmsiLayerKind.Carriageway: return "road";
                case OmsiLayerKind.Kerb: return "kerb";
                case OmsiLayerKind.Sidewalk: return "sidewalk";
                case OmsiLayerKind.CyclePath: return "cycle";
                case OmsiLayerKind.Verge: return "verge";
                case OmsiLayerKind.Hedge: return "hedge";
                case OmsiLayerKind.Median: return "median";
                case OmsiLayerKind.Shoulder: return "shoulder";
                case OmsiLayerKind.Parking: return "parking";
                case OmsiLayerKind.Rail: return "rail";
                case OmsiLayerKind.Upright: return "upright";
                default: return "other";
            }
        }

        public static bool TryKind(string word, out OmsiLayerKind kind)
        {
            foreach (OmsiLayerKind each in Enum.GetValues(typeof(OmsiLayerKind)))
                if (string.Equals(Word(each), word, StringComparison.OrdinalIgnoreCase))
                {
                    kind = each;
                    return true;
                }
            if (string.Equals(word, "curb", StringComparison.OrdinalIgnoreCase))
            {
                kind = OmsiLayerKind.Kerb;
                return true;
            }
            kind = OmsiLayerKind.Other;
            return false;
        }

        public static string Word(OmsiLayerBehaviour behaviour)
        {
            switch (behaviour)
            {
                case OmsiLayerBehaviour.ContinuesAcross: return "across";
                case OmsiLayerBehaviour.FollowsCorner: return "follow";
                default: return "end";
            }
        }

        public static bool TryBehaviour(string word, out OmsiLayerBehaviour behaviour)
        {
            foreach (OmsiLayerBehaviour each in Enum.GetValues(typeof(OmsiLayerBehaviour)))
                if (string.Equals(Word(each), word, StringComparison.OrdinalIgnoreCase))
                {
                    behaviour = each;
                    return true;
                }
            behaviour = OmsiLayerBehaviour.EndsAtCorner;
            return false;
        }

        /// <summary>A line per layer for logs and probes, such as <c>2 Right Sidewalk 4.00..7.00 h0.25 Inferred/High follow</c>.</summary>
        public string Describe()
        {
            var text = new StringBuilder();
            foreach (var layer in Layers)
                text.Append(layer.Index).Append(' ').Append(layer.Side).Append(' ').Append(layer.Kind).Append(' ')
                    .Append(OmsiNumberFormat.Format(layer.Left)).Append("..").Append(OmsiNumberFormat.Format(layer.Right)).Append(" h")
                    .Append(OmsiNumberFormat.Format(layer.Height)).Append(' ').Append(layer.Source).Append('/').Append(layer.Confidence).Append(' ')
                    .Append(Word(layer.Behaviour)).Append(layer.Texture != null ? " " + System.IO.Path.GetFileName(layer.Texture) : string.Empty).Append('\n');
            return text.ToString();
        }
    }
}
