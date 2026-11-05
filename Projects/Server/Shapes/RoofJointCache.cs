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
            public ShapeGeometry Roof, WallGeometry;
            public int X, Y, Z;
            public bool Equals(Key b) { return ReferenceEquals(Wall,b.Wall)&&ReferenceEquals(Roof,b.Roof)&&ReferenceEquals(WallGeometry,b.WallGeometry)&&X==b.X&&Y==b.Y&&Z==b.Z; }
            public override bool Equals(object b) { return b is Key && Equals((Key)b); }
            public override int GetHashCode() { unchecked { return ((((Wall.GetHashCode()*397^Roof.GetHashCode())*397^(WallGeometry==null?0:WallGeometry.GetHashCode()))*397^X)*397^Y)*397^Z; } }
        }
        private readonly Dictionary<Key,ShapeGeometry> _cache = new Dictionary<Key,ShapeGeometry>();
        public void Clear() { _cache.Clear(); }

        // Offset is roof-origin minus wall-origin in fixed-point fine XY / UO Z.
        // The result is local to the wall. It is optical/collision geometry only;
        // callers must not paint invisible join volumes into the classic art.
        public ShapeGeometry Get(Shapes.Structure wall, ShapeGeometry roof, ShapePoint offset)
        { return Get(wall,null,roof,offset); }

        // Exact wall caps may differ fractionally from the compatibility mounting
        // height. Use only finite opaque, colliding caps near that nominal datum.
        // Each roof part must also be opaque and colliding; materials are never
        // borrowed from Part0. The legacy overload retains its original policy.
        // Door slabs and low walls never manufacture roof attachments.
        public ShapeGeometry Get(Shapes.Structure wall, ShapeGeometry wallGeometry, ShapeGeometry roof, ShapePoint offset)
        {
            if(wall==null||roof==null||!roof.Detailed||roof.RoofPitch<0||wall.Top<=0
                ||wall.Class!="wall"&&wall.Class!="opening") { return null; }
            if(offset.Z>(wall.Top+Math.Max(1,roof.RoofPitch))*ShapeGeometry.Unit) { return null; }
            // A floor below the wall top cannot leave a mounting gap. Reject it
            // before caching/clipping; ordinary ground paving is very common.
            bool above=false;
            foreach(var p in roof.Parts) { if((long)p.Z1*ShapeGeometry.Unit+offset.Z>(long)wall.Top*ShapeGeometry.Unit) { above=true;break; } }
            if(!above) { return null; }
            bool measured=false;
            if(wallGeometry!=null&&wallGeometry.Detailed)
                foreach(var p in wallGeometry.Parts) { if(p.Prism!=null) { measured=true;break; } }
            if(!measured) { wallGeometry=null; }
            var key=new Key { Wall=wall,WallGeometry=wallGeometry,Roof=roof,X=offset.X,Y=offset.Y,Z=offset.Z };
            ShapeGeometry result;
            if(_cache.TryGetValue(key,out result)) { return result; }
            result=measured?BuildMeasured(wall,wallGeometry,roof,offset):Build(wall,roof,offset);
            if(_cache.Count>=2048) { _cache.Clear(); }
            _cache.Add(key,result);
            return result;
        }

        internal static ShapeGeometry BuildMeasured(Shapes.Structure wall,ShapeGeometry geometry,ShapeGeometry roof,ShapePoint offset,bool course=false)
        {
            const int U=ShapeGeometry.Unit;
            var parts=new List<ShapePart>();
            foreach(var wallPart in geometry.Parts)
            {
                var wp=wallPart.Prism;
                if(wp==null||!geometry.Materials[wallPart.MaterialIndex].Transmission.Dark||!geometry.Materials[wallPart.MaterialIndex].Collides) { continue; }
                if(wallPart.Kind!=ShapeIntervalKind.Solid&&wallPart.Kind!=ShapeIntervalKind.LowWall) { continue; }
                foreach(var roofPart in roof.Parts)
                {
                    var rp=roofPart.Prism;if(rp==null) { continue; }
                    if(!roof.Materials[roofPart.MaterialIndex].Transmission.Dark||!roof.Materials[roofPart.MaterialIndex].Collides
                        ||roofPart.Kind!=ShapeIntervalKind.Solid&&roofPart.Kind!=ShapeIntervalKind.LowWall) { continue; }
                    var polygon=new List<P>();foreach(var p in rp.Footprint) { polygon.Add(new P(p[0]+offset.X,p[1]+offset.Y)); }
                    for(int i=2;i<wp.Planes.Length;i++)
                    { var face=wp.Planes[i];polygon=Clip(polygon,face.X,face.Y,face.D); }
                    var lower=(int[])wp.Upper.Clone();
                    // Lower sills and intermediate pieces must not fill a window,
                    // arch or doorway up to the roof. Only the actual upper cap
                    // within one Z of the nominal attachment height is eligible.
                    polygon=Clip(polygon,-lower[0],-lower[1],(long)lower[3]-(long)lower[2]*(wall.Top-1)*U);
                    polygon=Clip(polygon,lower[0],lower[1],(long)lower[2]*(wall.Top+1)*U-lower[3]);
                    var upper=(int[])rp.Lower.Clone();
                    long d=(long)upper[3]-(long)upper[0]*offset.X-(long)upper[1]*offset.Y+(long)upper[2]*offset.Z;
                    if(d<int.MinValue||d>int.MaxValue) { continue; }upper[3]=(int)d;
                    long ax=(long)lower[2]*upper[0]-(long)upper[2]*lower[0];
                    long ay=(long)lower[2]*upper[1]-(long)upper[2]*lower[1];
                    long constant=(long)lower[2]*upper[3]-(long)upper[2]*lower[3];
                    polygon=Clip(polygon,-ax,-ay,constant);
                    if(course)
                    {
                        // The upper piece must supply an actual underside near
                        // the nominal course datum; never close a floating gap.
                        polygon=Clip(polygon,-upper[0],-upper[1],(long)upper[3]-(long)upper[2]*(wall.Top-1)*U);
                        polygon=Clip(polygon,upper[0],upper[1],(long)upper[2]*(wall.Top+1)*U-upper[3]);
                        polygon=Clip(polygon,ax,ay,(long)U*lower[2]*upper[2]-constant);
                    }
                    int[][] footprint=Hull(polygon);if(footprint.Length<3) { continue; }
                    bool gap=false;foreach(var p in footprint) { gap|=ax*p[0]+ay*p[1]+constant>0; }
                    if(!gap) { continue; }
                    long denominator=2L*upper[2]*lower[2];
                    long rounding=((long)Math.Abs(upper[0])+Math.Abs((long)upper[1]))*lower[2]
                        +((long)Math.Abs(lower[0])+Math.Abs((long)lower[1]))*upper[2];
                    long overlap=Math.Max(1,(rounding+denominator-1)/denominator);
                    long bottom=(long)lower[3]-overlap*lower[2];if(bottom<int.MinValue||bottom>int.MaxValue) { continue; }
                    lower[3]=(int)bottom;
                    bool valid=true;foreach(var p in footprint)
                    { long lo=(long)lower[0]*p[0]+(long)lower[1]*p[1]+lower[3],hi=(long)upper[0]*p[0]+(long)upper[1]*p[1]+upper[3];if(lo*upper[2]>hi*lower[2]) { valid=false;break; } }
                    if(!valid) { continue; }
                    if(footprint.Length<=8) { AddMeasured(parts,footprint,lower,upper); }
                    else for(int i=1;i<footprint.Length-1;i++) { AddMeasured(parts,new[]{footprint[0],footprint[i],footprint[i+1]},lower,upper); }
                }
            }
            if(parts.Count==0) { return null; }
            return new ShapeGeometry(course?"wall-course-joint":"roof-wall-joint-measured","inferred",null,"none",
                new[]{new ShapeMaterial(course?"wall-course-joint":"roof-wall-joint",true,false,new ShapeTransmission(0,0,0))},parts.ToArray());
        }
        private static void AddMeasured(List<ShapePart> parts,int[][] footprint,int[] lower,int[] upper)
        {
            if(parts.Count>=ShapeGeometry.MaxParts) { throw new FormatException("Roof/wall assembly complexity limit exceeded."); }
            var solid=new ShapePrism(footprint,lower,upper);
            parts.Add(new ShapePart(parts.Count+1,0,Bounds(solid),ShapeIntervalKind.Solid,false,false,"roof-wall-joint",prism:solid,opticalGroup:1));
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
