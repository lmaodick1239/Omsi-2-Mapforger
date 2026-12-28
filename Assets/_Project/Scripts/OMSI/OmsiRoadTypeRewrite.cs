using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// One road type of the builder made ready to be written anew from its own description (ADR 101, addendum "Rewrite road types"): the
    /// file as it is and as the writer makes it now. Nothing of the .sli is written before <see cref="Apply"/>.
    /// </summary>
    public sealed class OmsiRoadTypeRewrite
    {
        private readonly string fullPath;
        private readonly byte[] before;
        private readonly byte[] after;

        internal OmsiRoadTypeRewrite(string fullPath, string assetPath, OmsiRoadType type, byte[] before, byte[] after)
        {
            this.fullPath = fullPath;
            AssetPath = assetPath;
            Type = type;
            this.before = before;
            this.after = after;
        }

        /// <summary>The profile's path relative to the installation, as tile files name it.</summary>
        public string AssetPath { get; }

        /// <summary>The road type as its description in the file gives it.</summary>
        public OmsiRoadType Type { get; }

        /// <summary>Whether the writer makes the very bytes the file holds: nothing needs to be written.</summary>
        public bool IsUnchanged => SameBytes(before, after);

        /// <summary>Writes the new file (through a file beside it) and returns the change with both states for undo.</summary>
        /// <exception cref="InvalidOperationException">The file would not change.</exception>
        public OmsiRoadTypeChange Apply()
        {
            if (IsUnchanged)
                throw new InvalidOperationException(AssetPath + " would not change.");
            var change = new OmsiRoadTypeChange(fullPath, AssetPath, before, after);
            change.Redo();
            return change;
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
                return false;
            for (var index = 0; index < a.Length; index++)
                if (a[index] != b[index])
                    return false;
            return true;
        }
    }

    /// <summary>What a rewrite of the project's road types did, for the status line and the log.</summary>
    public sealed class OmsiRoadTypeRewriteReport
    {
        /// <summary>The road types whose file was written anew.</summary>
        public List<string> Rewritten { get; } = new List<string>();

        /// <summary>The road types the writer makes exactly as they are; their files were not touched.</summary>
        public List<string> Unchanged { get; } = new List<string>();

        /// <summary>The road types that could not be rewritten, each with the reason.</summary>
        public List<KeyValuePair<string, string>> Failed { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>The roads of the map (pieces and junctions made with them) that use a rewritten road type.</summary>
        public int RoadsUpdated { get; set; }

        /// <summary>One English line for the log.</summary>
        public string Describe()
        {
            return "Rewrote " + Rewritten.Count + " road types, " + RoadsUpdated + " roads updated; " + Unchanged.Count + " unchanged, " + Failed.Count + " failed";
        }
    }
}
