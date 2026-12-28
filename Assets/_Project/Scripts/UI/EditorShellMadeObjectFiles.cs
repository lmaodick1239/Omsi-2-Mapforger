using System;
using System.Collections.Generic;
using System.IO;
using OmsiMapEditor.OMSI;
using UnityEngine;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Writing the folders of objects the editor makes (junctions, road pieces; <see cref="OmsiGeneratedObjectStore"/>, ADR 026): the .sco
    /// just written is kept in memory, so the junction or piece is read from those very bytes instead of from the disk right after,
    /// and a folder made for a step that then did not happen is removed again, so no orphaned folder stays behind.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        // How many of the .sco files written last stay in memory; enough for the next reads of the object being worked on.
        private const int WrittenMadeObjectsKept = 16;

        // The bytes of the .sco files written last, by installation and object path, and the order they came in.
        private readonly Dictionary<string, byte[]> writtenMadeObjects = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> writtenMadeObjectOrder = new Queue<string>();

        /// <summary>
        /// Writes a made object under the project's folder, linking the textures that <paramref name="formerAssetPath"/>'s folder holds unchanged
        /// (the version it replaces; null for a new object), and keeps its .sco in memory. Its path relative to the installation.
        /// </summary>
        private string WriteMadeObject(string root, string objectName, OmsiGeneratedObject generated, string formerAssetPath)
        {
            OmsiGeneratedObjectWrite written;
            try
            {
                written = OmsiGeneratedObjectStore.WriteObject(root, currentProjectName, objectName, generated, formerAssetPath);
            }
            catch (Exception exception) when (exception.Data.Contains(OmsiGeneratedObjectStore.CleanupFailureKey))
            {
                // The store removes a folder it could not finish; when even that failed, it says so here, and the caller reports the write's failure.
                Debug.LogWarning(exception.Data[OmsiGeneratedObjectStore.CleanupFailureKey]);
                throw;
            }
            RememberMadeObject(root, written);
            return written.AssetPath;
        }

        /// <summary>Keeps the bytes of a .sco just written, so reading the object right after needs no disk.</summary>
        private void RememberMadeObject(string root, OmsiGeneratedObjectWrite written)
        {
            if (written == null || written.ScoBytes == null || string.IsNullOrEmpty(written.AssetPath))
                return;
            var key = MadeObjectKey(root, written.AssetPath);
            if (!writtenMadeObjects.ContainsKey(key))
                writtenMadeObjectOrder.Enqueue(key);
            writtenMadeObjects[key] = written.ScoBytes;
            while (writtenMadeObjectOrder.Count > WrittenMadeObjectsKept)
                writtenMadeObjects.Remove(writtenMadeObjectOrder.Dequeue());
        }

        /// <summary>The bytes of a made object's .sco as the editor wrote them in this session; null when they are not kept.</summary>
        private byte[] WrittenMadeObject(string root, string assetPath)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(assetPath))
                return null;
            return writtenMadeObjects.TryGetValue(MadeObjectKey(root, assetPath), out var bytes) ? bytes : null;
        }

        /// <summary>
        /// Removes the folder of an object just written when the step it was made for stopped or failed, so nothing is left behind for it.
        /// Kept when putting back the map's files failed as well (<paramref name="failure"/>): the workspace may name the object then.
        /// </summary>
        private void RemoveUnplacedObject(string root, string assetPath, Exception failure = null)
        {
            if (string.IsNullOrEmpty(assetPath) || OmsiMapSession.HoldsRollBackFailure(failure))
                return;
            ForgetWrittenMadeObject(MadeObjectKey(root, assetPath));
            try
            {
                OmsiGeneratedObjectStore.Remove(root, assetPath);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                Debug.LogWarning("The folder made for " + assetPath + " stays, as it could not be removed: " + exception.Message);
            }
        }

        /// <summary>Drops a kept .sco from the memory and from the order it came in, so both always name the same objects.</summary>
        private void ForgetWrittenMadeObject(string key)
        {
            if (!writtenMadeObjects.Remove(key))
                return;
            var kept = writtenMadeObjectOrder.ToArray();
            writtenMadeObjectOrder.Clear();
            foreach (var item in kept)
                if (!string.Equals(item, key, StringComparison.OrdinalIgnoreCase))
                    writtenMadeObjectOrder.Enqueue(item);
        }

        /// <summary>
        /// Forgets what was read or kept of made objects after their folders were deleted as unused: the .sco bytes, the made junctions,
        /// the connection points and the pieces. Their names are never given again while the editor runs, so this only frees the memory.
        /// </summary>
        private void ForgetMadeObjectCaches()
        {
            writtenMadeObjects.Clear();
            writtenMadeObjectOrder.Clear();
            madeJunctions.Clear();
            junctionCatalog = null;
            junctionCatalogRoot = null;
            ForgetPiecePlans();
        }

        private static string MadeObjectKey(string root, string assetPath)
        {
            return root + "|" + assetPath;
        }
    }
}
