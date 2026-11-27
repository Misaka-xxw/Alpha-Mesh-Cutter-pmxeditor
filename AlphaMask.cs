using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using SlimDX;

internal sealed class AlphaMask
{
    private readonly int[,] sum;
    private readonly byte[,] alpha;
    private readonly int threshold;
    private readonly int width, height;

    private readonly int imageWidth, imageHeight;
    private readonly double tolerance, angle;
    private ContourMesh contour;
    private int cachedPieces;
    private readonly Dictionary<Tuple<Vector2, Vector2, Vector2>, Vector3[][]> clippedFaces =
        new Dictionary<Tuple<Vector2, Vector2, Vector2>, Vector3[][]>();

    public AlphaMask(string path, int threshold, int step, double tolerance, double angle = 0)
    {
        this.threshold = threshold;
        this.tolerance = tolerance;
        this.angle = angle;
        using (var image = new Bitmap(path))
        {
            imageWidth = image.Width;
            imageHeight = image.Height;
            width = (image.Width + step - 1) / step + 1;
            height = (image.Height + step - 1) / step + 1;
            alpha = new byte[height + 1, width + 1];
            sum = new int[height + 2, width + 2];
            // Read texels directly so image DPI cannot change the UV-to-pixel mapping.
            var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[image.Width * 4];
                for (int y = 0; y <= height; y++)
                {
                    int sy = Math.Min((int)(SampleCenter(y, height) * image.Height), image.Height - 1);
                    Marshal.Copy(IntPtr.Add(data.Scan0, sy * data.Stride), row, 0, row.Length);
                    for (int x = 0; x <= width; x++)
                    {
                        int sx = Math.Min((int)(SampleCenter(x, width) * image.Width), image.Width - 1);
                        alpha[y, x] = row[sx * 4 + 3];
                        int visible = alpha[y, x] >= threshold ? 1 : 0;
                        sum[y + 1, x + 1] = visible + sum[y, x + 1] + sum[y + 1, x] - sum[y, x];
                    }
                }
            }
            finally { image.UnlockBits(data); }
        }
    }

    public IEnumerable<Vector3[]> Clip(Vector2[] uv)
    {
        var key = Tuple.Create(uv[0], uv[1], uv[2]);
        Vector3[][] pieces;
        if (clippedFaces.TryGetValue(key, out pieces)) return pieces;
        if (contour == null) contour = new ContourMesh(this, imageWidth, imageHeight, tolerance, angle);
        pieces = contour.Clip(uv).ToArray();
        if (clippedFaces.Count < 20000 && cachedPieces + pieces.Length <= 100000)
        {
            clippedFaces.Add(key, pieces);
            cachedPieces += pieces.Length;
        }
        return pieces;
    }

    internal IEnumerable<Vector3[]> ClipSamples(Vector2[] uv)
    {
        double left = Math.Min(uv[0].X, Math.Min(uv[1].X, uv[2].X));
        double right = Math.Max(uv[0].X, Math.Max(uv[1].X, uv[2].X));
        double top = Math.Min(uv[0].Y, Math.Min(uv[1].Y, uv[2].Y));
        double bottom = Math.Max(uv[0].Y, Math.Max(uv[1].Y, uv[2].Y));
        if (double.IsNaN(left + right + top + bottom) || Math.Max(Math.Abs(left), Math.Abs(right)) > 10000 ||
            Math.Max(Math.Abs(top), Math.Abs(bottom)) > 10000 || (right - left + 2) * (bottom - top + 2) > 4096)
            throw new InvalidOperationException("UV coordinates exceed the supported texture repeat range.");
        var triangle = new List<Vector3> { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
        if (sum[height + 1, width + 1] == (width + 1) * (height + 1))
        {
            yield return triangle.ToArray();
            yield break;
        }
        for (int y = (int)Math.Floor(top); y <= Math.Max(Math.Floor(top), Math.Ceiling(bottom) - 1); y++)
        for (int x = (int)Math.Floor(left); x <= Math.Max(Math.Floor(left), Math.Ceiling(right) - 1); x++)
        foreach (var piece in Visit(uv, triangle, x, y, 0, 0, width, height))
            yield return piece;
    }

    private IEnumerable<Vector3[]> Visit(Vector2[] uv, List<Vector3> polygon, int tileX, int tileY,
        int x, int y, int right, int bottom)
    {
        int visible = sum[bottom + 1, right + 1] - sum[y, right + 1] - sum[bottom + 1, x] + sum[y, x];
        if (visible == 0) yield break;
        polygon = Cut(polygon, uv, true, tileX + SampleCenter(x, width), true, true);
        polygon = Cut(polygon, uv, true, tileX + SampleCenter(right, width), false, false);
        polygon = Cut(polygon, uv, false, tileY + SampleCenter(y, height), true, true);
        polygon = Cut(polygon, uv, false, tileY + SampleCenter(bottom, height), false, false);
        if (polygon.Count < 3) yield break;
        if (visible == (right - x + 1) * (bottom - y + 1))
        {
            foreach (var triangle in Triangulate(polygon)) yield return triangle;
            yield break;
        }
        if (right - x == 1 && bottom - y == 1)
        {
            double u = tileX + SampleCenter(x, width), v = tileY + SampleCenter(y, height);
            double du = SampleCenter(x + 1, width) - SampleCenter(x, width);
            double dv = SampleCenter(y + 1, height) - SampleCenter(y, height);
            double tl = alpha[y, x], tr = alpha[y, x + 1];
            double bl = alpha[y + 1, x], br = alpha[y + 1, x + 1];
            // Split around the bilinear center to resolve cells with diagonal visibility.
            double center = (tl + tr + bl + br) / 4;
            double edge = threshold;
            Func<Vector3, double> px = p => (UV(uv, p, true) - u) / du;
            Func<Vector3, double> py = p => (UV(uv, p, false) - v) / dv;
            Func<Vector3, double> diagonal = p => px(p) - py(p);
            Func<Vector3, double> other = p => px(p) + py(p) - 1;
            foreach (var triangle in Triangulate(ClipPolygon(
                ClipPolygon(ClipPolygon(polygon, diagonal, true), p => -other(p), true),
                p => tl + (tr - tl) * px(p) + (2 * center - tl - tr) * py(p) - edge, true)))
                yield return triangle;
            foreach (var triangle in Triangulate(ClipPolygon(
                ClipPolygon(ClipPolygon(polygon, diagonal, true), other, false),
                p => (2 * center - tr - br) * (1 - px(p)) + tr + (br - tr) * py(p) - edge, true)))
                yield return triangle;
            foreach (var triangle in Triangulate(ClipPolygon(
                ClipPolygon(ClipPolygon(polygon, p => -diagonal(p), false), other, false),
                p => (2 * center - bl - br) * (1 - py(p)) + bl + (br - bl) * px(p) - edge, true)))
                yield return triangle;
            foreach (var triangle in Triangulate(ClipPolygon(
                ClipPolygon(ClipPolygon(polygon, p => -diagonal(p), false), p => -other(p), true),
                p => tl + (bl - tl) * py(p) + (2 * center - tl - bl) * px(p) - edge, true)))
                yield return triangle;
            yield break;
        }
        bool splitX = right - x >= bottom - y;
        int mx = splitX ? (x + right) / 2 : right;
        int my = splitX ? bottom : (y + bottom) / 2;
        foreach (var piece in Visit(uv, polygon, tileX, tileY, x, y, mx, my)) yield return piece;
        foreach (var piece in Visit(uv, polygon, tileX, tileY, splitX ? mx : x, splitX ? y : my, right, bottom))
            yield return piece;
    }

    private static IEnumerable<Vector3[]> Triangulate(List<Vector3> polygon)
    {
        for (int i = 1; i + 1 < polygon.Count; i++)
        {
            var a = polygon[i] - polygon[0];
            var b = polygon[i + 1] - polygon[0];
            if ((double)a.Y * b.Z - (double)a.Z * b.Y > 1e-10)
                yield return new[] { polygon[0], polygon[i], polygon[i + 1] };
        }
    }

    private static double SampleCenter(int node, int cells)
    {
        if (node == 0) return 0;
        if (node == cells) return 1;
        return (node - 0.5) / (cells - 1);
    }

    private static double UV(Vector2[] uv, Vector3 p, bool horizontal)
    {
        double a = horizontal ? uv[0].X : uv[0].Y;
        double b = horizontal ? uv[1].X : uv[1].Y;
        double c = horizontal ? uv[2].X : uv[2].Y;
        return a + (b - a) * p.Y + (c - a) * p.Z;
    }

    private static List<Vector3> Cut(List<Vector3> input, Vector2[] uv, bool horizontal,
        double boundary, bool lower, bool inclusive)
    {
        return ClipPolygon(input, p => (lower ? 1 : -1) * (UV(uv, p, horizontal) - boundary), inclusive);
    }

    private static List<Vector3> ClipPolygon(List<Vector3> input, Func<Vector3, double> distance, bool inclusive)
    {
        if (input.Count == 0) return input;
        var result = new List<Vector3>();
        var previous = input[input.Count - 1];
        double old = distance(previous);
        foreach (var current in input)
        {
            double next = distance(current);
            bool inside = next > 0 || (inclusive && next == 0);
            bool wasInside = old > 0 || (inclusive && old == 0);
            if (inside != wasInside) result.Add(previous + (current - previous) * (float)(old / (old - next)));
            if (inside) result.Add(current);
            previous = current;
            old = next;
        }
        return result;
    }
}
