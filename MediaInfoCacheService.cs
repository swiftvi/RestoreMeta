using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Dto;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace RestoreMeta
{
    public sealed class MediaInfoCacheService
    {
        private const string MediaInfoFileExtension = "-mediainfo.json";

        private readonly ILogger _logger;
        private readonly ILibraryManager _libraryManager;
        private readonly IItemRepository _itemRepository;
        private readonly IFileSystem _fileSystem;
        private readonly IJsonSerializer _jsonSerializer;
        private readonly Func<string> _jsonRootFolderAccessor;

        private sealed class MediaInfoSnapshot
        {
            public MediaSourceInfo MediaSourceInfo { get; set; }
            public List<ChapterInfo> Chapters { get; set; } = new List<ChapterInfo>();
        }

        public MediaInfoCacheService(ILogger logger, ILibraryManager libraryManager, IItemRepository itemRepository,
            IFileSystem fileSystem, IJsonSerializer jsonSerializer, Func<string> jsonRootFolderAccessor)
        {
            _logger = logger;
            _libraryManager = libraryManager;
            _itemRepository = itemRepository;
            _fileSystem = fileSystem;
            _jsonSerializer = jsonSerializer;
            _jsonRootFolderAccessor = jsonRootFolderAccessor;
        }

        public void IgnoreJsonSidecars(ILibraryMonitor libraryMonitor)
        {
            try
            {
                var implementations = Assembly.Load("Emby.Server.Implementations");
                var monitorType = implementations.GetType("Emby.Server.Implementations.IO.LibraryMonitor");
                var field = monitorType?.GetField("_alwaysIgnoreExtensions",
                    BindingFlags.Instance | BindingFlags.NonPublic);

                if (field?.GetValue(libraryMonitor) is string[] current &&
                    !current.Contains(".json", StringComparer.OrdinalIgnoreCase))
                {
                    var next = new string[current.Length + 1];
                    Array.Copy(current, next, current.Length);
                    next[next.Length - 1] = ".json";
                    field.SetValue(libraryMonitor, next);
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("RestoreMeta - Failed to add .json to ignored library monitor extensions");
                _logger.Debug(ex.Message);
                _logger.Debug(ex.StackTrace);
            }
        }

        public static bool HasMediaInfo(BaseItem item)
        {
            if (item == null) return false;
            if (!item.RunTimeTicks.HasValue) return false;
            if (item.Size == 0) return false;

            return item.GetMediaStreams().Any(stream =>
                stream.Type == MediaStreamType.Video || stream.Type == MediaStreamType.Audio);
        }

        public List<Video> GetAllVideoItems()
        {
            return _libraryManager.GetItemList(new InternalItemsQuery
                {
                    HasPath = true,
                    MediaTypes = new[] { MediaType.Video }
                })
                .OfType<Video>()
                .Where(IsSupportedVideo)
                .ToList();
        }

        public bool HasCacheFile(Video item, IDirectoryService directoryService)
        {
            var file = directoryService.GetFile(GetJsonPath(item));
            return file?.Exists == true;
        }

        public string GetJsonPath(BaseItem item)
        {
            var jsonRootFolder = (_jsonRootFolderAccessor?.Invoke() ?? string.Empty).Trim();
            var relativeFolder = item.ContainingFolderPath;

            if (!string.IsNullOrEmpty(jsonRootFolder) && Path.IsPathRooted(item.ContainingFolderPath))
            {
                relativeFolder = Path.GetRelativePath(Path.GetPathRoot(item.ContainingFolderPath) ?? string.Empty,
                    item.ContainingFolderPath);
            }

            return !string.IsNullOrEmpty(jsonRootFolder)
                ? Path.Combine(jsonRootFolder, relativeFolder, item.FileNameWithoutExtension + MediaInfoFileExtension)
                : Path.Combine(item.ContainingFolderPath, item.FileNameWithoutExtension + MediaInfoFileExtension);
        }

        public Task<bool> PersistAsync(Video item, IDirectoryService directoryService, bool overwrite,
            string source)
        {
            if (!IsSupportedVideo(item)) return Task.FromResult(false);

            var current = _libraryManager.GetItemById(item.InternalId) as Video ?? item;
            if (!IsSupportedVideo(current) || !HasMediaInfo(current)) return Task.FromResult(false);

            var path = GetJsonPath(current);
            var file = directoryService.GetFile(path);
            if (!overwrite && file?.Exists == true) return Task.FromResult(false);

            try
            {
                var libraryOptions = _libraryManager.GetLibraryOptions(current);
                var mediaSources = current.GetMediaSources(false, false, libraryOptions);
                if (mediaSources == null || mediaSources.Count == 0) return Task.FromResult(false);

                var chapters = _itemRepository.GetChapters(current) ?? new List<ChapterInfo>();
                var snapshots = mediaSources
                    .Select(mediaSource => new MediaInfoSnapshot
                    {
                        MediaSourceInfo = mediaSource,
                        Chapters = chapters
                    })
                    .ToList();

                foreach (var snapshot in snapshots)
                {
                    snapshot.MediaSourceInfo.Id = null;
                    snapshot.MediaSourceInfo.ItemId = null;
                    snapshot.MediaSourceInfo.Path = null;

                    foreach (var subtitle in (snapshot.MediaSourceInfo.MediaStreams ?? new List<MediaStream>()).Where(stream =>
                                 stream.IsExternal &&
                                 stream.Type == MediaStreamType.Subtitle &&
                                 stream.Protocol == MediaProtocol.File))
                    {
                        subtitle.Path = _fileSystem.GetFileInfo(subtitle.Path).Name;
                    }

                    foreach (var chapter in snapshot.Chapters)
                    {
                        chapter.ImageTag = null;
                    }
                }

                var parentDirectory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parentDirectory))
                {
                    Directory.CreateDirectory(parentDirectory);
                }

                _jsonSerializer.SerializeToFile(snapshots, path);
                _logger.Info("RestoreMeta - Persisted MediaInfo (" + source + "): " + path);
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                _logger.Error("RestoreMeta - Persist failed (" + source + "): " + path);
                _logger.Error(ex.Message);
                _logger.Debug(ex.StackTrace);
                return Task.FromResult(false);
            }
        }

        public async Task<bool> TryRestoreAsync(Video item, IDirectoryService directoryService, bool ignoreFileChange,
            string source)
        {
            if (!IsSupportedVideo(item) || HasMediaInfo(item)) return false;

            var current = _libraryManager.GetItemById(item.InternalId) as Video ?? item;
            if (HasMediaInfo(current)) return false;

            var path = GetJsonPath(current);
            var file = directoryService.GetFile(path);
            if (file?.Exists != true) return false;

            try
            {
                var snapshots = await _jsonSerializer
                    .DeserializeFromFileAsync<List<MediaInfoSnapshot>>(path)
                    .ConfigureAwait(false);
                var snapshot = snapshots?.FirstOrDefault(s => s?.MediaSourceInfo?.RunTimeTicks.HasValue == true);

                if (snapshot?.MediaSourceInfo == null) return false;
                if (!ignoreFileChange && HasFileChanged(current, directoryService)) return false;

                foreach (var subtitle in (snapshot.MediaSourceInfo.MediaStreams ?? new List<MediaStream>()).Where(stream =>
                             stream.IsExternal &&
                             stream.Type == MediaStreamType.Subtitle &&
                             stream.Protocol == MediaProtocol.File))
                {
                    subtitle.Path = Path.Combine(current.ContainingFolderPath,
                        _fileSystem.GetFileInfo(subtitle.Path).Name);
                }

                _itemRepository.SaveMediaStreams(current.InternalId, snapshot.MediaSourceInfo.MediaStreams,
                    CancellationToken.None);

                current.Size = snapshot.MediaSourceInfo.Size.GetValueOrDefault();
                current.RunTimeTicks = snapshot.MediaSourceInfo.RunTimeTicks;
                current.Container = snapshot.MediaSourceInfo.Container;
                current.TotalBitrate = snapshot.MediaSourceInfo.Bitrate.GetValueOrDefault();

                var videoStream = snapshot.MediaSourceInfo.MediaStreams
                    .Where(stream => stream.Type == MediaStreamType.Video && stream.Width.HasValue &&
                                     stream.Height.HasValue)
                    .OrderByDescending(stream => (long)stream.Width.Value * stream.Height.Value)
                    .FirstOrDefault();

                if (videoStream != null)
                {
                    current.Width = videoStream.Width.GetValueOrDefault();
                    current.Height = videoStream.Height.GetValueOrDefault();
                }

                _libraryManager.UpdateItems(new List<BaseItem> { current }, null,
                    ItemUpdateType.MetadataImport, false, false, null, CancellationToken.None);

                _itemRepository.SaveChapters(current.InternalId, true, snapshot.Chapters ?? new List<ChapterInfo>());

                _logger.Info("RestoreMeta - Restored MediaInfo (" + source + "): " + path);
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("RestoreMeta - Restore failed (" + source + "): " + path);
                _logger.Error(ex.Message);
                _logger.Debug(ex.StackTrace);
                return false;
            }
        }

        public void DeleteCache(Video item, IDirectoryService directoryService, string source)
        {
            if (!IsSupportedVideo(item)) return;

            var path = GetJsonPath(item);
            var file = directoryService.GetFile(path);
            if (file?.Exists != true) return;

            try
            {
                _fileSystem.DeleteFile(path);
                _logger.Info("RestoreMeta - Deleted MediaInfo cache (" + source + "): " + path);

                var jsonRootFolder = (_jsonRootFolderAccessor?.Invoke() ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(jsonRootFolder)) return;

                var normalizedRoot = _fileSystem.GetFullPath(jsonRootFolder).TrimEnd(Path.DirectorySeparatorChar);
                var currentDirectory =
                    _fileSystem.GetFullPath(_fileSystem.GetDirectoryName(path) ?? string.Empty);

                while (!string.IsNullOrEmpty(currentDirectory) &&
                       !string.Equals(currentDirectory, normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
                       IsDirectoryEmpty(currentDirectory))
                {
                    _fileSystem.DeleteDirectory(currentDirectory, false);
                    currentDirectory = Path.GetDirectoryName(currentDirectory);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("RestoreMeta - Delete cache failed (" + source + "): " + path);
                _logger.Error(ex.Message);
                _logger.Debug(ex.StackTrace);
            }
        }

        private static bool IsSupportedVideo(Video item)
        {
            return item != null && !item.IsFolder && !string.IsNullOrWhiteSpace(item.Path);
        }

        private static bool HasFileChanged(BaseItem item, IDirectoryService directoryService)
        {
            if (!item.IsFileProtocol) return false;

            var file = directoryService.GetFile(item.Path);
            return file != null && item.HasDateModifiedChanged(file.LastWriteTimeUtc);
        }

        private bool IsDirectoryEmpty(string path)
        {
            return !Directory.EnumerateFileSystemEntries(path).Any();
        }
    }
}
