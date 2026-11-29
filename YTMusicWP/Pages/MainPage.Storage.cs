using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using YTMusicWP.Models;
using YTMusicWP.Services;

namespace YTMusicWP
{
    public sealed partial class MainPage
    {
        public class AppStorageStats
        {
            public ulong DownloadedBytes { get; set; }
            public int DownloadedCount { get; set; }
            public ulong ImageCacheBytes { get; set; }
            public int ImageCacheCount { get; set; }
            public ulong TempStreamBytes { get; set; }
            public int TempStreamCount { get; set; }
            public ulong DataCacheBytes { get; set; }
            public int DataCacheCount { get; set; }

            public ulong TotalBytes
            {
                get { return DownloadedBytes + ImageCacheBytes + TempStreamBytes + DataCacheBytes; }
            }
        }

        public static string FormatFileSize(ulong bytes)
        {
            if (bytes < 1024)
                return bytes + " B";
            if (bytes < 1024 * 1024)
                return (bytes / 1024.0).ToString("F1") + " KB";
            if (bytes < 1024 * 1024 * 1024)
                return (bytes / (1024.0 * 1024.0)).ToString("F1") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2") + " GB";
        }

        public async Task<AppStorageStats> CalculateStorageStatsAsync()
        {
            var stats = new AppStorageStats();

            try
            {
                // 1. Scan LocalFolder
                var localFolder = ApplicationData.Current.LocalFolder;
                var localFiles = await localFolder.GetFilesAsync();

                foreach (var file in localFiles)
                {
                    var props = await file.GetBasicPropertiesAsync();
                    ulong size = props.Size;
                    string nameLower = file.Name.ToLowerInvariant();

                    if (nameLower.EndsWith(".m4a") && !nameLower.StartsWith("temp_play_"))
                    {
                        stats.DownloadedBytes += size;
                        stats.DownloadedCount++;
                    }
                    else if (nameLower.StartsWith("thumb_"))
                    {
                        // Group offline cover artwork with downloaded songs
                        stats.DownloadedBytes += size;
                    }
                    else if (nameLower.EndsWith(".jpg") || nameLower.EndsWith(".jpeg") || nameLower.EndsWith(".png") || nameLower.EndsWith(".webp"))
                    {
                        stats.ImageCacheBytes += size;
                        stats.ImageCacheCount++;
                    }
                    else if (nameLower.StartsWith("temp_play_") || nameLower.StartsWith("temp_live_buf_") || nameLower.EndsWith(".tmp") || nameLower.EndsWith(".tagging"))
                    {
                        stats.TempStreamBytes += size;
                        stats.TempStreamCount++;
                    }
                    else if (nameLower.EndsWith(".json") || nameLower.EndsWith(".xml") || nameLower.EndsWith(".txt"))
                    {
                        stats.DataCacheBytes += size;
                        stats.DataCacheCount++;
                    }
                    else
                    {
                        stats.DataCacheBytes += size;
                        stats.DataCacheCount++;
                    }
                }
            }
            catch { }

            try
            {
                // 2. Scan TemporaryFolder
                var tempFolder = ApplicationData.Current.TemporaryFolder;
                var tempFiles = await tempFolder.GetFilesAsync();

                foreach (var file in tempFiles)
                {
                    var props = await file.GetBasicPropertiesAsync();
                    stats.TempStreamBytes += props.Size;
                    stats.TempStreamCount++;
                }
            }
            catch { }

            return stats;
        }

        public async Task UpdateStorageDisplayAsync()
        {
            try
            {
                if (SettingsPanel.StorageLoadingRing != null) SettingsPanel.StorageLoadingRing.IsActive = true;
                if (SettingsPanel.StorageLoadingRing != null) SettingsPanel.StorageLoadingRing.Visibility = Visibility.Visible;

                var stats = await CalculateStorageStatsAsync();

                if (SettingsPanel.StorageTotalText != null)
                    SettingsPanel.StorageTotalText.Text = FormatFileSize(stats.TotalBytes) + " Used";

                if (SettingsPanel.StorageDownloadsSizeText != null)
                    SettingsPanel.StorageDownloadsSizeText.Text = FormatFileSize(stats.DownloadedBytes);

                if (SettingsPanel.StorageDownloadsCountText != null)
                    SettingsPanel.StorageDownloadsCountText.Text = "(" + stats.DownloadedCount + " songs)";

                if (SettingsPanel.StorageImagesSizeText != null)
                    SettingsPanel.StorageImagesSizeText.Text = FormatFileSize(stats.ImageCacheBytes);

                if (SettingsPanel.StorageImagesCountText != null)
                    SettingsPanel.StorageImagesCountText.Text = "(" + stats.ImageCacheCount + " files)";

                if (SettingsPanel.StorageTempSizeText != null)
                    SettingsPanel.StorageTempSizeText.Text = FormatFileSize(stats.TempStreamBytes);

                if (SettingsPanel.StorageTempCountText != null)
                    SettingsPanel.StorageTempCountText.Text = "(" + stats.TempStreamCount + " files)";

                if (SettingsPanel.StorageDataSizeText != null)
                    SettingsPanel.StorageDataSizeText.Text = FormatFileSize(stats.DataCacheBytes);
            }
            catch { }
            finally
            {
                if (SettingsPanel.StorageLoadingRing != null)
                {
                    SettingsPanel.StorageLoadingRing.IsActive = false;
                    SettingsPanel.StorageLoadingRing.Visibility = Visibility.Collapsed;
                }
            }
        }

        public async Task<int> CleanImageCacheInternalAsync()
        {
            int count = 0;
            try
            {
                var folder = ApplicationData.Current.LocalFolder;
                var files = await folder.GetFilesAsync();
                foreach (var file in files)
                {
                    string name = file.Name.ToLowerInvariant();
                    if (name.StartsWith("thumb_")) continue; // Preserve offline downloaded covers
                    if (name.StartsWith("tile_")) continue; // Preserve active live tile assets
                    if (name.EndsWith(".jpg") || name.EndsWith(".jpeg") || name.EndsWith(".png") || name.EndsWith(".webp"))
                    {
                        try { await file.DeleteAsync(); count++; } catch { }
                    }
                }
            }
            catch { }
            return count;
        }

        public async Task<int> CleanTempStreamsInternalAsync()
        {
            int count = 0;
            try
            {
                var folder = ApplicationData.Current.LocalFolder;
                var files = await folder.GetFilesAsync();
                foreach (var file in files)
                {
                    string name = file.Name.ToLowerInvariant();
                    if (name.StartsWith("temp_play_") || name.StartsWith("temp_live_buf_") || name.EndsWith(".tmp") || name.EndsWith(".tagging"))
                    {
                        try { await file.DeleteAsync(); count++; } catch { }
                    }
                }
            }
            catch { }

            try
            {
                var tempFolder = ApplicationData.Current.TemporaryFolder;
                var files = await tempFolder.GetFilesAsync();
                foreach (var file in files)
                {
                    try { await file.DeleteAsync(); count++; } catch { }
                }
            }
            catch { }

            return count;
        }

        public async Task<int> CleanAllCacheInternalAsync()
        {
            int count = 0;
            count += await CleanImageCacheInternalAsync();
            count += await CleanTempStreamsInternalAsync();

            // Clear YouTube browse/sub caches (safe: keeps user playlists & offline downloads & favorites/history)
            try
            {
                var f1 = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_playlists_cache.json");
                await f1.DeleteAsync();
                count++;
            }
            catch { }

            try
            {
                var f2 = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_subs_cache.json");
                await f2.DeleteAsync();
                count++;
            }
            catch { }

            return count;
        }

        private async Task LoadFavoritesAsync()
        {
            if (favoriteTracks.Count > 0) return;
            try
            {
                var tracks = await YTMusicWP.Services.DatabaseHelper.GetFavoritesAsync();
                favoriteTracks.Clear();
                if (tracks.Count > 0)
                {
                    foreach (var t in tracks) favoriteTracks.Add(t);
                }
                else
                {
                    var localSettings = ApplicationData.Current.LocalSettings;
                    bool isMigrated = localSettings.Values.ContainsKey("FavoritesMigrated_v1");
                    if (!isMigrated && YTMusicWP.Services.DatabaseHelper.IsReady)
                    {
                        // Migrate from JSON if SQLite is empty
                        StorageFolder folder = ApplicationData.Current.LocalFolder;
                        try
                        {
                            StorageFile file = await folder.GetFileAsync("favorites.json");
                            string json = await FileIO.ReadTextAsync(file);
                            JArray array = JArray.Parse(json);
                            foreach (var item in array)
                            {
                                var t = new YouTubeTrack
                                {
                                    VideoId = item["VideoId"]?.ToString(),
                                    Title = item["Title"]?.ToString(),
                                    ChannelName = item["ChannelName"]?.ToString(),
                                    ThumbnailUrl = GetSquareThumbnail(item["ThumbnailUrl"]?.ToString())
                                };
                                favoriteTracks.Add(t);
                                await YTMusicWP.Services.DatabaseHelper.AddFavoriteAsync(t);
                            }
                            localSettings.Values["FavoritesMigrated_v1"] = true;
                        }
                        catch (System.IO.FileNotFoundException)
                        {
                            localSettings.Values["FavoritesMigrated_v1"] = true;
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private async Task LoadHistoryAsync()
        {
            if (historyTracks.Count > 0) return;
            try
            {
                var tracks = await YTMusicWP.Services.DatabaseHelper.GetHistoryAsync(50); // increased from 20 for better history
                historyTracks.Clear();
                if (tracks.Count > 0)
                {
                    foreach (var t in tracks) historyTracks.Add(t);
                }
                else
                {
                    var localSettings = ApplicationData.Current.LocalSettings;
                    bool isMigrated = localSettings.Values.ContainsKey("HistoryMigrated_v1");
                    if (!isMigrated && YTMusicWP.Services.DatabaseHelper.IsReady)
                    {
                        // Migrate from JSON
                        StorageFolder folder = ApplicationData.Current.LocalFolder;
                        try
                        {
                            StorageFile file = await folder.GetFileAsync("history.json");
                            string json = await FileIO.ReadTextAsync(file);
                            JArray array = JArray.Parse(json);
                            foreach (var item in array)
                            {
                                var t = new YouTubeTrack
                                {
                                    VideoId = item["VideoId"]?.ToString(),
                                    Title = item["Title"]?.ToString(),
                                    ChannelName = item["ChannelName"]?.ToString(),
                                    ChannelId = item["ChannelId"]?.ToString(),
                                    ThumbnailUrl = GetSquareThumbnail(item["ThumbnailUrl"]?.ToString())
                                };
                                historyTracks.Add(t);
                                await YTMusicWP.Services.DatabaseHelper.AddOrUpdateHistoryAsync(t);
                            }
                            localSettings.Values["HistoryMigrated_v1"] = true;
                        }
                        catch (System.IO.FileNotFoundException)
                        {
                            localSettings.Values["HistoryMigrated_v1"] = true;
                        }
                        catch { }
                    }
                }
                RefreshHomeHistorySections();
            }
            catch { }
        }

        private static readonly HashSet<string> _attemptedThumbnailUpgradeIds = new HashSet<string>();

        /// <summary>
        /// Asynchronously upgrade any 16:9 YouTube video thumbnails (i.ytimg.com) in Favorites
        /// to genuine 1:1 square YouTube Music album art (googleusercontent.com).
        /// </summary>
        public async Task UpgradeCachedThumbnailsAsync()
        {
            if (!IsInternetAvailable()) return;

            bool hasUpdated = false;
            try
            {
                int count = 0;
                foreach (var track in favoriteTracks.ToList())
                {
                    if (count >= 5) break;
                    if (string.IsNullOrEmpty(track.VideoId)) continue;
                    if (_attemptedThumbnailUpgradeIds.Contains(track.VideoId)) continue;

                    if (!string.IsNullOrEmpty(track.ThumbnailUrl) && (track.ThumbnailUrl.Contains("i.ytimg.com") || !track.ThumbnailUrl.Contains("googleusercontent.com")))
                    {
                        _attemptedThumbnailUpgradeIds.Add(track.VideoId);
                        count++;

                        string squareArt = await InnerTubeClient.GetSquareArtworkForTrackAsync(track.Title, track.ChannelName, track.ThumbnailUrl);
                        if (!string.IsNullOrEmpty(squareArt) && squareArt.Contains("googleusercontent.com"))
                        {
                            track.ThumbnailUrl = squareArt;
                            hasUpdated = true;
                            var _ = YTMusicWP.Services.DatabaseHelper.AddFavoriteAsync(track);
                        }
                    }
                }

                if (hasUpdated)
                {
                    SaveFavoritesAsync();
                    TileService.UpdateRecommendations(homeTracks, favoriteTracks, historyTracks, 5);
                }
            }
            catch { }
        }

        private async Task LoadDownloadsAsync()
        {
            try
            {
                var files = await ApplicationData.Current.LocalFolder.GetFilesAsync();
                var downloadedMap = await DatabaseHelper.GetDownloadedMapAsync();

                // FIX #4: Smart diff — chỉ thêm/xóa item thay đổi, tránh UI flicker
                var currentFileNames = new HashSet<string>();
                // [OPT] Build existing-ID set once → O(1) lookup instead of O(n) .Any()
                var existingMap = new Dictionary<string, YouTubeTrack>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in downloadedTracks) existingMap[t.VideoId] = t;

                foreach (var file in files)
                {
                    if (file.Name.EndsWith(".m4a") && !file.Name.StartsWith("temp_play_"))
                    {
                        var props = await file.GetBasicPropertiesAsync();
                        if (props.Size == 0)
                        {
                            // Skip recently created 0-byte files so active background downloads aren't deleted mid-flight
                            if ((DateTimeOffset.UtcNow - props.DateModified).TotalMinutes > 2)
                            {
                                try { await file.DeleteAsync(); } catch { }
                            }
                            continue;
                        }

                        currentFileNames.Add(file.Name);
                        string localId = "LOCAL:" + file.Name;
                        YouTubeTrack existingTrack;
                        if (!existingMap.TryGetValue(localId, out existingTrack))
                        {
                            DownloadedEntity meta;
                            if (downloadedMap.TryGetValue(file.Name, out meta))
                            {
                                downloadedTracks.Add(meta.ToYouTubeTrack());
                            }
                            else
                            {
                                downloadedTracks.Add(new YouTubeTrack
                                {
                                    VideoId = localId,
                                    Title = file.Name.Replace(".m4a", ""),
                                    ChannelName = "Offline Track",
                                    ThumbnailUrl = "ms-appx:///Assets/Square71x71Logo.scale-240.png"
                                });
                            }
                        }
                        else
                        {
                            // Backfill metadata if existing item had placeholder metadata
                            DownloadedEntity meta;
                            if (downloadedMap.TryGetValue(file.Name, out meta))
                            {
                                if (existingTrack.ChannelName == "Offline Track" && !string.IsNullOrEmpty(meta.ChannelName))
                                {
                                    existingTrack.ChannelName = meta.ChannelName;
                                    existingTrack.Title = meta.Title;
                                    existingTrack.ThumbnailUrl = meta.ThumbnailUrl;
                                }
                            }
                        }
                    }
                }

                // Xóa các track đã bị xóa khỏi ổ đĩa (chỉ xử lý LOCAL: tracks)
                for (int i = downloadedTracks.Count - 1; i >= 0; i--)
                {
                    if (!downloadedTracks[i].VideoId.StartsWith("LOCAL:")) continue;
                    string fileName = downloadedTracks[i].VideoId.Substring(6); // "LOCAL:".Length = 6
                    if (!currentFileNames.Contains(fileName))
                    {
                        downloadedTracks.RemoveAt(i);
                        var ignored = DatabaseHelper.RemoveDownloadedAsync(fileName);
                    }
                }
            }
            catch { }
        }

        private async Task LoadPlaylistsAsync()
        {
            if (userPlaylists.Count > 0) return;
            try
            {
                StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync("playlists.json");
                string json = await FileIO.ReadTextAsync(file);
                JArray pArray = JArray.Parse(json);
                userPlaylists.Clear();
                foreach (var pObj in pArray)
                {
                    UserPlaylist up = new UserPlaylist { Name = pObj["Name"]?.ToString() };
                    var tArray = pObj["Tracks"] as JArray;
                    if (tArray != null)
                    {
                        foreach (var item in tArray)
                        {
                            up.Tracks.Add(new YouTubeTrack
                            {
                                VideoId = item["VideoId"]?.ToString(),
                                Title = item["Title"]?.ToString(),
                                ChannelName = item["ChannelName"]?.ToString(),
                                ThumbnailUrl = item["ThumbnailUrl"]?.ToString()
                            });
                        }
                    }
                    userPlaylists.Add(up);
                }
            }
            catch { }
        }

        private static readonly System.Threading.SemaphoreSlim _jsonSaveGate = new System.Threading.SemaphoreSlim(1, 1);

        internal static async Task WriteLocalJsonAtomicAsync(string fileName, string content)
        {
            await _jsonSaveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                StorageFile tmpFile = null;
                try
                {
                    tmpFile = await ApplicationData.Current.LocalFolder.CreateFileAsync(fileName + ".tmp", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(tmpFile, content);
                    await tmpFile.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
                }
                catch
                {
                    if (tmpFile != null)
                    {
                        try { await tmpFile.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                    }
                }
            }
            finally
            {
                _jsonSaveGate.Release();
            }
        }

        private async Task SavePlaylistsAsync()
        {
            try
            {
                var snapshot = userPlaylists.ToList();
                JArray pArray = new JArray();
                foreach (var p in snapshot)
                {
                    JObject pObj = new JObject();
                    pObj["Name"] = p.Name;
                    JArray tArray = new JArray();
                    foreach (var t in p.Tracks.ToList())
                    {
                        JObject tObj = new JObject();
                        tObj["VideoId"] = t.VideoId; tObj["Title"] = t.Title;
                        tObj["ChannelName"] = t.ChannelName; tObj["ThumbnailUrl"] = t.ThumbnailUrl;
                        tArray.Add(tObj);
                    }
                    pObj["Tracks"] = tArray;
                    pArray.Add(pObj);
                }
                await WriteLocalJsonAtomicAsync("playlists.json", pArray.ToString());
            }
            catch { }
        }

        private void OpenCreatePlaylistDialog_Click(object sender, RoutedEventArgs e)
        {
            NewPlaylistNameTextBox.Text = "";
            Services.MotionHelper.ShowDialog(CreatePlaylistDialog, CreatePlaylistCard);
        }

    }
}
