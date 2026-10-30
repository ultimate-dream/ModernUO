using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace Uohd.Enclosures
{
    public static class GeometryContract
    {
        public const string Version = "room-boxes-3-occupiable-doors-map-archive";
        public static bool Verify(string archive, string assets, string shapes, out string reason, Func<bool> defer = null)
        {
            try
            {
                using (var reader = new StringReader(new MapArchive(archive).Contract))
                {
                    if (reader.ReadLine() != Version + " " + GeometryBuild.SourceHash) { reason="geometry code differs"; return false; }
                    string line;
                    while ((line=reader.ReadLine()) != null)
                    {
                        var p=line.Split(' ');
                        if (p.Length!=3 || p[1]!=Path.GetFileName(p[1]) || p[0]!="asset" && p[0]!="shape") { reason="invalid geometry contract"; return false; }
                        string root=p[0]=="asset"?assets:shapes;
                        using (var hash=SHA256.Create())
                        using (var stream=File.OpenRead(Path.Combine(root,p[1])))
                        {
                            var buffer=new byte[131072]; int count;
                            while ((count=stream.Read(buffer,0,buffer.Length))>0)
                            {
                                while (defer!=null && defer()) { System.Threading.Thread.Sleep(10); }
                                hash.TransformBlock(buffer,0,count,buffer,0);
                            }
                            hash.TransformFinalBlock(new byte[0],0,0);
                            string actual=BitConverter.ToString(hash.Hash).Replace("-","");
                            if (!string.Equals(actual,p[2],StringComparison.OrdinalIgnoreCase)) { reason="geometry input differs: "+p[1]; return false; }
                        }
                    }
                }
                reason=null; return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            { reason="cannot verify geometry inputs: "+e.Message; return false; }
        }
    }
}
