using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OmsiMapEditor.OMSI
{
    /// <summary>What made an object file: a star junction, a road piece with mouths (ADR 106) or something else.</summary>
    public enum OmsiGeneratedObjectKind
    {
        Foreign,
        StarJunction,
        RoadPiece
    }

    public static class OmsiGeneratedObjects
    {
        private const string StarMark = ": a junction of ";

        /// <summary>The starts of the description line the star generator writes, now and before the rename (ADR 034).</summary>
        private static readonly string[] StarMakers = { "Made by OMSI MapWorks", "Made by OMSI Map Editor (Mapforge)" };

        /// <summary>
        /// The kind of a .sco by its text: a road piece carries a line starting <c>MapWorks road piece:</c>, a star junction
        /// a line starting <c>MapWorks arms:</c> or the star generator's description (<c>Made by OMSI MapWorks: a junction of</c>).
        /// A foreign description that merely holds ": a junction of " stays foreign. A road piece wins, so tools never treat
        /// one as a star.
        /// </summary>
        public static OmsiGeneratedObjectKind KindOf(string scoText)
        {
            if (string.IsNullOrEmpty(scoText))
                return OmsiGeneratedObjectKind.Foreign;
            var star = false;
            foreach (var raw in scoText.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith(OmsiRoadPieceDefinition.VersionPrefix, StringComparison.Ordinal))
                    return OmsiGeneratedObjectKind.RoadPiece;
                if (line.StartsWith(OmsiGeneratedJunction.ArmsPrefix, StringComparison.Ordinal) || IsStarDescription(line))
                    star = true;
            }
            return star ? OmsiGeneratedObjectKind.StarJunction : OmsiGeneratedObjectKind.Foreign;
        }

        private static bool IsStarDescription(string line)
        {
            foreach (var maker in StarMakers)
                if (line.StartsWith(maker + StarMark, StringComparison.Ordinal))
                    return true;
            return false;
        }

        public static OmsiGeneratedObjectKind KindOf(byte[] scoBytes)
        {
            return scoBytes == null ? OmsiGeneratedObjectKind.Foreign : KindOf(OmsiTextFile.Decode(scoBytes));
        }
    }

    public enum OmsiRoadPieceSide
    {
        Left,
        Right
    }

    /// <summary>The form of a corner between main road and side road.</summary>
    public enum OmsiRoadPieceCornerKind
    {
        Kerb,
        Flat,
        Taper
    }

    /// <summary>One corner of a mouth: upstream (towards the piece's start) or downstream.</summary>
    public sealed class OmsiRoadPieceCorner
    {
        public const double DefaultRadius = 8.0;

        public double Radius { get; set; } = DefaultRadius;

        /// <summary>Length of the funnel along the main road in metres; 0 for none.</summary>
        public double Flare { get; set; }

        public OmsiRoadPieceCornerKind Kind { get; set; } = OmsiRoadPieceCornerKind.Kerb;

        /// <summary>Tokens of the line the editor does not know, kept verbatim.</summary>
        public List<string> UnknownTokens { get; } = new List<string>();
    }

    /// <summary>The behaviours the user chose for the layers on one corner of a mouth, with a fingerprint per layer index.</summary>
    public sealed class OmsiRoadPieceLayerSettings
    {
        /// <summary>Behaviour choices by layer index of the main profile; kinds are not kept here.</summary>
        public OmsiLayerOverrides Overrides { get; } = new OmsiLayerOverrides();

        /// <summary>
        /// Per index the layer the choice was made for, such as <c>sidewalk@4.25</c> (kind and left edge to the centimetre).
        /// Lets a stored choice be recognised as stale when the classification of the profile changes.
        /// </summary>
        public Dictionary<int, string> Fingerprints { get; } = new Dictionary<int, string>();

        public static string FingerprintOf(OmsiCrossSectionLayer layer)
        {
            if (layer == null)
                throw new ArgumentNullException(nameof(layer));
            var left = Math.Round(layer.Left, 2, MidpointRounding.AwayFromZero);
            return OmsiCrossSectionLayers.Word(layer.Kind) + "@" + OmsiNumberFormat.Format(left == 0.0 ? 0.0 : left);
        }

        /// <summary>Sets a behaviour and records the fingerprint of the layer it is meant for.</summary>
        public void Set(OmsiCrossSectionLayer layer, OmsiLayerBehaviour behaviour, double setback = 0.0)
        {
            Overrides.SetBehaviour(layer.Index, behaviour, setback);
            Fingerprints[layer.Index] = FingerprintOf(layer);
        }

        /// <summary>
        /// The indexes whose choice no longer fits the layers: the layer is gone, or its kind or left edge differ from the
        /// fingerprint. A choice without fingerprint counts as fitting.
        /// </summary>
        public List<int> Stale(OmsiCrossSectionLayers layers)
        {
            if (layers == null)
                throw new ArgumentNullException(nameof(layers));
            var stale = new List<int>();
            foreach (var index in new SortedSet<int>(Overrides.Behaviours.Keys))
            {
                var layer = layers.ByIndex(index);
                if (layer == null)
                    stale.Add(index);
                else if (Fingerprints.TryGetValue(index, out var print) && !string.Equals(print, FingerprintOf(layer), StringComparison.Ordinal))
                    stale.Add(index);
            }
            return stale;
        }

        public bool IsEmpty => Overrides.Behaviours.Count == 0;
    }

    /// <summary>Where a side road joins the main road of a piece.</summary>
    public sealed class OmsiRoadPieceMouth
    {
        public const double MinimumAngle = 20.0;
        public const double MaximumAngle = 160.0;

        /// <summary>Station along the main road in metres from the piece's start.</summary>
        public double Station { get; set; }

        public OmsiRoadPieceSide Side { get; set; } = OmsiRoadPieceSide.Right;

        /// <summary>Angle in degrees between the direction of travel and the side road, 20 to 160.</summary>
        public double AngleDegrees { get; set; } = 90.0;

        public string ProfilePath { get; set; }
        public bool Mirrored { get; set; }

        /// <summary>Length of the arm in metres; null lets the layout choose.</summary>
        public double? ArmLength { get; set; }

        public OmsiRoadPieceCorner Upstream { get; } = new OmsiRoadPieceCorner();
        public OmsiRoadPieceCorner Downstream { get; } = new OmsiRoadPieceCorner();

        public OmsiRoadPieceLayerSettings UpstreamLayers { get; } = new OmsiRoadPieceLayerSettings();
        public OmsiRoadPieceLayerSettings DownstreamLayers { get; } = new OmsiRoadPieceLayerSettings();

        /// <summary>
        /// Whether the main road's own edge line on the mouth's side is cut between the corners, kept as the token
        /// <c>edgeline=cut</c> or <c>edgeline=keep</c> of the mouth line (ADR 106, markings at road pieces); null when the choice was never
        /// made, which writes no token and builds as kept. With <c>cut</c> the generator draws the main road's line strips on that side
        /// (<see cref="OmsiRoadPieceMarkings.EdgeLineStrips"/>) only up to the corners; kept, they run across the mouth, also where they lie
        /// on the edge of a verge or shoulder that ends at the corners. An edge line painted into the carriageway's texture cannot be cut.
        /// </summary>
        public bool? CutsEdgeLine { get; set; }

        public List<string> UnknownTokens { get; } = new List<string>();
    }

    /// <summary>
    /// All a road piece with mouths needs to be built again (ADR 106, M1): the main road it replaces, its mouths with
    /// corners and layer choices, the user's layer kinds and the path keys. Kept as free text in the generated .sco:
    /// <code>
    /// MapWorks road piece: 1
    /// MapWorks piece main: profile="Splines\a b.sli" spline=12 s0=10 s1=58.2 mirrored=0 radius=-310 h0=12.4 h1=13.1 g0=1.2 g1=1.6 c0=-2.5 c1=-2.5 skew0=0 skew1=0 chain=153.7
    /// MapWorks piece mouth 0: at=21.5 side=right angle=34 profile="Splines\side.sli" mirrored=0 length=auto
    /// MapWorks piece corner 0.up: radius=8 flare=6 kind=kerb
    /// MapWorks piece layers 0.up: 3=end 4=across:1.5 | 3=sidewalk@4.25 4=cycle@6.5
    /// MapWorks piece layer kinds: main.4=cycle side.2=sidewalk
    /// MapWorks path keys: 0.0.1.0 0.0.1.1 0.2.0.0
    /// MapWorks piece markings: 0.0.1-1.0.3 edge 0; 2.1.0-2.1.2 giveway 0
    /// MapWorks piece marking points: p0 2 1.5 -1.75
    /// </code>
    /// A missing line or key keeps its default; unknown keys and unknown <c>MapWorks piece</c> lines are kept verbatim
    /// (with their blanks, without their line ending). Mouths are numbered 0, 1, 2 ... without gaps, and corner and layers
    /// lines need the line of their mouth. Layer indexes lie below <see cref="OmsiLayerOverrides.IndexLimit"/>.
    /// A higher version than <see cref="CurrentVersion"/> is read only: <see cref="Write"/> gives back its lines unchanged.
    /// </summary>
    public sealed class OmsiRoadPieceDefinition
    {
        public const int CurrentVersion = 1;
        internal const string VersionPrefix = "MapWorks road piece:";
        private const string LinePrefix = "MapWorks piece ";
        private const string MainPrefix = "MapWorks piece main:";
        private const string MouthPrefix = "MapWorks piece mouth ";
        private const string CornerPrefix = "MapWorks piece corner ";
        private const string LayersPrefix = "MapWorks piece layers ";
        private const string KindsPrefix = "MapWorks piece layer kinds:";
        private const string KeysPrefix = "MapWorks path keys:";

        public int Version { get; private set; } = CurrentVersion;

        /// <summary>Written by a newer MapWorks: shown, never rebuilt or rewritten.</summary>
        public bool IsReadOnly => Version > CurrentVersion;

        // ---- Main road ----
        public string ProfilePath { get; set; }

        /// <summary>ID of the spline the piece was cut from; null when unknown.</summary>
        public long? SplineId { get; set; }

        /// <summary>Station range along the main spline in metres that the piece replaces.</summary>
        public double StartStation { get; set; }

        public double EndStation { get; set; }
        public double Length => EndStation - StartStation;
        public bool Mirrored { get; set; }

        /// <summary>Radius as the spline writes it (sign = direction); 0 for straight.</summary>
        public double Radius { get; set; }

        public double StartHeight { get; set; }
        public double EndHeight { get; set; }

        /// <summary>Gradient in percent at start and end.</summary>
        public double StartGradient { get; set; }

        public double EndGradient { get; set; }

        /// <summary>Cant in percent at start and end.</summary>
        public double StartCant { get; set; }

        public double EndCant { get; set; }
        public double StartSkew { get; set; }
        public double EndSkew { get; set; }

        /// <summary>The chain distance of the main spline at the piece's start (field 17).</summary>
        public double ChainOffset { get; set; }

        public List<string> MainUnknownTokens { get; } = new List<string>();

        public List<OmsiRoadPieceMouth> Mouths { get; } = new List<OmsiRoadPieceMouth>();

        /// <summary>The user's layer kinds for the main profile and for the side profile, by layer index.</summary>
        public OmsiLayerOverrides MainKinds { get; } = new OmsiLayerOverrides();

        public OmsiLayerOverrides SideKinds { get; } = new OmsiLayerOverrides();

        /// <summary>Stable path keys such as <c>0.2.1.0</c> (node.arm.lane.part); the position is the path index (step 6).</summary>
        public List<string> PathKeys { get; } = new List<string>();

        /// <summary>
        /// The road markings of the piece (ADR 044 at road pieces): lines, areas, arrows and free points, read from and written to the
        /// <see cref="OmsiMarkingPrefixes.Piece"/> lines after the path keys, each only with something to keep. A MapWorks before them
        /// kept these lines as <see cref="UnknownLines"/>, so they read the same either way.
        /// </summary>
        public OmsiMarkingSet Markings { get; private set; } = new OmsiMarkingSet();

        /// <summary>Lines starting <c>MapWorks piece</c> the editor does not know, verbatim and in order.</summary>
        public List<string> UnknownLines { get; } = new List<string>();

        private List<string> readOnlyLines;

        public int PathIndexOf(string key)
        {
            return PathKeys.IndexOf(key);
        }

        // ---- Validation ----

        /// <summary>Every problem of the definition as a sentence; empty when it can be built.</summary>
        public List<string> Validate()
        {
            var errors = new List<string>();
            if (string.IsNullOrWhiteSpace(ProfilePath))
                errors.Add("The main road has no profile.");
            if (!IsFinite(StartStation) || !IsFinite(EndStation))
                errors.Add("The piece runs from " + Number(StartStation) + " m to " + Number(EndStation) + " m; both must be finite numbers.");
            else if (!(EndStation > StartStation))
                errors.Add("The piece ends at " + Number(EndStation) + " m, not after its start at " + Number(StartStation) + " m.");
            else if (Length > MaximumSize)
                errors.Add("The piece is " + Number(Length) + " m long, more than " + Number(MaximumSize) + " m.");
            if (!IsFinite(Radius) || (Radius != 0.0 && Math.Abs(Radius) < MinimumMainRadius))
                errors.Add("The main road's radius of " + Number(Radius) + " m must be 0 m (straight) or at least " + Number(MinimumMainRadius) + " m.");
            foreach (var value in new[] { StartHeight, EndHeight, StartGradient, EndGradient, StartCant, EndCant, StartSkew, EndSkew, ChainOffset })
                if (!IsFinite(value))
                {
                    errors.Add("The main road holds a value of " + Number(value) + "; heights, gradients, cants, skews and the chain must be finite numbers.");
                    break;
                }
            for (var index = 0; index < Mouths.Count; index++)
            {
                var mouth = Mouths[index];
                var name = "Mouth " + index.ToString(CultureInfo.InvariantCulture);
                if (double.IsNaN(mouth.AngleDegrees) || mouth.AngleDegrees < OmsiRoadPieceMouth.MinimumAngle || mouth.AngleDegrees > OmsiRoadPieceMouth.MaximumAngle)
                    errors.Add(name + ": the angle of " + Number(mouth.AngleDegrees) + "° lies outside " + Number(OmsiRoadPieceMouth.MinimumAngle) + "° to " +
                               Number(OmsiRoadPieceMouth.MaximumAngle) + "°.");
                if (!(mouth.Station > 0.0 && mouth.Station < Length))
                    errors.Add(name + ": it lies at " + Number(mouth.Station) + " m, not inside the piece of " + Number(Length) + " m.");
                if (string.IsNullOrWhiteSpace(mouth.ProfilePath))
                    errors.Add(name + ": the side road has no profile.");
                if (mouth.ArmLength.HasValue && !(mouth.ArmLength.Value > 0.0 && mouth.ArmLength.Value <= MaximumSize))
                    errors.Add(name + ": the arm length of " + Number(mouth.ArmLength.Value) + " m must be above 0 m and at most " + Number(MaximumSize) + " m.");
                var pieceLength = IsFinite(Length) && Length > 0.0 ? Length : 0.0;
                CheckCorner(errors, name + ", upstream corner", mouth.Upstream, pieceLength);
                CheckCorner(errors, name + ", downstream corner", mouth.Downstream, pieceLength);
                CheckSetbacks(errors, name + ", upstream layers", mouth.UpstreamLayers);
                CheckSetbacks(errors, name + ", downstream layers", mouth.DownstreamLayers);
            }
            for (var first = 0; first < Mouths.Count; first++)
                for (var second = first + 1; second < Mouths.Count; second++)
                {
                    var a = Mouths[first];
                    var b = Mouths[second];
                    if (a.Side != b.Side)
                        continue;
                    var from = Math.Max(a.Station - Reach(a.Upstream), b.Station - Reach(b.Upstream));
                    var to = Math.Min(a.Station + Reach(a.Downstream), b.Station + Reach(b.Downstream));
                    if (from < to || a.Station == b.Station)
                        errors.Add("Mouth " + first.ToString(CultureInfo.InvariantCulture) + " and mouth " + second.ToString(CultureInfo.InvariantCulture) +
                                   " on the " + (a.Side == OmsiRoadPieceSide.Left ? "left" : "right") + " overlap from " + Number(Math.Min(from, to)) +
                                   " m to " + Number(Math.Max(from, to)) + " m.");
                }
            return errors;
        }

        /// <summary>How far a corner reaches along the main road from its mouth's station: radius and flare.</summary>
        private static double Reach(OmsiRoadPieceCorner corner)
        {
            var radius = double.IsNaN(corner.Radius) ? 0.0 : Math.Max(0.0, corner.Radius);
            var flare = double.IsNaN(corner.Flare) ? 0.0 : Math.Max(0.0, corner.Flare);
            return radius + flare;
        }

        private static void CheckSetbacks(List<string> errors, string name, OmsiRoadPieceLayerSettings settings)
        {
            foreach (var index in new SortedSet<int>(settings.Overrides.Setbacks.Keys))
            {
                var setback = settings.Overrides.Setbacks[index];
                if (double.IsNaN(setback) || setback < 0.0)
                    errors.Add(name + ": the setback of " + Number(setback) + " m for layer " + index.ToString(CultureInfo.InvariantCulture) +
                               " must not be negative.");
                else if (setback > MaximumSize)
                    errors.Add(name + ": the setback of " + Number(setback) + " m for layer " + index.ToString(CultureInfo.InvariantCulture) +
                               " is more than " + Number(MaximumSize) + " m.");
            }
        }

        private static void CheckCorner(List<string> errors, string name, OmsiRoadPieceCorner corner, double pieceLength)
        {
            if (double.IsNaN(corner.Radius) || corner.Radius < 0.0)
                errors.Add(name + ": the radius of " + Number(corner.Radius) + " m must not be negative.");
            else if (corner.Radius > MaximumSize)
                errors.Add(name + ": the radius of " + Number(corner.Radius) + " m is more than " + Number(MaximumSize) + " m.");
            else if (corner.Radius == 0.0 && corner.Kind == OmsiRoadPieceCornerKind.Kerb)
                errors.Add(name + ": a kerbed corner needs a radius above 0 m.");
            if (double.IsNaN(corner.Flare) || corner.Flare < 0.0)
                errors.Add(name + ": the flare of " + Number(corner.Flare) + " m must not be negative.");
            else if (corner.Flare > pieceLength)
                errors.Add(name + ": the flare of " + Number(corner.Flare) + " m is longer than the piece of " + Number(pieceLength) + " m.");
        }

        /// <summary>The largest length, radius, flare or setback a piece accepts, in metres.</summary>
        public const double MaximumSize = 500.0;

        /// <summary>The smallest radius of a curved main road, in metres.</summary>
        public const double MinimumMainRadius = 1.0;

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string Number(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? value.ToString(CultureInfo.InvariantCulture) : OmsiNumberFormat.Format(value);
        }

        // ---- Reading ----

        /// <summary>The definition in the text of a .sco, or null when it holds no road piece.</summary>
        /// <exception cref="FormatException">
        /// A known key holds a value that cannot be read (the message names line and key), the mouths' numbers have a gap,
        /// or a corner or layers line has no mouth line.
        /// </exception>
        public static OmsiRoadPieceDefinition Parse(string scoText)
        {
            if (scoText == null)
                throw new ArgumentNullException(nameof(scoText));
            OmsiRoadPieceDefinition definition = null;
            var lines = new List<string>();
            foreach (var raw in scoText.Split('\n'))
            {
                // Kept as written but for the line ending; only the prefixes are matched on the trimmed line.
                var verbatim = raw.TrimEnd('\r');
                var line = verbatim.Trim();
                if (line.StartsWith(VersionPrefix, StringComparison.Ordinal))
                {
                    definition = new OmsiRoadPieceDefinition();
                    var value = line.Substring(VersionPrefix.Length).Trim();
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) || version < 1)
                        throw new FormatException("\"" + line + "\" names no version.");
                    definition.Version = version;
                }
                if (line.StartsWith(VersionPrefix, StringComparison.Ordinal) || line.StartsWith(LinePrefix, StringComparison.Ordinal) ||
                    line.StartsWith(KeysPrefix, StringComparison.Ordinal))
                    lines.Add(verbatim);
            }
            if (definition == null)
                return null;
            if (definition.IsReadOnly)
            {
                definition.readOnlyLines = lines;
                return definition;
            }
            var mouthLines = new SortedSet<int>();
            var dependants = new List<KeyValuePair<int, string>>();
            var markingLines = new StringBuilder();
            foreach (var verbatim in lines)
            {
                var line = verbatim.Trim();
                if (IsMarkingLine(line))
                    markingLines.Append(line).Append('\n');
                else if (!line.StartsWith(VersionPrefix, StringComparison.Ordinal))
                    definition.ReadLine(verbatim, line, mouthLines, dependants);
            }
            definition.Markings = OmsiMarkingSet.Read(markingLines.ToString(), OmsiMarkingPrefixes.Piece);
            var expected = 0;
            foreach (var index in mouthLines)
            {
                if (index != expected)
                    throw new FormatException("The road piece has no line \"" + MouthPrefix + expected.ToString(CultureInfo.InvariantCulture) +
                                              ":\" but one for mouth " + index.ToString(CultureInfo.InvariantCulture) + "; mouths are numbered without gaps.");
                expected++;
            }
            foreach (var pair in dependants)
                if (!mouthLines.Contains(pair.Key))
                    throw new FormatException("\"" + pair.Value + "\": the road piece has no line \"" + MouthPrefix +
                                              pair.Key.ToString(CultureInfo.InvariantCulture) + ":\".");
            return definition;
        }

        private void ReadLine(string verbatim, string line, SortedSet<int> mouthLines, List<KeyValuePair<int, string>> dependants)
        {
            if (line.StartsWith(MainPrefix, StringComparison.Ordinal))
                ReadMain(line, Body(line, MainPrefix));
            else if (line.StartsWith(KindsPrefix, StringComparison.Ordinal))
                ReadKinds(line, Body(line, KindsPrefix));
            else if (line.StartsWith(KeysPrefix, StringComparison.Ordinal))
            {
                PathKeys.Clear();
                PathKeys.AddRange(Body(line, KeysPrefix).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            }
            else if (line.StartsWith(MouthPrefix, StringComparison.Ordinal) && TryHead(line, MouthPrefix, out var head, out var body) &&
                     TryIndex(head, out var mouthIndex))
            {
                mouthLines.Add(mouthIndex);
                ReadMouth(line, MouthAt(mouthIndex), body);
            }
            else if (line.StartsWith(CornerPrefix, StringComparison.Ordinal) && TryHead(line, CornerPrefix, out head, out body) &&
                     TryCorner(head, out mouthIndex, out var upstream))
            {
                dependants.Add(new KeyValuePair<int, string>(mouthIndex, line));
                var mouth = MouthAt(mouthIndex);
                ReadCorner(line, upstream ? mouth.Upstream : mouth.Downstream, body);
            }
            else if (line.StartsWith(LayersPrefix, StringComparison.Ordinal) && TryHead(line, LayersPrefix, out head, out body) &&
                     TryCorner(head, out mouthIndex, out upstream))
            {
                dependants.Add(new KeyValuePair<int, string>(mouthIndex, line));
                var mouth = MouthAt(mouthIndex);
                ReadLayers(line, upstream ? mouth.UpstreamLayers : mouth.DownstreamLayers, body);
            }
            else
                UnknownLines.Add(verbatim);
        }

        /// <summary>True for a trimmed line under one of the <see cref="OmsiMarkingPrefixes.Piece"/> prefixes.</summary>
        private static bool IsMarkingLine(string line)
        {
            var prefixes = OmsiMarkingPrefixes.Piece;
            return line.StartsWith(prefixes.Lines, StringComparison.Ordinal) || line.StartsWith(prefixes.Areas, StringComparison.Ordinal) ||
                   line.StartsWith(prefixes.Arrows, StringComparison.Ordinal) || line.StartsWith(prefixes.Points, StringComparison.Ordinal);
        }

        /// <summary>Takes a copy of a set of markings as the piece's own.</summary>
        internal void SetMarkings(OmsiMarkingSet markings)
        {
            Markings = markings == null ? new OmsiMarkingSet() : markings.Copy();
        }

        private OmsiRoadPieceMouth MouthAt(int index)
        {
            while (Mouths.Count <= index)
                Mouths.Add(new OmsiRoadPieceMouth());
            return Mouths[index];
        }

        private static string Body(string line, string prefix)
        {
            return line.Substring(prefix.Length).Trim();
        }

        /// <summary>Splits <c>prefix head: body</c>.</summary>
        private static bool TryHead(string line, string prefix, out string head, out string body)
        {
            var rest = line.Substring(prefix.Length);
            var colon = rest.IndexOf(':');
            head = colon < 0 ? null : rest.Substring(0, colon).Trim();
            body = colon < 0 ? null : rest.Substring(colon + 1).Trim();
            return colon > 0;
        }

        private static bool TryIndex(string text, out int index)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out index) && OmsiLayerOverrides.IsValidIndex(index);
        }

        private static bool TryCorner(string head, out int index, out bool upstream)
        {
            index = -1;
            upstream = false;
            var dot = head.IndexOf('.');
            if (dot <= 0 || !TryIndex(head.Substring(0, dot), out index))
                return false;
            var end = head.Substring(dot + 1);
            upstream = end == "up";
            return upstream || end == "down";
        }

        private void ReadMain(string line, string body)
        {
            foreach (var token in Tokens(body))
            {
                var key = KeyOf(token, out var value);
                switch (key)
                {
                    case "profile": ProfilePath = Unquote(value); break;
                    case "spline": SplineId = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : throw Bad(line, key, value); break;
                    case "s0": StartStation = Double(line, key, value); break;
                    case "s1": EndStation = Double(line, key, value); break;
                    case "mirrored": Mirrored = Flag(line, key, value); break;
                    case "radius": Radius = Double(line, key, value); break;
                    case "h0": StartHeight = Double(line, key, value); break;
                    case "h1": EndHeight = Double(line, key, value); break;
                    case "g0": StartGradient = Double(line, key, value); break;
                    case "g1": EndGradient = Double(line, key, value); break;
                    case "c0": StartCant = Double(line, key, value); break;
                    case "c1": EndCant = Double(line, key, value); break;
                    case "skew0": StartSkew = Double(line, key, value); break;
                    case "skew1": EndSkew = Double(line, key, value); break;
                    case "chain": ChainOffset = Double(line, key, value); break;
                    default: MainUnknownTokens.Add(token); break;
                }
            }
        }

        private static void ReadMouth(string line, OmsiRoadPieceMouth mouth, string body)
        {
            foreach (var token in Tokens(body))
            {
                var key = KeyOf(token, out var value);
                switch (key)
                {
                    case "at": mouth.Station = Double(line, key, value); break;
                    case "side":
                        if (value == "left")
                            mouth.Side = OmsiRoadPieceSide.Left;
                        else if (value == "right")
                            mouth.Side = OmsiRoadPieceSide.Right;
                        else
                            throw Bad(line, key, value);
                        break;
                    case "angle": mouth.AngleDegrees = Double(line, key, value); break;
                    case "profile": mouth.ProfilePath = Unquote(value); break;
                    case "mirrored": mouth.Mirrored = Flag(line, key, value); break;
                    case "length": mouth.ArmLength = value == "auto" ? (double?)null : Double(line, key, value); break;
                    case "edgeline":
                        if (value == "cut")
                            mouth.CutsEdgeLine = true;
                        else if (value == "keep")
                            mouth.CutsEdgeLine = false;
                        else
                            throw Bad(line, key, value);
                        break;
                    default: mouth.UnknownTokens.Add(token); break;
                }
            }
        }

        private static void ReadCorner(string line, OmsiRoadPieceCorner corner, string body)
        {
            foreach (var token in Tokens(body))
            {
                var key = KeyOf(token, out var value);
                switch (key)
                {
                    case "radius": corner.Radius = Double(line, key, value); break;
                    case "flare": corner.Flare = Double(line, key, value); break;
                    case "kind": corner.Kind = CornerKind(line, value); break;
                    default: corner.UnknownTokens.Add(token); break;
                }
            }
        }

        private static OmsiRoadPieceCornerKind CornerKind(string line, string value)
        {
            switch (value)
            {
                case "kerb":
                case "curb": return OmsiRoadPieceCornerKind.Kerb;
                case "flat": return OmsiRoadPieceCornerKind.Flat;
                case "taper": return OmsiRoadPieceCornerKind.Taper;
                default: throw Bad(line, "kind", value);
            }
        }

        private static string Word(OmsiRoadPieceCornerKind kind)
        {
            return kind == OmsiRoadPieceCornerKind.Flat ? "flat" : kind == OmsiRoadPieceCornerKind.Taper ? "taper" : "kerb";
        }

        private static void ReadLayers(string line, OmsiRoadPieceLayerSettings settings, string body)
        {
            var bar = body.IndexOf('|');
            var choices = bar < 0 ? body : body.Substring(0, bar);
            OmsiLayerOverrides parsed;
            try
            {
                parsed = OmsiLayerOverrides.Parse(choices);
            }
            catch (FormatException exception)
            {
                throw new FormatException("\"" + line + "\": " + exception.Message, exception);
            }
            if (parsed.Kinds.Count > 0)
                throw new FormatException("\"" + line + "\": kinds belong in '" + KindsPrefix + "'.");
            foreach (var pair in parsed.Behaviours)
                settings.Overrides.SetBehaviour(pair.Key, pair.Value, parsed.Setbacks.TryGetValue(pair.Key, out var setback) ? setback : 0.0);
            if (bar < 0)
                return;
            foreach (var token in body.Substring(bar + 1).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = token.IndexOf('=');
                if (equals <= 0 || !TryIndex(token.Substring(0, equals), out var index) || token.IndexOf('@', equals) < 0)
                    throw new FormatException("\"" + line + "\": \"" + token + "\" is no fingerprint; write index=kind@left.");
                settings.Fingerprints[index] = token.Substring(equals + 1);
            }
        }

        private void ReadKinds(string line, string body)
        {
            foreach (var token in body.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var dot = token.IndexOf('.');
                var group = dot < 0 ? null : token.Substring(0, dot);
                var target = group == "main" ? MainKinds : group == "side" ? SideKinds : null;
                if (target == null)
                    throw new FormatException("\"" + line + "\": \"" + token + "\" names no profile; write main.index=kind or side.index=kind.");
                OmsiLayerOverrides parsed;
                try
                {
                    parsed = OmsiLayerOverrides.Parse(token.Substring(dot + 1));
                }
                catch (FormatException exception)
                {
                    throw new FormatException("\"" + line + "\": " + exception.Message, exception);
                }
                if (parsed.Kinds.Count != 1)
                    throw new FormatException("\"" + line + "\": \"" + token + "\" names no layer kind.");
                foreach (var pair in parsed.Kinds)
                    target.SetKind(pair.Key, pair.Value);
            }
        }

        /// <summary>Splits on blanks outside double quotes.</summary>
        private static List<string> Tokens(string body)
        {
            var tokens = new List<string>();
            var current = new StringBuilder();
            var quoted = false;
            foreach (var character in body)
            {
                if (character == '"')
                    quoted = !quoted;
                if (!quoted && (character == ' ' || character == '\t'))
                {
                    if (current.Length > 0)
                        tokens.Add(current.ToString());
                    current.Clear();
                    continue;
                }
                current.Append(character);
            }
            if (current.Length > 0)
                tokens.Add(current.ToString());
            return tokens;
        }

        private static string KeyOf(string token, out string value)
        {
            var equals = token.IndexOf('=');
            value = equals < 0 ? string.Empty : token.Substring(equals + 1);
            return equals < 0 ? token : token.Substring(0, equals);
        }

        private static string Unquote(string value)
        {
            return value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"' ? value.Substring(1, value.Length - 2) : value;
        }

        private static double Double(string line, string key, string value)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || double.IsNaN(result) || double.IsInfinity(result))
                throw Bad(line, key, value);
            return result;
        }

        private static bool Flag(string line, string key, string value)
        {
            if (value == "1")
                return true;
            if (value == "0")
                return false;
            throw Bad(line, key, value);
        }

        private static FormatException Bad(string line, string key, string value)
        {
            return new FormatException("\"" + line + "\": " + key + "=" + value + " cannot be read.");
        }

        // ---- Writing ----

        /// <summary>The lines of the definition, each ended by CRLF.</summary>
        public string Write()
        {
            var text = new StringBuilder();
            if (IsReadOnly)
            {
                foreach (var line in readOnlyLines)
                    text.Append(line).Append("\r\n");
                return text.ToString();
            }
            text.Append(VersionPrefix).Append(' ').Append(OmsiNumberFormat.Format(CurrentVersion)).Append("\r\n");
            var main = new List<string>
            {
                "profile=" + Quote(ProfilePath)
            };
            if (SplineId.HasValue)
                main.Add("spline=" + SplineId.Value.ToString(CultureInfo.InvariantCulture));
            main.Add("s0=" + OmsiNumberFormat.Format(StartStation));
            main.Add("s1=" + OmsiNumberFormat.Format(EndStation));
            main.Add("mirrored=" + (Mirrored ? "1" : "0"));
            main.Add("radius=" + OmsiNumberFormat.Format(Radius));
            main.Add("h0=" + OmsiNumberFormat.Format(StartHeight));
            main.Add("h1=" + OmsiNumberFormat.Format(EndHeight));
            main.Add("g0=" + OmsiNumberFormat.Format(StartGradient));
            main.Add("g1=" + OmsiNumberFormat.Format(EndGradient));
            main.Add("c0=" + OmsiNumberFormat.Format(StartCant));
            main.Add("c1=" + OmsiNumberFormat.Format(EndCant));
            main.Add("skew0=" + OmsiNumberFormat.Format(StartSkew));
            main.Add("skew1=" + OmsiNumberFormat.Format(EndSkew));
            main.Add("chain=" + OmsiNumberFormat.Format(ChainOffset));
            main.AddRange(MainUnknownTokens);
            text.Append(MainPrefix).Append(' ').Append(string.Join(" ", main)).Append("\r\n");
            for (var index = 0; index < Mouths.Count; index++)
            {
                var mouth = Mouths[index];
                var number = index.ToString(CultureInfo.InvariantCulture);
                var words = new List<string>
                {
                    "at=" + OmsiNumberFormat.Format(mouth.Station),
                    "side=" + (mouth.Side == OmsiRoadPieceSide.Left ? "left" : "right"),
                    "angle=" + OmsiNumberFormat.Format(mouth.AngleDegrees),
                    "profile=" + Quote(mouth.ProfilePath),
                    "mirrored=" + (mouth.Mirrored ? "1" : "0"),
                    "length=" + (mouth.ArmLength.HasValue ? OmsiNumberFormat.Format(mouth.ArmLength.Value) : "auto")
                };
                // A choice never made writes nothing, so pieces without the token stay as they were; a choice made is written either way.
                if (mouth.CutsEdgeLine.HasValue)
                    words.Add(mouth.CutsEdgeLine.Value ? "edgeline=cut" : "edgeline=keep");
                words.AddRange(mouth.UnknownTokens);
                text.Append(MouthPrefix).Append(number).Append(": ").Append(string.Join(" ", words)).Append("\r\n");
                WriteCorner(text, number + ".up", mouth.Upstream);
                WriteCorner(text, number + ".down", mouth.Downstream);
                WriteLayers(text, number + ".up", mouth.UpstreamLayers);
                WriteLayers(text, number + ".down", mouth.DownstreamLayers);
            }
            var kinds = new List<string>();
            AddKinds(kinds, "main.", MainKinds);
            AddKinds(kinds, "side.", SideKinds);
            if (kinds.Count > 0)
                text.Append(KindsPrefix).Append(' ').Append(string.Join(" ", kinds)).Append("\r\n");
            if (PathKeys.Count > 0)
                text.Append(KeysPrefix).Append(' ').Append(string.Join(" ", PathKeys)).Append("\r\n");
            foreach (var line in Markings.WriteLines(OmsiMarkingPrefixes.Piece))
                text.Append(line).Append("\r\n");
            foreach (var line in UnknownLines)
                text.Append(line).Append("\r\n");
            return text.ToString();
        }

        private static void WriteCorner(StringBuilder text, string head, OmsiRoadPieceCorner corner)
        {
            text.Append(CornerPrefix).Append(head).Append(": radius=").Append(OmsiNumberFormat.Format(corner.Radius)).Append(" flare=")
                .Append(OmsiNumberFormat.Format(corner.Flare)).Append(" kind=").Append(Word(corner.Kind));
            foreach (var token in corner.UnknownTokens)
                text.Append(' ').Append(token);
            text.Append("\r\n");
        }

        private static void WriteLayers(StringBuilder text, string head, OmsiRoadPieceLayerSettings settings)
        {
            if (settings.IsEmpty)
                return;
            text.Append(LayersPrefix).Append(head).Append(": ").Append(settings.Overrides);
            var prints = new List<string>();
            foreach (var index in new SortedSet<int>(settings.Fingerprints.Keys))
                if (settings.Overrides.Behaviours.ContainsKey(index))
                    prints.Add(index.ToString(CultureInfo.InvariantCulture) + "=" + settings.Fingerprints[index]);
            if (prints.Count > 0)
                text.Append(" | ").Append(string.Join(" ", prints));
            text.Append("\r\n");
        }

        private static void AddKinds(List<string> words, string group, OmsiLayerOverrides overrides)
        {
            foreach (var index in new SortedSet<int>(overrides.Kinds.Keys))
                words.Add(group + index.ToString(CultureInfo.InvariantCulture) + "=" + OmsiCrossSectionLayers.Word(overrides.Kinds[index]));
        }

        private static string Quote(string path)
        {
            var value = path ?? string.Empty;
            if (value.IndexOf('"') >= 0)
                throw new ArgumentException("A profile path cannot hold a double quote: " + value);
            return "\"" + value + "\"";
        }

        /// <summary>
        /// The text of a .sco with the definition's lines in place of the old ones, all other lines untouched. The old lines
        /// may lie apart; the new block takes the place of the first of them, so the definition's lines end up gathered there.
        /// Without old lines the block goes at the end. New lines take the file's line ending (CRLF if the file holds any).
        /// </summary>
        public string WriteInto(string scoText)
        {
            if (scoText == null)
                throw new ArgumentNullException(nameof(scoText));
            var newline = scoText.Contains("\r\n") ? "\r\n" : scoText.Contains("\n") ? "\n" : "\r\n";
            var block = Write().Replace("\r\n", newline);
            var result = new StringBuilder();
            var placed = false;
            var position = 0;
            while (position < scoText.Length)
            {
                var end = scoText.IndexOf('\n', position);
                var next = end < 0 ? scoText.Length : end + 1;
                var line = scoText.Substring(position, next - position);
                var trimmed = line.Trim();
                var ours = trimmed.StartsWith(VersionPrefix, StringComparison.Ordinal) || trimmed.StartsWith(LinePrefix, StringComparison.Ordinal) ||
                           trimmed.StartsWith(KeysPrefix, StringComparison.Ordinal);
                if (!ours)
                    result.Append(line);
                else if (!placed)
                {
                    result.Append(block);
                    placed = true;
                }
                position = next;
            }
            if (!placed)
            {
                if (result.Length > 0 && result[result.Length - 1] != '\n')
                    result.Append(newline);
                result.Append(block);
            }
            return result.ToString();
        }
    }
}
