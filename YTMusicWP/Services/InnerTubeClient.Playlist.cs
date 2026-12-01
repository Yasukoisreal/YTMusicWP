using System;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using System.Threading.Tasks;

namespace YTMusicWP
{
    public static partial class InnerTubeClient
    {
        // -----------------------------------------------------
        // PLAYLIST & LIKE MANAGEMENT (Using WEB_REMIX client)
        // -----------------------------------------------------

        private static bool IsEditSucceeded(JObject json, bool checkStatus = true)
        {
            if (json == null || json["_error"] != null || json["error"] != null) return false;
            if (checkStatus)
            {
                string status = json["status"]?.ToString();
                if (!string.IsNullOrEmpty(status))
                {
                    return status.Equals("STATUS_SUCCEEDED", StringComparison.OrdinalIgnoreCase);
                }
            }
            return true;
        }

        public static async Task<string> CreateYouTubePlaylistAsync(string title, string accessToken)
        {
            try
            {
                if (HasCookieAuth)
                {
                    var extra = new JObject
                    {
                        ["title"] = title,
                        ["privacyStatus"] = "PRIVATE"
                    };
                    var json = await AuthInnerTubePostAsync("playlist/create", extra, accessToken, "WEB_REMIX", "1.20260304.03.00").ConfigureAwait(false);
                    if (IsEditSucceeded(json, checkStatus: false))
                    {
                        string newId = json["playlistId"]?.ToString();
                        if (!string.IsNullOrEmpty(newId)) return newId;
                    }
                }

                // TVHTML5 OAuth tokens are blocked from creating playlists by YouTube API (Precondition failed).
                // WEB_REMIX/ANDROID clients are blocked from using TVHTML5 OAuth tokens (Invalid argument).
                // Data API v3 is disabled for the TVHTML5 OAuth project.
                // Therefore, creating a YouTube playlist is physically impossible with Device Code flow.
                // We must fallback to local playlists if using OAuth.
                await Task.Delay(100).ConfigureAwait(false);
                return "LOCAL_" + System.Guid.NewGuid().ToString("N");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Error: " + ex.Message);
                return null;
            }
        }

        public static async Task<bool> DeleteYouTubePlaylistAsync(string playlistId, string accessToken)
        {
            if (playlistId.StartsWith("LOCAL_")) return true;

            try
            {
                var extra = new JObject { ["playlistId"] = playlistId };
                var json = await AuthInnerTubePostAsync("playlist/delete", extra, accessToken, "TVHTML5", "7.20250312.16.00").ConfigureAwait(false);
                return IsEditSucceeded(json, checkStatus: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Error: " + ex.Message);
                return false;
            }
        }

        public static async Task<bool> RenameYouTubePlaylistAsync(string playlistId, string newTitle, string accessToken)
        {
            if (playlistId.StartsWith("LOCAL_")) return true;
            if (playlistId.StartsWith("VL")) playlistId = playlistId.Substring(2);

            try
            {
                var extra = new JObject
                {
                    ["playlistId"] = playlistId,
                    ["actions"] = new JArray
                    {
                        new JObject
                        {
                            ["action"] = "ACTION_SET_PLAYLIST_NAME",
                            ["playlistName"] = newTitle
                        }
                    }
                };
                var json = await AuthInnerTubePostAsync("browse/edit_playlist", extra, accessToken, "WEB_REMIX", "1.20260304.03.00").ConfigureAwait(false);
                return IsEditSucceeded(json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Error: " + ex.Message);
                return false;
            }
        }

        public static async Task<string> AddToYouTubePlaylistAsync(string playlistId, string videoId, string accessToken)
        {
            if (playlistId.StartsWith("LOCAL_")) return null;
            if (playlistId.StartsWith("VL")) playlistId = playlistId.Substring(2);

            try
            {
                var extra = new JObject
                {
                    ["playlistId"] = playlistId,
                    ["actions"] = new JArray
                    {
                        new JObject
                        {
                            ["action"] = "ACTION_ADD_VIDEO",
                            ["addedVideoId"] = videoId
                        }
                    }
                };
                var json = await AuthInnerTubePostAsync("browse/edit_playlist", extra, accessToken, "WEB_REMIX", "1.20260304.03.00").ConfigureAwait(false);
                
                // Extract the setVideoId returned by YouTube
                if (IsEditSucceeded(json))
                {
                    var editResults = json["playlistEditResults"] as JArray;
                    if (editResults != null && editResults.Count > 0)
                    {
                        string setVideoId = editResults[0]?.SelectToken("playlistEditVideoAddedResultData.setVideoId")?.ToString();
                        return setVideoId ?? "SUCCESS";
                    }
                    return "SUCCESS";
                }
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Error: " + ex.Message);
                return null;
            }
        }

        public static async Task<bool> RemoveFromYouTubePlaylistAsync(string playlistId, string videoId, string setVideoId, string accessToken)
        {
            if (playlistId.StartsWith("LOCAL_")) return true;
            if (playlistId.StartsWith("VL")) playlistId = playlistId.Substring(2);

            try
            {
                var actionObj = new JObject
                {
                    ["action"] = "ACTION_REMOVE_VIDEO",
                    ["removedVideoId"] = videoId
                };
                if (!string.IsNullOrEmpty(setVideoId))
                {
                    actionObj["setVideoId"] = setVideoId;
                }

                var extra = new JObject
                {
                    ["playlistId"] = playlistId,
                    ["actions"] = new JArray { actionObj }
                };
                var json = await AuthInnerTubePostAsync("browse/edit_playlist", extra, accessToken, "WEB_REMIX", "1.20260304.03.00").ConfigureAwait(false);
                return IsEditSucceeded(json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Error: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Moves a playlist item before <paramref name="movedSetVideoIdSuccessor"/> (or to end when null/empty)
        /// via YouTube Music's ACTION_MOVE_VIDEO_BEFORE.
        /// </summary>
        public static async Task<bool> MoveItemYouTubePlaylistAsync(
            string playlistId,
            string setVideoId,
            string movedSetVideoIdSuccessor,
            string accessToken)
        {
            if (string.IsNullOrEmpty(playlistId) || playlistId.StartsWith("LOCAL_") || string.IsNullOrEmpty(setVideoId))
                return false;
            if (playlistId.StartsWith("VL")) playlistId = playlistId.Substring(2);

            try
            {
                var actionObj = new JObject
                {
                    ["action"] = "ACTION_MOVE_VIDEO_BEFORE",
                    ["setVideoId"] = setVideoId
                };
                if (!string.IsNullOrEmpty(movedSetVideoIdSuccessor))
                {
                    actionObj["movedSetVideoIdSuccessor"] = movedSetVideoIdSuccessor;
                }

                var extra = new JObject
                {
                    ["playlistId"] = playlistId,
                    ["actions"] = new JArray { actionObj }
                };
                var json = await AuthInnerTubePostAsync("browse/edit_playlist", extra, accessToken, "WEB_REMIX", "1.20260304.03.00").ConfigureAwait(false);
                return IsEditSucceeded(json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Move error: " + ex.Message);
                return false;
            }
        }

        public static async Task<bool> LikeVideoAsync(string videoId, string accessToken)
        {
            try
            {
                var extra = new JObject
                {
                    ["target"] = new JObject { ["videoId"] = videoId }
                };
                var json = await AuthInnerTubePostAsync("like/like", extra, accessToken, "TVHTML5", "7.20250312.16.00").ConfigureAwait(false);
                return IsEditSucceeded(json, checkStatus: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Error: " + ex.Message);
                return false;
            }
        }

        public static async Task<bool> UnlikeVideoAsync(string videoId, string accessToken)
        {
            try
            {
                var extra = new JObject
                {
                    ["target"] = new JObject { ["videoId"] = videoId }
                };
                var json = await AuthInnerTubePostAsync("like/removelike", extra, accessToken, "TVHTML5", "7.20250312.16.00").ConfigureAwait(false);
                return IsEditSucceeded(json, checkStatus: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Playlist] Error: " + ex.Message);
                return false;
            }
        }
    }
}
