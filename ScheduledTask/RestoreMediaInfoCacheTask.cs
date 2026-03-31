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
    public sealed class RestoreMediaInfoCacheTask : IScheduledTask
    {
        private readonly IFileSystem _fileSystem;

        public RestoreMediaInfoCacheTask(IFileSystem fileSystem)
        {
            _fileSystem = fileSystem;
        }

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var logger = Plugin.Instance.Logger;
            logger.Info("RestoreMeta - Restore task started");

            var directoryService = new DirectoryService(logger, _fileSystem);
            var items = Plugin.Instance.CacheService.GetAllVideoItems()
                .Where(item => !MediaInfoCacheService.HasMediaInfo(item))
                .Where(item => Plugin.Instance.CacheService.HasCacheFile(item, directoryService))
                .ToList();

            double total = items.Count;
            var processed = 0;
            var restored = 0;

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await Plugin.Instance.CacheService
                        .TryRestoreAsync(item, directoryService, false, "Scheduled Restore")
                        .ConfigureAwait(false))
                {
                    restored++;
                }

                processed++;
                progress.Report(total == 0 ? 100 : processed / total * 100);
            }

            progress.Report(100);
            logger.Info("RestoreMeta - Restore task complete. Restored: " + restored);
        }

        public string Category => "RestoreMeta";

        public string Key => "RestoreMetaRestoreMediaInfoCacheTask";

        public string Description => "Restore missing Emby MediaInfo from sidecar JSON cache files.";

        public string Name => "Restore MediaInfo Cache";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return Array.Empty<TaskTriggerInfo>();
        }
    }
}
