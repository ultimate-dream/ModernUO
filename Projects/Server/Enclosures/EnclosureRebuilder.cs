using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Uohd.Enclosures
{
    public interface IEnclosureSource
    {
        int Width { get; }
        int Height { get; }
        ColumnInput Read(int x, int y);
    }

    /// <summary>Main-loop cooperative rebuild. Publish a complete region only after all its columns and links exist.</summary>
    public sealed class EnclosureRebuilder
    {
        private readonly string _root;
        private readonly int _map;
        private RebuildIndex _index;
        private readonly IEnclosureSource _source;
        private readonly HashSet<ChunkKey> _dirty = new HashSet<ChunkKey>();
        private readonly Dictionary<ChunkKey, HashSet<ChunkKey>> _groups = new Dictionary<ChunkKey, HashSet<ChunkKey>>();
        private List<ChunkKey> _work;
        private readonly List<EnclosureColumn> _columns = new List<EnclosureColumn>();
        private int _cursor;
        private IEnumerator<int> _graph;
        private uint _revision;
        public readonly Dictionary<ChunkKey, RoomTable> Tables = new Dictionary<ChunkKey, RoomTable>();
        public EnclosureRebuilder(string root, int map, IEnclosureSource source) { _root = root; _map = map; _source = source; }
        public bool Busy { get { return _dirty.Count > 0 || _work != null; } }
        public void Invalidate(int x0, int y0, int x1, int y1)
        {
            for (int x = EnclosureConstants.ChunkOf(x0) - 1; x <= EnclosureConstants.ChunkOf(x1) + 1; x++)
            {
                for (int y = EnclosureConstants.ChunkOf(y0) - 1; y <= EnclosureConstants.ChunkOf(y1) + 1; y++)
                { if (x >= 0 && y >= 0 && x * 16 < _source.Width && y * 16 < _source.Height) { _dirty.Add(new ChunkKey(_map, x, y)); } }
            }
            if (_work != null) { foreach (var k in _work) { _dirty.Add(k); } _work = null; _columns.Clear(); if (_graph!=null) { _graph.Dispose(); _graph=null; } }
        }
        public bool Step(int columnBudget)
        {
            if (columnBudget <= 0) { throw new ArgumentOutOfRangeException("columnBudget"); }
            if (_work == null)
            {
                if (_dirty.Count == 0) { return false; }
                var queue = new Queue<ChunkKey>(_dirty);
                if (_index==null) { _index=new RebuildIndex(Path.Combine(_root,_map.ToString()),_map); }
                while (queue.Count > 0)
                {
                    var k = queue.Dequeue(); HashSet<ChunkKey> group;
                    if (_groups.TryGetValue(k, out group)) { foreach (var g in group) { if (_dirty.Add(g)) { queue.Enqueue(g); } } }
                    foreach (var g in _index.Region(k)) { if (_dirty.Add(g)) { queue.Enqueue(g); } }
                }
                _work = new List<ChunkKey>(_dirty); _work.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
                _dirty.Clear(); _cursor = 0;
            }
            while (columnBudget-- > 0 && _cursor < _work.Count * 256)
            {
                var k = _work[_cursor / 256]; int index = _cursor++ % 256;
                int x = k.X * 16 + index % 16, y = k.Y * 16 + index / 16;
                if (x < _source.Width && y < _source.Height) { _columns.Add(ColumnBuilder.Build(_source.Read(x, y))); }
            }
            if (_cursor != _work.Count * 256) { return false; }
            if (_graph==null) { _graph=VolumeBuilder.CalculateSteps(_map,_columns,new EdgeBarrier[0]).GetEnumerator(); }
            var watch=System.Diagnostics.Stopwatch.StartNew(); bool finished=false;
            do { if (!_graph.MoveNext()) { finished=true; break; } } while (watch.ElapsedMilliseconds<2);
            if (!finished) { return false; }
            _graph.Dispose(); _graph=null;
            if (_revision == uint.MaxValue) { throw new InvalidOperationException("Enclosure revisions exhausted; restart the session."); }
            _revision++; var completed = new HashSet<ChunkKey>(_work);
            var table = RoomTopology.Build(_map, _work[0].X * 16, _work[0].Y * 16, _revision, true, _columns);
            var obsolete = new List<ChunkKey>();
            foreach (var pair in Tables)
            { foreach (var k in completed) { if (pair.Value.Covers(k.X*16,k.Y*16)) { obsolete.Add(pair.Key); break; } } }
            foreach (var k in obsolete) { Tables.Remove(k); }
            Tables[new ChunkKey(_map,table.X,table.Y)] = table;
            foreach (var k in completed) { _groups[k] = completed; }
            _work = null; _columns.Clear(); return true;
        }
    }
}
