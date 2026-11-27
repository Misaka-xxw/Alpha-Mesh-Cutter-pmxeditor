using System;
using System.Collections.Generic;
using System.Linq;
using PEPlugin;
using PEPlugin.Pmx;
using SlimDX;

internal sealed class MeshCut
{
    private readonly IPXPmx model;
    private readonly IPXPmxBuilder builder;
    private readonly Dictionary<IPXVertex, int> indices;
    private readonly Dictionary<string, IPXVertex> cache = new Dictionary<string, IPXVertex>();
    private readonly List<Action<IPXVertex, IPXVertex[], Vector3>> morphs =
        new List<Action<IPXVertex, IPXVertex[], Vector3>>();

    public MeshCut(IPXPmx model, IPXPmxBuilder builder)
    {
        this.model = model;
        this.builder = builder;
        indices = model.Vertex.Select((v, i) => new { v, i }).ToDictionary(p => p.v, p => p.i);
        foreach (var morph in model.Morph)
        {
            if (morph.IsVertex)
            {
                var offsets = morph.Offsets.OfType<IPXVertexMorphOffset>().GroupBy(o => o.Vertex)
                    .ToDictionary(g => g.Key, g => g.Aggregate(Vector3.Zero, (s, o) => s + (Vector3)o.Offset));
                morphs.Add((target, source, w) =>
                {
                    Vector3 a, b, c;
                    offsets.TryGetValue(source[0], out a);
                    offsets.TryGetValue(source[1], out b);
                    offsets.TryGetValue(source[2], out c);
                    var value = a * w.X + b * w.Y + c * w.Z;
                    if (value == Vector3.Zero) return;
                    var offset = builder.VertexMorphOffset();
                    offset.Vertex = target;
                    offset.Offset = value;
                    morph.Offsets.Add(offset);
                });
            }
            if (morph.IsUV)
            {
                var offsets = morph.Offsets.OfType<IPXUVMorphOffset>().GroupBy(o => o.Vertex)
                    .ToDictionary(g => g.Key, g => g.Aggregate(Vector4.Zero, (s, o) => s + (Vector4)o.Offset));
                morphs.Add((target, source, w) =>
                {
                    Vector4 a, b, c;
                    offsets.TryGetValue(source[0], out a);
                    offsets.TryGetValue(source[1], out b);
                    offsets.TryGetValue(source[2], out c);
                    var value = a * w.X + b * w.Y + c * w.Z;
                    if (value == Vector4.Zero) return;
                    var offset = builder.UVMorphOffset();
                    offset.Vertex = target;
                    offset.Offset = value;
                    morph.Offsets.Add(offset);
                });
            }
        }
    }

    public void Apply(IPXMaterial material, AlphaMask mask)
    {
        var faces = new List<IPXFace>();
        foreach (var face in material.Faces)
        {
            var source = new[] { face.Vertex1, face.Vertex2, face.Vertex3 };
            var pieces = mask.Clip(source.Select(v => (Vector2)v.UV).ToArray()).ToList();
            double coverage = pieces.Sum(p =>
            {
                var a = p[1] - p[0];
                var b = p[2] - p[0];
                return (double)a.Y * b.Z - (double)a.Z * b.Y;
            });
            if (coverage >= 0.999999)
            {
                faces.Add(face);
                continue;
            }
            foreach (var p in pieces)
            {
                var a = Vertex(source, p[0]);
                var b = Vertex(source, p[1]);
                var c = Vertex(source, p[2]);
                if (a == b || b == c || c == a) continue;
                var result = builder.Face();
                result.Vertex1 = a;
                result.Vertex2 = b;
                result.Vertex3 = c;
                faces.Add(result);
            }
        }
        material.Faces.Clear();
        foreach (var face in faces) material.Faces.Add(face);
    }

    private IPXVertex Vertex(IPXVertex[] source, Vector3 w)
    {
        var weights = new[] { w.X, w.Y, w.Z };
        var parts = Enumerable.Range(0, 3).Where(i => weights[i] > 0.000001f).ToArray();
        if (parts.Length == 1) return source[parts[0]];
        var key = string.Join("/", parts.OrderBy(i => indices[source[i]])
            .Select(i => indices[source[i]] + ":" + Math.Round(weights[i] * 1000000)));
        IPXVertex vertex;
        if (cache.TryGetValue(key, out vertex)) return vertex;

        var a = source[0];
        var b = source[1];
        var c = source[2];
        vertex = builder.Vertex();
        vertex.Position = a.Position * w.X + b.Position * w.Y + c.Position * w.Z;
        Vector3 normal = a.Normal * w.X + b.Normal * w.Y + c.Normal * w.Z;
        if (normal.LengthSquared() > 0) normal.Normalize();
        vertex.Normal = normal;
        vertex.UV = a.UV * w.X + b.UV * w.Y + c.UV * w.Z;
        vertex.UVA1 = a.UVA1 * w.X + b.UVA1 * w.Y + c.UVA1 * w.Z;
        vertex.UVA2 = a.UVA2 * w.X + b.UVA2 * w.Y + c.UVA2 * w.Z;
        vertex.UVA3 = a.UVA3 * w.X + b.UVA3 * w.Y + c.UVA3 * w.Z;
        vertex.UVA4 = a.UVA4 * w.X + b.UVA4 * w.Y + c.UVA4 * w.Z;
        vertex.EdgeScale = a.EdgeScale * w.X + b.EdgeScale * w.Y + c.EdgeScale * w.Z;

        var influences = new Dictionary<IPXBone, float>();
        foreach (int i in parts)
        {
            var v = source[i];
            var bones = new[] { v.Bone1, v.Bone2, v.Bone3, v.Bone4 };
            var values = new[] { v.Weight1, v.Weight2, v.Weight3, v.Weight4 };
            for (int j = 0; j < bones.Length; j++)
            {
                if (bones[j] == null || values[j] <= 0) continue;
                float old;
                influences.TryGetValue(bones[j], out old);
                influences[bones[j]] = old + values[j] * weights[i];
            }
        }

        if (parts.All(i => source[i].SDEF && source[i].Bone1 == source[parts[0]].Bone1 && source[i].Bone2 == source[parts[0]].Bone2))
        {
            vertex.Bone1 = source[parts[0]].Bone1;
            vertex.Bone2 = source[parts[0]].Bone2;
            vertex.Weight1 = a.Weight1 * w.X + b.Weight1 * w.Y + c.Weight1 * w.Z;
            vertex.Weight2 = 1 - vertex.Weight1;
            vertex.SDEF_C = a.SDEF_C * w.X + b.SDEF_C * w.Y + c.SDEF_C * w.Z;
            vertex.SDEF_R0 = a.SDEF_R0 * w.X + b.SDEF_R0 * w.Y + c.SDEF_R0 * w.Z;
            vertex.SDEF_R1 = a.SDEF_R1 * w.X + b.SDEF_R1 * w.Y + c.SDEF_R1 * w.Z;
            vertex.SDEF = true;
        }
        else
        {
            var strongest = influences.OrderByDescending(p => p.Value).Take(4).ToArray();
            var bones = strongest.Select(p => p.Key).Concat(new IPXBone[4]).Take(4).ToArray();
            float total = strongest.Sum(p => p.Value);
            var values = strongest.Select(p => p.Value / total).Concat(new float[4]).Take(4).ToArray();
            vertex.Bone1 = bones[0]; vertex.Weight1 = values[0];
            vertex.Bone2 = bones[1]; vertex.Weight2 = values[1];
            vertex.Bone3 = bones[2]; vertex.Weight3 = values[2];
            vertex.Bone4 = bones[3]; vertex.Weight4 = values[3];
            vertex.QDEF = strongest.Length > 0 && parts.All(i => source[i].QDEF);
        }
        model.Vertex.Add(vertex);
        foreach (var migrate in morphs) migrate(vertex, source, w);
        cache.Add(key, vertex);
        return vertex;
    }
}

