using System.IO;

namespace Server.Commands
{
    // Apply only the three missing lower ladder flights, using decoration's duplicate checks.
    public static class RepairBarracksLadders
    {
        public static void Initialize()
        {
            CommandSystem.Register("RepairBarracksLadders", AccessLevel.Administrator, OnCommand);
        }

        [Usage("RepairBarracksLadders")]
        [Description("Adds the missing lower barracks ladder flights on Felucca and Trammel; safe to repeat.")]
        private static void OnCommand(CommandEventArgs e)
        {
            var path = Path.Combine(Core.BaseDirectory, "Data", "Decoration", "Britannia", "uohd-barracks-ladders.cfg");
            if (!File.Exists(path))
            {
                e.Mobile.SendMessage("Missing uohd-barracks-ladders.cfg. Run task shared:sync first.");
                return;
            }

            var maps = new[] { Map.Felucca, Map.Trammel };
#if NETFRAMEWORK
            Decorate.GenerateFromFile("deco", path, maps);
            e.Mobile.SendMessage("Barracks ladder repair applied; existing lower flights were preserved.");
#else
            var count = 0;
            foreach (var list in DecorationList.ReadAll(path))
            {
                count += list.Generate(maps);
            }
            e.Mobile.SendMessage($"Barracks ladder repair: {count} lower flights added; existing flights were preserved.");
#endif
        }
    }
}
