using Uohd.Physics;

namespace Server.Misc
{
    public static class Animations
    {
        public static void AnimateRequest(Mobile from, string actionName)
        {
            if (JumpWire.TryRequest(actionName, out bool moving, out int x, out int y))
            {
                from.RequestJump(moving, x, y);
                return;
            }

            if (Server.Movement.Movement.IsWetSupportAt(from.Map, from.Location))
            {
                return;
            }

            var action = actionName switch
            {
                "bow"    => 32,
                "salute" => 33,
                _        => 0
            };

            if (action > 0 && from.Alive && !from.Mounted && from.Body.IsHuman)
            {
                from.Animate(action, 5, 1, true, false, 0);
            }
        }
    }
}
