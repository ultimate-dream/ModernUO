using System;
using System.Diagnostics;
using Server;
using Server.Engines.Pathing.Cache;
using Server.Tests;
using Server.Tests.Terrain;
using Xunit;
using Xunit.Abstractions;
using Walk = Server.Movement.Movement;

namespace UOContent.Tests.Movement;

[Collection("Sequential Pathfinding Tests")]
public class SharedMovementPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void WarmLiveStepsProbesAndSweeps()
    {
        using var terrain = TestTerrain.Scope();
        var map = Map.Maps[1];
        var loc = new Point3D(1500, 1600, 0);
        TestTerrain.AddStatic(loc.X + 1, loc.Y, TestTiles.Floor, 0);
        var walker = new WalkerStub();
        var floor = new Item(TestTiles.Floor) { Movable = false };
        try
        {
            walker.MoveToWorld(loc, map);
            floor.MoveToWorld(new Point3D(loc.X + 1, loc.Y + 1, 0), map);
            Walk.EnsureFootprints();
            Measure("diagonal steps", 20000, () => Walk.CheckMovement(walker, map, loc, Direction.Down, out var z) && z == 0);
            Measure("eight-direction masks", 5000, () => StepProbe.ComputeMaskAt(map, loc.X, loc.Y, 0).WalkMask == 255);
            Measure("six-unit sweeps", 5000, () => Walk.CanSweepFine(map, loc, 0, 0, 6, 0, 6));
        }
        finally
        {
            floor.Delete();
            walker.Delete();
        }
    }

    private void Measure(string operation, int count, Func<bool> run)
    {
        for (int i = 0; i < 1000; ++i) { Assert.True(run()); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        int successes = 0;
        for (int i = 0; i < count; ++i)
        {
            if (run()) { ++successes; }
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"{operation}: {count} in {elapsed.TotalMilliseconds:F3} ms, {allocated} allocated bytes");
        Assert.Equal(count, successes);
        Assert.Equal(0, allocated);
        // A generous ceiling catches runaway scans on slower CI hosts.
        Assert.True(elapsed < TimeSpan.FromSeconds(5), operation);
    }
}
