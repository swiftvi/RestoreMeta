using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Querying;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RestoreMeta
{
    [Flags]
    public enum WatchMode
    {
        None = 0,
        Backup = 1,
        Restore = 2
    }

    public sealed class AutoSyncService : IDisposable
    {
        private sealed class WatchEntry
        {
            public long ItemId { get; set; }
            public WatchMode Mode { get; set; }
            public DateTimeOffset ExpireAtUtc { get; set; }
            public string Source { get; set; }
        }

        private readonly ILogger _logger;
        private readonly ILibraryManager _libraryManager;
        private readonly IFileSystem _fileSystem;
        private readonly MediaInfoCacheService _cacheService;
        private readonly Func<PluginOptions> _optionsAccessor;
        private readonly ConcurrentDictionary<long, WatchEntry> _watchEntries =
            new ConcurrentDictionary<long, WatchEntry>();

        private CancellationTokenSource _cancellationTokenSource;
        private Task _backgroundTask;

        public AutoSyncService(ILogger logger, ILibraryManager libraryManager, IFileSystem fileSystem,
            MediaInfoCacheService cacheService, Func<PluginOptions> optionsAccessor)
        {
            _logger = logger;
            _libraryManager = libraryManager;
            _fileSystem = fileSystem;
            _cacheService = cacheService;
            _optionsAccessor = optionsAccessor;
        }

        public void Start()
        {
            if (_backgroundTask != null && !_backgroundTask.IsCompleted) return;

            _cancellationTokenSource = new CancellationTokenSource();
            _backgroundTask = Task.Run(() => RunAsync(_cancellationTokenSource.Token));
        }

        public void Watch(long itemId, WatchMode mode, string source)
        {
            if (itemId <= 0 || mode == WatchMode.None) return;

            var options = _optionsAccessor();
            var expireAtUtc = DateTimeOffset.UtcNow.AddMinutes(options.WatchDurationMinutes);

            _watchEntries.AddOrUpdate(itemId,
                _ => new WatchEntry
                {
                    ItemId = itemId,
                    Mode = mode,
                    ExpireAtUtc = expireAtUtc,
                    Source = source
                },
                (_, existing) =>
                {
                    existing.Mode |= mode;
                    existing.ExpireAtUtc = expireAtUtc;
                    existing.Source = source;
                    return existing;
                });
        }

        public void QueueLibraryRestoreSweep(BaseItem item, string source)
        {
            if (item == null || !item.IsTopParent) return;
            if (!_optionsAccessor().AutoRestoreEnabled) return;

            Task.Run(async () =>
            {
                try
                {
                    var directoryService = new DirectoryService(_logger, _fileSystem);
                    var query = new InternalItemsQuery
                    {
                        Recursive = true,
                        AncestorIds = new[] { item.InternalId },
                        HasPath = true,
                        MediaTypes = new[] { MediaType.Video }
                    };

                    var descendants = _libraryManager.GetItemList(query).OfType<Video>().ToList();
                    var queued = 0;

                    foreach (var video in descendants)
                    {
                        if (MediaInfoCacheService.HasMediaInfo(video)) continue;
                        if (!_cacheService.HasCacheFile(video, directoryService)) continue;

                        Watch(video.InternalId, WatchMode.Restore, source);
                        queued++;
                    }

                    _logger.Info("RestoreMeta - Queued library restore sweep ({0}): {1} item(s)", source, queued);
                }
                catch (Exception ex)
                {
                    _logger.Error("RestoreMeta - Library restore sweep failed (" + source + ")");
                    _logger.Error(ex.Message);
                    _logger.Debug(ex.StackTrace);
                }

                await Task.CompletedTask.ConfigureAwait(false);
            });
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            _logger.Info("RestoreMeta - Auto sync watcher started");

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await ProcessWatchEntries(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error("RestoreMeta - Auto sync watcher loop failed");
                    _logger.Error(ex.Message);
                    _logger.Debug(ex.StackTrace);
                }

                var delaySeconds = _optionsAccessor().PollIntervalSeconds;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
            }

            _logger.Info("RestoreMeta - Auto sync watcher stopped");
        }

        private async Task ProcessWatchEntries(CancellationToken cancellationToken)
        {
            if (_watchEntries.IsEmpty) return;

            var directoryService = new DirectoryService(_logger, _fileSystem);
            var options = _optionsAccessor();
            var now = DateTimeOffset.UtcNow;

            foreach (var kvp in _watchEntries.ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();

                var entry = kvp.Value;

                if (entry.ExpireAtUtc <= now)
                {
                    _watchEntries.TryRemove(entry.ItemId, out _);
                    continue;
                }

                var video = _libraryManager.GetItemById(entry.ItemId) as Video;
                if (video == null || string.IsNullOrWhiteSpace(video.Path))
                {
                    _watchEntries.TryRemove(entry.ItemId, out _);
                    continue;
                }

                var remainingMode = entry.Mode;

                if (options.AutoRestoreEnabled && remainingMode.HasFlag(WatchMode.Restore))
                {
                    if (!MediaInfoCacheService.HasMediaInfo(video))
                    {
                        if (await _cacheService
                                .TryRestoreAsync(video, directoryService, false, "Auto Watch Restore: " + entry.Source)
                                .ConfigureAwait(false))
                        {
                            remainingMode &= ~WatchMode.Restore;
                        }
                    }
                    else
                    {
                        remainingMode &= ~WatchMode.Restore;
                    }
                }

                if (options.AutoBackupEnabled && remainingMode.HasFlag(WatchMode.Backup))
                {
                    if (MediaInfoCacheService.HasMediaInfo(video))
                    {
                        if (await _cacheService
                                .PersistAsync(video, directoryService, true, "Auto Watch Backup: " + entry.Source)
                                .ConfigureAwait(false) || _cacheService.HasCacheFile(video, directoryService))
                        {
                            remainingMode &= ~WatchMode.Backup;
                        }
                    }
                }

                if (remainingMode == WatchMode.None)
                {
                    _watchEntries.TryRemove(entry.ItemId, out _);
                }
                else
                {
                    entry.Mode = remainingMode;
                }
            }
        }

        public void Dispose()
        {
            try
            {
                _cancellationTokenSource?.Cancel();
            }
            catch
            {
                // ignored
            }
        }
    }
}
