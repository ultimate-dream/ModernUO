// Deterministic placed-geometry assembly. A roof's nominal mounting datum may be
// up to one tiled rise above the wall top; its visual skin still seals to the wall.
using System;
using System.Collections.Generic;

namespace Uohd.World
{
    public sealed class RoofJointCache
    {
        private struct Key : IEquatable<Key>
        {
            public Shapes.Structure Wall;
            public ShapeGeometry Roof;
            public int X, Y, Z;
            public bool Equals(Key b) { return ReferenceEquals(Wall,b.Wall)&&ReferenceEquals(Roof,b.Roof)&&X==b.X&&Y==b.Y&&Z==b.Z; }
            public override bool Equals(object b) { return b is Key && Equals((Key)b); }
            public override int GetHashCode() { unchecked { return (((Wall.GetHashCode()*397^Roof.GetHashCode())*397^X)*397^Y)*397^Z; } }
        }
        private readonly Dictionary<Key,ShapeGeometry> _cache = new Dictionary<Key,ShapeGeometry>();
        public void Clear() { _cache.Clear(); }

        // Offset is roof-origin minus wall-origin in fixed-point fine XY / UO Z.
        // The result is local to the wall. It is optical/collision geometry only;
        // callers must not paint invisible join volumes into the classic art.
        public ShapeGeometry Get(Shapes.Structure wall, ShapeGeometry roof, ShapePoint offset)
        {
            if(wall==null||roof==null||!roof.Detailed||roof.RoofPitch<0||wall.Top<=0
                ||wall.Class!="wall"&&wall.Class!="opening") { return null; }
            if(offset.Z>(wall.Top+Math.Max(1,roof.RoofPitch))*ShapeGeometry.Unit) { return null; }
            // A floor below the wall top cannot leave a mounting gap. Reject it
            // before caching/clipping; ordinary ground paving is very common.
            bool above=false;
            foreach(var p in roof.Parts) { if((long)p.Z1*ShapeGeometry.Unit+offset.Z>(long)wall.Top*ShapeGeometry.Unit) { above=true;break; } }
            if(!above) { return null; }
            var key=new Key { Wall=wall,Roof=roof,X=offset.X,Y=offset.Y,Z=offset.Z };
            ShapeGeometry result;
            if(_cache.TryGetValue(key,out result)) { return result; }
            result=Build(wall,roof,offset);
            if(_cache.Count>=2048) { _cache.Clear(); }
            _cache.Add(key,result);
            return result;
        }

        private static ShapeGeometry Build(Shapes.Structure wall, ShapeGeometry roof, ShapePoint offset)
        {
            const int U=ShapeGeometry.Unit;
            var strip=new ShapePart(1,0,new[]{0,0,0,22,22,Math.Max(1,wall.Top)},ShapeIntervalKind.Solid,false,false,"wall",wall.Cells);
            var parts=new List<ShapePart>();
            foreach(var rect in strip.Rectangles) foreach(var roofPart in roof.Parts)
            {
                var prism=roofPart.Prism;
                if(prism==null||roofPart.X1*U+offset.X<rect.X0*U||roofPart.X0*U+offset.X>rect.X1*U
                    ||roofPart.Y1*U+offset.Y<rect.Y0*U||roofPart.Y0*U+offset.Y>rect.Y1*U) { continue; }
                var polygon=new List<P>();
                foreach(var p in prism.Footprint) { polygon.Add(new P(p[0]+offset.X,p[1]+offset.Y)); }
                polygon=Clip(polygon,-1,0,-rect.X0*U);polygon=Clip(polygon,1,0,rect.X1*U);
                polygon=Clip(polygon,0,-1,-rect.Y0*U);polygon=Clip(polygon,0,1,rect.Y1*U);
                var upper=(int[])prism.Lower.Clone();
                long d=(long)upper[3]-(long)upper[0]*offset.X-(long)upper[1]*offset.Y+(long)upper[2]*offset.Z;
                if(d<int.MinValue||d>int.MaxValue) { continue; }
                upper[3]=(int)d;
                polygon=Clip(polygon,-upper[0],-upper[1],d-(long)upper[2]*wall.Top*U);
                int[][] footprint=Hull(polygon);
                if(footprint.Length<3) { continue; }
                bool gap=false;foreach(var p in footprint) { gap|=(long)upper[0]*p[0]+(long)upper[1]*p[1]+upper[3]>(long)upper[2]*wall.Top*U; }
                if(!gap) { continue; }
                // Overlap the wall by one fixed-point Z unit. Clipping a rational
                // intersection onto the XY lattice must not discard the whole joint
                // because its first vertex rounded a fraction below the wall top.
                int rounding=(int)(((long)Math.Abs(upper[0])+Math.Abs(upper[1])+2L*upper[2]-1)/(2L*upper[2]));
                int bottom=wall.Top*U-Math.Max(1,rounding);
                bool valid=true;foreach(var p in footprint) { if((long)upper[0]*p[0]+(long)upper[1]*p[1]+upper[3]<(long)upper[2]*bottom) { valid=false;break; } }
                if(!valid) { continue; }
                var solid=new ShapePrism(footprint,new[]{0,0,1,bottom},upper);
                var bounds=Bounds(solid);
                parts.Add(new ShapePart(parts.Count+1,0,bounds,ShapeIntervalKind.Solid,false,false,"roof-wall-joint",prism:solid));
            }
            if(parts.Count==0) { return null; }
            var material=roof.Materials[roof.Parts[0].MaterialIndex];
            return new ShapeGeometry("roof-wall-joint","inferred",null,"none",
                new[]{new ShapeMaterial("roof-wall-joint",material.Collides,false,material.Transmission)},parts.ToArray());
        }

        internal static int[] Bounds(ShapePrism prism)
        {
            int[] b={int.MaxValue,int.MaxValue,int.MaxValue,int.MinValue,int.MinValue,int.MinValue};
            foreach(var p in prism.Vertices)
            { b[0]=Math.Min(b[0],p.X);b[1]=Math.Min(b[1],p.Y);b[2]=Math.Min(b[2],p.Z);b[3]=Math.Max(b[3],p.X);b[4]=Math.Max(b[4],p.Y);b[5]=Math.Max(b[5],p.Z); }
            for(int i=0;i<3;i++) { b[i]=(int)ShapeGeometry.FloorDiv(b[i],ShapeGeometry.Unit);b[i+3]=-(int)ShapeGeometry.FloorDiv(-(long)b[i+3],ShapeGeometry.Unit); }
            return b;
        }
        private struct P { public int X,Y;public P(int x,int y) { X=x;Y=y; } }
        private static List<P> Clip(List<P> polygon,long a,long b,long c)
        {
            var output=new List<P>();
            for(int i=0;i<polygon.Count;i++)
            {
                var s=polygon[i];var e=polygon[(i+1)%polygon.Count];long ds=a*s.X+b*s.Y-c,de=a*e.X+b*e.Y-c;
                if(ds<=0) { output.Add(s); }
                if(ds<0&&de>0||ds>0&&de<0) { long denominator=ds-de;output.Add(new P(s.X+RoundRatio((long)(e.X-s.X)*ds,denominator),s.Y+RoundRatio((long)(e.Y-s.Y)*ds,denominator))); }
            }
            return output;
        }
        // Cache construction is integer too: client/server must compile identical
        // seams on every runtime. Intersections round once onto the XY lattice;
        // the wall overlap above covers the resulting sub-unit height error.
        private static int RoundRatio(long numerator,long denominator)
        {
            if(denominator<0) { numerator=-numerator;denominator=-denominator; }
            long value=numerator/denominator,remainder=numerator%denominator;
            if(Math.Abs(remainder)*2>=denominator) { value+=numerator<0?-1:1; }
            return (int)value;
        }
        private static int[][] Hull(List<P> points)
        {
            var ordered=new List<int[]>();
            foreach(var p in points) { ordered.Add(new[]{p.X,p.Y}); }
            ordered.Sort((a,b)=>a[0]!=b[0]?a[0].CompareTo(b[0]):a[1].CompareTo(b[1]));
            var unique=new List<int[]>();foreach(var p in ordered) { if(unique.Count==0||p[0]!=unique[unique.Count-1][0]||p[1]!=unique[unique.Count-1][1]) { unique.Add(p); } }
            if(unique.Count<3) { return new int[0][]; }
            var hull=new List<int[]>();
            for(int phase=0;phase<2;phase++)
            {
                int start=hull.Count;
                for(int j=0;j<unique.Count;j++)
                {
                    var p=unique[phase==0?j:unique.Count-1-j];
                    while(hull.Count>=start+2&&Cross(hull[hull.Count-2],hull[hull.Count-1],p)<=0) { hull.RemoveAt(hull.Count-1); }
                    hull.Add(p);
                }
                hull.RemoveAt(hull.Count-1);
            }
            return hull.ToArray();
        }
        private static long Cross(int[] a,int[] b,int[] c) { return (long)(b[0]-a[0])*(c[1]-a[1])-(long)(b[1]-a[1])*(c[0]-a[0]); }
    }
}
