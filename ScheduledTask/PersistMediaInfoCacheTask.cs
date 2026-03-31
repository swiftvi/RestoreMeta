using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RestoreMeta.ScheduledTask
{
    public sealed class PersistMediaInfoCacheTask : IScheduledTask
    {
        private readonly IFileSystem _fileSystem;

        public PersistMediaInfoCacheTask(IFileSystem fileSystem)
        {
            _fileSystem = fileSystem;
        }

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var logger = Plugin.Instance.Logger;
            logger.Info("RestoreMeta - Persist task started");

            var directoryService = new DirectoryService(logger, _fileSystem);
            var items = Plugin.Instance.CacheService.GetAllVideoItems();

            double total = items.Count;
            var processed = 0;
            var persisted = 0;

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await Plugin.Instance.CacheService
                        .PersistAsync(item, directoryService, false, "Scheduled Persist")
                        .ConfigureAwait(false))
                {
                    persisted++;
                }

                processed++;
                progress.Report(total == 0 ? 100 : processed / total * 100);
            }

            progress.Report(100);
            logger.Info("RestoreMeta - Persist task complete. Persisted: " + persisted);
        }

        public string Category => "RestoreMeta";

        public string Key => "RestoreMetaPersistMediaInfoCacheTask";

        public string Description => "Persist existing Emby MediaInfo into sidecar JSON cache files.";

        public string Name => "Persist MediaInfo Cache";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return Array.Empty<TaskTriggerInfo>();
        }
    }
}
