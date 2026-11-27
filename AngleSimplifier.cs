using System;
using System.Collections.Generic;
using Clipper2Lib;

internal static class AngleSimplifier
{
    public static Path64 Simplify(Path64 path, double maxDistance, double maxDegrees)
    {
        if (path.Count <= 3 || maxDistance <= 0 || maxDegrees <= 0) return path;

        var remaining = new LinkedList<int>();
        for (int i = 0; i < path.Count; i++) remaining.AddLast(i);
        double minimumCosine = Math.Cos(maxDegrees * Math.PI / 180);
        double limitSquared = maxDistance * maxDistance;
        bool changed;
        do
        {
            changed = false;
            for (var node = remaining.First; node != null && remaining.Count > 3;)
            {
                var next = node.Next;
                int before = (node.Previous ?? remaining.Last).Value;
                int after = (next ?? remaining.First).Value;
                if (CanRemove(path, before, node.Value, after, minimumCosine, limitSquared))
                {
                    remaining.Remove(node);
                    changed = true;
                }
                node = next;
            }
        } while (changed);

        var result = new Path64(remaining.Count);
        foreach (int i in remaining) result.Add(path[i]);
        return result;
    }

    private static bool CanRemove(Path64 path, int before, int at, int after,
        double minimumCosine, double limitSquared)
    {
        var a = path[before];
        var b = path[at];
        var c = path[after];
        double ux = b.X - a.X, uy = b.Y - a.Y;
        double vx = c.X - b.X, vy = c.Y - b.Y;
        double length = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy));
        if (length == 0 || ux * vx + uy * vy < minimumCosine * length) return false;

        // Check the entire original arc so successive removals cannot grow the error.
        double dx = c.X - a.X, dy = c.Y - a.Y;
        double lengthSquared = dx * dx + dy * dy;
        for (int i = (before + 1) % path.Count; i != after; i = (i + 1) % path.Count)
        {
            double x = path[i].X - a.X, y = path[i].Y - a.Y;
            double t = Math.Max(0, Math.Min(1, (x * dx + y * dy) / lengthSquared));
            double ex = x - t * dx, ey = y - t * dy;
            if (ex * ex + ey * ey > limitSquared) return false;
        }
        return true;
    }
}
