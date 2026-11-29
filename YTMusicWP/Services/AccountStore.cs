using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace YTMusicWP.Services
{
    /// <summary>
    /// The YouTube identities the user has added (<see cref="YouTubeAccount"/>), each with the cookie session it
    /// belongs to. Kept in a file rather than LocalSettings: a cookie string alone is several KB and LocalSettings
    /// values are limited to 8 KB. The active identity is also mirrored into the GoogleCookieString /
    /// GoogleSAPISID / GoogleAuthUser / GooglePageId settings that InnerTubeClient loads at startup.
    /// </summary>
    public static class AccountStore
    {
        private const string FileName = "yt_accounts.json";
        private const string ActiveKeySetting = "ActiveAccountKey";

        private static readonly object _listLock = new object();
        private static readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private static List<YouTubeAccount> _accounts = new List<YouTubeAccount>();
        private static bool _loaded;

        public static IReadOnlyList<YouTubeAccount> Accounts
        {
            get
            {
                lock (_listLock)
                {
                    return _accounts.ToList();
                }
            }
        }

        public static string ActiveKey
        {
            get
            {
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    return s.ContainsKey(ActiveKeySetting) ? s[ActiveKeySetting] as string : null;
                }
                catch { return null; }
            }
            set
            {
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    if (value == null) s.Remove(ActiveKeySetting); else s[ActiveKeySetting] = value;
                }
                catch { }
            }
        }

        public static YouTubeAccount Active
        {
            get
            {
                string key = ActiveKey;
                if (key == null) return null;
                lock (_listLock)
                {
                    return _accounts.FirstOrDefault(a => a.Key == key);
                }
            }
        }

        public static async Task LoadAsync()
        {
            if (_loaded) return;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_loaded) return;
                try
                {
                    var file = await ApplicationData.Current.LocalFolder.GetFileAsync(FileName);
                    string json = await FileIO.ReadTextAsync(file);
                    var list = new List<YouTubeAccount>();
                    foreach (var t in JArray.Parse(json))
                    {
                        var o = t as JObject;
                        if (o == null) continue;
                        var a = new YouTubeAccount
                        {
                            Name = (string)o["name"],
                            Handle = (string)o["handle"],
                            Email = (string)o["email"],
                            AvatarUrl = (string)o["avatar"],
                            AuthUser = (int?)o["authUser"] ?? 0,
                            PageId = (string)o["pageId"],
                            GaiaId = (string)o["gaiaId"],
                            CookieString = (string)o["cookie"],
                            Sapisid = (string)o["sapisid"]
                        };
                        if (!string.IsNullOrEmpty(a.CookieString) && !string.IsNullOrEmpty(a.Sapisid)) list.Add(a);
                    }
                    lock (_listLock)
                    {
                        _accounts = list;
                    }
                    _loaded = true;
                }
                catch (System.IO.FileNotFoundException)
                {
                    _loaded = true;
                }
                catch { }
            }
            finally
            {
                _gate.Release();
            }
        }

        public static async Task SaveAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                List<YouTubeAccount> snapshot;
                lock (_listLock)
                {
                    snapshot = _accounts.ToList();
                }

                // Built by hand: Newtonsoft's reflection-based serialization of app types throws
                // TypeAccessException on Windows Phone 8.1
                var array = new JArray();
                foreach (var a in snapshot)
                {
                    array.Add(new JObject
                    {
                        ["name"] = a.Name,
                        ["handle"] = a.Handle,
                        ["email"] = a.Email,
                        ["avatar"] = a.AvatarUrl,
                        ["authUser"] = a.AuthUser,
                        ["pageId"] = a.PageId,
                        ["gaiaId"] = a.GaiaId,
                        ["cookie"] = a.CookieString,
                        ["sapisid"] = a.Sapisid
                    });
                }
                string tmpName = FileName + ".tmp";
                StorageFile tmpFile = null;
                try
                {
                    tmpFile = await ApplicationData.Current.LocalFolder.CreateFileAsync(tmpName, CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(tmpFile, array.ToString(Formatting.None));
                    await tmpFile.RenameAsync(FileName, NameCollisionOption.ReplaceExisting);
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
                _gate.Release();
            }
        }

        /// <summary>Adds identities, or refreshes the stored copy (name, avatar, cookie) of ones already known.</summary>
        public static void Merge(IEnumerable<YouTubeAccount> accounts)
        {
            if (accounts == null) return;
            lock (_listLock)
            {
                foreach (var a in accounts)
                {
                    int i = _accounts.FindIndex(x => x.Key == a.Key);
                    if (i >= 0) _accounts[i] = a; else _accounts.Add(a);
                }
            }
        }

        public static void Remove(YouTubeAccount account)
        {
            if (account == null) return;
            lock (_listLock)
            {
                _accounts.RemoveAll(a => a.Key == account.Key);
            }
            if (ActiveKey == account.Key) ActiveKey = null;
        }

        public static async Task ClearAsync()
        {
            lock (_listLock)
            {
                _accounts.Clear();
            }
            ActiveKey = null;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync(FileName);
                await file.DeleteAsync();
            }
            catch { }
            finally
            {
                _gate.Release();
            }
        }
    }
}
