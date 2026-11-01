// Canonical convex solid: a finite XY polygon between two exact rational height planes.
// C# 7.3. Plane [a,b,c,d] means Z=(a*X+b*Y+d)/c in fixed-point local coordinates.
using System;

namespace Uohd.World
{
    public sealed class ShapePrism
    {
        public readonly int[][] Footprint;
        public readonly int[] Lower, Upper;
        internal readonly ShapePlane[] Planes;
        public readonly ShapePoint[] Vertices;

        public ShapePrism(int[][] footprint, int[] lower, int[] upper)
        {
            if (footprint == null || footprint.Length < 3 || footprint.Length > 8)
            { throw new FormatException("A prism needs three to eight footprint vertices."); }
            ValidatePlane(lower); ValidatePlane(upper);
            Lower = (int[])lower.Clone(); Upper = (int[])upper.Clone();
            Footprint = new int[footprint.Length][];
            for (int i = 0; i < footprint.Length; i++)
            {
                int[] p = footprint[i];
                if (p == null || p.Length != 2 || p[0] < -88 * ShapeGeometry.Unit || p[0] > 110 * ShapeGeometry.Unit
                    || p[1] < -88 * ShapeGeometry.Unit || p[1] > 110 * ShapeGeometry.Unit)
                { throw new FormatException("Invalid prism footprint vertex."); }
                Footprint[i] = (int[])p.Clone();
            }
            long area = 0;
            for (int i = 0; i < Footprint.Length; i++)
            { var p = Footprint[i]; var q = Footprint[(i + 1) % Footprint.Length]; area += (long)p[0] * q[1] - (long)p[1] * q[0]; }
            if (area == 0) { throw new FormatException("Degenerate prism footprint."); }
            if (area < 0) { Array.Reverse(Footprint); }
            Planes = new ShapePlane[Footprint.Length + 2];
            Planes[0] = new ShapePlane(-Upper[0], -Upper[1], Upper[2], Upper[3]);
            Planes[1] = new ShapePlane(Lower[0], Lower[1], -Lower[2], -(long)Lower[3]);
            Vertices = new ShapePoint[Footprint.Length * 2];
            for (int i = 0; i < Footprint.Length; i++)
            {
                var p = Footprint[i]; var q = Footprint[(i + 1) % Footprint.Length];
                int dx = q[0] - p[0], dy = q[1] - p[1], gcd = Gcd(Math.Abs(dx), Math.Abs(dy));
                if (gcd == 0) { throw new FormatException("Duplicate prism vertex."); }
                int nx = dy / gcd, ny = -dx / gcd;
                var plane = new ShapePlane(nx, ny, 0, (long)nx * p[0] + (long)ny * p[1]);
                for (int j = 0; j < Footprint.Length; j++)
                { if ((long)nx * Footprint[j][0] + (long)ny * Footprint[j][1] > plane.D) { throw new FormatException("Prism footprint must be convex."); } }
                Planes[i + 2] = plane;
                long lo = Numerator(Lower, p[0], p[1]), hi = Numerator(Upper, p[0], p[1]);
                if (lo * Upper[2] > hi * Lower[2]) { throw new FormatException("Prism lower plane crosses its upper plane."); }
                int bottom = Floor(lo, Lower[2]), top = -Floor(-hi, Upper[2]);
                if (bottom < -512 * ShapeGeometry.Unit || top > 512 * ShapeGeometry.Unit)
                { throw new FormatException("Prism height is out of bounds."); }
                Vertices[i] = new ShapePoint(p[0], p[1], bottom);
                Vertices[i + Footprint.Length] = new ShapePoint(p[0], p[1], top);
            }
        }

        private static void ValidatePlane(int[] p)
        {
            if (p == null || p.Length != 4 || p[2] < 1 || p[2] > 4096 || Math.Abs((long)p[0]) > 65536 || Math.Abs((long)p[1]) > 65536)
            { throw new FormatException("Invalid rational height plane."); }
        }
        private static int Gcd(int a, int b) { while (b != 0) { int r = a % b; a = b; b = r; } return a; }
        private static long Numerator(int[] p, int x, int y) { return (long)p[0] * x + (long)p[1] * y + p[3]; }
        internal static int Floor(long a, int b) { return (int)ShapeGeometry.FloorDiv(a, b); }
        // Occupied columns round outwards. In particular a support point must not
        // put a resting body's feet a fraction below its exact collision plane.
        public int TopAt(int x, int y) { return -Floor(-Numerator(Upper, x, y), Upper[2]); }
        public int BottomAt(int x, int y) { return Floor(Numerator(Lower, x, y), Lower[2]); }
        public bool ContainsXY(int x, int y)
        {
            for (int i = 2; i < Planes.Length; i++)
            { var p = Planes[i]; if ((long)p.X * x + (long)p.Y * y > p.D) { return false; } }
            return true;
        }
    }
}
