using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// Triangles with one texture, in the object frame OMSI models use: x right, y up, z forward. Triangles wind as in
    /// OMSI's own models: seen from the side they face, (b - a) × (c - a) points towards the viewer in this frame.
    /// </summary>
    public sealed class OmsiGeneratedMesh
    {
        /// <summary>The texture file name, looked up in the <c>texture</c> folder next to the .sco.</summary>
        public string Texture { get; set; }

        /// <summary>True when the texture's alpha channel cuts it, as for broken lines of a road profile ([matl_alpha] 1).</summary>
        public bool UsesAlpha { get; set; }

        /// <summary>
        /// True for a road marking the editor paints itself (lines, areas, arrows, zebra crossings, turn lanes): it is worn
        /// (<see cref="OmsiMarkingWear"/>), with texture coordinates from the ground. False for the strips of a road profile, even when
        /// their texture has the same name, such as the road builder's lines in <see cref="OmsiRoadTypeWriter.WhiteTexture"/>.
        /// </summary>
        public bool IsMarking { get; set; }

        public List<double> Positions { get; } = new List<double>();
        public List<double> Uvs { get; } = new List<double>();
        public List<int> Triangles { get; } = new List<int>();
    }

    /// <summary>Writes text .x models as OMSI reads them: one mesh, a material per texture, face normals and texture coordinates.</summary>
    public static class OmsiXWriter
    {
        public static string Write(IReadOnlyList<OmsiGeneratedMesh> meshes)
        {
            if (meshes == null)
                throw new ArgumentNullException(nameof(meshes));
            var text = new StringBuilder();
            text.Append("xof 0302txt 0032\n\n");
            text.Append("// Written by OMSI MapWorks.\n\n");
            text.Append("Mesh MapforgeMesh {\n");

            var vertices = 0;
            var faces = 0;
            foreach (var mesh in meshes)
            {
                vertices += mesh.Positions.Count / 3;
                faces += mesh.Triangles.Count / 3;
            }
            text.Append(vertices).Append(";\n");
            var written = 0;
            foreach (var mesh in meshes)
                for (var index = 0; index < mesh.Positions.Count; index += 3)
                {
                    written++;
                    text.Append(Number(mesh.Positions[index])).Append(';').Append(Number(mesh.Positions[index + 1])).Append(';')
                        .Append(Number(mesh.Positions[index + 2])).Append(';').Append(written == vertices ? ";\n" : ",\n");
                }
            text.Append(faces).Append(";\n");
            var offset = 0;
            var face = 0;
            foreach (var mesh in meshes)
            {
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    face++;
                    text.Append("3;").Append(offset + mesh.Triangles[index]).Append(',').Append(offset + mesh.Triangles[index + 1]).Append(',')
                        .Append(offset + mesh.Triangles[index + 2]).Append(face == faces ? ";;\n" : ";,\n");
                }
                offset += mesh.Positions.Count / 3;
            }

            text.Append("MeshMaterialList {\n").Append(meshes.Count).Append(";\n").Append(faces).Append(";\n");
            face = 0;
            for (var material = 0; material < meshes.Count; material++)
                for (var index = 0; index < meshes[material].Triangles.Count; index += 3)
                {
                    face++;
                    text.Append(material).Append(face == faces ? ";;\n" : ",\n");
                }
            for (var material = 0; material < meshes.Count; material++)
            {
                text.Append("Material Material").Append(material).Append(" {\n");
                text.Append("1.000000;1.000000;1.000000;1.000000;;\n0.000000;\n0.000000;0.000000;0.000000;;\n0.000000;0.000000;0.000000;;\n");
                if (!string.IsNullOrEmpty(meshes[material].Texture))
                    text.Append("TextureFilename {\"").Append(meshes[material].Texture).Append("\";}\n");
                text.Append("}\n");
            }
            text.Append("}\n");

            // One normal per face, from its winding.
            text.Append("MeshNormals {\n").Append(faces).Append(";\n");
            face = 0;
            foreach (var mesh in meshes)
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    face++;
                    Normal(mesh, index, out var x, out var y, out var z);
                    text.Append(Number(x)).Append(';').Append(Number(y)).Append(';').Append(Number(z)).Append(face == faces ? ";;\n" : ";,\n");
                }
            text.Append(faces).Append(";\n");
            for (face = 0; face < faces; face++)
                text.Append("3;").Append(face).Append(',').Append(face).Append(',').Append(face).Append(face + 1 == faces ? ";;\n" : ";,\n");
            text.Append("}\n");

            text.Append("MeshTextureCoords {\n").Append(vertices).Append(";\n");
            written = 0;
            foreach (var mesh in meshes)
                for (var index = 0; index < mesh.Positions.Count / 3; index++)
                {
                    written++;
                    var u = index * 2 < mesh.Uvs.Count ? mesh.Uvs[index * 2] : 0.0;
                    var v = index * 2 + 1 < mesh.Uvs.Count ? mesh.Uvs[index * 2 + 1] : 0.0;
                    text.Append(Number(u)).Append(';').Append(Number(v)).Append(written == vertices ? ";;\n" : ";,\n");
                }
            text.Append("}\n");
            text.Append("}\n");
            return text.ToString();
        }

        private static void Normal(OmsiGeneratedMesh mesh, int index, out double x, out double y, out double z)
        {
            double[] Point(int vertex) => new[] { mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 1], mesh.Positions[vertex * 3 + 2] };
            var a = Point(mesh.Triangles[index]);
            var b = Point(mesh.Triangles[index + 1]);
            var c = Point(mesh.Triangles[index + 2]);
            double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
            double vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
            // (b - a) × (c - a), which points out of the faces of OMSI's own models.
            x = uy * vz - uz * vy;
            y = uz * vx - ux * vz;
            z = ux * vy - uy * vx;
            var length = Math.Sqrt(x * x + y * y + z * z);
            if (length < 1e-12)
            {
                x = 0.0;
                y = 1.0;
                z = 0.0;
                return;
            }
            x /= length;
            y /= length;
            z /= length;
        }

        internal static string Number(double value)
        {
            // A made object written again (a marking edit at a road piece rewrites the whole model) repeats nearly all its numbers, and the
            // custom format costs microseconds each under Mono. The text depends on the value's bits alone, so it is kept per bits.
            var known = numbers ?? (numbers = new Dictionary<long, string>());
            var bits = BitConverter.DoubleToInt64Bits(value);
            if (known.TryGetValue(bits, out var text))
                return text;
            text = value.ToString("0.######", CultureInfo.InvariantCulture);
            if (known.Count >= NumberCacheSize)
            {
                // A new store rather than Clear(), which would keep the full one's arrays for the thread's life.
                known = numbers = new Dictionary<long, string>();
            }
            known.Add(bits, text);
            return text;
        }

        /// <summary>
        /// How many numbers <see cref="Number"/> keeps per thread before it starts again, about 1 MB at most; a road piece's model has
        /// 3,900 to 12,800 different ones (8,300 typically), so a piece edited again and again stays in the store.
        /// </summary>
        internal const int NumberCacheSize = 16384;

        [ThreadStatic]
        private static Dictionary<long, string> numbers;
    }

    /// <summary>A scenery object made by the editor: its .sco text, its model and the textures it needs from the installation.</summary>
    public sealed class OmsiGeneratedObject
    {
        public string Sco { get; internal set; }
        public string Model { get; internal set; }

        /// <summary>Texture files to copy next to the object, as paths relative to the installation.</summary>
        public List<string> Textures { get; } = new List<string>();

        /// <summary>
        /// The file name a texture of <see cref="Textures"/> gets in the object's folder when it differs from its own, because another
        /// texture of the same name comes from another folder (such as <c>road_2.bmp</c>); the model's materials name it so. Its
        /// companion .dds, .cfg and .surf files take the same name.
        /// </summary>
        public Dictionary<string, string> TextureNames { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Files the editor makes for the object, such as the plain textures of road markings, by their path in its folder.</summary>
        public Dictionary<string, byte[]> Files { get; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Ways through that obeyed a light but are gone from the junction made anew (ADR 085); their binding is dropped.</summary>
        public List<string> LostSignalWays { get; } = new List<string>();
    }

    /// <summary>
    /// Makes junction objects. For the first test (stage 4b) a straight piece in a road's profile: its surfaces, a
    /// connection point at each end suggesting that profile, and the profile's lanes as paths, so vehicles and
    /// pedestrians drive and walk through it as along the road.
    /// </summary>
    public static class OmsiJunctionGenerator
    {
        public static OmsiGeneratedObject StraightPiece(string profilePath, OmsiSplineProfile profile, double lengthMeters, string friendlyName)
        {
            if (string.IsNullOrWhiteSpace(profilePath))
                throw new ArgumentException("A spline profile (.sli) is required.", nameof(profilePath));
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));
            if (!(lengthMeters >= 1.0))
                throw new ArgumentOutOfRangeException(nameof(lengthMeters), "The piece must be at least 1 m long.");
            var half = lengthMeters / 2.0;
            var generated = new OmsiGeneratedObject();

            // The surfaces of a straight spline running forward through the origin are the piece's model.
            var spline = new OmsiSplineRecord { LocalX = 0.0, LocalY = -half, HeadingDegrees = 0.0, LengthMeters = lengthMeters };
            var meshes = new List<OmsiGeneratedMesh>();
            foreach (var surface in OmsiSplineSurface.Build(spline, profile, true))
            {
                var texture = profile.Textures[surface.TextureIndex].Path;
                var mesh = new OmsiGeneratedMesh { Texture = Path.GetFileName(texture) };
                mesh.Positions.AddRange(surface.Positions);
                mesh.Uvs.AddRange(surface.Uvs);
                mesh.Triangles.AddRange(surface.Triangles);
                meshes.Add(mesh);
                if (!generated.Textures.Contains(texture))
                    generated.Textures.Add(texture);
            }
            generated.Model = OmsiXWriter.Write(meshes);

            var sco = new StringBuilder();
            sco.Append("Made by OMSI MapWorks: a straight test piece in the profile ").Append(profilePath.Trim()).Append(".\r\n\r\n");
            Section(sco, "friendlyname", friendlyName);
            Section(sco, "groups", "1", "Mapforge");
            Section(sco, "rendertype", "surface");
            Section(sco, "fixed");
            Section(sco, "surface");
            foreach (var end in new[] { -1.0, 1.0 })
                Section(sco, "splinehelper", profilePath.Trim(), "0", "0", OmsiXWriter.Number(end * half), end < 0 ? "180" : "0", "0", "0");
            foreach (var lane in profile.Lanes)
            {
                // A lane against the spline runs backwards from the far end; one used both ways is written once.
                var backwards = lane.Direction == 1;
                Section(sco, "path", OmsiXWriter.Number(lane.X), OmsiXWriter.Number(backwards ? half : -half), OmsiXWriter.Number(lane.Height),
                    backwards ? "180" : "0", "0", OmsiXWriter.Number(lengthMeters), "0", "0", lane.Kind.ToString(CultureInfo.InvariantCulture),
                    OmsiXWriter.Number(lane.Width), lane.Direction == 2 ? "2" : "0", "0");
            }
            Section(sco, "mesh", "model.x");
            Section(sco, "collision_mesh", "model.x");
            generated.Sco = sco.ToString();
            return generated;
        }

        /// <summary>
        /// A junction of its arms (stage 4c): carriageway, rounded kerbs and pavements from the arms' profiles, a
        /// connection point at the end of each arm suggesting its profile, and lanes for every way through.
        /// </summary>
        /// <param name="roadTexture">A plain carriageway texture relative to the installation, or null for the first arm's.</param>
        /// <param name="markings">Road markings to build in (ADR 044), by the anchors of the arms; null or empty for none.</param>
        /// <param name="areas">Marked areas to build in, such as restricted areas; null or empty for none.</param>
        /// <param name="arrows">Direction arrows to build in; null or empty for none.</param>
        /// <param name="connections">The ways through to build as lanes (ADR 048); null for every way through.</param>
        /// <param name="points">Free marking points the markings may name as anchors; null or empty for none.</param>
        /// <param name="unreadPointEntries">Entries of a points line read before that could not be read, written again word for word; null for none.</param>
        public static OmsiGeneratedObject Junction(IEnumerable<OmsiJunctionArm> arms, string roadTexture, string friendlyName,
            IList<OmsiMarkingLine> markings = null, IList<OmsiMarkingArea> areas = null, IList<OmsiMarkingArrow> arrows = null,
            ICollection<string> connections = null, OmsiJunctionSignals signals = null, IList<OmsiMarkingPoint> points = null,
            IList<string> unreadPointEntries = null, uint? wearSeed = null)
        {
            var layout = OmsiJunctionLayout.Build(arms, roadTexture, connections);
            var meshes = new List<OmsiGeneratedMesh>(layout.Meshes);
            var marks = new OmsiMarkingSet();
            if (markings != null)
                marks.Lines.AddRange(markings);
            if (areas != null)
                marks.Areas.AddRange(areas);
            if (arrows != null)
                marks.Arrows.AddRange(arrows);
            if (points != null)
                marks.Points.AddRange(points);
            if (unreadPointEntries != null)
                marks.UnreadPointEntries.AddRange(unreadPointEntries);
            if (marks.Lines.Count > 0 || marks.Areas.Count > 0 || marks.Arrows.Count > 0)
                OmsiJunctionMarkings.AddMeshes(new OmsiJunctionMarkingFrame(layout), marks, meshes);
            // The markings wear after the junction's own seed: the one it was made with, or, made anew, one from its name and arms.
            var wear = wearSeed ?? OmsiMarkingWear.Seed("junction", friendlyName ?? string.Empty, ArmsLine(layout.Arms));
            var generated = new OmsiGeneratedObject();
            WearMarkings(meshes, layout.Textures.Keys, wear, generated.Files);
            generated.Model = OmsiXWriter.Write(meshes);
            generated.Textures.AddRange(layout.Textures.Values);
            // A profile strip in a texture named as the markings' (the road builder's lines) keeps the plain picture it always had here.
            foreach (var mesh in meshes)
                if (!mesh.IsMarking && OmsiJunctionMarkings.IsMarkingTexture(mesh.Texture))
                    generated.Files["texture\\" + mesh.Texture] = OmsiJunctionMarkings.PlainMarkingBitmap(mesh.Texture);

            var sco = new StringBuilder();
            sco.Append("Made by OMSI MapWorks: a junction of ").Append(layout.Arms.Count).Append(" arms.\r\n");
            // What the [splinehelper] sections cannot say, in their order, so the junction can be made again (OmsiGeneratedJunction).
            sco.Append(OmsiGeneratedJunction.ArmsPrefix);
            for (var index = 0; index < layout.Arms.Count; index++)
            {
                var arm = layout.Arms[index];
                sco.Append(index == 0 ? " " : "; ").Append(OmsiXWriter.Number(arm.HeadingDegrees));
                if (arm.Main)
                    sco.Append(" main");
                if (arm.Mirrored)
                    sco.Append(" mirrored");
            }
            sco.Append("\r\n");
            // Lines, areas, arrows and free points, each only with something to keep.
            foreach (var line in marks.WriteLines(OmsiMarkingPrefixes.Junction))
                sco.Append(line).Append("\r\n");
            if (connections != null)
                sco.Append(OmsiLaneConnections.Write(connections)).Append("\r\n");
            // The traffic light program goes with the junction (ADR 085); its bindings are written once the paths are there.
            signals = signals?.Program.HasProgram == true ? signals.Copy() : null;
            var signalsLine = sco.Length;
            var turnLanes = OmsiTurnLane.Write(layout.Arms);
            if (turnLanes != null)
                sco.Append(turnLanes).Append("\r\n");
            var crossings = OmsiCrossing.Write(layout.Arms);
            if (crossings != null)
                sco.Append(crossings).Append("\r\n");
            sco.Append(OmsiMarkingWear.WriteLine(wear)).Append("\r\n");
            sco.Append("\r\n");
            Section(sco, "friendlyname", friendlyName);
            Section(sco, "groups", "1", "Mapforge");
            Section(sco, "rendertype", "surface");
            Section(sco, "fixed");
            Section(sco, "surface");
            foreach (var arm in layout.Arms)
            {
                var radians = arm.HeadingDegrees * Math.PI / 180.0;
                Section(sco, "splinehelper", arm.ProfilePath.Trim(), OmsiXWriter.Number(Math.Sin(radians) * arm.Length), "0",
                    OmsiXWriter.Number(Math.Cos(radians) * arm.Length), OmsiXWriter.Number(arm.HeadingDegrees), "0", "0");
            }
            foreach (var path in layout.Paths)
            {
                Section(sco, "path", OmsiXWriter.Number(path.X), OmsiXWriter.Number(path.Y), OmsiXWriter.Number(path.Height),
                    OmsiXWriter.Number(path.HeadingDegrees), OmsiXWriter.Number(path.RadiusMeters), OmsiXWriter.Number(path.LengthMeters), "0", "0",
                    path.Kind.ToString(CultureInfo.InvariantCulture), OmsiXWriter.Number(path.Width), path.Direction.ToString(CultureInfo.InvariantCulture),
                    path.Blinker.ToString(CultureInfo.InvariantCulture));
                // Tracks through the junction lie as evenly as the street's (ADR 049, stage 4).
                if (path.Kind == OmsiSplineCategories.RailLane)
                    Section(sco, "rail_enh", OmsiRoadTypeWriter.StreetTrack);
            }
            Section(sco, "mesh", "model.x");
            // Materials whose texture's alpha cuts them, by their place among the model's materials of that texture.
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var mesh in meshes)
            {
                seen.TryGetValue(mesh.Texture ?? string.Empty, out var place);
                seen[mesh.Texture ?? string.Empty] = place + 1;
                if (!mesh.UsesAlpha)
                    continue;
                Section(sco, "matl", mesh.Texture, place.ToString(CultureInfo.InvariantCulture));
                Section(sco, "matl_alpha", "1");
            }
            Section(sco, "collision_mesh", "model.x");
            var text = sco.ToString();
            if (signals != null)
            {
                generated.LostSignalWays.AddRange(signals.WriteInto(ref text, layout));
                text = text.Insert(signalsLine, signals.Line() + "\r\n");
            }
            generated.Sco = text;
            return generated;
        }

        private static void Section(StringBuilder text, string name, params string[] lines)
        {
            text.Append('[').Append(name).Append("]\r\n");
            foreach (var line in lines)
                text.Append(line).Append("\r\n");
            text.Append("\r\n");
        }

        /// <summary>
        /// Wears the junction's own markings (<see cref="OmsiGeneratedMesh.IsMarking"/>): texture coordinates from the ground and a worn
        /// texture of each colour after <paramref name="wear"/>, added to <paramref name="files"/>. A texture of the profiles with the same
        /// name, such as the road builder's lines, keeps its name and its strips; the markings' file then takes the next free name
        /// (<c>_2</c>, ...), as on a road piece. The other meshes stay as they are.
        /// </summary>
        private static void WearMarkings(List<OmsiGeneratedMesh> meshes, IEnumerable<string> profileTextures, uint wear, Dictionary<string, byte[]> files)
        {
            var usedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in profileTextures)
                usedStems.Add(Path.GetFileNameWithoutExtension(name));
            var ownFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mesh in meshes)
            {
                if (!mesh.IsMarking)
                    continue;
                OmsiMarkingWear.MapUvs(mesh);
                var name = mesh.Texture;
                if (!ownFiles.TryGetValue(name, out var file))
                {
                    var stem = Path.GetFileNameWithoutExtension(name);
                    var extension = Path.GetExtension(name);
                    file = name;
                    for (var number = 2; usedStems.Contains(Path.GetFileNameWithoutExtension(file)); number++)
                        file = stem + "_" + number.ToString(CultureInfo.InvariantCulture) + extension;
                    usedStems.Add(Path.GetFileNameWithoutExtension(file));
                    ownFiles.Add(name, file);
                    // The seed goes by the markings' own name, so a junction keeps its wear whether or not a profile took the name.
                    files["texture\\" + file] = OmsiJunctionMarkings.MarkingBitmap(name, wear);
                }
                mesh.Texture = file;
            }
        }

        /// <summary>The arms' profiles, headings and sides as text, for the seed of a junction made anew.</summary>
        private static string ArmsLine(IEnumerable<OmsiJunctionArm> arms)
        {
            var text = new StringBuilder();
            foreach (var arm in arms)
                text.Append((arm.ProfilePath ?? string.Empty).Trim().ToLowerInvariant()).Append(' ').Append(OmsiXWriter.Number(arm.HeadingDegrees))
                    .Append(arm.Main ? " main" : string.Empty).Append(arm.Mirrored ? " mirrored" : string.Empty).Append(';');
            return text.ToString();
        }
    }

    /// <summary>What <see cref="OmsiGeneratedObjectStore.WriteObject"/> wrote, and how long each part took, for the player log.</summary>
    public sealed class OmsiGeneratedObjectWrite
    {
        /// <summary>The object's path relative to the installation, as tile files name objects.</summary>
        public string AssetPath { get; internal set; }

        /// <summary>The bytes of the .sco as written, so the object can be read again without the disk.</summary>
        public byte[] ScoBytes { get; internal set; }

        public double FolderMilliseconds { get; internal set; }
        public double ModelMilliseconds { get; internal set; }
        public double TextureMilliseconds { get; internal set; }
        public double FilesMilliseconds { get; internal set; }
        public double ScoMilliseconds { get; internal set; }

        /// <summary>Texture files (with their .dds, .cfg and .surf) copied from the installation.</summary>
        public int CopiedFiles { get; internal set; }

        /// <summary>Texture files linked to the same file in the object's former folder (NTFS hard link) instead of copied.</summary>
        public int LinkedFiles { get; internal set; }

        public double TotalMilliseconds => FolderMilliseconds + ModelMilliseconds + TextureMilliseconds + FilesMilliseconds + ScoMilliseconds;

        /// <summary>The parts in one line for the player log.</summary>
        public string Describe()
        {
            return "write " + Ms(TotalMilliseconds) + " ms (folder " + Ms(FolderMilliseconds) + ", model.x " + Ms(ModelMilliseconds) + ", textures " +
                   Ms(TextureMilliseconds) + " with " + LinkedFiles.ToString(CultureInfo.InvariantCulture) + " linked and " +
                   CopiedFiles.ToString(CultureInfo.InvariantCulture) + " copied, own files " + Ms(FilesMilliseconds) + ", .sco " + Ms(ScoMilliseconds) + ")";
        }

        private static string Ms(double milliseconds)
        {
            return milliseconds.ToString("0.0", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Stores objects the editor makes under <c>Sceneryobjects\Mapforge\&lt;project&gt;</c> of the installation, as map packages
    /// keep their own objects (ADR 026): each in its own folder with its model and copies of its textures. Existing files
    /// are never overwritten; a name in use gets a number. An object made again takes the textures its former folder holds
    /// unchanged as NTFS hard links of those files instead of copies (ADR 106, 15 December 2026; <see cref="OmsiHardLinks"/>).
    /// </summary>
    public static class OmsiGeneratedObjectStore
    {
        public const string Folder = @"Sceneryobjects\Mapforge";

        /// <returns>The object's path relative to the installation, as tile files name objects.</returns>
        /// <param name="formerAssetPath">
        /// The path of the version the object replaces, when it is made again: a texture its folder holds that is still the same as the
        /// installation's is linked rather than copied. Only a path below <see cref="Folder"/> is used; null copies every texture.
        /// </param>
        public static string Write(string installationRoot, string projectName, string objectName, OmsiGeneratedObject generated, string formerAssetPath = null)
        {
            return WriteObject(installationRoot, projectName, objectName, generated, formerAssetPath).AssetPath;
        }

        /// <summary>As <see cref="Write"/>, with the bytes of the .sco written and how long each part took.</summary>
        public static OmsiGeneratedObjectWrite WriteObject(string installationRoot, string projectName, string objectName, OmsiGeneratedObject generated,
            string formerAssetPath = null)
        {
            if (string.IsNullOrWhiteSpace(installationRoot))
                throw new ArgumentException("The OMSI installation folder is required.", nameof(installationRoot));
            if (generated == null)
                throw new ArgumentNullException(nameof(generated));
            var report = new OmsiGeneratedObjectWrite();
            var watch = Stopwatch.StartNew();
            var project = SafeName(projectName, "Project");
            var name = SafeName(objectName, "Junction");
            var projectFolder = Path.Combine(installationRoot, Folder, project);
            // The object's folder is made by this call or not taken at all; a failure up to here leaves nothing to clean up.
            var folderName = ClaimFolder(projectFolder, name);
            var folder = Path.Combine(projectFolder, folderName);
            try
            {
                Directory.CreateDirectory(Path.Combine(folder, "model"));
                Directory.CreateDirectory(Path.Combine(folder, "texture"));
                report.FolderMilliseconds = Lap(watch);

                File.WriteAllText(Path.Combine(folder, "model", "model.x"), generated.Model, new UTF8Encoding(false));
                report.ModelMilliseconds = Lap(watch);
                var store = Path.Combine(installationRoot, Folder);
                var formerTextures = FormerTextureFolder(installationRoot, formerAssetPath);
                foreach (var texture in generated.Textures)
                {
                    // OMSI prefers a .dds of the same name; a .cfg sets wetness and puddles, a .surf the kind of surface.
                    var target = generated.TextureNames.TryGetValue(texture, out var own) ? own : Path.GetFileName(texture);
                    var sources = new[] { texture, Path.ChangeExtension(texture, ".dds"), texture + ".cfg", texture + ".surf" };
                    var targets = new[] { target, Path.ChangeExtension(target, ".dds"), target + ".cfg", target + ".surf" };
                    for (var index = 0; index < sources.Length; index++)
                    {
                        var from = OmsiRelativePath.Resolve(installationRoot, sources[index]);
                        var to = Path.Combine(folder, "texture", Path.GetFileName(targets[index]));
                        if (!File.Exists(from) || File.Exists(to))
                            continue;
                        if (formerTextures != null && OmsiHardLinks.TryLinkSame(Path.Combine(formerTextures, Path.GetFileName(to)), from, to, store))
                        {
                            report.LinkedFiles++;
                            continue;
                        }
                        File.Copy(from, to);
                        report.CopiedFiles++;
                    }
                }
                report.TextureMilliseconds = Lap(watch);
                foreach (var file in generated.Files)
                {
                    var path = Path.Combine(folder, file.Key.Replace('\\', Path.DirectorySeparatorChar));
                    // A file of the same name is taken away first: when it is a link, writing into it would change the former folder's file too.
                    if (File.Exists(path))
                        File.Delete(path);
                    File.WriteAllBytes(path, file.Value);
                }
                report.FilesMilliseconds = Lap(watch);
                var scoName = folderName + ".sco";
                report.ScoBytes = ScoBytes(generated);
                File.WriteAllBytes(Path.Combine(folder, scoName), report.ScoBytes);
                report.ScoMilliseconds = Lap(watch);
                report.AssetPath = Folder + "\\" + project + "\\" + folderName + "\\" + scoName;
                return report;
            }
            catch (Exception exception)
            {
                // The half-written folder goes again, so no orphan stays behind; its name stays taken (see ClaimFolder). It is the folder
                // this call made, never one that was there before.
                RemoveHalfWritten(folder, exception);
                throw;
            }
        }

        /// <summary>The key under which <see cref="WriteObject"/> notes on an exception why the half-written folder could not be removed.</summary>
        public const string CleanupFailureKey = "Mapforge.CleanupFailure";

        private static void RemoveHalfWritten(string folder, Exception failure)
        {
            try
            {
                OmsiFolderTree.Delete(folder);
            }
            catch (Exception cleanup) when (cleanup is IOException || cleanup is UnauthorizedAccessException)
            {
                failure.Data[CleanupFailureKey] = "The half-written folder " + folder + " stays, as it could not be removed: " + cleanup.Message;
            }
        }

        // Every object folder (full path) this process gave out, wrote, removed or saw deleted as unused. Such a name is never given
        // again while the editor runs: caches by object path (connection points, outlines, made junctions, pieces, models) stay true
        // without being told, as a path once read never names other contents.
        private static readonly HashSet<string> usedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly object usedFoldersLock = new object();

        /// <summary>Notes a made object's folder as used for good in this process, so its name is never given again (see <see cref="FreeFolderName"/>).</summary>
        internal static void NoteUsedFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                return;
            var full = FullFolder(folder);
            lock (usedFoldersLock)
                usedFolders.Add(full);
        }

        private static string FullFolder(string folder)
        {
            return Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        // How many names in a row ClaimFolder tries when other programs make each one first, before it gives up.
        private const int ClaimAttempts = 1000;

        /// <summary>
        /// Called with the full path of each folder <see cref="ClaimFolder"/> is about to make, after the name was found free. Only tests
        /// set it, to make a folder of that name in between, as another editor window would.
        /// </summary>
        internal static Action<string> ClaimingFolder;

        /// <summary>
        /// Makes the folder of a new object and returns its name: the first free one as <see cref="FreeFolderName"/> gives it, made by
        /// this call (<see cref="OmsiFolderTree.TryCreateNew"/>). A name another editor window or program took in the meantime is skipped
        /// for the next, so a folder that was there before is never taken over, written into or removed. Each name tried is noted as
        /// used at once, so two writes of this process never get the same one.
        /// </summary>
        private static string ClaimFolder(string projectFolder, string name)
        {
            Directory.CreateDirectory(projectFolder);
            lock (usedFoldersLock)
            {
                for (var attempt = 0; attempt < ClaimAttempts; attempt++)
                {
                    var folderName = FreeFolderName(projectFolder, name);
                    var folder = Path.Combine(projectFolder, folderName);
                    usedFolders.Add(FullFolder(folder));
                    ClaimingFolder?.Invoke(folder);
                    if (OmsiFolderTree.TryCreateNew(folder))
                        return folderName;
                }
            }
            throw new IOException("No free folder name for " + name + " in " + projectFolder + " after " +
                                  ClaimAttempts.ToString(CultureInfo.InvariantCulture) + " attempts.");
        }

        /// <summary>
        /// The name of the folder an object of this name gets: the name itself, or the first of <c>name_2</c>, <c>name_3</c>, ... that no
        /// folder in the project folder has yet and that this process never gave out, wrote or removed before. Lists the project folder once.
        /// </summary>
        public static string FreeFolderName(string projectFolder, string name)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(projectFolder))
                foreach (var directory in Directory.EnumerateDirectories(projectFolder, "*", SearchOption.TopDirectoryOnly))
                    taken.Add(Path.GetFileName(directory));
            var parent = FullFolder(projectFolder) + Path.DirectorySeparatorChar;
            lock (usedFoldersLock)
            {
                var folderName = name;
                for (var number = 2; taken.Contains(folderName) || usedFolders.Contains(parent + folderName); number++)
                    folderName = name + "_" + number.ToString(CultureInfo.InvariantCulture);
                return folderName;
            }
        }

        /// <summary>
        /// The texture folder of the version an object replaces, when that lies below <see cref="Folder"/> and no folder on the way is a
        /// junction or symbolic link; null otherwise.
        /// </summary>
        private static string FormerTextureFolder(string installationRoot, string formerAssetPath)
        {
            if (string.IsNullOrWhiteSpace(formerAssetPath))
                return null;
            try
            {
                var store = Path.GetFullPath(Path.Combine(installationRoot, Folder)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var folder = Path.GetDirectoryName(Path.GetFullPath(OmsiRelativePath.Resolve(installationRoot, formerAssetPath)));
                if (folder == null || !folder.StartsWith(store, StringComparison.OrdinalIgnoreCase) || folder.Length <= store.Length)
                    return null;
                var textures = Path.Combine(folder, "texture");
                // Every folder from the store down to the textures is a true folder, no junction or symbolic link that may lead elsewhere.
                return Directory.Exists(textures) && !OmsiHardLinks.HasReparsePointBelow(store, textures) ? textures : null;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException || exception is IOException)
            {
                return null;
            }
        }

        /// <summary>The bytes <see cref="Write"/> gives an object's .sco: its text in Windows-1252, as OMSI reads it.</summary>
        public static byte[] ScoBytes(OmsiGeneratedObject generated)
        {
            if (generated == null)
                throw new ArgumentNullException(nameof(generated));
            return OmsiTextFile.Encode(generated.Sco, OmsiTextEncoding.Windows1252);
        }

        private static double Lap(Stopwatch watch)
        {
            var milliseconds = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            return milliseconds;
        }

        /// <summary>
        /// Removes the folder of an object <see cref="Write"/> just made (each write makes a new folder), when what it was made for failed.
        /// Only folders under <see cref="Folder"/> are removed; a junction or symbolic link in it, or the folder itself as one, is taken
        /// away by itself, never what it leads to (<see cref="OmsiFolderTree.Delete"/>).
        /// </summary>
        public static void Remove(string installationRoot, string assetPath)
        {
            if (string.IsNullOrWhiteSpace(installationRoot) || string.IsNullOrWhiteSpace(assetPath))
                return;
            var store = Path.GetFullPath(Path.Combine(installationRoot, Folder)) + Path.DirectorySeparatorChar;
            var folder = Path.GetDirectoryName(Path.GetFullPath(OmsiRelativePath.Resolve(installationRoot, assetPath)));
            if (folder == null || !folder.StartsWith(store, StringComparison.OrdinalIgnoreCase) || folder.Length <= store.Length)
                throw new ArgumentException("Only objects made by the editor are removed: " + assetPath, nameof(assetPath));
            NoteUsedFolder(folder);
            OmsiFolderTree.Delete(folder);
        }

        /// <summary>A file and folder name from free text: letters, digits, spaces, '-' and '_' only.</summary>
        public static string SafeName(string text, string fallback)
        {
            var result = new StringBuilder();
            foreach (var character in text ?? string.Empty)
                result.Append(char.IsLetterOrDigit(character) || character == '-' || character == '_' || character == ' ' ? character : '_');
            var name = result.ToString().Trim();
            return name.Length == 0 ? fallback : name;
        }
    }
}
