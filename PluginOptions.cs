using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;
using System.ComponentModel;

namespace RestoreMeta
{
    public class PluginOptions : EditableOptionsBase
    {
        [DisplayName("Editor")]
        public override string EditorTitle => "RestoreMeta";

        [DisplayName("Auto Backup")]
        [Description("Automatically persist MediaInfo to sidecar JSON as soon as it becomes available.")]
        [Required]
        public bool AutoBackupEnabled { get; set; } = true;

        [DisplayName("Auto Restore")]
        [Description("Automatically restore MediaInfo from sidecar JSON after refresh, scan, or item rebuild.")]
        [Required]
        public bool AutoRestoreEnabled { get; set; } = true;

        [DisplayName("Watch Playback Start")]
        [Description("Use playback start events as a trigger to detect freshly generated MediaInfo and persist it immediately.")]
        [Required]
        public bool WatchPlaybackStartEnabled { get; set; } = true;

        [DisplayName("Watch Duration Minutes")]
        [Description("How long RestoreMeta should keep watching recently touched items for fresh MediaInfo or restore opportunities.")]
        [Required]
        [MinValue(1)]
        [MaxValue(240)]
        public int WatchDurationMinutes { get; set; } = 30;

        [DisplayName("Watch Poll Interval Seconds")]
        [Description("Polling interval used by the background watcher for recent items.")]
        [Required]
        [MinValue(2)]
        [MaxValue(60)]
        public int PollIntervalSeconds { get; set; } = 5;

        public string MediaInfoJsonRootFolder { get; set; } = string.Empty;

        public bool DeleteCacheOnItemRemoved { get; set; } = false;
    }
}
