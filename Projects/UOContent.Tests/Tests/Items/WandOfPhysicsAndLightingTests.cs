using System;
using Server;
using Server.Items;
using Server.Mobiles;
using Server.Tests;
using Server.Targeting;
using Xunit;
using Uohd.Physics;
using static Server.Tests.TimerWheelScope;

namespace UOContent.Tests.Items;

[Collection("Sequential Pathfinding Tests")]
public class WandOfPhysicsAndLightingTests
{
    [Theory]
    [InlineData(AccessLevel.Player, false)]
    [InlineData(AccessLevel.GameMaster, false)]
    [InlineData(AccessLevel.Administrator, true)]
    public void OnlyAdministratorCanTargetAndLaunchWithoutConsumingWand(AccessLevel level, bool allowed)
    {
        using var clock = new TimerWheelScope();
        var player = new PlayerMobile(World.NewMobile);
        player.DefaultMobileInit();
        player.AccessLevel = level;
        var map = Map.Maps[1];
        player.MoveToWorld(new Point3D(1500, 1600, map.GetAverageZ(1500, 1600)), map);
        var wand = new WandOfPhysicsAndLighting();
        player.AddItem(new Backpack());
        player.Backpack.DropItem(wand);
        try
        {
            wand.OnDoubleClick(player);
            Assert.Equal(allowed, player.Target != null);
            if (allowed)
            {
                player.Target.Invoke(player, new LandTarget(new Point3D(player.X + 5, player.Y, player.Z), map));
                Assert.Equal(1, PhysicsFireworks.ActiveCount);
                Assert.False(wand.Deleted);
                RunFor((FireworkBurst.MaxTicks + 20) * SpherePhysics.TickMs + 1000);
                Assert.Equal(0, PhysicsFireworks.ActiveCount);
                // Re-use after the cooldown: no charge state is consumed.
                wand.OnDoubleClick(player);
                Assert.NotNull(player.Target);
            }
        }
        finally
        {
            wand.Delete();
            player.Delete();
        }
    }
}
