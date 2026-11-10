using System;
using System.Collections.Generic;

namespace Uohd.Movement
{
    public struct FinePosition : IEquatable<FinePosition>
    {
        public int X, Y, Z;
        public FinePosition(int x, int y, int z) { X=x; Y=y; Z=z; }
        public bool Equals(FinePosition other) { return X==other.X && Y==other.Y && Z==other.Z; }
        public override bool Equals(object other) { return other is FinePosition && Equals((FinePosition)other); }
        public override int GetHashCode() { unchecked { return (X*397^Y)*397^Z; } }
    }

    // The caller supplies the same swept collision, floor and tile-edge rules used
    // for ordinary movement. Steering only chooses legal normal movement requests.
    public delegate bool FineStepValidator(FinePosition from, byte direction, byte distance, out FinePosition to);

    public sealed class FineObstacleSteering
    {
        // Forward room includes both sides of the object's inflated body clearance.
        public const int MaxSideways = 12, MaxForward = 36;
        public const int MaxExpanded = 1536, MaxProbes = 8192;
        private const int IdleResetMs = 500, RetryMs = 150, MaxElevation = 8, MaxRetreat = 2;
        private static readonly int[] DX = {0,1,1,1,0,-1,-1,-1};
        private static readonly int[] DY = {-1,-1,0,1,1,1,0,-1};
        private List<FinePosition> _route;
        private int _cursor, _revision;
        private byte _requested;
        private long _lastTick, _retryAt;
        private FinePosition _failedAt;
        private bool _initialized, _failed;
        public int LastExpanded { get; private set; }
        public int LastProbes { get; private set; }
        public bool FollowingRoute { get { return _route!=null; } }

        public void Reset()
        { _route=null; _cursor=0; _initialized=_failed=false; _retryAt=0; LastExpanded=LastProbes=0; }

        // Calling this does not advance the route. Its cursor follows the actual
        // predicted position, so a direction-only turn cannot consume movement.
        public bool TryChoose(FinePosition position, byte requested, byte distance, long tick, int revision,
            FineStepValidator check, out byte direction, out byte step)
        {
            if(check==null) throw new ArgumentNullException("check");
            if(requested>=16 || distance<1 || distance>22) throw new ArgumentOutOfRangeException();
            direction=requested; step=distance;
            if(!_initialized || requested!=_requested || revision!=_revision || tick<_lastTick || tick-_lastTick>IdleResetMs)
            { Reset(); _initialized=true; _requested=requested; _revision=revision; }
            _lastTick=tick;
            if(_route!=null)
            {
                while(_cursor<_route.Count && !_route[_cursor].Equals(position)) _cursor++;
                if(_cursor<_route.Count-1 && ChooseSegment(position,distance,check,out direction,out step)) return true;
                _route=null; _cursor=0;
                direction=requested; step=distance;
            }
            FinePosition direct;
            if(check(position,requested,distance,out direct)) { _failed=false; return true; }
            if(_failed && position.Equals(_failedAt) && tick<_retryAt) return false;
            _route=FindRoute(position,requested,distance,check);
            _cursor=0;
            if(_route!=null && ChooseSegment(position,distance,check,out direction,out step))
            { _failed=false; return true; }
            _route=null;
            _failed=true; _failedAt=position; _retryAt=tick+RetryMs;
            direction=requested; step=distance;
            return false;
        }

        private bool ChooseSegment(FinePosition position, byte distance, FineStepValidator check, out byte direction, out byte step)
        {
            direction=0; step=0;
            if(_cursor>=_route.Count-1) return false;
            for(int end=Math.Min(_route.Count-1,_cursor+distance);end>_cursor;end--)
            {
                int x=_route[end].X-position.X,y=_route[end].Y-position.Y;
                int size=Math.Max(Math.Abs(x),Math.Abs(y));
                if(size==0 || size>distance) continue;
                // Compress a staircase into the actual 16-way packet direction
                // where possible, instead of changing facing every single cell.
                for(int n=0;n<16;n++)
                {
                    byte d=(byte)(n<8?n*2:(n-8)*2+1);
                    int dx,dy;GetDelta(d,size,out dx,out dy);
                    if(dx!=x || dy!=y) continue;
                    if(!InsideSidewaysBound(position,dx,dy,size)) continue;
                    FinePosition actual;
                    // Full sweeps are revalidated even when shortcutting route points.
                    if(check(position,d,(byte)size,out actual) && actual.Equals(_route[end]))
                    { direction=d;step=(byte)size;return true; }
                }
            }
            return false;
        }

        private bool InsideSidewaysBound(FinePosition position,int dx,int dy,int distance)
        {
            int ax,ay;GetDelta(_requested,2,out ax,out ay);
            int limit=MaxSideways*Math.Max(Math.Abs(ax),Math.Abs(ay));
            for(int k=1;k<=distance;k++)
            {
                int x=position.X-_route[0].X+dx*k/distance,y=position.Y-_route[0].Y+dy*k/distance;
                if(Math.Abs(x*ay-y*ax)>limit) return false;
            }
            return true;
        }

        private struct Node
        { public FinePosition Position; public int Parent, Cost; }
        private struct Entry : IComparable<Entry>
        {
            public int Index, Cost, Order;
            public int CompareTo(Entry other)
            { int c=Cost.CompareTo(other.Cost); return c!=0?c:Order.CompareTo(other.Order); }
        }

        private List<FinePosition> FindRoute(FinePosition start, byte requested, byte distance, FineStepValidator check)
        {
            LastExpanded=LastProbes=0;
            int ax,ay; GetDelta(requested,2,out ax,out ay);
            int scale=Math.Max(Math.Abs(ax),Math.Abs(ay)), length=ax*ax+ay*ay;
            var nodes=new List<Node> {new Node {Position=start,Parent=-1,Cost=0}};
            var indexes=new Dictionary<FinePosition,int> {{start,0}};
            var open=new SortedSet<Entry> {new Entry {Index=0,Cost=0,Order=0}};
            int order=0;
            // A candidate must rejoin the original heading beyond the obstruction
            // with a clear continuation. Merely finding a sideways step is insufficient.
            var goals=new HashSet<long>();
            for(int n=1;n<=MaxForward;n++)
            { int x,y; GetDelta(requested,n,out x,out y); goals.Add(Key(x,y)); }
            while(open.Count!=0 && LastExpanded<MaxExpanded && LastProbes<MaxProbes)
            {
                var entry=open.Min; open.Remove(entry);
                var node=nodes[entry.Index];
                if(entry.Cost!=node.Cost) continue;
                LastExpanded++;
                int rx=node.Position.X-start.X, ry=node.Position.Y-start.Y;
                FinePosition ahead;
                if(entry.Index!=0 && goals.Contains(Key(rx,ry)))
                {
                    LastProbes++;
                    if(check(node.Position,requested,(byte)Math.Max((int)distance,MaxSideways),out ahead))
                    {
                        var route=new List<FinePosition>();
                        for(int i=entry.Index;i>=0;i=nodes[i].Parent) route.Add(nodes[i].Position);
                        route.Reverse(); return route;
                    }
                }
                // Stable clockwise/counterclockwise tie order prevents jitter when
                // both sides of an object are equally short.
                int primary=((requested+1)/2)&7;
                for(int j=0;j<8 && LastProbes<MaxProbes;j++)
                {
                    int offset=j==0?0:(j+1)/2*(j%2==1?1:-1);
                    int d=(primary+offset+8)&7;
                    int x=rx+DX[d], y=ry+DY[d];
                    int progress=x*ax+y*ay;
                    // A couple of cells of clearance are needed when contact is
                    // too close to turn, especially at an odd (16-way) heading.
                    if(progress*scale < -MaxRetreat*length || progress*scale>MaxForward*length ||
                        Math.Abs(x*ay-y*ax)>MaxSideways*scale) continue;
                    LastProbes++;
                    FinePosition next;
                    if(!check(node.Position,(byte)(d*2),1,out next) ||
                        next.X!=node.Position.X+DX[d] || next.Y!=node.Position.Y+DY[d] ||
                        Math.Abs((long)next.Z-start.Z)>MaxElevation) continue;
                    int dot=DX[d]*ax+DY[d]*ay;
                    int cost=node.Cost+10+(dot<0?6:dot==0?2:0);
                    int index;
                    if(indexes.TryGetValue(next,out index))
                    {
                        if(nodes[index].Cost<=cost) continue;
                        nodes[index]=new Node {Position=next,Parent=entry.Index,Cost=cost};
                    }
                    else
                    { index=nodes.Count; indexes.Add(next,index); nodes.Add(new Node {Position=next,Parent=entry.Index,Cost=cost}); }
                    open.Add(new Entry {Index=index,Cost=cost,Order=++order});
                }
            }
            return null;
        }

        private static long Key(int x,int y) { return (long)x<<32 | (uint)y; }
        public static void GetDelta(int direction,int distance,out int x,out int y)
        {
            int a=(direction>>1)&7, b=(a+1)&7;
            x=(direction&1)==0?DX[a]*distance:(DX[a]+DX[b])*distance/2;
            y=(direction&1)==0?DY[a]*distance:(DY[a]+DY[b])*distance/2;
        }
    }
}
