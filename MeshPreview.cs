using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SlimDX;

internal static class MeshPreview
{
    public static Bitmap Render(string path, IEnumerable<Vector2[]> triangles)
    {
        using (var texture = new Bitmap(path))
        {
            double scale = Math.Min(1, 1024.0 / Math.Max(texture.Width, texture.Height));
            int width = Math.Max(1, (int)Math.Round(texture.Width * scale));
            int height = Math.Max(1, (int)Math.Round(texture.Height * scale));
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                using (var overlay = new GraphicsPath(FillMode.Winding))
                using (var fill = new SolidBrush(Color.FromArgb(125, 0, 190, 160)))
                {
                    graphics.Clear(Color.FromArgb(45, 47, 52));
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    using (var attributes = new ImageAttributes())
                    {
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        graphics.DrawImage(texture, new Rectangle(0, 0, width, height),
                            0, 0, texture.Width, texture.Height, GraphicsUnit.Pixel, attributes);
                    }
                    foreach (var triangle in triangles)
                        AddTiles(overlay, triangle, width, height);
                    if (overlay.PointCount != 0)
                    {
                        graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        graphics.FillPath(fill, overlay);
                    }
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
    }

    private static void AddTiles(GraphicsPath overlay, Vector2[] triangle, int width, int height)
    {
        var a = triangle[0];
        var b = triangle[1];
        var c = triangle[2];
        double area = (double)(b.X - a.X) * (c.Y - a.Y) - (double)(b.Y - a.Y) * (c.X - a.X);
        if (area == 0) return;
        // Equal winding combines overlapping UV islands without darkening or canceling them.
        if (area < 0)
        {
            var swap = b;
            b = c;
            c = swap;
        }

        int left = (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)));
        int right = (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)));
        int top = (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)));
        int bottom = (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)));
        var points = new PointF[3];
        for (int y = top; y < bottom; y++)
        for (int x = left; x < right; x++)
        {
            points[0] = new PointF((a.X - x) * width, (a.Y - y) * height);
            points[1] = new PointF((b.X - x) * width, (b.Y - y) * height);
            points[2] = new PointF((c.X - x) * width, (c.Y - y) * height);
            overlay.AddPolygon(points);
        }
    }
}
