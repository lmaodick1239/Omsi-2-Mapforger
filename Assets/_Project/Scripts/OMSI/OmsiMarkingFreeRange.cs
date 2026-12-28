using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// Finds the widest part across a road texture without markings (ADR 106, M1 step 5): the mouth of a road piece repeats only that
    /// u-range, so centre and edge lines painted into the carriageway's texture do not show up inside the mouth. A column of the texture
    /// counts as a marking where enough of its pixels along v are clearly brighter than the texture's usual asphalt; dashed lines count too.
    /// The column analysis is kept per texture (path and content), so a piece made again does not decode the image again.
    /// </summary>
    public static class OmsiMarkingFreeRange
    {
        /// <summary>The narrowest clean u-range the mouth may repeat; narrower ones tile too often to look like asphalt.</summary>
        public const double MinimumWidth = 0.1;

        /// <summary>A pixel this much brighter (0–255) than the median of the analysed columns is a marking pixel.</summary>
        private const int BrighterBy = 45;

        /// <summary>A column with at least this share of marking pixels along v is a marking column (a dashed line covers a third or more).</summary>
        private const double MarkedShare = 0.04;

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, bool[]> Cache = new Dictionary<string, bool[]>(StringComparer.Ordinal);

        /// <summary>
        /// The widest u-interval within [<paramref name="low"/>, <paramref name="high"/>] (the range the profile's strips lay the texture
        /// over, raw u, may run past 0 and 1: the texture repeats) that crosses no marking column, at least <see cref="MinimumWidth"/>
        /// wide, kept a column clear of markings at both ends. False when the image cannot be read or no such interval exists.
        /// </summary>
        public static bool TryFind(string path, byte[] image, double low, double high, out double from, out double to)
        {
            from = to = 0.0;
            if (image == null || !(high > low))
                return false;
            var marked = MarkedColumns(path, image);
            if (marked == null)
                return false;
            return TryFind(marked, low, high, out from, out to);
        }

        /// <summary>As <see cref="TryFind(string, byte[], double, double, out double, out double)"/> for columns already analysed.</summary>
        public static bool TryFind(bool[] marked, double low, double high, out double from, out double to)
        {
            from = to = 0.0;
            if (marked == null || marked.Length == 0 || !(high > low))
                return false;
            var width = marked.Length;
            var first = (int)Math.Floor(low * width + 1e-9);
            var last = (int)Math.Ceiling(high * width - 1e-9) - 1;
            if (last - first > 4 * width)
                last = first + 4 * width;
            double bestFrom = 0.0, bestTo = 0.0;
            var runStart = -1;
            for (var column = first; column <= last + 1; column++)
            {
                var clean = column <= last && !marked[((column % width) + width) % width];
                if (clean && runStart < 0)
                    runStart = column;
                if (clean || runStart < 0)
                    continue;
                // The run covers columns runStart..column-1; a run touching the range's ends ends there, otherwise half a column inside.
                var a = runStart == first ? low : (runStart + 0.5) / width;
                var b = column - 1 == last ? high : (column - 0.5) / width;
                if (b - a > bestTo - bestFrom)
                {
                    bestFrom = a;
                    bestTo = b;
                }
                runStart = -1;
            }
            if (bestTo - bestFrom < MinimumWidth)
                return false;
            from = bestFrom;
            to = bestTo;
            return true;
        }

        /// <summary>
        /// Which columns of a texture carry a marking, widened by a column or two either side for the line's blurred edge; null when the
        /// image is no format <see cref="OmsiImageReader"/> reads.
        /// </summary>
        public static bool[] MarkedColumns(string path, byte[] image)
        {
            if (image == null)
                throw new ArgumentNullException(nameof(image));
            var key = (path ?? string.Empty).ToLowerInvariant() + "|" + image.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" +
                      Fingerprint(image).ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
            lock (Gate)
                if (Cache.TryGetValue(key, out var known))
                    return known;
            OmsiImage decoded;
            try
            {
                if (!OmsiImageReader.TryDecode(image, out decoded))
                    return null;
            }
            catch (System.IO.InvalidDataException)
            {
                return null;
            }
            var marked = MarkedColumns(decoded);
            lock (Gate)
                Cache[key] = marked;
            return marked;
        }

        /// <summary>The marking columns of a decoded image (see <see cref="MarkedColumns(string, byte[])"/>).</summary>
        public static bool[] MarkedColumns(OmsiImage image)
        {
            if (image == null)
                throw new ArgumentNullException(nameof(image));
            int width = image.Width, height = image.Height, channels = image.Channels;
            var pixels = image.Pixels;
            var light = new byte[width * height];
            var histogram = new int[256];
            for (var index = 0; index < width * height; index++)
            {
                var value = channels == 1
                    ? pixels[index]
                    : (pixels[index * 4] * 299 + pixels[index * 4 + 1] * 587 + pixels[index * 4 + 2] * 114) / 1000;
                light[index] = (byte)value;
                histogram[value]++;
            }
            var median = 0;
            for (int seen = 0, half = width * height / 2; median < 255; median++)
            {
                seen += histogram[median];
                if (seen > half)
                    break;
            }
            var threshold = Math.Min(255, median + BrighterBy);
            var raw = new bool[width];
            for (var column = 0; column < width; column++)
            {
                var bright = 0;
                for (var row = 0; row < height; row++)
                    if (light[row * width + column] > threshold)
                        bright++;
                raw[column] = bright >= MarkedShare * height;
            }
            var reach = Math.Max(1, width / 128);
            var marked = new bool[width];
            for (var column = 0; column < width; column++)
                if (raw[column])
                    for (var offset = -reach; offset <= reach; offset++)
                        marked[((column + offset) % width + width) % width] = true;
            return marked;
        }

        private static ulong Fingerprint(byte[] bytes)
        {
            // FNV-1a over the content: cheap next to decoding, and a changed file is analysed again.
            var hash = 14695981039346656037UL;
            foreach (var value in bytes)
            {
                hash ^= value;
                hash *= 1099511628211UL;
            }
            return hash;
        }
    }
}
