# RestoreMeta

`RestoreMeta` 是一个 Emby 插件，用来保护已经生成的 `MediaInfo` 不被“刷新元数据”或媒体库扫描轻易刷掉。

它主要面向 `strm` 等依赖远端探测的媒体场景。`MediaInfo` 一旦被 Emby 生成出来，插件会尽快备份到 sidecar JSON；当条目被刷新或重扫后，如果 `MediaInfo` 丢失，插件会自动尝试恢复。

这里说的 `MediaInfo` 指的是 Emby 内部保存的媒体流、时长、分辨率、章节等信息，不是 `nfo`。

## 适用场景

- `strm` 直链媒体首次探测耗时较高
- 刷新元数据后，视频时长、流信息、章节等被重置
- 希望把 `MediaInfo` 持久化下来，避免反复 probe

## 功能概览

- 自动备份
  当 Emby 为视频生成 `MediaInfo` 后，插件会自动落盘备份
- 自动恢复
  当刷新元数据、媒体库扫描或条目重建导致 `MediaInfo` 丢失时，插件会自动恢复
- 手动兜底
  提供两个计划任务，用于全库补齐和排查
- 可视化设置
  可在 Emby 插件页面决定是否启用自动备份、自动恢复等功能

## 安装

1. 下载或编译得到 `RestoreMeta.dll`
2. 放入 Emby 的插件目录
3. 重启 Emby Server
4. 在 Emby 后台的插件页面确认 `RestoreMeta` 已加载

## 使用方式

安装后，插件默认即可工作。

推荐的使用方式是：

1. 保持自动备份开启
2. 保持自动恢复开启
3. 首次安装后手动执行一次 `Persist MediaInfo Cache`
4. 之后让插件自动处理日常新增、刷新与恢复

## 设置项

- `Auto Backup`
  自动备份新生成的 `MediaInfo`
- `Auto Restore`
  自动恢复被刷新或扫描刷掉的 `MediaInfo`
- `Watch Playback Start`
  使用播放启动事件更快捕捉刚刚生成的 `MediaInfo`
- `Watch Duration Minutes`
  最近触发过的条目保留在观察队列中的时间
- `Watch Poll Interval Seconds`
  后台观察器的轮询频率
- `MediaInfoJsonRootFolder`
  可选。留空时默认将 sidecar JSON 写在媒体文件同目录
- `DeleteCacheOnItemRemoved`
  可选。删除媒体条目时是否一并删除对应缓存文件

## 计划任务

- `Persist MediaInfo Cache`
  将当前库里已经存在的 `MediaInfo` 统一备份到 sidecar JSON
- `Restore MediaInfo Cache`
  将当前库里缺失的 `MediaInfo` 从 sidecar JSON 恢复回来

## 注意事项

- 本插件只处理 `MediaInfo` 持久化与恢复，不处理 `nfo`
- sidecar JSON 是插件自己的缓存文件，不是媒体管理器通用元数据格式
- 如果你关闭自动备份或自动恢复，建议配合计划任务使用

## 致谢

`RestoreMeta` 在设计思路和部分实现上借鉴了 `StrmAssistant`（神医助手）


上游项目：

- https://github.com/sjtuross/StrmAssistant

详细说明见 [NOTICE.md](./NOTICE.md)。

## 免责声明

本项目仅用于增强合法部署的 Emby Server 的使用体验。
