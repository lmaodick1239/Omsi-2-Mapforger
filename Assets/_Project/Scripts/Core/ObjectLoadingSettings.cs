using System;

namespace OmsiMapEditor.Core
{
    /// <summary>User-configurable object loading thresholds and texture quality settings.</summary>
    public static class ObjectLoadingSettings
    {
        public const float AlwaysLoadThreshold = 0f;
        public const float DefaultZoomThresholdMetersPerPixel = 2f;
        public const int DefaultMaxTextureSize = 512;
        public const bool DefaultLoadVisibleOnly = true;

        public const string ZoomThresholdKey = "Mapforge.ObjectZoomThresholdMpp";
        public const string LoadVisibleOnlyKey = "Mapforge.ObjectLoadVisibleOnly";
        public const string MaxTextureSizeKey = "Mapforge.ObjectMaxTextureSize";

        public static readonly float[] AllowedZoomThresholds = { 1f, DefaultZoomThresholdMetersPerPixel, 4f, 8f, AlwaysLoadThreshold };
        public static readonly int[] AllowedMaxTextureSizes = { 256, DefaultMaxTextureSize, 1024 };

        public static float NormalizeZoomThreshold(float value)
        {
            foreach (var allowed in AllowedZoomThresholds)
                if (Math.Abs(allowed - value) < 0.01f)
                    return allowed;
            return DefaultZoomThresholdMetersPerPixel;
        }

        public static int NormalizeMaxTextureSize(int size)
        {
            return Array.IndexOf(AllowedMaxTextureSizes, size) >= 0 ? size : DefaultMaxTextureSize;
        }
    }

    /// <summary>Snapshot of background asset loading progress for the UI progress indicator.</summary>
    public struct AssetLoadingProgress
    {
        public bool Active;
        public int Completed;
        public int Total;
        public int SecondaryCompleted;
        public int SecondaryTotal;
        public int ResidentTextures;
        public bool Indeterminate;
    }
}
