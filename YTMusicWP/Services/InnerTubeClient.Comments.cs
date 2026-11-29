using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace YTMusicWP
{
    public static partial class InnerTubeClient
    {
        private const string WebRemixClientVersion = "1.20260304.03.00";
        private const string WebRemixApiKey = "AIzaSyC9XL3ZjWddXya6X74dJoCTL-WEYFDNX30";

        private static async Task<JObject> PostCommentsWebRemixAsync(string endpoint, JObject extraParams, bool allowCookie)
        {
            if (allowCookie && HasCookieAuth)
            {
                return await CookieInnerTubePostAsync(endpoint, extraParams, "WEB_REMIX", WebRemixClientVersion).ConfigureAwait(false);
            }

            string vd = await GetVisitorDataAsync().ConfigureAwait(false);
            var body = new JObject
            {
                ["context"] = BuildMusicContext(vd)
            };
            if (extraParams != null)
            {
                foreach (var prop in extraParams.Properties())
                {
                    body[prop.Name] = prop.Value;
                }
            }

            string url = "https://music.youtube.com/youtubei/v1/" + endpoint + "?key=" + WebRemixApiKey + "&prettyPrint=false";
            var headers = new Dictionary<string, string>
            {
                ["X-YouTube-Client-Name"] = "67",
                ["X-YouTube-Client-Version"] = WebRemixClientVersion,
                ["X-Goog-Api-Format-Version"] = "1"
            };
            return await PostWinrtJsonAsync(url, body, null, headers, isMusic: true).ConfigureAwait(false);
        }

        /// <summary>
        /// Loads the first page of YouTube Music comments for <paramref name="videoId"/>,
        /// resolving the Comments tab continuation token from /next and fetching its first page.
        /// </summary>
        public static async Task<YouTubeCommentsPage> GetCommentsAsync(string videoId, CancellationToken token)
        {
            if (string.IsNullOrEmpty(videoId))
            {
                return new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
            }

            try
            {
                token.ThrowIfCancellationRequested();
                var nextExtra = new JObject { ["videoId"] = videoId };
                var nextJson = await PostCommentsWebRemixAsync("next", nextExtra, allowCookie: true).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                if (nextJson == null || nextJson["_error"] != null || nextJson["error"] != null)
                {
                    return new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
                }

                string tabToken = ExtractCommentsTabToken(nextJson);
                if (string.IsNullOrEmpty(tabToken))
                {
                    return new YouTubeCommentsPage { Status = CommentsLoadStatus.TurnedOff };
                }

                var pageExtra = new JObject { ["continuation"] = tabToken };
                var commentsJson = await PostCommentsWebRemixAsync("next", pageExtra, allowCookie: true).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                if (commentsJson == null || commentsJson["_error"] != null || commentsJson["error"] != null)
                {
                    return new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
                }

                var page = ParseCommentsPage(commentsJson);
                if (page.Header == null && page.Comments.Count == 0)
                {
                    page.Status = CommentsLoadStatus.TurnedOff;
                }
                else
                {
                    page.Status = CommentsLoadStatus.Loaded;
                }
                return page;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
            }
        }

        /// <summary>Loads the next page of comments, a comment thread's replies, or more replies.</summary>
        public static async Task<YouTubeCommentsPage> GetCommentsPageAsync(string continuationToken, CancellationToken token)
        {
            if (string.IsNullOrEmpty(continuationToken))
            {
                return new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
            }

            try
            {
                token.ThrowIfCancellationRequested();
                var extra = new JObject { ["continuation"] = continuationToken };
                var json = await PostCommentsWebRemixAsync("next", extra, allowCookie: true).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                if (json == null || json["_error"] != null || json["error"] != null)
                {
                    return new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
                }

                var page = ParseCommentsPage(json);
                page.Status = CommentsLoadStatus.Loaded;
                return page;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
            }
        }

        public static async Task<bool> PerformCommentActionAsync(string action)
        {
            if (!HasCookieAuth || string.IsNullOrEmpty(action)) return false;

            try
            {
                var extra = new JObject
                {
                    ["actions"] = new JArray(action)
                };
                var resp = await CookieInnerTubePostAsync("comment/perform_comment_action", extra, "WEB_REMIX", WebRemixClientVersion).ConfigureAwait(false);
                return resp != null && resp["_error"] == null && resp["error"] == null;
            }
            catch
            {
                return false;
            }
        }

        public static async Task<Tuple<bool, YouTubeComment>> CreateCommentAsync(string createCommentParams, string commentText)
        {
            if (!HasCookieAuth || string.IsNullOrEmpty(createCommentParams) || string.IsNullOrWhiteSpace(commentText))
            {
                return Tuple.Create<bool, YouTubeComment>(false, null);
            }

            try
            {
                var extra = new JObject
                {
                    ["createCommentParams"] = createCommentParams,
                    ["commentText"] = commentText
                };
                var resp = await CookieInnerTubePostAsync("comment/create_comment", extra, "WEB_REMIX", WebRemixClientVersion).ConfigureAwait(false);
                if (resp == null || resp["_error"] != null || resp["error"] != null)
                {
                    return Tuple.Create<bool, YouTubeComment>(false, null);
                }
                return Tuple.Create(true, ParseCreatedComment(resp));
            }
            catch
            {
                return Tuple.Create<bool, YouTubeComment>(false, null);
            }
        }

        public static async Task<Tuple<bool, YouTubeComment>> CreateCommentReplyAsync(string createReplyParams, string commentText)
        {
            if (!HasCookieAuth || string.IsNullOrEmpty(createReplyParams) || string.IsNullOrWhiteSpace(commentText))
            {
                return Tuple.Create<bool, YouTubeComment>(false, null);
            }

            try
            {
                var extra = new JObject
                {
                    ["createReplyParams"] = createReplyParams,
                    ["commentText"] = commentText
                };
                var resp = await CookieInnerTubePostAsync("comment/create_comment_reply", extra, "WEB_REMIX", WebRemixClientVersion).ConfigureAwait(false);
                if (resp == null || resp["_error"] != null || resp["error"] != null)
                {
                    return Tuple.Create<bool, YouTubeComment>(false, null);
                }
                return Tuple.Create(true, ParseCreatedComment(resp));
            }
            catch
            {
                return Tuple.Create<bool, YouTubeComment>(false, null);
            }
        }

        // ── Parsing (1:1 port of SimpMusic CommentsPageParser) ──

        internal static string ExtractCommentsTabToken(JObject nextJson)
        {
            if (nextJson == null) return null;
            var tabs = nextJson.SelectToken("contents.singleColumnMusicWatchNextResultsRenderer.tabbedRenderer.watchNextTabbedResultsRenderer.tabs") as JArray;
            if (tabs == null) return null;

            for (int i = 0; i < tabs.Count; i++)
            {
                var continuations = tabs[i].SelectToken("tabRenderer.content.sectionListRenderer.continuations") as JArray;
                if (continuations == null) continue;
                for (int j = 0; j < continuations.Count; j++)
                {
                    string cont = continuations[j].SelectToken("reloadContinuationData.continuation")?.ToString();
                    if (!string.IsNullOrEmpty(cont)) return cont;
                }
            }
            return null;
        }

        internal static YouTubeCommentsPage ParseCommentsPage(JObject response)
        {
            var page = new YouTubeCommentsPage();
            if (response == null) return page;

            var entities = ExtractCommentEntities(response);
            var endpoints = response["onResponseReceivedEndpoints"] as JArray;
            if (endpoints == null) return page;

            for (int i = 0; i < endpoints.Count; i++)
            {
                var ep = endpoints[i] as JObject;
                if (ep == null) continue;

                var contObj = (ep["reloadContinuationItemsCommand"] ?? ep["appendContinuationItemsAction"]) as JObject;
                var items = contObj != null ? contObj["continuationItems"] as JArray : null;
                if (items == null) continue;

                for (int k = 0; k < items.Count; k++)
                {
                    var item = items[k] as JObject;
                    if (item == null) continue;

                    var headerRenderer = item["commentsHeaderRenderer"] as JObject;
                    if (headerRenderer != null)
                    {
                        page.Header = ParseCommentsHeader(headerRenderer);
                    }

                    var thread = item["commentThreadRenderer"] as JObject;
                    if (thread != null)
                    {
                        var repliesRenderer = thread.SelectToken("replies.commentRepliesRenderer") as JObject;
                        string repliesLabel = JoinRunsOrSimpleText(FindObjectByKey(repliesRenderer != null ? repliesRenderer["viewReplies"] : null, "text"));
                        string repliesToken = ExtractRepliesToken(repliesRenderer);
                        var vm = thread.SelectToken("commentViewModel.commentViewModel") as JObject;
                        var parsedComment = BuildYouTubeComment(vm, entities, repliesLabel, repliesToken);
                        if (parsedComment != null)
                        {
                            page.Comments.Add(parsedComment);
                        }
                    }

                    var directVm = item["commentViewModel"] as JObject;
                    if (directVm != null)
                    {
                        var parsedReply = BuildYouTubeComment(directVm, entities, null, null);
                        if (parsedReply != null)
                        {
                            page.Comments.Add(parsedReply);
                        }
                    }

                    var contItem = item["continuationItemRenderer"] as JObject;
                    if (contItem != null)
                    {
                        page.NextToken = ExtractContinuationToken(contItem);
                        page.NextLabel = JoinRunsOrSimpleText(FindObjectByKey(contItem["button"], "text"));
                    }
                }
            }

            return page;
        }

        internal static YouTubeComment ParseCreatedComment(JObject response)
        {
            if (response == null) return null;
            var entities = ExtractCommentEntities(response);

            JObject keys = null;
            var actions = response["actions"] as JArray;
            if (actions != null)
            {
                for (int i = 0; i < actions.Count && keys == null; i++)
                {
                    keys = FindObjectContainingKey(actions[i], "commentKey");
                }
            }

            if (keys == null)
            {
                foreach (var kvp in entities)
                {
                    if (kvp.Value != null && kvp.Value["commentEntityPayload"] != null)
                    {
                        keys = new JObject { ["commentKey"] = kvp.Key };
                        break;
                    }
                }
            }

            return BuildYouTubeComment(keys, entities, null, null);
        }

        private static Dictionary<string, JObject> ExtractCommentEntities(JObject response)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var mutations = response.SelectToken("frameworkUpdates.entityBatchUpdate.mutations") as JArray;
            if (mutations == null) return map;

            for (int i = 0; i < mutations.Count; i++)
            {
                var m = mutations[i] as JObject;
                if (m == null) continue;
                string key = m["entityKey"]?.ToString();
                var payload = m["payload"] as JObject;
                if (!string.IsNullOrEmpty(key) && payload != null)
                {
                    map[key] = payload;
                }
            }
            return map;
        }

        private static YouTubeCommentsHeader ParseCommentsHeader(JObject header)
        {
            var box = header.SelectToken("createRenderer.commentSimpleboxRenderer") as JObject;
            var thumbs = box != null ? box.SelectToken("authorThumbnail.thumbnails") as JArray : null;
            string userAvatar = (thumbs != null && thumbs.Count > 0) ? NormalizeAvatarUrl(thumbs[thumbs.Count - 1]["url"]?.ToString()) : null;

            return new YouTubeCommentsHeader
            {
                CountText = NullIfWhiteSpace(JoinRunsOrSimpleText(header["countText"])),
                CountShort = NullIfWhiteSpace(JoinRunsOrSimpleText(header["commentsCount"])),
                CreateParams = box != null ? FindStringByKey(box["submitButton"], "createCommentParams") : null,
                Placeholder = box != null ? NullIfWhiteSpace(JoinRunsOrSimpleText(box["placeholderText"])) : null,
                UserAvatarUrl = userAvatar
            };
        }

        private static YouTubeComment BuildYouTubeComment(
            JObject vm,
            Dictionary<string, JObject> entities,
            string repliesLabel,
            string repliesToken)
        {
            if (vm == null) return null;
            string commentKey = vm["commentKey"]?.ToString();
            if (string.IsNullOrEmpty(commentKey)) return null;

            JObject commentPayload;
            if (!entities.TryGetValue(commentKey, out commentPayload) || commentPayload == null) return null;
            var entity = commentPayload["commentEntityPayload"] as JObject;
            if (entity == null) return null;

            var props = entity["properties"] as JObject;
            string id = vm["commentId"]?.ToString() ?? (props != null ? props["commentId"]?.ToString() : null);
            if (string.IsNullOrEmpty(id)) return null;

            string toolbarStateKey = vm["toolbarStateKey"]?.ToString();
            JObject toolbarStatePayload = null;
            JObject stateObj = null;
            if (!string.IsNullOrEmpty(toolbarStateKey) && entities.TryGetValue(toolbarStateKey, out toolbarStatePayload))
            {
                stateObj = toolbarStatePayload["engagementToolbarStateEntityPayload"] as JObject;
            }

            string toolbarSurfaceKey = vm["toolbarSurfaceKey"]?.ToString();
            JObject toolbarSurfacePayload = null;
            JObject surfaceObj = null;
            if (!string.IsNullOrEmpty(toolbarSurfaceKey) && entities.TryGetValue(toolbarSurfaceKey, out toolbarSurfacePayload))
            {
                surfaceObj = toolbarSurfacePayload["engagementToolbarSurfaceEntityPayload"] as JObject;
            }

            var author = entity["author"] as JObject;
            var toolbar = entity["toolbar"] as JObject;
            string likeCount = toolbar != null ? (toolbar["likeCountNotliked"]?.ToString() ?? "") : "";
            string likeCountLiked = (toolbar != null ? toolbar["likeCountLiked"]?.ToString() : null) ?? likeCount;

            string rawLikeState = stateObj != null ? stateObj["likeState"]?.ToString() : null;
            CommentLikeState likeState = CommentLikeState.None;
            if (string.Equals(rawLikeState, "TOOLBAR_LIKE_STATE_LIKED", StringComparison.Ordinal))
                likeState = CommentLikeState.Liked;
            else if (string.Equals(rawLikeState, "TOOLBAR_LIKE_STATE_DISLIKED", StringComparison.Ordinal))
                likeState = CommentLikeState.Disliked;

            return new YouTubeComment
            {
                Id = id,
                Author = author != null ? (author["displayName"]?.ToString() ?? "") : "",
                AuthorAvatarUrl = author != null ? NormalizeAvatarUrl(author["avatarThumbnailUrl"]?.ToString()) : null,
                AuthorChannelId = author != null ? author["channelId"]?.ToString() : null,
                IsVerified = author != null && author["isVerified"] != null && author["isVerified"].Type == JTokenType.Boolean && (bool)author["isVerified"],
                IsCreator = author != null && author["isCreator"] != null && author["isCreator"].Type == JTokenType.Boolean && (bool)author["isCreator"],
                Text = props != null ? (props.SelectToken("content.content")?.ToString() ?? "") : "",
                PublishedTime = props != null ? (props["publishedTime"]?.ToString() ?? "") : "",
                LikeCount = likeCount,
                LikeCountLiked = likeCountLiked,
                LikeState = likeState,
                IsHearted = stateObj != null && string.Equals(stateObj["heartState"]?.ToString(), "TOOLBAR_HEART_STATE_HEARTED", StringComparison.Ordinal),
                IsPinned = vm["pinnedText"] != null && vm["pinnedText"].Type != JTokenType.Null,
                RepliesLabel = repliesLabel,
                RepliesToken = repliesToken,
                LikeAction = surfaceObj != null ? ExtractCommentAction(surfaceObj["likeCommand"]) : null,
                UnlikeAction = surfaceObj != null ? ExtractCommentAction(surfaceObj["unlikeCommand"]) : null,
                DislikeAction = surfaceObj != null ? ExtractCommentAction(surfaceObj["dislikeCommand"]) : null,
                UndislikeAction = surfaceObj != null ? ExtractCommentAction(surfaceObj["undislikeCommand"]) : null,
                ReplyParams = surfaceObj != null ? FindStringByKey(surfaceObj["replyCommand"], "createReplyParams") : null,
                ReplyPlaceholder = surfaceObj != null ? JoinRunsOrSimpleText(FindObjectByKey(surfaceObj["replyCommand"], "placeholderText")) : null
            };
        }

        private static string ExtractRepliesToken(JObject repliesRenderer)
        {
            if (repliesRenderer == null) return null;
            foreach (string key in new[] { "subThreads", "contents" })
            {
                var arr = repliesRenderer[key] as JArray;
                if (arr == null) continue;
                for (int i = 0; i < arr.Count; i++)
                {
                    var contItem = arr[i]["continuationItemRenderer"] as JObject;
                    string tok = ExtractContinuationToken(contItem);
                    if (!string.IsNullOrEmpty(tok)) return tok;
                }
            }
            return null;
        }

        private static string ExtractContinuationToken(JObject contItem)
        {
            if (contItem == null) return null;
            return FindStringByKey(contItem["continuationEndpoint"], "token")
                ?? FindStringByKey(contItem["button"], "token");
        }

        private static string ExtractCommentAction(JToken command)
        {
            if (command == null) return null;
            var ep = FindObjectByKey(command, "performCommentActionEndpoint");
            return FindStringByKey(ep, "action");
        }

        private static string NormalizeAvatarUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            return url.StartsWith("//") ? ("https:" + url) : url;
        }

        private static string NullIfWhiteSpace(string s)
        {
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        private static string JoinRunsOrSimpleText(JToken token)
        {
            var obj = token as JObject;
            if (obj == null) return null;

            var simple = obj["simpleText"];
            if (simple != null && simple.Type == JTokenType.String)
            {
                return simple.ToString();
            }

            var runs = obj["runs"] as JArray;
            if (runs == null || runs.Count == 0) return null;

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < runs.Count; i++)
            {
                var t = runs[i]?["text"];
                if (t != null && t.Type == JTokenType.String) sb.Append(t.ToString());
            }
            string joined = sb.ToString();
            return string.IsNullOrWhiteSpace(joined) ? null : joined;
        }

        private static string FindStringByKey(JToken token, string key)
        {
            if (token == null) return null;
            var obj = token as JObject;
            if (obj != null)
            {
                var direct = obj[key];
                if (direct != null && direct.Type == JTokenType.String)
                {
                    return direct.ToString();
                }
                foreach (var prop in obj.Properties())
                {
                    string found = FindStringByKey(prop.Value, key);
                    if (found != null) return found;
                }
                return null;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    string found = FindStringByKey(arr[i], key);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static JObject FindObjectByKey(JToken token, string key)
        {
            if (token == null) return null;
            var obj = token as JObject;
            if (obj != null)
            {
                var direct = obj[key] as JObject;
                if (direct != null) return direct;
                foreach (var prop in obj.Properties())
                {
                    var found = FindObjectByKey(prop.Value, key);
                    if (found != null) return found;
                }
                return null;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    var found = FindObjectByKey(arr[i], key);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static JObject FindObjectContainingKey(JToken token, string key)
        {
            if (token == null) return null;
            var obj = token as JObject;
            if (obj != null)
            {
                if (obj[key] != null) return obj;
                foreach (var prop in obj.Properties())
                {
                    var found = FindObjectContainingKey(prop.Value, key);
                    if (found != null) return found;
                }
                return null;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    var found = FindObjectContainingKey(arr[i], key);
                    if (found != null) return found;
                }
            }
            return null;
        }
    }
}
