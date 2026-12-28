using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// Worn paint for the road markings the editor makes at star junctions and road pieces: the textures of the markings are no plain
    /// colour but the colour with patches and grain where it has worn towards the asphalt. Only the texture wears; the markings' edges stay
    /// straight and opaque. The pattern comes from a seed of each junction or piece, so neighbours look different and a piece made again
    /// is the same byte for byte. The noise is a hash of the seed and the place, written out here, so it does not depend on the runtime
    /// (no <see cref="System.Random"/>, no <see cref="string.GetHashCode()"/>).
    /// </summary>
    public static class OmsiMarkingWear
    {
        /// <summary>
        /// The worn textures are this many pixels square: over <see cref="RepeatMeters"/> a pixel covers 6.25 cm, finer than a marking's
        /// narrowest line (12 cm), and a 24-bit file stays at 48 KB.
        /// </summary>
        public const int Size = 128;

        /// <summary>One repeat of the texture covers this many metres on the ground each way; the markings' texture coordinates follow the ground.</summary>
        public const double RepeatMeters = 8.0;

        /// <summary>How far the worn patches go towards the asphalt at most, 0 (none) to 1 (gone). The fine grain adds <see cref="GrainStrength"/>.</summary>
        public const double Strength = 0.5;

        /// <summary>How far the fine grain goes towards the asphalt at most.</summary>
        public const double GrainStrength = 0.14;

        /// <summary>The grey the paint wears towards, the asphalt showing through (red, green and blue alike).</summary>
        public const byte AsphaltGrey = 90;

        /// <summary>
        /// The line of a junction's .sco that keeps the seed of its markings' wear, so the junction made again wears alike. The line is
        /// <c>MapWorks marking wear: &lt;version&gt; &lt;seed&gt;</c>, both whole numbers without sign (<see cref="WriteLine"/>,
        /// <see cref="ReadLine"/>). OMSI reads text outside a [section] as a comment, so the line changes nothing in the game.
        /// </summary>
        internal const string LinePrefix = "MapWorks marking wear:";

        /// <summary>
        /// The version of the way the textures are worked out from a seed, written before the seed in the junction's line. It goes up when
        /// the same seed would wear in other places, such as with another noise; the patches lie where their lattice puts them whatever
        /// <see cref="Size"/> is, so a change of the resolution alone keeps the version.
        /// </summary>
        public const int NoiseVersion = 1;

        /// <summary>The share of the paint the worn patches touch at all; the rest is whole but for the grain.</summary>
        public const double PatchCoverage = 0.3;

        /// <summary>The share of the paint worn fully as far as <see cref="Strength"/> goes, in the middle of the largest patches.</summary>
        public const double FullyWorn = 0.015;

        // Cells across the texture per octave of the patches, and their weights: from blotches of 2 m (32 pixels) down to specks of
        // 12.5 cm (2 pixels, the finest a cell can be and still blend between its corners); a finer octave would be the grain's.
        private static readonly int[] Cells = { 4, 8, 16, 32, 64 };
        private static readonly double[] Weights = { 1.0, 0.55, 0.3, 0.16, 0.08 };

        // The patches of the last seed asked for, so the pixels of one texture are worked out once.
        private static readonly object CacheLock = new object();
        private static uint cachedSeed;
        private static double[] cachedPatches;

        // The last textures made, by seed and colour, oldest first.
        private const int KeptBitmaps = 12;
        private static readonly List<KeyValuePair<ulong, byte[]>> MadeBitmaps = new List<KeyValuePair<ulong, byte[]>>();

        /// <summary>A stable seed from text: FNV-1a over its UTF-16 code units, the same on every runtime.</summary>
        public static uint Seed(string text)
        {
            var hash = 2166136261u;
            foreach (var character in text ?? string.Empty)
            {
                hash = unchecked((hash ^ (character & 0xFFu)) * 16777619u);
                hash = unchecked((hash ^ ((uint)character >> 8)) * 16777619u);
            }
            return Mix(hash);
        }

        /// <summary>A stable seed from several parts, each kept apart from the next.</summary>
        public static uint Seed(params string[] parts)
        {
            return Seed(string.Join("\u001F", parts ?? new string[0]));
        }

        /// <summary>
        /// The seed of a road piece's wear: the spline it was cut from and where along it (its start and end station), as its file keeps
        /// them, so pieces along a road differ and the piece made again wears alike, also with another profile, mouth, markings, corners or
        /// layers. Numbers count as the file writes them, so a piece read back from its file has the seed it was made with.
        /// </summary>
        public static uint SeedOf(OmsiRoadPieceDefinition definition)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            return Seed("road piece", definition.SplineId.HasValue ? definition.SplineId.Value.ToString(CultureInfo.InvariantCulture) : "-",
                OmsiNumberFormat.Format(definition.StartStation), OmsiNumberFormat.Format(definition.EndStation));
        }

        /// <summary>
        /// The seed of a junction made at a place on a spline: its tile, the spline and the distance along it, so junctions made side by side
        /// wear differently. The junction keeps it in its file (<see cref="LinePrefix"/>) and is made again with it.
        /// </summary>
        public static uint SeedAt(int tileX, int tileY, int splineId, double distance)
        {
            return Seed("junction at", tileX.ToString(CultureInfo.InvariantCulture), tileY.ToString(CultureInfo.InvariantCulture),
                splineId.ToString(CultureInfo.InvariantCulture), OmsiNumberFormat.Format(distance));
        }

        /// <summary>The seed of a texture of an object: its own seed mixed with the texture's name, so white and yellow do not wear in the same places.</summary>
        public static uint SeedOf(uint objectSeed, string texture)
        {
            return Mix(objectSeed ^ Seed((texture ?? string.Empty).ToLowerInvariant()));
        }

        /// <summary>
        /// How far the paint at a pixel is worn, 0 to <see cref="Strength"/> + <see cref="GrainStrength"/>: patches of several octaves of
        /// smooth value noise, cut so most paint is whole and some lies in worn blotches, and a fine grain over all. Pixels repeat every
        /// <see cref="Size"/> each way, so the texture tiles without a seam.
        /// </summary>
        public static double Amount(uint seed, int x, int y)
        {
            return Amount(seed, Patches(seed), Wrap(x, Size), Wrap(y, Size));
        }

        private static double Amount(uint seed, double[] patches, int x, int y)
        {
            var grain = Unit(Hash(seed, 0x6A09E667u, (uint)x, (uint)y));
            return Strength * patches[y * Size + x] + GrainStrength * grain * grain;
        }

        /// <summary>The worn patches alone at a pixel, 0 (whole) to 1 (fully worn); they repeat every <see cref="Size"/> pixels.</summary>
        internal static double Patch(uint seed, int x, int y)
        {
            return Patches(seed)[Wrap(y, Size) * Size + Wrap(x, Size)];
        }

        /// <summary>
        /// The patches of a seed for every pixel, row by row: the octaves summed, then cut where their highest <see cref="PatchCoverage"/>
        /// begins and eased up to 1 for the highest <see cref="FullyWorn"/>, so every seed wears about as much, only in other places.
        /// </summary>
        private static double[] Patches(uint seed)
        {
            lock (CacheLock)
            {
                if (cachedPatches != null && cachedSeed == seed)
                    return cachedPatches;
            }
            var values = new double[Size * Size];
            var total = 0.0;
            foreach (var weight in Weights)
                total += weight;
            for (var octave = 0; octave < Cells.Length; octave++)
            {
                // The octave's lattice of random values, wrapping at its edges, laid smoothly over the pixels.
                var cells = Cells[octave];
                var octaveSeed = Mix(seed + (uint)octave * 0x9E3779B9u);
                var lattice = new double[cells * cells];
                for (var latticeRow = 0; latticeRow < cells; latticeRow++)
                    for (var latticeColumn = 0; latticeColumn < cells; latticeColumn++)
                        lattice[latticeRow * cells + latticeColumn] = Unit(Hash(octaveSeed, 0xBB67AE85u, (uint)latticeColumn, (uint)latticeRow));
                var pixelsPerCell = (double)Size / cells;
                var weight = Weights[octave] / total;
                for (var y = 0; y < Size; y++)
                {
                    var inCellsY = y / pixelsPerCell;
                    var cellY = (int)Math.Floor(inCellsY);
                    var blendY = Fade(inCellsY - cellY);
                    var row = cellY % cells * cells;
                    var nextRow = (cellY + 1) % cells * cells;
                    for (var x = 0; x < Size; x++)
                    {
                        var inCellsX = x / pixelsPerCell;
                        var cellX = (int)Math.Floor(inCellsX);
                        var blendX = Fade(inCellsX - cellX);
                        var column = cellX % cells;
                        var nextColumn = (cellX + 1) % cells;
                        var top = Lerp(lattice[row + column], lattice[row + nextColumn], blendX);
                        var bottom = Lerp(lattice[nextRow + column], lattice[nextRow + nextColumn], blendX);
                        values[y * Size + x] += weight * Lerp(top, bottom, blendY);
                    }
                }
            }
            var sorted = (double[])values.Clone();
            Array.Sort(sorted);
            var from = sorted[(int)Math.Floor((1.0 - PatchCoverage) * (sorted.Length - 1))];
            var to = sorted[(int)Math.Floor((1.0 - FullyWorn) * (sorted.Length - 1))];
            for (var index = 0; index < values.Length; index++)
            {
                var share = to > from ? (values[index] - from) / (to - from) : 0.0;
                values[index] = share <= 0.0 ? 0.0 : share >= 1.0 ? 1.0 : share * share * (3.0 - 2.0 * share);
            }
            lock (CacheLock)
            {
                cachedSeed = seed;
                cachedPatches = values;
            }
            return values;
        }

        /// <summary>
        /// The worn texture of a colour: a 24-bit BMP <see cref="Size"/> pixels square, each pixel the colour moved towards
        /// <see cref="AsphaltGrey"/> by <see cref="Amount"/>. Opaque, without alpha, as the plain textures were.
        /// </summary>
        public static byte[] Bitmap(byte red, byte green, byte blue, uint seed)
        {
            // A junction or piece made again asks for the same textures: they are kept for a few seeds.
            var key = ((ulong)seed << 24) | ((ulong)red << 16) | ((ulong)green << 8) | blue;
            lock (CacheLock)
            {
                var kept = MadeBitmaps.Find(pair => pair.Key == key);
                if (kept.Value != null)
                    return (byte[])kept.Value.Clone();
            }
            var patches = Patches(seed);
            var pixels = new byte[Size * Size * 3];
            for (var y = 0; y < Size; y++)
                for (var x = 0; x < Size; x++)
                {
                    var amount = Amount(seed, patches, x, y);
                    // BMP rows run from the bottom; the pattern tiles, so its turn does not matter, but keep the rows in their place.
                    var at = ((Size - 1 - y) * Size + x) * 3;
                    pixels[at] = Towards(blue, amount);
                    pixels[at + 1] = Towards(green, amount);
                    pixels[at + 2] = Towards(red, amount);
                }
            var bitmap = OmsiJunctionMarkings.Bitmap24(Size, Size, pixels);
            lock (CacheLock)
            {
                MadeBitmaps.Add(new KeyValuePair<ulong, byte[]>(key, bitmap));
                if (MadeBitmaps.Count > KeptBitmaps)
                    MadeBitmaps.RemoveAt(0);
            }
            return (byte[])bitmap.Clone();
        }

        /// <summary>
        /// Gives a marking mesh texture coordinates from its ground position, x and z of the model's frame over <see cref="RepeatMeters"/>,
        /// so the worn texture lies on the ground at one scale whatever the shape. Positions and heights stay as they are.
        /// </summary>
        public static void MapUvs(OmsiGeneratedMesh mesh)
        {
            if (mesh == null)
                throw new ArgumentNullException(nameof(mesh));
            var count = mesh.Positions.Count / 3;
            mesh.Uvs.Clear();
            for (var vertex = 0; vertex < count; vertex++)
            {
                // Rounded to the six places the .x keeps (OmsiXWriter.Number), half to even; the writer alone would round a half away
                // from zero, so a half on the seventh place would come out otherwise without this.
                mesh.Uvs.Add(Math.Round(mesh.Positions[vertex * 3] / RepeatMeters, 6));
                mesh.Uvs.Add(Math.Round(mesh.Positions[vertex * 3 + 2] / RepeatMeters, 6));
            }
        }

        /// <summary>
        /// The line of a .sco keeping a seed: <see cref="LinePrefix"/>, a space, <see cref="NoiseVersion"/>, a space and the seed, such as
        /// <c>MapWorks marking wear: 1 1234567</c>.
        /// </summary>
        internal static string WriteLine(uint seed)
        {
            return LinePrefix + " " + NoiseVersion.ToString(CultureInfo.InvariantCulture) + " " + seed.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The seed in a .sco's line (the first starting with <see cref="LinePrefix"/>), or null without one it can read. A line of another
        /// version gives its seed too: the seed is the junction's own and keeps it apart from its neighbours, and the junction made again is
        /// worn as this version wears and says so in its new line. A line without both numbers, or with a sign or a fraction, gives null,
        /// and the junction made again takes a seed from its name and arms.
        /// </summary>
        internal static uint? ReadLine(string scoText)
        {
            return TryReadLine(scoText, out _, out var seed) ? seed : (uint?)null;
        }

        /// <summary>The version and seed in a .sco's line, as <see cref="ReadLine"/> reads them; false without a line it can read.</summary>
        internal static bool TryReadLine(string scoText, out int version, out uint seed)
        {
            version = 0;
            seed = 0;
            foreach (var raw in (scoText ?? string.Empty).Split('\n'))
            {
                var line = raw.Trim();
                if (!line.StartsWith(LinePrefix, StringComparison.Ordinal))
                    continue;
                var words = line.Substring(LinePrefix.Length).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                return words.Length == 2 &&
                       int.TryParse(words[0], NumberStyles.None, CultureInfo.InvariantCulture, out version) && version > 0 &&
                       uint.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out seed);
            }
            return false;
        }

        private static byte Towards(byte value, double amount)
        {
            var result = value + (AsphaltGrey - value) * amount;
            return (byte)Math.Max(0, Math.Min(255, (int)Math.Round(result, MidpointRounding.AwayFromZero)));
        }

        /// <summary>The quintic ease of a share 0 to 1, flat at both ends, so cells blend without a crease.</summary>
        private static double Fade(double share)
        {
            return share * share * share * (share * (share * 6.0 - 15.0) + 10.0);
        }

        private static double Lerp(double from, double to, double share)
        {
            return from + (to - from) * share;
        }

        private static int Wrap(int value, int period)
        {
            var result = value % period;
            return result < 0 ? result + period : result;
        }

        /// <summary>A hash in [0, 1).</summary>
        private static double Unit(uint hash)
        {
            return (hash >> 8) / 16777216.0;
        }

        private static uint Hash(uint seed, uint salt, uint x, uint y)
        {
            return Mix(Mix(Mix(seed ^ salt) ^ x) + y * 0x85EBCA6Bu);
        }

        /// <summary>A 32-bit integer mix (lowbias32, Chris Wellons), the source of every random number here.</summary>
        private static uint Mix(uint value)
        {
            unchecked
            {
                value ^= value >> 16;
                value *= 0x7FEB352Du;
                value ^= value >> 15;
                value *= 0x846CA68Bu;
                value ^= value >> 16;
                return value;
            }
        }
    }
}
