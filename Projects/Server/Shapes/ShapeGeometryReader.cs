// Versioned geometry reader and compatibility compiler. Canonical copy, C# 7.3.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Uohd.World
{
    public static partial class Shapes
    {
        private static int _roofTileReach = -1;
        private static int _geometryTileReach = -1;
        public static int GeometryTileReach
        {
            get
            {
                if(_geometryTileReach>=0) { return _geometryTileReach; }
                int reach=1; // A fine-positioned instance can cross its owner edge.
                foreach(var pair in _entries)
                {
                    var structure=pair.Value.Structural;
                    if(structure==null||structure.Class=="none"||structure.Class=="light") { continue; }
                    var geometry=GetGeometry(pair.Key);if(geometry==null) { continue; }
                    foreach(var part in geometry.Parts)
                    {
                        if(part.Kind==ShapeIntervalKind.None) { continue; }
                        int outside=Math.Max(Math.Max(-part.X0,-part.Y0),Math.Max(part.X1-22,part.Y1-22));
                        outside+=11; // maximum fine-position displacement of an instance
                        reach=Math.Max(reach,(outside+21)/22);
                    }
                }
                return _geometryTileReach=reach;
            }
        }
        /// <summary>Owner tiles to search for finite roof overhangs. Cached per loaded table.</summary>
        public static int RoofTileReach
        {
            get
            {
                if (_roofTileReach >= 0) { return _roofTileReach; }
                int reach=1;
                foreach(var pair in _entries)
                {
                    var geometry=GetGeometry(pair.Key);
                    if(geometry==null || !geometry.Detailed || geometry.RoofPitch<0) { continue; }
                    foreach(var p in geometry.Parts)
                    {
                        if(!geometry.Materials[p.MaterialIndex].Collides) { continue; }
                        int overhang=Math.Max(Math.Max(-p.X0,-p.Y0),Math.Max(p.X1-22,p.Y1-22));
                        reach=Math.Max(reach,(overhang+21)/22);
                    }
                }
                return _roofTileReach=reach;
            }
        }
        /// <summary>Cached local geometry; existing footprints and structure remain independent.</summary>
        public static ShapeGeometry GetGeometry(int graphic)
        {
            Entry e;
            if (!_entries.TryGetValue(graphic,out e)) { return null; }
            if (e.CachedGeometry != null) { return e.CachedGeometry; }
            if (e.Geometry != null && (e.Geometry.Basis == null || e.Geometry.Basis == StructureIdentity(e.Structural)))
            { return e.CachedGeometry=e.Geometry; }
            // An edited structural override invalidates geometry derived from the previous structure.
            // The fallback is explicit in Source/Confidence/Detailed, never stale reviewed geometry.
            return e.CachedGeometry=GeometryFromStructure(e.Structural);
        }

        public static string StructureIdentity(Structure s)
        {
            if (s==null) { return null; }
            var b=new StringBuilder();
            b.Append(s.Class).Append('|').Append(s.Facing).Append('|').Append(s.Top.ToString(CultureInfo.InvariantCulture)).Append('|').Append(s.ArtTop.ToString(CultureInfo.InvariantCulture));
            if (s.Cells != null) { foreach (uint row in s.Cells) { b.Append('|').Append(row.ToString("X6",CultureInfo.InvariantCulture)); } }
            foreach (var a in s.Apertures)
            { b.Append('|').Append(a.Start.ToString(CultureInfo.InvariantCulture)).Append(',').Append(a.End.ToString(CultureInfo.InvariantCulture)).Append(',').Append(a.Sill.ToString(CultureInfo.InvariantCulture)).Append(',').Append(a.Lintel.ToString(CultureInfo.InvariantCulture)).Append(',').Append(a.Passable?'1':'0'); }
            using (var hash=SHA256.Create()) { return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(b.ToString()))).Replace("-",""); }
        }

        private static int GeometryInt(object o)
        {
            if (!(o is double) || (double)o != Math.Truncate((double)o) || (double)o < int.MinValue || (double)o > int.MaxValue)
            { throw new FormatException("Geometry requires integral numbers."); }
            return (int)(double)o;
        }
        private static int GeometryInt(Dictionary<string,object> o,string key)
        { object v; if (!o.TryGetValue(key,out v)) { throw new FormatException("Missing geometry field: "+key); } return GeometryInt(v); }
        private static string GeometryString(Dictionary<string,object> o,string key,string fallback=null)
        {
            object v; if (!o.TryGetValue(key,out v) || v==null) { return fallback; }
            if (!(v is string) || ((string)v).Length>128) { throw new FormatException("Invalid geometry string: "+key); }
            return (string)v;
        }
        private static bool GeometryBool(Dictionary<string,object> o,string key,bool fallback=false)
        { object v; if (!o.TryGetValue(key,out v)) { return fallback; } if (!(v is bool)) { throw new FormatException("Invalid geometry boolean: "+key); } return (bool)v; }
        private static List<object> GeometryList(Dictionary<string,object> o,string key,int max)
        { object v; if (!o.TryGetValue(key,out v) || !(v is List<object>) || ((List<object>)v).Count>max) { throw new FormatException("Invalid geometry list: "+key); } return (List<object>)v; }
        private static int[] GeometryInts(Dictionary<string,object> o,string key,int size)
        {
            var list=GeometryList(o,key,size); if (list.Count!=size) { throw new FormatException("Wrong geometry array length: "+key); }
            var result=new int[size]; for(int i=0;i<size;i++) { result[i]=GeometryInt(list[i]); } return result;
        }
        private static ShapeGeometry ReadGeometry(object value)
        {
            var o=value as Dictionary<string,object>;
            if (o==null || GeometryInt(o,"version")<1 || GeometryInt(o,"version")>ShapeGeometry.Version) { throw new FormatException("Unsupported shape geometry version."); }
            string source=GeometryString(o,"source"), confidence=GeometryString(o,"confidence"), basis=GeometryString(o,"basis"), ascent=GeometryString(o,"ascent","none");
            if (string.IsNullOrEmpty(source) || confidence!="measured" && confidence!="reviewed" && confidence!="inferred" && confidence!="fallback") { throw new FormatException("Geometry needs provenance and confidence."); }
            if (ascent!="none" && ascent!="north" && ascent!="east" && ascent!="south" && ascent!="west" && ascent!="northwest" && ascent!="northeast" && ascent!="southwest" && ascent!="southeast") { throw new FormatException("Invalid stair ascent."); }
            var materials=new List<ShapeMaterial>();
            foreach(object item in GeometryList(o,"materials",ShapeGeometry.MaxMaterials))
            {
                var m=item as Dictionary<string,object>; if(m==null) { throw new FormatException("Invalid material."); }
                int[] rgb=GeometryInts(m,"transmission",3);
                materials.Add(new ShapeMaterial(GeometryString(m,"name"),GeometryBool(m,"collides"),GeometryBool(m,"receives"),new ShapeTransmission(rgb[0],rgb[1],rgb[2]),m.TryGetValue("backlight",out var backlight)&&backlight!=null?GeometryInt(backlight):0));
            }
            var parts=new List<ShapePart>();
            foreach(object item in GeometryList(o,"parts",ShapeGeometry.MaxParts))
            {
                var p=item as Dictionary<string,object>; if(p==null) { throw new FormatException("Invalid geometry part."); }
                string kind=GeometryString(p,"kind","none"); ShapeIntervalKind k;
                switch(kind) { case "solid": k=ShapeIntervalKind.Solid; break; case "opening": k=ShapeIntervalKind.Opening; break; case "lowWall": k=ShapeIntervalKind.LowWall; break; case "seeThrough": k=ShapeIntervalKind.SeeThrough; break; case "none": k=ShapeIntervalKind.None; break; default: throw new FormatException("Unknown geometry interval kind."); }
                uint[] cells=null;
                object optional;
                if(p.TryGetValue("cells",out optional) && optional!=null)
                {
                    var rows=GeometryList(p,"cells",22); if(rows.Count!=22) { throw new FormatException("Geometry masks need 22 rows."); }
                    cells=new uint[22]; for(int i=0;i<22;i++) { if(!(rows[i] is string) || !uint.TryParse((string)rows[i],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out cells[i])) { throw new FormatException("Invalid geometry cell mask."); } }
                }
                int[][] polygon=null;
                if(p.TryGetValue("polygon",out optional)&&optional!=null)
                {
                    var vertices=GeometryList(p,"polygon",8);polygon=new int[vertices.Count][];
                    for(int i=0;i<vertices.Count;i++)
                    { var vertex=vertices[i] as List<object>;if(vertex==null||vertex.Count!=3) { throw new FormatException("Polygon vertices need three integers."); }
                        polygon[i]=new[] {GeometryInt(vertex[0]),GeometryInt(vertex[1]),GeometryInt(vertex[2])}; }
                }
                ShapePrism prism=null;
                if(p.TryGetValue("prism",out optional)&&optional!=null)
                {
                    if(GeometryInt(o,"version")<3) { throw new FormatException("Convex prisms need geometry version 3."); }
                    var solid=optional as Dictionary<string,object>;
                    if(solid==null) { throw new FormatException("Invalid convex prism."); }
                    var polygon2=GeometryList(solid,"footprint",8);var footprint=new int[polygon2.Count][];
                    for(int i=0;i<footprint.Length;i++)
                    { var point=polygon2[i] as List<object>;if(point==null||point.Count!=2) { throw new FormatException("Prism footprint vertices need two fixed-point integers."); } footprint[i]=new[]{GeometryInt(point[0]),GeometryInt(point[1])}; }
                    prism=new ShapePrism(footprint,GeometryInts(solid,"lower",4),GeometryInts(solid,"upper",4));
                }
                int opticalGroup=p.TryGetValue("opticalGroup",out optional)&&optional!=null?GeometryInt(optional):0;
                if(opticalGroup!=0&&GeometryInt(o,"version")<3) { throw new FormatException("Optical unions need geometry version 3."); }
                parts.Add(new ShapePart(GeometryInt(p,"id"),GeometryInt(p,"material"),GeometryInts(p,"bounds",6),k,GeometryBool(p,"support"),GeometryBool(p,"passable"),GeometryString(p,"role","body"),cells,p.TryGetValue("topPlane",out optional)&&optional!=null?GeometryInts(p,"topPlane",3):null,polygon,p.TryGetValue("polygonScale",out optional)&&optional!=null?GeometryInt(optional):1,p.TryGetValue("halfOpenEdges",out optional)&&optional!=null&&GeometryBool(p,"halfOpenEdges"),prism,opticalGroup));
            }
            if(GeometryInt(o,"version")==1 && (materials.Exists(m=>m.Backlight!=0)||parts.Exists(p=>p.Polygon!=null)))
            { throw new FormatException("Polygon sheets and backlight need geometry version 2."); }
            int roofPitch=o.TryGetValue("roofPitch",out var pitch)&&pitch!=null?GeometryInt(pitch):-1;
            if(roofPitch!=-1&&GeometryInt(o,"version")<3) { throw new FormatException("Roof assembly metadata needs geometry version 3."); }
            ShapeArtCalibration calibration=null;object artValue;
            if(o.TryGetValue("artCalibration",out artValue)&&artValue!=null)
            {
                if(GeometryInt(o,"version")<4) { throw new FormatException("Art calibration needs geometry version 4."); }
                var art=artValue as Dictionary<string,object>;
                if(art==null) { throw new FormatException("Invalid art calibration."); }
                calibration=new ShapeArtCalibration(GeometryInts(art,"source",6),GeometryInts(art,"target",6));
            }
            return new ShapeGeometry(source,confidence,basis,ascent,materials.ToArray(),parts.ToArray(),true,roofPitch,calibration);
        }

        /// <summary>Explicit compatibility compiler, also used by the offline generator.</summary>
        public static ShapeGeometry GeometryFromStructure(Structure s)
        {
            if(s==null) { return null; }
            var opaque=new ShapeMaterial("opaque",true,true,new ShapeTransmission(0,0,0));
            var air=new ShapeMaterial("air",false,false,new ShapeTransmission(255,255,255));
            var glass=new ShapeMaterial("glazed-barrier",true,false,new ShapeTransmission(255,255,255));
            var porous=new ShapeMaterial("porous-barrier",true,true,new ShapeTransmission(255,255,255));
            var parts=new List<ShapePart>();
            ShapeIntervalKind kind=s.Class=="lowWall"?ShapeIntervalKind.LowWall:s.Class=="seeThrough"?ShapeIntervalKind.SeeThrough:ShapeIntervalKind.Solid;
            if(s.Class!="none" && s.Class!="light")
            {
                var cuts=new SortedSet<int> { 0,s.Top };
                if(s.Class=="opening") { foreach(var a in s.Apertures) { cuts.Add(a.Sill); cuts.Add(a.Lintel); } }
                var heights=new List<int>(cuts);
                if(s.Top==0) { parts.Add(new ShapePart(1,0,new[] { 0,0,0,22,22,0 },kind,s.Class=="floor"||s.Class=="roof",false,"slab",s.Cells)); }
                for(int i=0;i<heights.Count-1;i++)
                {
                    int lo=heights[i],hi=heights[i+1]; var mask=new uint[22];
                    for(int y=0;y<22;y++) { for(int x=0;x<22;x++)
                    {
                        if(s.Cells!=null && (s.Cells[y]&(1u<<x))==0) { continue; }
                        int along=s.Facing=="north"||s.Facing=="south"?x:y; bool hole=false;
                        if(s.Class=="opening") { foreach(var a in s.Apertures) { if(along>=a.Start && along<a.End && lo>=a.Sill && hi<=a.Lintel) { hole=true;break; } } }
                        if(!hole) { mask[y]|=1u<<x; }
                    } }
                    bool any=false; foreach(uint row in mask) { any|=row!=0; }
                    if(any) { parts.Add(new ShapePart(parts.Count+1,s.Class=="seeThrough"?3:0,new[] { 0,0,lo,22,22,hi },kind,s.Class=="floor"||s.Class=="block"||s.Class=="roof",false,"body",mask)); }
                }
                if(s.Class=="opening")
                {
                    bool alongX=s.Facing=="north"||s.Facing=="south";
                    foreach(var a in s.Apertures)
                    {
                        var mask=new uint[22]; int d0=22,d1=0;
                        for(int y=0;y<22;y++) { for(int x=0;x<22;x++)
                        { int along=alongX?x:y; if(along>=a.Start&&along<a.End&&(s.Cells==null||(s.Cells[y]&(1u<<x))!=0))
                            { mask[y]|=1u<<x; d0=Math.Min(d0,alongX?y:x);d1=Math.Max(d1,(alongX?y:x)+1); } } }
                        if(d1<=d0) { continue; }
                        parts.Add(new ShapePart(parts.Count+1,1,new[] { 0,0,a.Sill,22,22,a.Lintel },ShapeIntervalKind.Opening,false,a.Passable,"aperture",mask));
                        if(!a.Passable)
                        {
                            int plane=(d0+d1)/2;
                            int[] bounds=alongX?new[] { a.Start,plane,a.Sill,a.End,plane,a.Lintel }:new[] { plane,a.Start,a.Sill,plane,a.End,a.Lintel };
                            parts.Add(new ShapePart(parts.Count+1,2,bounds,ShapeIntervalKind.None,false,false,"pane"));
                        }
                    }
                }
            }
            return new ShapeGeometry("structure-adapter","fallback",StructureIdentity(s),"none",new[] { opaque,air,glass,porous },parts.ToArray(),false);
        }
    }
}
