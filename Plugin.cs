using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Events;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using System;

namespace RestoreMeta
{
    public sealed class Plugin : BasePluginSimpleUI<PluginOptions>
    {
        private readonly Guid _id = new Guid("1a136349-f9be-4b7c-9bfb-87fd1ee6621c");

        private readonly ILibraryManager _libraryManager;
        private readonly IProviderManager _providerManager;
        private readonly ISessionManager _sessionManager;
        private readonly IFileSystem _fileSystem;

        public static Plugin Instance { get; private set; }

        public ILogger Logger { get; }
        public MediaInfoCacheService CacheService { get; }
        public AutoSyncService AutoSyncService { get; }

        public Plugin(IApplicationHost applicationHost, IApplicationPaths applicationPaths, ILogManager logManager,
            ILibraryManager libraryManager, IProviderManager providerManager, ISessionManager sessionManager,
            IFileSystem fileSystem, IItemRepository itemRepository, IJsonSerializer jsonSerializer,
            ILibraryMonitor libraryMonitor)
            : base(applicationHost)
        {
            Instance = this;
            Logger = logManager.GetLogger(Name);
            _libraryManager = libraryManager;
            _providerManager = providerManager;
            _sessionManager = sessionManager;
            _fileSystem = fileSystem;

            CacheService = new MediaInfoCacheService(Logger, libraryManager, itemRepository, fileSystem,
                jsonSerializer, () => GetOptions().MediaInfoJsonRootFolder);
            AutoSyncService = new AutoSyncService(Logger, libraryManager, fileSystem, CacheService, GetOptions);
            CacheService.IgnoreJsonSidecars(libraryMonitor);
            AutoSyncService.Start();

            _libraryManager.ItemAdded += OnItemAdded;
            _libraryManager.ItemRemoved += OnItemRemoved;
            _providerManager.RefreshCompleted += OnRefreshCompleted;
            _sessionManager.PlaybackStart += OnPlaybackStart;

            Logger.Info("RestoreMeta loaded");
        }

        public override Guid Id => _id;

        public sealed override string Name => "RestoreMeta";

        public override string Description =>
            "Persist and restore Emby MediaInfo sidecar cache so metadata refresh does not wipe media streams.";

        protected override void OnOptionsSaved(PluginOptions options)
        {
            Logger.Info("RestoreMeta - AutoBackupEnabled: {0}", options.AutoBackupEnabled);
            Logger.Info("RestoreMeta - AutoRestoreEnabled: {0}", options.AutoRestoreEnabled);
            Logger.Info("RestoreMeta - WatchPlaybackStartEnabled: {0}", options.WatchPlaybackStartEnabled);
            Logger.Info("RestoreMeta - WatchDurationMinutes: {0}", options.WatchDurationMinutes);
            Logger.Info("RestoreMeta - PollIntervalSeconds: {0}", options.PollIntervalSeconds);
            Logger.Info("RestoreMeta - MediaInfoJsonRootFolder: {0}",
                string.IsNullOrWhiteSpace(options.MediaInfoJsonRootFolder) ? "EMPTY" : options.MediaInfoJsonRootFolder);
            Logger.Info("RestoreMeta - DeleteCacheOnItemRemoved: {0}", options.DeleteCacheOnItemRemoved);

            base.OnOptionsSaved(options);
        }

        private async void OnItemAdded(object sender, ItemChangeEventArgs e)
        {
            if (!(e.Item is Video video) || video.IsFolder) return;

            var directoryService = new DirectoryService(Logger, _fileSystem);
            var options = GetOptions();

            try
            {
                if (options.AutoBackupEnabled && MediaInfoCacheService.HasMediaInfo(video))
                {
                    await CacheService.PersistAsync(video, directoryService, true, "ItemAdded Persist")
                        .ConfigureAwait(false);
                }

                if (options.AutoRestoreEnabled && !MediaInfoCacheService.HasMediaInfo(video))
                {
                    await CacheService.TryRestoreAsync(video, directoryService, true, "ItemAdded Restore")
                        .ConfigureAwait(false);
                }

                if (options.AutoBackupEnabled && !MediaInfoCacheService.HasMediaInfo(video))
                {
                    AutoSyncService.Watch(video.InternalId, WatchMode.Backup, "ItemAdded");
                }

                if (options.AutoRestoreEnabled && !MediaInfoCacheService.HasMediaInfo(video))
                {
                    AutoSyncService.Watch(video.InternalId, WatchMode.Restore, "ItemAdded");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("RestoreMeta - ItemAdded processing failed: " + video.Path);
                Logger.Error(ex.Message);
                Logger.Debug(ex.StackTrace);
            }
        }

        private async void OnRefreshCompleted(object sender, GenericEventArgs<RefreshProgressInfo> e)
        {
            if (e.Argument?.Item == null) return;

            var directoryService = new DirectoryService(Logger, _fileSystem);
            var options = GetOptions();

            try
            {
                if (e.Argument.Item.IsTopParent && options.AutoRestoreEnabled)
                {
                    AutoSyncService.QueueLibraryRestoreSweep(e.Argument.Item, "TopParent RefreshCompleted");
                }

                if (!(e.Argument.Item is Video video) || video.IsFolder) return;

                if (options.AutoBackupEnabled && MediaInfoCacheService.HasMediaInfo(video))
                {
                    await CacheService.PersistAsync(video, directoryService, true, "RefreshCompleted Persist")
                        .ConfigureAwait(false);
                }

                if (options.AutoRestoreEnabled && !MediaInfoCacheService.HasMediaInfo(video))
                {
                    await CacheService.TryRestoreAsync(video, directoryService, false, "RefreshCompleted Restore")
                        .ConfigureAwait(false);
                }

                if (options.AutoBackupEnabled && !MediaInfoCacheService.HasMediaInfo(video))
                {
                    AutoSyncService.Watch(video.InternalId, WatchMode.Backup, "RefreshCompleted");
                }

                if (options.AutoRestoreEnabled && !MediaInfoCacheService.HasMediaInfo(video))
                {
                    AutoSyncService.Watch(video.InternalId, WatchMode.Restore, "RefreshCompleted");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("RestoreMeta - RefreshCompleted processing failed: " + e.Argument?.Item?.Path);
                Logger.Error(ex.Message);
                Logger.Debug(ex.StackTrace);
            }
        }

        private void OnItemRemoved(object sender, ItemChangeEventArgs e)
        {
            if (!GetOptions().DeleteCacheOnItemRemoved) return;
            if (!(e.Item is Video video) || video.IsFolder) return;

            var directoryService = new DirectoryService(Logger, _fileSystem);
            CacheService.DeleteCache(video, directoryService, "ItemRemoved");
        }

        private async void OnPlaybackStart(object sender, PlaybackProgressEventArgs e)
        {
            var options = GetOptions();
            if (!options.AutoBackupEnabled || !options.WatchPlaybackStartEnabled) return;
            if (!(e.Item is Video video) || video.IsFolder) return;

            var directoryService = new DirectoryService(Logger, _fileSystem);

            try
            {
                if (MediaInfoCacheService.HasMediaInfo(video))
                {
                    await CacheService.PersistAsync(video, directoryService, true, "PlaybackStart Persist")
                        .ConfigureAwait(false);
                }
                else
                {
                    AutoSyncService.Watch(video.InternalId, WatchMode.Backup, "PlaybackStart");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("RestoreMeta - PlaybackStart processing failed: " + video.Path);
                Logger.Error(ex.Message);
                Logger.Debug(ex.StackTrace);
            }
        }
    }
}
