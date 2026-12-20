using System;
using System.IO;

namespace Uohd.WorldModels
{
    public readonly struct ModelSearch
    {
        public readonly bool Ready;
        public readonly string Identity, Path;

        public ModelSearch(bool ready, string identity, string path)
        {
            Ready = ready;
            Identity = identity;
            Path = path;
        }
    }

    public enum ModelLoadStatus { None, Loaded, Missing, Corrupt }

    public readonly struct ModelLoadState
    {
        public readonly string AttemptedIdentity, Path;
        public readonly ModelLoadStatus Status;
        public readonly bool FromDisk;
        // Retain the current payload across cache hits, independently of the static facade.
        internal readonly WorldModelData Data;

        public ModelLoadState(string attemptedIdentity, string path, ModelLoadStatus status,
            bool fromDisk, WorldModelData data = null)
        {
            AttemptedIdentity = attemptedIdentity;
            Path = path;
            Status = status;
            FromDisk = fromDisk;
            Data = data;
        }

        public static ModelLoadState InMemory(WorldModelData data)
        {
            return new ModelLoadState(null, null, ModelLoadStatus.None, false, data);
        }
    }

    public readonly struct ModelLoadResult
    {
        public readonly ModelLoadState State;
        public readonly Exception Error;
        public WorldModelData Data => State.Data;
        public ModelLoadStatus Status => State.Status;

        public ModelLoadResult(in ModelLoadState state, Exception error = null)
        {
            State = state;
            Error = error;
        }
    }

    public static class WorldModelLoader
    {
        // Paths are supplied by adapters. Resolution never consults the environment,
        // current directory or filesystem. A ready server search can find no file.
        public static ModelSearch Resolve(string environmentDirectory, string clientDataDirectory,
            bool serverDataReady, string serverModelPath)
        {
            if (!string.IsNullOrEmpty(environmentDirectory))
            {
                return new ModelSearch(true, "env:" + environmentDirectory, Path.Combine(environmentDirectory, "models.bin"));
            }
            if (!string.IsNullOrEmpty(clientDataDirectory))
            {
                return new ModelSearch(true, "client:" + clientDataDirectory,
                    Path.Combine(clientDataDirectory, "world_models", "models.bin"));
            }
            return serverDataReady
                ? new ModelSearch(true, "server:" + serverModelPath, serverModelPath)
                : default(ModelSearch);
        }

        public static bool ShouldAttempt(in ModelSearch search, in ModelLoadState previous)
        {
            return search.Ready && (previous.Status == ModelLoadStatus.None ||
                !string.Equals(search.Identity, previous.AttemptedIdentity, StringComparison.Ordinal));
        }

        // A null stream or missing path means Missing. Error is reported on the
        // failing attempt only, so callers need not log the same failure each step.
        public static ModelLoadResult Ensure<TState>(in ModelSearch search, in ModelLoadState previous,
            TState state, Func<TState, string, Stream> open)
        {
            // Removing an override before server startup leaves the search pending
            // again. Returning to that override later must trigger a fresh attempt.
            if (!search.Ready)
            {
                return new ModelLoadResult(ModelLoadState.InMemory(previous.FromDisk ? null : previous.Data));
            }
            if (!ShouldAttempt(search, previous)) { return new ModelLoadResult(previous); }

            WorldModelData fallback = previous.FromDisk ? null : previous.Data;
            if (!string.IsNullOrEmpty(search.Path))
            {
                try
                {
                    using (Stream stream = open(state, search.Path))
                    {
                        if (stream != null)
                        {
                            WorldModelData data = WorldModelData.Load(stream);
                            return new ModelLoadResult(new ModelLoadState(search.Identity, search.Path,
                                ModelLoadStatus.Loaded, true, data));
                        }
                    }
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) when (ex is InvalidDataException || ex is IOException ||
                    ex is UnauthorizedAccessException || ex is ArgumentException || ex is OverflowException ||
                    ex is NotSupportedException || ex is System.Security.SecurityException)
                {
                    return new ModelLoadResult(new ModelLoadState(search.Identity, search.Path,
                        ModelLoadStatus.Corrupt, false, fallback), ex);
                }
            }
            return new ModelLoadResult(new ModelLoadState(search.Identity, search.Path,
                ModelLoadStatus.Missing, false, fallback));
        }
    }
}
