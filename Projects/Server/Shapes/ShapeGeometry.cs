// Canonical shared local geometry. C# 7.3, no external dependencies.
// Coordinates: unsigned fine X/Y and UO Z, each multiplied by Unit. Never world tiles.
using System;
using System.Collections.Generic;

namespace Uohd.World
{
    // Optional receiver-art calibration. Both boxes are fixed-point local XYZ;
    // this maps legacy art ray coordinates into one coherent physical model.
    public sealed class ShapeArtCalibration
    {
        private readonly int[] Source, Target;
        public ShapePoint ArtProxyMin { get { return new ShapePoint(Source[0],Source[1],Source[2]); } }
        public ShapePoint ArtProxyMax { get { return new ShapePoint(Source[3],Source[4],Source[5]); } }
        public ShapePoint ModelMin { get { return new ShapePoint(Target[0],Target[1],Target[2]); } }
        public ShapePoint ModelMax { get { return new ShapePoint(Target[3],Target[4],Target[5]); } }
        public ShapeArtCalibration(int[] source,int[] target)
        {
            if(source==null||target==null||source.Length!=6||target.Length!=6) { throw new FormatException("Art calibration needs two six-coordinate boxes."); }
            Source=(int[])source.Clone();Target=(int[])target.Clone();
            for(int i=0;i<3;i++)
            {
                int bound=(i==2?512:110)*ShapeGeometry.Unit;
                if(Source[i]<-bound||Source[i+3]>bound||Target[i]<-bound||Target[i+3]>bound||Source[i]>=Source[i+3]||Target[i]>=Target[i+3])
                { throw new FormatException("Invalid art calibration bounds."); }
                long a=Source[i+3]-Source[i],b=Target[i+3]-Target[i];
                if(a>4*b||b>4*a) { throw new FormatException("Art calibration scale must stay between one quarter and four."); }
            }
        }
        public bool TryToModel(ShapePoint proxy,out ShapePoint physical)
        { return Transform(proxy,Source,Target,out physical); }
        public bool TryToArtProxy(ShapePoint physical,out ShapePoint proxy)
        { return Transform(physical,Target,Source,out proxy); }
        private static bool Transform(ShapePoint p,int[] source,int[] target,out ShapePoint result)
        {
            result=new ShapePoint();
            long x=Map(p.X,0,source,target),y=Map(p.Y,1,source,target),z=Map(p.Z,2,source,target);
            if(x<int.MinValue||x>int.MaxValue||y<int.MinValue||y>int.MaxValue||z<int.MinValue||z>int.MaxValue) { return false; }
            result=new ShapePoint((int)x,(int)y,(int)z);return true;
        }
        private static long Map(int p,int axis,int[] source,int[] target)
        { return target[axis]+ShapeGeometry.FloorDiv(((long)p-source[axis])*(target[axis+3]-target[axis]),source[axis+3]-source[axis]); }
        internal double Inverse(int p,int axis)
        { return Source[axis]+(p-(double)Target[axis])*(Source[axis+3]-Source[axis])/(Target[axis+3]-Target[axis]); }
    }

    public enum ShapeQuery { Collision, Receiver, Optical }
    public enum ShapeIntervalKind { None, Solid, Opening, LowWall, SeeThrough }

    public struct ShapePoint
    {
        public int X, Y, Z;
        public ShapePoint(int x, int y, int z) { X = x; Y = y; Z = z; }
    }

    public struct ShapeTransmission
    {
        public int Red, Green, Blue;
        public ShapeTransmission(int red, int green, int blue) { Red = red; Green = green; Blue = blue; }
        public bool Clear { get { return Red == 255 && Green == 255 && Blue == 255; } }
        public bool Dark { get { return Red == 0 && Green == 0 && Blue == 0; } }
        public ShapeTransmission Multiply(ShapeTransmission b)
        { return new ShapeTransmission(Red * b.Red / 255, Green * b.Green / 255, Blue * b.Blue / 255); }
    }

    public sealed class ShapeMaterial
    {
        public readonly string Name;
        public readonly bool Collides, Receives;
        public readonly int Backlight; // receiver coefficient, 0..255; independent of optical transport
        public readonly ShapeTransmission Transmission;
        public ShapeMaterial(string name, bool collides, bool receives, ShapeTransmission transmission, int backlight = 0)
        { Name = name; Collides = collides; Receives = receives; Transmission = transmission; Backlight = backlight; }
    }

    public struct ShapeRayHit
    {
        public ShapePoint Position;
        public int NormalX, NormalY, NormalZ;
        public int PartId, SurfaceId, MaterialIndex, Fraction;
    }

    public struct ShapeColumnSpan
    {
        public int Bottom, Top, PartId, MaterialIndex; // fixed-point local heights
        public ShapeIntervalKind Kind;
        public bool Passable, Support;
    }

    // Bounds are integral fine XY / UO Z. A single equal pair denotes a two-sided sheet.
    // Masks are optional tile-local fine cells. Slopes retain their analytic top plane.
    public sealed class ShapePart
    {
        public readonly int Id, MaterialIndex, X0, Y0, Z0, X1, Y1, Z1;
        public readonly int OpticalGroup; // 0: independent part; positive: one material solid split into convex pieces
        public readonly ShapeIntervalKind Kind;
        public readonly bool Support, Passable;
        public readonly string Role;
        public readonly uint[] Cells;
        public readonly int[] TopPlane;
        public readonly ShapePrism Prism;
        public readonly int[][] Polygon; // integral fine XY/UO Z vertices; a finite convex two-sided sheet
        public readonly bool IsSheet;
        public readonly bool HalfOpenEdges;
        public readonly int PolygonScale; // power-of-two vertex units per fine XY / UO Z
        internal readonly ShapePlane[] PolygonPlanes;
        internal readonly ShapeRect[] Rectangles;
        public ShapePart(int id, int material, int[] bounds, ShapeIntervalKind kind, bool support,
            bool passable, string role, uint[] cells = null, int[] topPlane = null, int[][] polygon = null, int polygonScale = 1, bool halfOpenEdges = false, ShapePrism prism = null, int opticalGroup = 0)
        {
            if (bounds == null || bounds.Length != 6) { throw new FormatException("Geometry bounds need six integers."); }
            Id = id; MaterialIndex = material;
            X0 = bounds[0]; Y0 = bounds[1]; Z0 = bounds[2]; X1 = bounds[3]; Y1 = bounds[4]; Z1 = bounds[5];
            Kind = kind; Support = support; Passable = passable; Role = role ?? "body";
            Prism = prism;
            if (opticalGroup < 0 || opticalGroup > 4095 || opticalGroup != 0 && prism == null)
            { throw new FormatException("Optical unions require convex solids and a bounded group ID."); }
            OpticalGroup = opticalGroup;
            Cells = cells == null ? null : (uint[])cells.Clone();
            TopPlane = topPlane == null ? null : (int[])topPlane.Clone();
            if (Id < 1 || Id > 4095 || X0 < (polygon==null&&prism==null?-22:-88) || Y0 < (polygon==null&&prism==null?-22:-88) || X1 > (polygon==null&&prism==null?44:110) || Y1 > (polygon==null&&prism==null?44:110) || Z0 < -512 || Z1 > 512
                || X0 > X1 || Y0 > Y1 || Z0 > Z1 || (X0 == X1 ? 1 : 0) + (Y0 == Y1 ? 1 : 0) + (Z0 == Z1 ? 1 : 0) > 1)
            { throw new FormatException("Invalid geometry bounds or part ID."); }
            if (Support && (X0 == X1 || Y0 == Y1)) { throw new FormatException("Vertical sheets cannot support bodies."); }
            if (Cells != null && (Cells.Length != 22 || X0 < 0 || Y0 < 0 || X1 > 22 || Y1 > 22 || X0 == X1 || Y0 == Y1))
            { throw new FormatException("Masked geometry must have a nonempty tile-local footprint."); }
            if (Cells != null) { foreach (uint row in Cells) { if ((row & ~0x3FFFFFu) != 0) { throw new FormatException("Geometry mask exceeds 22 cells."); } } }
            if (TopPlane != null)
            {
                if (TopPlane.Length != 3 || X0 == X1 || Y0 == Y1 || Z0 == Z1) { throw new FormatException("Invalid top plane."); }
                foreach (int z in TopPlane) { if (z < -512 || z > 512) { throw new FormatException("Top plane exceeds height limits."); } }
                foreach (int x in new[] { X0, X1 }) { foreach (int y in new[] { Y0, Y1 })
                { long n = (long)TopPlane[0] * 22 + (long)(TopPlane[1] - TopPlane[0]) * x + (long)(TopPlane[2] - TopPlane[0]) * y;
                    if (n <= (long)Z0 * 22 || n > (long)Z1 * 22) { throw new FormatException("Top plane outside part bounds."); } } }
            }
            if(polygonScale<1||polygonScale>1024||(polygonScale&(polygonScale-1))!=0||polygon==null&&polygonScale!=1)
            { throw new FormatException("Polygon scale must be a power of two through 1024."); }
            if(halfOpenEdges&&polygon==null) { throw new FormatException("Half-open edges require a polygon sheet."); }
            HalfOpenEdges=halfOpenEdges;PolygonScale=polygonScale;
            IsSheet = prism == null && (polygon != null || X0 == X1 || Y0 == Y1 || Z0 == Z1);
            if (prism != null)
            {
                if (Cells != null || TopPlane != null || polygon != null || halfOpenEdges)
                { throw new FormatException("A prism cannot also be a mask, legacy slope or sheet."); }
                foreach (var v in prism.Vertices)
                { if (v.X < X0*ShapeGeometry.Unit || v.X > X1*ShapeGeometry.Unit || v.Y < Y0*ShapeGeometry.Unit || v.Y > Y1*ShapeGeometry.Unit || v.Z < Z0*ShapeGeometry.Unit || v.Z > Z1*ShapeGeometry.Unit) { throw new FormatException("Prism outside part bounds."); } }
            }
            if (polygon != null)
            {
                if (Cells != null || TopPlane != null || Support || polygon.Length < 3 || polygon.Length > 8)
                { throw new FormatException("Polygon sheets need 3..8 vertices, no mask/top plane, and no support policy."); }
                Polygon = new int[polygon.Length][];
                for (int i=0;i<polygon.Length;i++)
                {
                    var v=polygon[i];
                    if(v==null || v.Length!=3 || v[0]<X0*polygonScale || v[0]>X1*polygonScale || v[1]<Y0*polygonScale || v[1]>Y1*polygonScale || v[2]<Z0*polygonScale || v[2]>Z1*polygonScale)
                    { throw new FormatException("Polygon vertex outside bounds."); }
                    Polygon[i]=(int[])v.Clone();
                    for(int j=0;j<i;j++) { if(v[0]==Polygon[j][0]&&v[1]==Polygon[j][1]&&v[2]==Polygon[j][2]) { throw new FormatException("Repeated polygon vertex."); } }
                }
                PolygonPlanes=CompilePolygon();
            }
            Rectangles = CompileRectangles();
        }

        private ShapePlane[] CompilePolygon()
        {
            var a=Polygon[0];var b=Polygon[1];var c=Polygon[2];
            int[] normal=Cross(b[0]-a[0],b[1]-a[1],b[2]-a[2],c[0]-a[0],c[1]-a[1],c[2]-a[2]);
            long d=(long)normal[0]*a[0]+(long)normal[1]*a[1]+(long)normal[2]*a[2];
            var result=new ShapePlane[Polygon.Length+2];
            result[0]=new ShapePlane(normal[0],normal[1],normal[2],d);
            result[1]=new ShapePlane(-normal[0],-normal[1],-normal[2],-d);
            for(int i=0;i<Polygon.Length;i++)
            {
                var v=Polygon[i];var w=Polygon[(i+1)%Polygon.Length];
                if((long)normal[0]*v[0]+(long)normal[1]*v[1]+(long)normal[2]*v[2]!=d) { throw new FormatException("Polygon vertices must be coplanar."); }
                int[] n=Cross(w[0]-v[0],w[1]-v[1],w[2]-v[2],normal[0],normal[1],normal[2]);
                long limit=(long)n[0]*v[0]+(long)n[1]*v[1]+(long)n[2]*v[2];
                foreach(var point in Polygon)
                { if((long)n[0]*point[0]+(long)n[1]*point[1]+(long)n[2]*point[2]>limit) { throw new FormatException("Polygon must be convex with consistent winding."); } }
                result[i+2]=new ShapePlane(n[0],n[1],n[2],limit);
            }
            return result;
        }
        private static int[] Cross(int ax,int ay,int az,int bx,int by,int bz)
        {
            long x=(long)ay*bz-(long)az*by,y=(long)az*bx-(long)ax*bz,z=(long)ax*by-(long)ay*bx;
            long g=Gcd(Gcd(Math.Abs(x),Math.Abs(y)),Math.Abs(z));
            if(g==0) { throw new FormatException("Degenerate polygon edge or plane."); }
            x/=g;y/=g;z/=g;
            if(Math.Abs(x)>65536||Math.Abs(y)>65536||Math.Abs(z)>65536) { throw new FormatException("Polygon plane exceeds exact arithmetic limits."); }
            return new[] {(int)x,(int)y,(int)z};
        }
        private static long Gcd(long a,long b) { while(b!=0) { long r=a%b;a=b;b=r; }return a; }

        internal int TopAt(int x, int y)
        {
            if (Prism != null) { return Prism.TopAt(x,y); }
            if (TopPlane == null) { return Z1 * ShapeGeometry.Unit; }
            long n = (long)(TopPlane[1] - TopPlane[0]) * x + (long)(TopPlane[2] - TopPlane[0]) * y;
            return TopPlane[0] * ShapeGeometry.Unit + (int)ShapeGeometry.FloorDiv(n, 22);
        }

        internal bool ContainsXY(int x, int y)
        {
            if (x < X0 * ShapeGeometry.Unit || x >= X1 * ShapeGeometry.Unit || y < Y0 * ShapeGeometry.Unit || y >= Y1 * ShapeGeometry.Unit) { return false; }
            return Prism != null ? Prism.ContainsXY(x,y) : Cells == null || (Cells[y / ShapeGeometry.Unit] & (1u << (x / ShapeGeometry.Unit))) != 0;
        }

        private ShapeRect[] CompileRectangles()
        {
            if (Cells == null) { return new[] { new ShapeRect(X0, Y0, X1, Y1) }; }
            var list = new List<ShapeRect>();
            var used = new uint[22];
            for (int y = Y0; y < Y1; y++) { for (int x = X0; x < X1; x++)
            {
                if ((Cells[y] & ~used[y] & (1u << x)) == 0) { continue; }
                int xx = x + 1;
                while (xx < X1 && (Cells[y] & ~used[y] & (1u << xx)) != 0) { xx++; }
                uint bits = ((1u << (xx - x)) - 1) << x;
                int yy = y + 1;
                while (yy < Y1 && (Cells[yy] & ~used[yy] & bits) == bits) { yy++; }
                for (int row = y; row < yy; row++) { used[row] |= bits; }
                list.Add(new ShapeRect(x, y, xx, yy));
            } }
            return list.ToArray();
        }
    }

    internal struct ShapePlane
    {
        internal int X,Y,Z;internal long D;
        internal ShapePlane(int x,int y,int z,long d) { X=x;Y=y;Z=z;D=d; }
    }

    internal struct ShapeRect
    {
        public int X0, Y0, X1, Y1;
        public ShapeRect(int x0, int y0, int x1, int y1) { X0=x0; Y0=y0; X1=x1; Y1=y1; }
    }

    public sealed class ShapeGeometry
    {
        public const int Version = 4, Unit = 1024, FractionUnit = 1048576;
        public const int MaxParts = 256, MaxMaterials = 16, MaxRectangles = 8192;
        // Bounded LOCAL endpoints keep all rational clipping products within Int64.
        public const int MaxQueryCoordinate = 4096 * Unit;
        public readonly string Source, Confidence, Basis, Ascent;
        public ShapeArtCalibration ArtCalibration { get; private set; }
        private ShapePoint _physicalMin, _physicalMax;
        public ShapePoint ArtProxyMin { get { return HasArtCalibration?ArtCalibration.ArtProxyMin:_physicalMin; } }
        public ShapePoint ArtProxyMax { get { return HasArtCalibration?ArtCalibration.ArtProxyMax:_physicalMax; } }
        public bool HasArtCalibration { get { return ArtCalibration != null; } }
        public readonly ShapeMaterial[] Materials;
        public readonly ShapePart[] Parts;
        public readonly bool Detailed;
        public readonly int RoofPitch; // -1: not an authored roof; 0: flat; otherwise tiled rise in UO Z
        private readonly ShapePart[] _columnOrder;
        private readonly ShapePart[][] _opticalGroups;

        public ShapeGeometry(string source, string confidence, string basis, string ascent,
            ShapeMaterial[] materials, ShapePart[] parts, bool detailed = true, int roofPitch = -1, ShapeArtCalibration artCalibration = null)
        {
            Source = source; Confidence = confidence; Basis = basis; Ascent = ascent ?? "none"; ArtCalibration = artCalibration;
            if (roofPitch < -1 || roofPitch > 32) { throw new FormatException("Invalid roof pitch."); }
            RoofPitch = roofPitch;
            if (materials == null || materials.Length == 0 || materials.Length > MaxMaterials || parts == null || parts.Length > MaxParts)
            { throw new FormatException("Geometry complexity limit exceeded."); }
            Materials = (ShapeMaterial[])materials.Clone(); Parts = (ShapePart[])parts.Clone(); Detailed = detailed && confidence != "fallback";
            _physicalMin=new ShapePoint(int.MaxValue,int.MaxValue,int.MaxValue);_physicalMax=new ShapePoint(int.MinValue,int.MinValue,int.MinValue);
            var ids = new HashSet<int>(); int rectangles = 0;
            foreach (var m in Materials)
            {
                if (m == null || string.IsNullOrEmpty(m.Name) || m.Transmission.Red < 0 || m.Transmission.Red > 255 || m.Transmission.Green < 0
                    || m.Transmission.Green > 255 || m.Transmission.Blue < 0 || m.Transmission.Blue > 255 || m.Backlight < 0 || m.Backlight > 255) { throw new FormatException("Invalid geometry material."); }
            }
            foreach (var p in Parts)
            {
                if (p == null || !ids.Add(p.Id) || p.MaterialIndex < 0 || p.MaterialIndex >= Materials.Length) { throw new FormatException("Invalid geometry part/material reference."); }
                rectangles += p.Rectangles.Length;
                _physicalMin.X=Math.Min(_physicalMin.X,p.X0*Unit);_physicalMin.Y=Math.Min(_physicalMin.Y,p.Y0*Unit);_physicalMin.Z=Math.Min(_physicalMin.Z,p.Z0*Unit);
                _physicalMax.X=Math.Max(_physicalMax.X,p.X1*Unit);_physicalMax.Y=Math.Max(_physicalMax.Y,p.Y1*Unit);_physicalMax.Z=Math.Max(_physicalMax.Z,p.Z1*Unit);
            }
            if(Parts.Length==0) { _physicalMin=new ShapePoint();_physicalMax=new ShapePoint(); }
            if (rectangles > MaxRectangles) { throw new FormatException("Compiled geometry rectangle limit exceeded."); }
            var groups = new List<List<ShapePart>>();
            var named = new Dictionary<int,List<ShapePart>>();
            foreach (var p in Parts)
            {
                List<ShapePart> group;
                if (p.OpticalGroup == 0 || !named.TryGetValue(p.OpticalGroup,out group))
                {
                    group = new List<ShapePart>(); groups.Add(group);
                    if (p.OpticalGroup != 0) { named.Add(p.OpticalGroup,group); }
                }
                if (group.Count != 0 && group[0].MaterialIndex != p.MaterialIndex)
                { throw new FormatException("An optical union must have one material."); }
                group.Add(p);
            }
            _opticalGroups = new ShapePart[groups.Count][];
            for (int i=0;i<groups.Count;i++) { _opticalGroups[i]=groups[i].ToArray(); }
            _columnOrder=(ShapePart[])Parts.Clone();
            Array.Sort(_columnOrder,(a,b)=>a.Z0!=b.Z0?a.Z0.CompareTo(b.Z0):a.Id.CompareTo(b.Id));
        }

        internal static long FloorDiv(long a, long b) { long q = a / b; return a < 0 && a % b != 0 ? q - 1 : q; }
        private static void CheckPoint(ShapePoint p)
        {
            if (p.X < -MaxQueryCoordinate || p.X > MaxQueryCoordinate || p.Y < -MaxQueryCoordinate || p.Y > MaxQueryCoordinate
                || p.Z < -MaxQueryCoordinate || p.Z > MaxQueryCoordinate) { throw new ArgumentOutOfRangeException("p", "Ray endpoints must be bounded local geometry coordinates."); }
        }

        // Compare rational parameters exactly. Fractions only become fixed point at the API boundary.
        private struct Time
        {
            public long N, D;
            public Time(long n, long d) { if (d < 0) { n=-n; d=-d; } N=n; D=d; }
            public int Compare(Time b)
            {
                // Decimal is only used as an exact 96-bit INTEGER product for extreme sloped
                // rays; ordinary axis-aligned art rays stay on the fast Int64 path.
                if (Math.Abs(N) <= long.MaxValue / b.D && Math.Abs(b.N) <= long.MaxValue / D)
                { return (N * b.D).CompareTo(b.N * D); }
                return ((decimal)N * b.D).CompareTo((decimal)b.N * D);
            }
        }

        private static bool Clip(long start, long delta, long maximum, int nx, int ny, int nz,
            ref Time lo, ref Time hi, ref ShapePoint enter, ref ShapePoint exit)
        {
            if (delta == 0) { return start <= maximum; }
            var t = new Time(maximum - start, delta);
            if (delta < 0)
            { if (t.Compare(lo) > 0 || t.Compare(lo) == 0 && enter.X == 0 && enter.Y == 0 && enter.Z == 0) { lo=t; enter=new ShapePoint(nx,ny,nz); } }
            else if (t.Compare(hi) < 0 || t.Compare(hi) == 0 && exit.X == 0 && exit.Y == 0 && exit.Z == 0) { hi=t; exit=new ShapePoint(nx,ny,nz); }
            return lo.Compare(hi) <= 0;
        }

        private static bool Intersect(ShapePart p, ShapeRect r, ShapePoint a, ShapePoint b,
            int halfX, int halfY, int height, out Time lo, out Time hi, out ShapePoint normal, out ShapePoint exit)
        {
            if(p.Prism != null) { return IntersectPrism(p.Prism,a,b,halfX,halfY,height,out lo,out hi,out normal,out exit); }
            if(p.Polygon != null) { return IntersectPolygon(p,a,b,halfX,halfY,height,out lo,out hi,out normal,out exit); }
            lo = new Time(0,1); hi = new Time(1,1); normal = new ShapePoint(); exit = new ShapePoint();
            long dx = (long)b.X-a.X, dy=(long)b.Y-a.Y, dz=(long)b.Z-a.Z;
            if (halfX!=0 || halfY!=0 || height!=0)
            {
                // A resting body may move along or away from its contact plane. Only inward
                // motion at that plane is an impact, including contact with zero-thickness floors.
                if (a.X==(long)r.X0*Unit-halfX && dx<=0 || a.X==(long)r.X1*Unit+halfX && dx>=0
                    || a.Y==(long)r.Y0*Unit-halfY && dy<=0 || a.Y==(long)r.Y1*Unit+halfY && dy>=0
                    || a.Z==(long)p.Z0*Unit-height && dz<=0) { return false; }
                int sx0=p.TopPlane==null?0:p.TopPlane[1]-p.TopPlane[0],sy0=p.TopPlane==null?0:p.TopPlane[2]-p.TopPlane[0];
                long ceiling=(long)(p.TopPlane==null?p.Z1:p.TopPlane[0])*Unit*22+(long)Math.Abs(sx0)*halfX+(long)Math.Abs(sy0)*halfY;
                if (22L*a.Z-(long)sx0*a.X-(long)sy0*a.Y==ceiling && 22*dz-sx0*dx-sy0*dy>=0) { return false; }
            }
            // A coplanar ray does not cross a zero-thickness sheet.
            if (halfX == 0 && halfY == 0 && height == 0 && (p.X0 == p.X1 && dx == 0 || p.Y0 == p.Y1 && dy == 0 || p.Z0 == p.Z1 && dz == 0)) { return false; }
            if (!Clip(-a.X,-dx,-(long)r.X0*Unit+halfX,-1,0,0,ref lo,ref hi,ref normal,ref exit)
                || !Clip(a.X,dx,(long)r.X1*Unit+halfX,1,0,0,ref lo,ref hi,ref normal,ref exit)
                || !Clip(-a.Y,-dy,-(long)r.Y0*Unit+halfY,0,-1,0,ref lo,ref hi,ref normal,ref exit)
                || !Clip(a.Y,dy,(long)r.Y1*Unit+halfY,0,1,0,ref lo,ref hi,ref normal,ref exit)
                || !Clip(-a.Z,-dz,-(long)p.Z0*Unit+height,0,0,-1,ref lo,ref hi,ref normal,ref exit)) { return false; }
            int sx=p.TopPlane == null ? 0 : p.TopPlane[1]-p.TopPlane[0], sy=p.TopPlane == null ? 0 : p.TopPlane[2]-p.TopPlane[0];
            long top=(long)(p.TopPlane == null ? p.Z1 : p.TopPlane[0])*Unit*22;
            // Conservative box sweep against a slope: use its support function, not a stair approximation.
            top += (long)Math.Abs(sx)*halfX+(long)Math.Abs(sy)*halfY;
            return Clip(22L*a.Z-(long)sx*a.X-(long)sy*a.Y,22*dz-sx*dx-sy*dy,top,-sx,-sy,22,ref lo,ref hi,ref normal,ref exit);
        }

        private static bool IntersectPolygon(ShapePart p,ShapePoint a,ShapePoint b,int halfX,int halfY,int height,
            out Time lo,out Time hi,out ShapePoint normal,out ShapePoint exit)
        {
            lo=new Time(0,1);hi=new Time(1,1);normal=new ShapePoint();exit=new ShapePoint();
            long dx=(long)b.X-a.X,dy=(long)b.Y-a.Y,dz=(long)b.Z-a.Z;
            var plane=p.PolygonPlanes[0];
            // A coplanar point ray does not cross or receive the sheet's edge.
            if(halfX==0&&halfY==0&&height==0&&(long)plane.X*dx+(long)plane.Y*dy+(long)plane.Z*dz==0) { return false; }
            foreach(var face in p.PolygonPlanes)
            {
                long start=(long)face.X*a.X+(long)face.Y*a.Y+(long)face.Z*a.Z;
                long delta=(long)face.X*dx+(long)face.Y*dy+(long)face.Z*dz;
                long maximum=face.D*(Unit/p.PolygonScale)+(long)Math.Abs(face.X)*halfX+(long)Math.Abs(face.Y)*halfY+(face.Z<0?-(long)face.Z*height:0);
                if((halfX!=0||halfY!=0||height!=0)&&start==maximum&&delta>=0) { return false; }
                if(!Clip(start,delta,maximum,face.X,face.Y,face.Z,ref lo,ref hi,ref normal,ref exit)) { return false; }
            }
            return true;
        }

        private static bool IntersectPrism(ShapePrism prism, ShapePoint a, ShapePoint b, int halfX, int halfY, int height,
            out Time lo, out Time hi, out ShapePoint normal, out ShapePoint exit)
        {
            lo=new Time(0,1); hi=new Time(1,1); normal=new ShapePoint(); exit=new ShapePoint();
            long dx=(long)b.X-a.X, dy=(long)b.Y-a.Y, dz=(long)b.Z-a.Z;
            foreach (var face in prism.Planes)
            {
                long start=(long)face.X*a.X+(long)face.Y*a.Y+(long)face.Z*a.Z;
                long delta=(long)face.X*dx+(long)face.Y*dy+(long)face.Z*dz;
                long maximum=face.D+(long)Math.Abs(face.X)*halfX+(long)Math.Abs(face.Y)*halfY+(face.Z<0?-(long)face.Z*height:0);
                if ((halfX!=0||halfY!=0||height!=0) && start==maximum && delta>=0) { return false; }
                if (!Clip(start,delta,maximum,face.X,face.Y,face.Z,ref lo,ref hi,ref normal,ref exit)) { return false; }
            }
            return true;
        }

        private static int Advance(int start, int end, Time t)
        {
            long delta=(long)end-start;
            if(delta==0) { return start; }
            if(Math.Abs(t.N)<=long.MaxValue/Math.Abs(delta)) { return start+(int)FloorDiv(delta*t.N,t.D); }
            // Extreme valid local queries against finely clipped prism edges can
            // exceed Int64 at interpolation, although their final point is bounded.
            return start+(int)decimal.Floor((decimal)delta*t.N/t.D);
        }
        private static ShapePoint At(ShapePoint a, ShapePoint b, Time t)
        { return new ShapePoint(Advance(a.X,b.X,t),Advance(a.Y,b.Y,t),Advance(a.Z,b.Z,t)); }

        private static int Face(ShapePoint n)
        { return n.Z > 0 ? 5 : n.Z < 0 ? 4 : n.Y > 0 ? 3 : n.Y < 0 ? 2 : n.X > 0 ? 1 : 0; }

        private static int Surface(ShapePart part, ShapePoint normal)
        {
            if (part.Prism != null)
            {
                for(int i=0;i<part.Prism.Planes.Length;i++)
                { var p=part.Prism.Planes[i]; if(p.X==normal.X&&p.Y==normal.Y&&p.Z==normal.Z) { return 65536+part.Id*16+i; } }
            }
            return part.Id*8+Face(normal);
        }

        public bool TrySurface(ShapePoint from, ShapePoint to, out ShapeRayHit hit)
        { return Trace(from,to,ShapeQuery.Receiver,out hit); }

        public bool Trace(ShapePoint from, ShapePoint to, ShapeQuery purpose, out ShapeRayHit hit)
        { return TraceCore(from,to,purpose,0,0,0,out hit); }

        private bool TraceCore(ShapePoint from, ShapePoint to, ShapeQuery purpose, int halfX, int halfY, int height, out ShapeRayHit hit)
        {
            CheckPoint(from); CheckPoint(to); hit=new ShapeRayHit(); bool found=false; var nearest=new Time(1,1);
            foreach (var p in Parts)
            {
                var m=Materials[p.MaterialIndex];
                if (purpose==ShapeQuery.Collision ? !m.Collides : purpose==ShapeQuery.Receiver ? !m.Receives : m.Transmission.Clear) { continue; }
                foreach (var r in p.Rectangles)
                {
                    Time lo, hi; ShapePoint normal, exit;
                    if (!Intersect(p,r,from,to,halfX,halfY,height,out lo,out hi,out normal,out exit)) { continue; }
                    // Non-sheet tangencies do not cross occupied space. Sweep contact is retained.
                    bool sheet=p.IsSheet;
                    if (!sheet && lo.Compare(hi)==0 && purpose!=ShapeQuery.Collision) { continue; }
                    if (normal.X==0 && normal.Y==0 && normal.Z==0)
                    { if (purpose==ShapeQuery.Collision) { normal=exit; } else { lo=hi; normal=exit; } }
                    if (normal.X==0 && normal.Y==0 && normal.Z==0 || lo.Compare(nearest)>0) { continue; }
                    // A ray leaving its receiver at t=0 must not self-shadow.
                    if (purpose==ShapeQuery.Optical && hi.N==0) { continue; }
                    if (found && lo.Compare(nearest)==0 && p.Id>=hit.PartId) { continue; }
                    found=true; nearest=lo;
                    hit=new ShapeRayHit { Position=At(from,to,lo),NormalX=normal.X,NormalY=normal.Y,NormalZ=normal.Z,
                        PartId=p.Id,SurfaceId=Surface(p,normal),MaterialIndex=p.MaterialIndex,Fraction=(int)(lo.N*FractionUnit/lo.D) };
                }
            }
            return found;
        }

        public ShapeTransmission Transmission(ShapePoint from, ShapePoint to)
        {
            CheckPoint(from); CheckPoint(to); var result=new ShapeTransmission(255,255,255);
            foreach (var group in _opticalGroups)
            {
                var m=Materials[group[0].MaterialIndex]; if (m.Transmission.Clear) { continue; }
                // A masked part may compile to many rectangles. Merge touching intersection
                // intervals before attenuation, while retaining disjoint material crossings.
                bool previous=false;var cursor=new Time(0,1);
                while(true)
                {
                    bool found=false;var first=new Time(1,1);var end=new Time(0,1);
                foreach (var p in group) foreach (var r in p.Rectangles)
                {
                    Time lo,hi; ShapePoint enter,exit;
                    if (!Intersect(p,r,from,to,0,0,0,out lo,out hi,out enter,out exit) || hi.N==0 || lo.Compare(new Time(1,1))>=0) { continue; }
                    bool sheet=p.IsSheet;
                    if (!sheet && lo.Compare(hi)==0) { continue; }
                    if(p.HalfOpenEdges && !OwnsPolygonBoundary(p,from,to,lo)) { continue; }
                    if(p.Polygon!=null && OnPolygonEdge(p,from,to,lo) && EarlierSharedEdge(p,from,to,lo)) { continue; }
                    if(m.Transmission.Dark) { return m.Transmission; }
                    if(previous && hi.Compare(cursor)<=0) { continue; }
                    if(!found || lo.Compare(first)<0) { found=true;first=lo;end=hi; }
                }
                    if(!found) { break; }
                    bool extended;
                    do
                    {
                        extended=false;
                        foreach(var p in group) foreach(var r in p.Rectangles)
                        {
                            Time lo,hi;ShapePoint enter,exit;
                            if(Intersect(p,r,from,to,0,0,0,out lo,out hi,out enter,out exit) && lo.Compare(end)<=0 && hi.Compare(end)>0)
                            { end=hi;extended=true; }
                        }
                    } while(extended);
                    result=result.Multiply(m.Transmission);
                    if(result.Dark) { return result; }
                    previous=true;cursor=end;
                    if(group.Length==1 && group[0].Rectangles.Length==1) { break; }
                }
            }
            return result;
        }

        private static bool OwnsPolygonBoundary(ShapePart p,ShapePoint a,ShapePoint b,Time time)
        {
            var plane=p.PolygonPlanes[0];
            // Use one fixed projection for tessellated sheet edge ownership.
            // This retains a common winding across the visible bent canvas and
            // roof families; first-nonzero/dominant-axis rules flip at folds.
            long facing=2L*plane.X+2L*plane.Y+plane.Z;
            int axis=plane.X!=0?plane.X:plane.Y!=0?plane.Y:plane.Z;
            int sign=(facing!=0?facing:axis)>0?1:-1;
            for(int i=0;i<p.Polygon.Length;i++)
            {
                var edge=p.PolygonPlanes[i+2];long start=(long)edge.X*a.X+(long)edge.Y*a.Y+(long)edge.Z*a.Z;
                long delta=(long)edge.X*(b.X-a.X)+(long)edge.Y*(b.Y-a.Y)+(long)edge.Z*(b.Z-a.Z),maximum=edge.D*(Unit/p.PolygonScale);
                if(!(delta==0?start==maximum:new Time(maximum-start,delta).Compare(time)==0)) { continue; }
                var v=p.Polygon[i];var w=p.Polygon[(i+1)%p.Polygon.Length];int dx=(w[0]-v[0])*sign,dy=(w[1]-v[1])*sign,dz=(w[2]-v[2])*sign;
                if((dx!=0?dx:dy!=0?dy:dz)<0) { return false; }
            }
            return true;
        }

        private static bool OnPolygonEdge(ShapePart p,ShapePoint a,ShapePoint b,Time time)
        {
            for(int i=2;i<p.PolygonPlanes.Length;i++)
            {
                var edge=p.PolygonPlanes[i];
                long start=(long)edge.X*a.X+(long)edge.Y*a.Y+(long)edge.Z*a.Z;
                long delta=(long)edge.X*(b.X-a.X)+(long)edge.Y*(b.Y-a.Y)+(long)edge.Z*(b.Z-a.Z);
                long maximum=edge.D*(Unit/p.PolygonScale);
                if(delta==0?start==maximum:new Time(maximum-start,delta).Compare(time)==0) { return true; }
            }
            return false;
        }
        private bool EarlierSharedEdge(ShapePart part,ShapePoint a,ShapePoint b,Time time)
        {
            foreach(var earlier in Parts)
            {
                if(ReferenceEquals(earlier,part)) { break; }
                if(earlier.Polygon==null||earlier.MaterialIndex!=part.MaterialIndex) { continue; }
                Time lo,hi;ShapePoint enter,exit;
                if(IntersectPolygon(earlier,a,b,0,0,0,out lo,out hi,out enter,out exit)&&lo.Compare(time)==0&&OnPolygonEdge(earlier,a,b,time)&&(!earlier.HalfOpenEdges||OwnsPolygonBoundary(earlier,a,b,time))) { return true; }
            }
            return false;
        }

        // Inverse of x=w/2+X-Y, y=h-22+X+Y-22-4Z. Sample pixel centres.
        // Move along (2,2,1), the isometric view nullspace, from camera to far side.
        public bool TryArtSurface(int artWidth, int artHeight, int pixelX, int pixelY, out ShapeRayHit hit)
        {
            hit=new ShapeRayHit();
            if (artWidth<=0 || artHeight<=0 || artWidth>4096 || artHeight>4096 || pixelX<0 || pixelX>=artWidth || pixelY<0 || pixelY>=artHeight) { return false; }
            if(HasArtCalibration)
            {
                ShapePoint from,to;
                return TryArtRay(artWidth,artHeight,pixelX+.5,pixelY+.5,out from,out to)&&TrySurface(from,to,out hit);
            }
            int screenX=(pixelX*2+1-artWidth)*Unit/2;
            int x=11*Unit+screenX/2, y=11*Unit-screenX/2, z=((artHeight-22)*2-pixelY*2-1)*Unit/8;
            const int extent=1024*Unit;
            return TrySurface(new ShapePoint(x+2*extent,y+2*extent,z+extent),new ShapePoint(x-2*extent,y-2*extent,z-extent),out hit);
        }

        // Pixel-edge coordinates: pixel(x,y) centre is(x+.5,y+.5). Rays are
        // finite physical local XYZ; they do not establish alpha or occupancy.
        public bool TryArtRay(int width,int height,double pixelX,double pixelY,out ShapePoint from,out ShapePoint to)
        {
            from=new ShapePoint();to=new ShapePoint();
            if(width<=0||height<=0||width>4096||height>4096||double.IsNaN(pixelX)||double.IsNaN(pixelY)||double.IsInfinity(pixelX)||double.IsInfinity(pixelY)||pixelX<0||pixelY<0||pixelX>=width||pixelY>=height) { return false; }
            int sx=(int)Math.Floor((pixelX-width/2.0)*Unit);
            int x=11*Unit+(int)FloorDiv(sx,2),y=11*Unit-(int)FloorDiv(sx,2),z=(int)Math.Floor((height-22-pixelY)*Unit/4);
            const int extent=1024*Unit;
            from=new ShapePoint(x+2*extent,y+2*extent,z+extent);to=new ShapePoint(x-2*extent,y-2*extent,z-extent);
            if(!HasArtCalibration) { return true; }
            ShapePoint modelFrom,modelTo;
            if(!ArtCalibration.TryToModel(from,out modelFrom)||!ArtCalibration.TryToModel(to,out modelTo)) { from=new ShapePoint();to=new ShapePoint();return false; }
            from=modelFrom;to=modelTo;
            // Preserve the exact same transformed segment as the public proxy
            // view path whenever it already fits the bounded query contract.
            if(from.X>=-MaxQueryCoordinate&&from.X<=MaxQueryCoordinate&&from.Y>=-MaxQueryCoordinate&&from.Y<=MaxQueryCoordinate&&from.Z>=-MaxQueryCoordinate&&from.Z<=MaxQueryCoordinate
                &&to.X>=-MaxQueryCoordinate&&to.X<=MaxQueryCoordinate&&to.Y>=-MaxQueryCoordinate&&to.Y<=MaxQueryCoordinate&&to.Z>=-MaxQueryCoordinate&&to.Z<=MaxQueryCoordinate) { return true; }
            // Affine scales can put synthetic camera endpoints outside the bounded
            // public query range. Clip once to a cube enclosing every legal part.
            var lo=new Time(0,1);var hi=new Time(1,1);var enter=new ShapePoint();var exit=new ShapePoint();
            long dx=(long)to.X-from.X,dy=(long)to.Y-from.Y,dz=(long)to.Z-from.Z;
            if(!Clip(-from.X,-dx,extent,-1,0,0,ref lo,ref hi,ref enter,ref exit)||!Clip(from.X,dx,extent,1,0,0,ref lo,ref hi,ref enter,ref exit)
                ||!Clip(-from.Y,-dy,extent,0,-1,0,ref lo,ref hi,ref enter,ref exit)||!Clip(from.Y,dy,extent,0,1,0,ref lo,ref hi,ref enter,ref exit)
                ||!Clip(-from.Z,-dz,extent,0,0,-1,ref lo,ref hi,ref enter,ref exit)||!Clip(from.Z,dz,extent,0,0,1,ref lo,ref hi,ref enter,ref exit))
            { from=new ShapePoint();to=new ShapePoint();return false; }
            var a=from;var b=to;from=At(a,b,lo);to=At(a,b,hi);return true;
        }

        // Inverse calibration then original isometric projection. Coordinates are
        // pixel edges; floor selects an alpha cell. No occupancy/alpha assertion.
        public bool TryProjectArtPoint(int width,int height,ShapePoint local,out double pixelX,out double pixelY)
        {
            pixelX=0;pixelY=0;
            if(width<=0||height<=0||width>4096||height>4096) { return false; }
            double x=local.X,y=local.Y,z=local.Z;
            if(HasArtCalibration) { x=ArtCalibration.Inverse(local.X,0);y=ArtCalibration.Inverse(local.Y,1);z=ArtCalibration.Inverse(local.Z,2); }
            double px=width/2.0+(x-y)/Unit,py=height-44+(x+y-4*z)/Unit;
            if(px<0||py<0||px>=width||py>=height) { return false; }
            pixelX=px;pixelY=py;return true;
        }

        public bool SweepBox(ShapePoint from, ShapePoint to, int halfWidth, int halfDepth, int height, out ShapeRayHit hit)
        {
            if (halfWidth<0 || halfDepth<0 || height<0 || halfWidth>22*Unit || halfDepth>22*Unit || height>512*Unit) { throw new ArgumentOutOfRangeException("height"); }
            return TraceCore(from,to,ShapeQuery.Collision,halfWidth,halfDepth,height,out hit);
        }

        public void AppendColumn(int cellX, int cellY, IList<ShapeColumnSpan> output)
        {
            if (output==null) { throw new ArgumentNullException("output"); }
            if(cellX < -88 || cellX >= 110 || cellY < -88 || cellY >= 110) { return; }
            int x=cellX*Unit+Unit/2,y=cellY*Unit+Unit/2;
            foreach (var p in _columnOrder)
            {
                if (p.Polygon!=null || p.Kind==ShapeIntervalKind.None || !p.ContainsXY(x,y)) { continue; }
                output.Add(new ShapeColumnSpan { Bottom=p.Prism==null?p.Z0*Unit:p.Prism.BottomAt(x,y),Top=p.TopAt(x,y),PartId=p.Id,MaterialIndex=p.MaterialIndex,Kind=p.Kind,Passable=p.Passable,Support=p.Support });
            }
        }

        public bool TrySupport(int x, int y, int feetZ, int stepUp, int drop, int bodyHeight, int radius, out ShapeRayHit hit)
        {
            CheckPoint(new ShapePoint(x,y,feetZ)); hit=new ShapeRayHit(); bool found=false; int best=int.MinValue;
            if (stepUp<0 || drop<0 || bodyHeight<0 || radius<0 || stepUp>512*Unit || drop>512*Unit || bodyHeight>512*Unit || radius>22*Unit) { throw new ArgumentOutOfRangeException("radius"); }
            foreach (var p in Parts)
            {
                if (p.Polygon!=null || !p.Support || !p.ContainsXY(x,y)) { continue; }
                int z=p.TopAt(x,y);
                if (z<feetZ-drop || z>feetZ+stepUp || z<best || z==best && found && p.Id>=hit.PartId) { continue; }
                bool blocked=false;
                foreach (var other in Parts)
                {
                    if (!Materials[other.MaterialIndex].Collides || other.Z0*Unit>=z+bodyHeight) { continue; }
                    foreach (var r in other.Rectangles)
                    {
                        int cx=Math.Max(r.X0*Unit,Math.Min(r.X1*Unit,x)),cy=Math.Max(r.Y0*Unit,Math.Min(r.Y1*Unit,y));
                        if ((long)(x-cx)*(x-cx)+(long)(y-cy)*(y-cy)>(long)radius*radius) { continue; }
                        // Tangent to a vertical wall is allowed; penetration is not.
                        if (radius==0 && !other.ContainsXY(x,y)) { continue; }
                        if (other.TopAt(cx,cy)>z && (other.Prism==null?other.Z0*Unit:other.Prism.BottomAt(cx,cy))<z+bodyHeight) { blocked=true; break; }
                    }
                    if (blocked) { break; }
                }
                if (blocked) { continue; }
                int nx=p.Prism!=null?-p.Prism.Upper[0]:p.TopPlane==null?0:p.TopPlane[0]-p.TopPlane[1],ny=p.Prism!=null?-p.Prism.Upper[1]:p.TopPlane==null?0:p.TopPlane[0]-p.TopPlane[2];
                best=z;found=true;
                int nz=p.Prism==null?22:p.Prism.Upper[2];
                hit=new ShapeRayHit { Position=new ShapePoint(x,y,z),NormalX=nx,NormalY=ny,NormalZ=nz,PartId=p.Id,SurfaceId=Surface(p,new ShapePoint(nx,ny,nz)),MaterialIndex=p.MaterialIndex };
            }
            return found;
        }
    }
}
