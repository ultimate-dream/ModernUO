using Uohd.Dances;
using Uohd.Physics;

namespace Server.Misc
{
    public static class Animations
    {
        public static void AnimateRequest(Mobile from, string actionName)
        {
            if (DistantFixtures.Handle(from, actionName) || from.HandleFlightRequest(actionName))
            {
                return;
            }

            if (JumpWire.TryRequest(actionName, out bool moving, out int x, out int y))
            {
                from.RequestJump(moving, x, y);
                return;
            }

            if (Server.Movement.Movement.IsWetSupportAt(from.Map, from.Location))
            {
                return;
            }

            byte dance = DanceWire.Action(actionName);
            if (dance != 0)
            {
                PlayDance(from, dance);
                return;
            }

            var action = actionName switch
            {
                "bow"         => 32,
                "salute"      => 33,
                "lookaround"  => 5,
                "handsonhips" => 6,
                _             => 0
            };

            if (action > 0 && from.Alive && !from.Mounted && from.Body.IsHuman)
            {
                from.Animate(action, 5, 1, true, false, 0);
            }
        }

        private static void PlayDance(Mobile from, byte dance)
        {
            if (!from.Alive || from.Mounted || from.Flying || from.Warmode || !from.Body.IsHuman || from.Map == null)
            {
                return;
            }

            from.ProcessDelta();
            byte[] packet = DanceWire.Play((uint)from.Serial, dance);

            foreach (var state in from.Map.GetClientsInRange(from.Location))
            {
                if (state.Mobile?.CanSee(from) == true)
                {
                    state.Mobile.ProcessDelta();
                    state.Send(packet);
                }
            }
        }
    }
}
