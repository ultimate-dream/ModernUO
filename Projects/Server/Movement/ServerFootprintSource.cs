using System;
using Uohd.World;
using Uohd.WorldModels;
using Server.Logging;

namespace Server.Movement;

public readonly struct ServerFootprintSource : IFootprintSource
{
    private static readonly ILogger _logger = LogFactory.GetLogger(typeof(ServerFootprintSource));
    private static string _directory;
    private static ModelSearch _search;

    public int WalkOverhangTiles => WorldModelCollision.WalkOverhangTiles;
    public bool ModelsLoaded => WorldModelCollision.Loaded;
    public bool TryGetModel(int graphic, out CompiledWorldModel model) =>
        WorldModelCollision.TryGetModel(graphic, out model);
    public uint[] GetCollisionRows(int graphic) => Shapes.Rows(graphic, Shapes.Purpose.Collide);

    internal static void EnsureWorldModels()
    {
        var directory = Environment.GetEnvironmentVariable("UOHD_WORLD_MODELS_DIRECTORY");
        bool ready = ServerConfiguration.HasDataDirectories;
        if (string.IsNullOrEmpty(directory)) { directory = ready ? string.Empty : null; }

        // Cache path resolution only. Clear and in-memory injections reset the catalog's own load state.
        if (directory != _directory)
        {
            var path = directory == string.Empty ? Core.FindDataFile("world_models/models.bin", false) : null;
            _search = WorldModelLoader.Resolve(directory, null, ready, path);
            _directory = directory;
        }

        var result = WorldModelCollision.Ensure(_search);
        if (result.Error != null)
        {
            _logger.Warning(result.Error, "Could not load world collision models from {Path}", _search.Path);
        }
    }
}
