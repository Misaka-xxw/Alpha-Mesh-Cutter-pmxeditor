using System;
using System.Collections.Generic;
using System.Linq;
using Clipper2Lib;
using SlimDX;

internal sealed class ContourMesh
{
    // Integer polygon operations use units of 1/1024 of a source texel.
    private const double Units = 1024;
    private readonly double scaleX, scaleY;
    private readonly Paths64 exact;
    private readonly Paths64 contours;
    private readonly AlphaMask mask;

    public ContourMesh(AlphaMask mask, int width, int height, double tolerance, double angle)
    {
        this.mask = mask;
        scaleX = width * Units;
        scaleY = height * Units;
        var a = new Vector2(0, 0);
        var b = new Vector2(1, 0);
        var c = new Vector2(0, 1);
        var d = new Vector2(1, 1);
        var pieces = new Paths64();
        AddPieces(pieces, new[] { a, b, c });
        AddPieces(pieces, new[] { d, c, b });
        exact = Clipper.Union(pieces, FillRule.NonZero);
        contours = exact;
        if (tolerance > 0 && exact.Count > 0)
        {
            var simplified = new Paths64();
            foreach (var path in exact)
            {
                var candidate = angle > 0
                    ? AngleSimplifier.Simplify(path, tolerance * Units, angle)
                    : Clipper.SimplifyPath(path, tolerance * Units, true);
                simplified.Add(candidate.Count >= 3 && Clipper.IsPositive(path) == Clipper.IsPositive(candidate)
                    ? candidate : path);
            }
            var clean = Clipper.Union(simplified, FillRule.NonZero);
            if (clean.Count == exact.Count &&
                clean.Count(p => Clipper.IsPositive(p)) == exact.Count(p => Clipper.IsPositive(p)))
                contours = clean;
        }
    }

    private void AddPieces(Paths64 paths, Vector2[] uv)
    {
        foreach (var triangle in mask.ClipSamples(uv))
        {
            var path = new Path64(triangle.Select(w => Point(uv[0] * w.X + uv[1] * w.Y + uv[2] * w.Z)));
            if (Clipper.Area(path) > 0) paths.Add(path);
        }
    }

    private Point64 Point(Vector2 uv)
    {
        return new Point64(uv.X * scaleX, uv.Y * scaleY);
    }

    private static bool TryEdgeWeights(Path64 source, Point64 point, out Vector3 weights)
    {
        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3;
            var a = source[i];
            var b = source[j];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double x = point.X - a.X, y = point.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            double cross = x * dy - y * dx;
            if (lengthSquared == 0 || cross * cross > 2 * lengthSquared) continue;
            double t = (x * dx + y * dy) / lengthSquared;
            if (t < 0 || t > 1) continue;
            var values = new float[3];
            values[i] = (float)(1 - t);
            values[j] = (float)t;
            weights = new Vector3(values[0], values[1], values[2]);
            return true;
        }
        weights = Vector3.Zero;
        return false;
    }

    private static bool Contains(Paths64 paths, Point64 point)
    {
        bool inside = false;
        foreach (var path in paths)
        {
            var relation = Clipper.PointInPolygon(point, path);
            if (relation == PointInPolygonResult.IsOn) return true;
            if (relation == PointInPolygonResult.IsInside) inside = !inside;
        }
        return inside;
    }

    public IEnumerable<Vector3[]> Clip(Vector2[] uv)
    {
        double ax = uv[0].X, ay = uv[0].Y;
        double bx = uv[1].X - ax, by = uv[1].Y - ay;
        double cx = uv[2].X - ax, cy = uv[2].Y - ay;
        double determinant = bx * cy - by * cx;
        if (Math.Abs(determinant) < 1e-10 || uv.Any(p => !(p.X >= 0 && p.X <= 1 && p.Y >= 0 && p.Y <= 1)))
            return mask.ClipSamples(uv);

        var source = new Path64(uv.Select(Point));
        double sourceArea = Math.Abs(Clipper.Area(source));
        if (sourceArea == 0) return mask.ClipSamples(uv);
        var sourcePaths = new Paths64 { source };
        var original = Clipper.Intersect(exact, sourcePaths, FillRule.NonZero);
        if (original.Count == 0) return Enumerable.Empty<Vector3[]>();
        if (Clipper.Area(original) >= sourceArea * 0.999999)
            return new[] { new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ } };

        var clipped = original;
        if (contours != exact)
        {
            var simplified = Clipper.Intersect(contours, sourcePaths, FillRule.NonZero);
            if (simplified.Count == original.Count &&
                simplified.Count(p => Clipper.IsPositive(p)) == original.Count(p => Clipper.IsPositive(p)) &&
                Clipper.Area(simplified) < sourceArea * 0.999999 &&
                source.All(p => !Contains(original, p) || Contains(simplified, p)))
                clipped = simplified;
        }
        Paths64 triangles;
        if (Clipper.Triangulate(clipped, out triangles, true) != TriangulateResult.success &&
            (clipped == original || Clipper.Triangulate(original, out triangles, true) != TriangulateResult.success))
            return mask.ClipSamples(uv);
        var result = new List<Vector3[]>();
        foreach (var path in triangles)
        {
            var triangle = path.Select(p =>
            {
                if (p == source[0]) return Vector3.UnitX;
                if (p == source[1]) return Vector3.UnitY;
                if (p == source[2]) return Vector3.UnitZ;
                Vector3 edgeWeights;
                if (TryEdgeWeights(source, p, out edgeWeights)) return edgeWeights;
                double x = p.X / scaleX - ax;
                double y = p.Y / scaleY - ay;
                double b = (x * cy - y * cx) / determinant;
                double c = (bx * y - by * x) / determinant;
                var w = new Vector3((float)Math.Max(0, 1 - b - c), (float)Math.Max(0, b), (float)Math.Max(0, c));
                return w / (w.X + w.Y + w.Z);
            }).ToArray();
            var ab = triangle[1] - triangle[0];
            var ac = triangle[2] - triangle[0];
            if (ab.Y * ac.Z - ab.Z * ac.Y < 0)
            {
                var swap = triangle[1];
                triangle[1] = triangle[2];
                triangle[2] = swap;
            }
            result.Add(triangle);
        }
        return result;
    }
}
