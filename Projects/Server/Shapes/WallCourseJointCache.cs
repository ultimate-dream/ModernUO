// Finite seals between reviewed opaque wall courses and measured door upper caps. These are invisible
// optical/collision attachments, never receivers or support surfaces.
using System;
using System.Collections.Generic;
namespace Uohd.World
{
    public sealed class WallCourseJointCache
    {
        private struct Key : IEquatable<Key>
        {
            public Shapes.Structure Lower, Upper;
            public ShapeGeometry LowerGeometry, UpperGeometry;
            public int X,Y,Z;
            public bool Equals(Key b)
            { return ReferenceEquals(Lower,b.Lower)&&ReferenceEquals(Upper,b.Upper)&&ReferenceEquals(LowerGeometry,b.LowerGeometry)&&ReferenceEquals(UpperGeometry,b.UpperGeometry)&&X==b.X&&Y==b.Y&&Z==b.Z; }
            public override bool Equals(object value) { return value is Key&&Equals((Key)value); }
            public override int GetHashCode()
            { unchecked { int h=Lower.GetHashCode();h=h*397^Upper.GetHashCode();h=h*397^LowerGeometry.GetHashCode();h=h*397^UpperGeometry.GetHashCode();return ((h*397^X)*397^Y)*397^Z; } }
        }
        private readonly Dictionary<Key,ShapeGeometry> _cache=new Dictionary<Key,ShapeGeometry>();
        public void Clear() { _cache.Clear(); }
        private static bool Eligible(Shapes.Structure structure,ShapeGeometry geometry,bool upper=false)
        { return structure!=null&&structure.Top>0&&(structure.Class=="wall"||structure.Class=="opening"||!upper&&structure.Class=="door"||upper&&structure.Class=="lowWall")&&geometry!=null&&geometry.Detailed; }
        // A Detailed finite door may supply a lower cap; an upper door or any
        // fallback door still cannot manufacture an attachment.
        // Offset is upper-origin minus lower-origin in fixed-point fine XY/UO Z.
        // Both actual faces must overlap in XY and lie within one Z of the lower
        // nominal top. A positive physical gap may be at most one Z high.
        public ShapeGeometry Get(Shapes.Structure lower,ShapeGeometry lowerGeometry,Shapes.Structure upper,ShapeGeometry upperGeometry,ShapePoint offset)
        {
            if(!Eligible(lower,lowerGeometry)||!Eligible(upper,upperGeometry,true)
                ||offset.Z<(long)(lower.Top-1)*ShapeGeometry.Unit||offset.Z>(long)(lower.Top+1)*ShapeGeometry.Unit) { return null; }
            var key=new Key{Lower=lower,Upper=upper,LowerGeometry=lowerGeometry,UpperGeometry=upperGeometry,X=offset.X,Y=offset.Y,Z=offset.Z};
            ShapeGeometry result;if(_cache.TryGetValue(key,out result)) { return result; }
            result=RoofJointCache.BuildMeasured(lower,lowerGeometry,upperGeometry,offset,true);
            if(_cache.Count>=2048) { _cache.Clear(); }
            _cache.Add(key,result);return result;
        }
    }
}
