## Architecture Summary

YTMusicWP is a Windows Phone 8.1 / Windows 10 Mobile YouTube Music client written in C# + XAML (WinRT/UWP), built as a single Visual Studio solution (`YTMusicWP.sln`) with four projects: `YTMusicWP` (main C#/XAML app), `AudioPlayerTask` (C# background audio playback task), `CanvasVideoComponent` (C++ native Windows Runtime component for Spotify canvas video), and `YTMusicWP.Tests` (MSTest unit tests). The app talks directly to YouTube's InnerTube API (`youtubei/v1`) without a proxy or API key for unauthenticated requests, and supports cookie-based SAPISIDHASH auth plus OAuth bearer/device-code auth for signed-in YouTube/Last.fm/Spotify features. Rough size: 144 total files, 121 scannable source files, ~84k lines (avg ~588 lines/file).

## Risk Map

### CRITICAL PRIORITY (scan first)
- `YTMusicWP\Pages\MainPage.Auth.cs` — trust boundary: Google OAuth device-code flow (`oauth2.googleapis.com/device/code`, `/token`), web sign-in via `WebAuthenticationBroker` to `accounts.google.com` ServiceLogin, cookie harvesting from `google.com`/`youtube.com`/`accounts.google.com`/`music.youtube.com`/`www.youtube.com`, embedded built-in OAuth client id/secret; writes signed-in state into `LocalSettings` (`GoogleCookieString`, `GoogleSAPISID`, `GoogleAccessToken`, `GoogleUserName`).
- `YTMusicWP\Services\InnerTubeClient.Auth.cs` — trust boundary: constructs SAPISIDHASH / SAPISID1PHASH / SAPISID3PHASH authorization headers (SHA1 of `timestamp + sapisid + origin`), embedded YouTube API key (`AIzaSyC9...`), cookie + OAuth-bearer InnerTube POST to `music.youtube.com/youtubei/v1/*`, static mutable `_cookieString`/`_sapisid` auth state shared across async calls.

### HIGH PRIORITY (scan second)
- `YTMusicWP\Pages\MainPage.Api.cs` — external input: thumbnail URL rewriting (ytimg.com, googleusercontent.com, ggpht.com) and YouTube video-id extraction parsed from attacker-controllable track metadata URLs; string-substitution on untrusted URLs.
- `YTMusicWP\Pages\MainPage.Storage.cs` — filesystem trust boundary: enumerates `LocalFolder`/`TemporaryFolder`, categorizes and deletes `.m4a` downloads, `thumb_*` artwork, temp streams, JSON/txt/xml caches; no path sanitization visible on file names derived from track metadata.

### MEDIUM PRIORITY (if capacity allows)
- `AudioPlayerTask\AudioTask.cs` — background audio trust boundary: WinRT HttpClient to YouTube/DASH segment URLs, SAPISIDHASH generation, `LocalSettings` playback state, temp buffer file creation/deletion, media stream sources.
- `AudioPlayerTask\ListeningLog.cs` — file I/O: appends listening rows to a timestamped log file in `LocalFolder`.
- `AudioPlayerTask\LiveMediaStreamSource.cs` — media stream source boundary for live playback.
- `AudioPlayerTask\LocalMusicServer.cs` — local HTTP server serving local music files with CORS headers (`Access-Control-Allow-Headers: Content-Type, Authorization`).
- `AudioPlayerTask\MiniProtoWriter.cs` — protobuf writer embedding playback cookie bytes into requests.
- `AudioPlayerTask\Properties\AssemblyInfo.cs` — context-only metadata.
- `AudioPlayerTask\SabrMediaStreamSource.cs` — SABR media stream source; certificate filter ignores Untrusted/InvalidName/Expired chain errors (trust boundary).
- `AudioPlayerTask\UmpParser.cs` — protobuf parser extracting `PlaybackCookie` byte[] from wire format.
- `CanvasVideoComponent\CanvasShaders.h` — C++ native shader code (unsafe/native boundary).
- `CanvasVideoComponent\CanvasVideoPlayer.cpp` — C++ native video player (unsafe/native boundary).
- `CanvasVideoComponent\CanvasVideoPlayer.h` — C++ native video player header.
- `YTMusicWP\App.xaml.cs` — app lifecycle trust boundary: `OnActivated` continuation handling (`PickSaveFileContinuation`, `PickFileContinuation`, `WebAuthenticationBrokerContinuation`), unhandled-exception crash logger writing `crash.log` to `LocalFolder` (swallows inner exceptions).
- `YTMusicWP\Controls\CommentsSheet.xaml.cs` — comment create/reply/action via `CookieInnerTubePostAsync`, gated on `HasCookieAuth`.
- `YTMusicWP\Controls\CreateSheet.xaml.cs` — playlist/create sheet UI.
- `YTMusicWP\Controls\LibraryView.xaml.cs` — library view UI.
- `YTMusicWP\Controls\ListenTogetherPanel.xaml.cs` — Listen Together UI surface.
- `YTMusicWP\Controls\LiveDebugDialog.xaml.cs` — writes debug text to `MusicLibrary\LiveStream_Debug.txt`, reads `LocalSettings["LiveDebugLog"]`.
- `YTMusicWP\Controls\LoginWebPanel.xaml.cs` — embedded web-view login panel navigating `accounts.google.com`.
- `YTMusicWP\Controls\MixForYouView.xaml.cs` — Mix For You UI.
- `YTMusicWP\Controls\NowPlayingMenu.xaml.cs` — now-playing actions menu.
- `YTMusicWP\Controls\RadioBuilderView.xaml.cs` — radio builder UI.
- `YTMusicWP\Controls\SettingsView.xaml.cs` — settings UI, `LoginCookieClick` event.
- `YTMusicWP\Controls\ShortsPanel.xaml.cs` — Shorts UI, WinRT HttpClient requests to YouTube.
- `YTMusicWP\Controls\SongCreditsDialog.xaml.cs` — song credits dialog.
- `YTMusicWP\Controls\StatsView.xaml.cs` — stats UI, reads listening log file via `FileIO.ReadLinesAsync`, builds `i.ytimg.com` thumb URIs.
- `YTMusicWP\Controls\TrackActionsSheet.xaml.cs` — track actions, builds thumb URIs from track metadata.
- `YTMusicWP\Controls\UpdateDialog.xaml.cs` — update dialog UI.
- `YTMusicWP\Converters\CommentValueConverters.cs` — UI value converters.
- `YTMusicWP\Converters\IsPlayingToColorConverter.cs` — UI value converter.
- `YTMusicWP\Converters\SmallAvatarConverter.cs` — UI value converter.
- `YTMusicWP\Converters\SquareThumbnailConverter.cs` — UI value converter.
- `YTMusicWP\MainPage.xaml.cs` — main page: static `_apiClient` HttpClient, navigation, file-save/open continuations, network-connectivity usage.
- `YTMusicWP\Models\DatabaseEntities.cs` — SQLite entity definitions (`HistoryEntity`, `FavoriteEntity`, `DownloadedEntity`) with `using SQLite`.
- `YTMusicWP\Models\LibraryItem.cs` — model.
- `YTMusicWP\Models\LyricLine.cs` — model.
- `YTMusicWP\Models\LyricWord.cs` — model.
- `YTMusicWP\Models\MoodCategoryItem.cs` — model.
- `YTMusicWP\Models\SongCredits.cs` — model.
- `YTMusicWP\Models\SponsorBlockSegment.cs` — model.
- `YTMusicWP\Models\UserPlaylist.cs` — model.
- `YTMusicWP\Models\YouTubeComment.cs` — model.
- `YTMusicWP\Models\YouTubeTrack.cs` — model.
- `YTMusicWP\Pages\MainPage.Accounts.cs` — account switching, clears playlists/subscriptions, cookie harvest from multiple Google hosts.
- `YTMusicWP\Pages\MainPage.AnimatedArtwork.cs` — animated artwork UI.
- `YTMusicWP\Pages\MainPage.Artist.cs` — artist page UI.
- `YTMusicWP\Pages\MainPage.Gestures.cs` — gesture handling UI.
- `YTMusicWP\Pages\MainPage.Home.cs` — home feed UI.
- `YTMusicWP\Pages\MainPage.LastFm.cs` — Last.fm sign-in via `WebAuthenticationBroker.AuthenticateAndContinue`.
- `YTMusicWP\Pages\MainPage.Library.cs` — library UI, playlist export writes YouTube watch URLs to strings, file deletion of downloads/thumbs.
- `YTMusicWP\Pages\MainPage.ListenTogether.cs` — Listen Together UI.
- `YTMusicWP\Pages\MainPage.Lyrics.cs` — lyrics UI.
- `YTMusicWP\Pages\MainPage.Navigation.cs` — navigation UI.
- `YTMusicWP\Pages\MainPage.NewReleases.cs` — new releases UI.
- `YTMusicWP\Pages\MainPage.NowPlaying.cs` — now-playing UI, Bluetooth settings launcher URIs, file deletion.
- `YTMusicWP\Pages\MainPage.Playback.cs` — playback UI, dominant-color HttpClient (`GetByteArrayAsync` from CDN URLs), watchtime stats posting to `s.youtube.com/api/stats/*`.
- `YTMusicWP\Pages\MainPage.RadioBuilder.cs` — radio builder UI.
- `YTMusicWP\Pages\MainPage.Search.cs` — search UI, avatar/thumb URI building from metadata.
- `YTMusicWP\Pages\MainPage.Shorts.cs` — Shorts UI, WinRT HttpClient requests.
- `YTMusicWP\Properties\AssemblyInfo.cs` — context-only metadata.
- `YTMusicWP\Services\AccountStore.cs` — trust boundary: persists `YouTubeAccount` identities (name, handle, email, cookie, sapisid, gaiaId) to `yt_accounts.json` via atomic write+rename; mirrors active identity into `LocalSettings` cookie/sapisid settings; gate + list-lock concurrency guard.
- `YTMusicWP\Services\AnimatedArtworkService.cs` — animated artwork service.
- `YTMusicWP\Services\AppUpdateRules.cs` — update rules logic.
- `YTMusicWP\Services\AppUpdateService.cs` — trust boundary: checks GitHub Releases (`Yasukoisreal/YTMusicWP`) over BouncyCastle TLS 1.2 (`api.github.com`).
- `YTMusicWP\Services\AppleMusicLyricsApi.cs` — Apple Music lyrics API client.
- `YTMusicWP\Services\AppleMusicMeshGenerator.cs` — Apple Music mesh/lyrics generation.
- `YTMusicWP\Services\AudioQualityFormatter.cs` — audio quality formatting.
- `YTMusicWP\Services\CommentTextTokenizer.cs` — comment text tokenization (URL spans).
- `YTMusicWP\Services\DatabaseHelper.cs` — trust boundary: SQLite (`SQLiteAsyncConnection`) history/favorites/downloads with `_dbGate` semaphore; JSON storage fallback; DB path in `LocalFolder\YTMusicWP.db3`.
- `YTMusicWP\Services\FormatSelector.cs` — format/token selection logic.
- `YTMusicWP\Services\InnerTubeAuthRules.cs` — auth rules: API key selection per client, playlist edit target routing (WEB_REMIX vs WEB vs TVHTML5), SAPISID token extraction.
- `YTMusicWP\Services\InnerTubeClient.Accounts.cs` — per-account cookie/sapisid identity, `Cookie` + `Authorization` headers on requests.
- `YTMusicWP\Services\InnerTubeClient.Browse.cs` — browse endpoints, cookie/OAuth gating.
- `YTMusicWP\Services\InnerTubeClient.Comments.cs` — comment endpoints, cookie-gated.
- `YTMusicWP\Services\InnerTubeClient.Moods.cs` — moods endpoints.
- `YTMusicWP\Services\InnerTubeClient.Player.cs` — player endpoints.
- `YTMusicWP\Services\InnerTubeClient.Playlist.cs` — playlist endpoints.
- `YTMusicWP\Services\InnerTubeClient.RadioBuilder.cs` — radio builder endpoints, direct-hostname URL note (no SecureDns IP rewrite).
- `YTMusicWP\Services\InnerTubeClient.Search.cs` — search endpoints, cookie-gated.
- `YTMusicWP\Services\InnerTubeClient.cs` — core InnerTube client: static `HttpClient` (no cookies), WinRT clients, visitor-data cache + `sw.js_data` fetch, `PostWinrtJsonAsync` (streaming JSON parse, catches Exception → null), `GetWinrtDirectIpClient` ignores `InvalidName` cert errors for IP-rewritten requests.
- `YTMusicWP\Services\KuGouLyricsApi.cs` — KuGou lyrics API client (static HttpClient).
- `YTMusicWP\Services\KuGouLyricsParser.cs` — KuGou lyrics parser.
- `YTMusicWP\Services\LastFmClient.cs` — Last.fm client: static HttpClient, MD5 `api_sig` signing, scrobbling, `AuthUrl` with API key.
- `YTMusicWP\Services\LastFmCredentials.cs` — Last.fm API key/secret loaded from ignored local partial file (`LastFmCredentials.Local.cs`, out of repo).
- `YTMusicWP\Services\LastFmRules.cs` — Last.fm signing rules (MD5 api_sig).
- `YTMusicWP\Services\ListenTogether\ListenTogetherClient.cs` — Listen Together client (protobuf over network).
- `YTMusicWP\Services\ListenTogether\ListenTogetherManager.cs` — Listen Together manager.
- `YTMusicWP\Services\ListenTogether\ProtobufCodec.cs` — Listen Together protobuf codec.
- `YTMusicWP\Services\ListenTogether\ServerClock.cs` — Listen Together server clock.
- `YTMusicWP\Services\ListeningStatsCalculator.cs` — listening stats calculation, reads log file.
- `YTMusicWP\Services\Loc.cs` — localization.
- `YTMusicWP\Services\LocaleSupport.cs` — locale support.
- `YTMusicWP\Services\LrcParser.cs` — LRC lyrics parser.
- `YTMusicWP\Services\LumiaBlurHelper.cs` — Lumia blur helper.
- `YTMusicWP\Services\LyricsMotionMath.cs` — lyrics motion math.
- `YTMusicWP\Services\M4aMetadataWriter.cs` — M4a metadata writer, temp file handling.
- `YTMusicWP\Services\MemoryHelper.cs` — memory helper (512MB device OOM concern).
- `YTMusicWP\Services\MixForYouRules.cs` — Mix For You rules.
- `YTMusicWP\Services\MotionHelper.cs` — motion helper.
- `YTMusicWP\Services\Mp4KeyframeParser.cs` — MP4 keyframe parser.
- `YTMusicWP\Services\NewReleaseRules.cs` — new release rules.
- `YTMusicWP\Services\NewReleasesTracker.cs` — new releases tracker.
- `YTMusicWP\Services\PlaybackTrackingHelper.cs` — playback watchtime/atr stats URL building for `music.youtube.com/api/stats/*`.
- `YTMusicWP\Services\QrCodeGenerator.cs` — QR code generator (calls `api.qrserver.com`).
- `YTMusicWP\Services\RadioBuilderRules.cs` — radio builder rules.
- `YTMusicWP\Services\ReturnYouTubeDislikeApi.cs` — Return YouTube Dislike API client.
- `YTMusicWP\Services\SecureDnsResolver.cs` — trust boundary: DNS-over-HTTPS to Cloudflare `1.1.1.1`/`1.0.0.1` and Google `8.8.8.8`/`dns.google`, rewrites hostnames to IP literals, ignores `InvalidName` cert errors for IP connections, in-memory cache (256 entries) guarded by `_cacheLock`.
- `YTMusicWP\Services\SponsorBlockApi.cs` — SponsorBlock API client.
- `YTMusicWP\Services\SponsorBlockFilter.cs` — SponsorBlock filter logic.
- `YTMusicWP\Services\SpotifyCanvas\BouncyCastleTlsHttpClient.cs` — trust boundary: managed BouncyCastle TLS 1.2 HTTP client bypassing WP8.1 SChannel; configurable cipher suites.
- `YTMusicWP\Services\SpotifyCanvas\SpotifyCanvasProto.cs` — Spotify canvas protobuf definitions.
- `YTMusicWP\Services\SpotifyCanvas\SpotifyCanvasService.cs` — trust boundary: Spotify client-token/server-time/canvas-cache protobuf calls over BouncyCastle TLS, `sp_dc` cookie + Bearer token auth, temp canvas file cache with eviction.
- `YTMusicWP\Services\SpotifyCanvas\SpotifyTotpGenerator.cs` — BouncyCastle HMAC-SHA1 TOTP for Spotify.
- `YTMusicWP\Services\SpotifyCanvas\SpotifyTrackMatcher.cs` — Spotify track matching.
- `YTMusicWP\Services\TileService.cs` — live tile service: writes PNG tiles to `LocalFolder`, `LocalSettings` flags, temp file cleanup.
- `YTMusicWP\Services\TrackDurationParser.cs` — track duration parser.
- `website\src\main.js` — website JS (out of app scope).
- `website\vite.config.js` — website Vite config (out of app scope).

### CONTEXT-ONLY (test files — read for intent, never report bugs in)
- `YTMusicWP.Tests\AppUpdateRulesTests.cs` — tests for AppUpdateRules
- `YTMusicWP.Tests\AppleMusicMeshGeneratorTests.cs` — tests for AppleMusicMeshGenerator
- `YTMusicWP.Tests\CommentTextTokenizerTests.cs` — tests for CommentTextTokenizer
- `YTMusicWP.Tests\FormatSelectorTests.cs` — tests for FormatSelector
- `YTMusicWP.Tests\InnerTubeAuthRulesTests.cs` — tests for InnerTubeAuthRules (SAPISID token extraction, playlist target routing)
- `YTMusicWP.Tests\KuGouLyricsParserTests.cs` — tests for KuGouLyricsParser
- `YTMusicWP.Tests\LastFmRulesTests.cs` — tests for LastFmRules
- `YTMusicWP.Tests\ListeningStatsCalculatorTests.cs` — tests for ListeningStatsCalculator
- `YTMusicWP.Tests\LocaleSupportTests.cs` — tests for LocaleSupport
- `YTMusicWP.Tests\LocalizationResourcesTests.cs` — tests for localization resources
- `YTMusicWP.Tests\LrcParserTests.cs` — tests for LrcParser
- `YTMusicWP.Tests\LyricsMotionMathTests.cs` — tests for LyricsMotionMath
- `YTMusicWP.Tests\MiniProtoWriterTests.cs` — tests for MiniProtoWriter (playback cookie)
- `YTMusicWP.Tests\MixForYouRulesTests.cs` — tests for MixForYouRules
- `YTMusicWP.Tests\Mp4KeyframeParserTests.cs` — tests for Mp4KeyframeParser
- `YTMusicWP.Tests\NewReleaseRulesTests.cs` — tests for NewReleaseRules
- `YTMusicWP.Tests\PlaybackTrackingHelperTests.cs` — tests for PlaybackTrackingHelper (stats URL normalization)
- `YTMusicWP.Tests\Properties\AssemblyInfo.cs` — test assembly metadata
- `YTMusicWP.Tests\RadioBuilderRulesTests.cs` — tests for RadioBuilderRules
- `YTMusicWP.Tests\SponsorBlockFilterTests.cs` — tests for SponsorBlockFilter
- `YTMusicWP.Tests\SpotifyCanvasTests.cs` — tests for SpotifyCanvas (BouncyCastle TLS handshake, Bearer auth)
- `YTMusicWP.Tests\TrackDurationParserTests.cs` — tests for TrackDurationParser
- `YTMusicWP.Tests\UmpParserTests.cs` — tests for UmpParser (playback cookie extraction)

## Detected Patterns

- Framework: C# / XAML (Windows Phone 8.1 + Windows 10 Mobile WinRT/UWP) | Auth: Cookie-based SAPISIDHASH / SAPISID1PHASH / SAPISID3PHASH + OAuth Bearer + Google device-code and WebAuthenticationBroker web sign-in | DB: SQLite-net (`SQLiteAsyncConnection`) with JSON file fallback, plus raw file storage (downloads, thumbnails, temp streams, account JSON)
- Key security-relevant dependencies: Newtonsoft.Json (JObject parsing of network responses), SQLite-net / SQLitePCLRaw, BouncyCastle (managed TLS 1.2 client, HMAC-SHA1 TOTP), WinRT `Windows.Web.Http` / `System.Net.Http`, `Windows.Security.Cryptography` (SHA1, MD5), `Windows.Storage` (LocalFolder/TemporaryFolder/LocalSettings)
- External API endpoints (trust boundaries): `music.youtube.com`/`www.youtube.com` `youtubei/v1/*` (InnerTube), `oauth2.googleapis.com` (device code/token), `accounts.google.com` (web sign-in), `api.qrserver.com` (QR codes), Cloudflare `1.1.1.1`/`1.0.0.1` + Google `8.8.8.8`/`dns.google` (DoH), `api.github.com` (app updates, BouncyCastle TLS), Spotify canvas/client-token/server-time endpoints (BouncyCastle TLS), Last.fm auth/scrobble, Apple Music lyrics, KuGou lyrics, Return YouTube Dislike, SponsorBlock, `i.ytimg.com`/`googleusercontent.com` thumbnails.

## Service Boundaries

Single-service: one app package (`YTMusicWP`) with an in-process background audio task (`AudioPlayerTask`) and a native Windows Runtime component (`CanvasVideoComponent`, C++). The `website/` folder (2 JS files, Vite) is a separate static site, not part of the mobile app and out of scope for the app's trust boundaries. No separate backend service — the phone calls Google/YouTube/Spotify/Last.fm APIs directly.

## File Metrics & Context Budget

Confirmed from `.bug-hunter/triage.json`: FILE_BUDGET=60, totalFiles=144, scannableFiles=121, strategy=scaled, avgLines≈588, avgTokensPerFile≈2352, estimatedTotalLines≈84672, sampledFiles=30. Critical=2, High=2, Medium=117 (incl. AudioPlayerTask 8, CanvasVideoComponent 3, website 2), Context-only=23 test files.

## Threat model

No threat model — using default boundary detection (external input entry points, state transitions, error boundaries, concurrency boundaries, service boundaries).

## Recommended scan order: [CRITICAL → HIGH → MEDIUM file list]

CRITICAL:
1. `YTMusicWP\Pages\MainPage.Auth.cs`
2. `YTMusicWP\Services\InnerTubeClient.Auth.cs`

HIGH:
3. `YTMusicWP\Pages\MainPage.Api.cs`
4. `YTMusicWP\Pages\MainPage.Storage.cs`

MEDIUM (in triage scanOrder order):
`AudioPlayerTask\AudioTask.cs`, `AudioPlayerTask\ListeningLog.cs`, `AudioPlayerTask\LiveMediaStreamSource.cs`, `AudioPlayerTask\LocalMusicServer.cs`, `AudioPlayerTask\MiniProtoWriter.cs`, `AudioPlayerTask\Properties\AssemblyInfo.cs`, `AudioPlayerTask\SabrMediaStreamSource.cs`, `AudioPlayerTask\UmpParser.cs`, `CanvasVideoComponent\CanvasShaders.h`, `CanvasVideoComponent\CanvasVideoPlayer.cpp`, `CanvasVideoComponent\CanvasVideoPlayer.h`, `YTMusicWP\App.xaml.cs`, `YTMusicWP\Controls\CommentsSheet.xaml.cs`, `YTMusicWP\Controls\CreateSheet.xaml.cs`, `YTMusicWP\Controls\LibraryView.xaml.cs`, `YTMusicWP\Controls\ListenTogetherPanel.xaml.cs`, `YTMusicWP\Controls\LiveDebugDialog.xaml.cs`, `YTMusicWP\Controls\LoginWebPanel.xaml.cs`, `YTMusicWP\Controls\MixForYouView.xaml.cs`, `YTMusicWP\Controls\NowPlayingMenu.xaml.cs`, `YTMusicWP\Controls\RadioBuilderView.xaml.cs`, `YTMusicWP\Controls\SettingsView.xaml.cs`, `YTMusicWP\Controls\ShortsPanel.xaml.cs`, `YTMusicWP\Controls\SongCreditsDialog.xaml.cs`, `YTMusicWP\Controls\StatsView.xaml.cs`, `YTMusicWP\Controls\TrackActionsSheet.xaml.cs`, `YTMusicWP\Controls\UpdateDialog.xaml.cs`, `YTMusicWP\Converters\CommentValueConverters.cs`, `YTMusicWP\Converters\IsPlayingToColorConverter.cs`, `YTMusicWP\Converters\SmallAvatarConverter.cs`, `YTMusicWP\Converters\SquareThumbnailConverter.cs`, `YTMusicWP\MainPage.xaml.cs`, `YTMusicWP\Models\DatabaseEntities.cs`, `YTMusicWP\Models\LibraryItem.cs`, `YTMusicWP\Models\LyricLine.cs`, `YTMusicWP\Models\LyricWord.cs`, `YTMusicWP\Models\MoodCategoryItem.cs`, `YTMusicWP\Models\SongCredits.cs`, `YTMusicWP\Models\SponsorBlockSegment.cs`, `YTMusicWP\Models\UserPlaylist.cs`, `YTMusicWP\Models\YouTubeComment.cs`, `YTMusicWP\Models\YouTubeTrack.cs`, `YTMusicWP\Pages\MainPage.Accounts.cs`, `YTMusicWP\Pages\MainPage.AnimatedArtwork.cs`, `YTMusicWP\Pages\MainPage.Artist.cs`, `YTMusicWP\Pages\MainPage.Gestures.cs`, `YTMusicWP\Pages\MainPage.Home.cs`, `YTMusicWP\Pages\MainPage.LastFm.cs`, `YTMusicWP\Pages\MainPage.Library.cs`, `YTMusicWP\Pages\MainPage.ListenTogether.cs`, `YTMusicWP\Pages\MainPage.Lyrics.cs`, `YTMusicWP\Pages\MainPage.Navigation.cs`, `YTMusicWP\Pages\MainPage.NewReleases.cs`, `YTMusicWP\Pages\MainPage.NowPlaying.cs`, `YTMusicWP\Pages\MainPage.Playback.cs`, `YTMusicWP\Pages\MainPage.RadioBuilder.cs`, `YTMusicWP\Pages\MainPage.Search.cs`, `YTMusicWP\Pages\MainPage.Shorts.cs`, `YTMusicWP\Properties\AssemblyInfo.cs`, `YTMusicWP\Services\AccountStore.cs`, `YTMusicWP\Services\AnimatedArtworkService.cs`, `YTMusicWP\Services\AppUpdateRules.cs`, `YTMusicWP\Services\AppUpdateService.cs`, `YTMusicWP\Services\AppleMusicLyricsApi.cs`, `YTMusicWP\Services\AppleMusicMeshGenerator.cs`, `YTMusicWP\Services\AudioQualityFormatter.cs`, `YTMusicWP\Services\CommentTextTokenizer.cs`, `YTMusicWP\Services\DatabaseHelper.cs`, `YTMusicWP\Services\FormatSelector.cs`, `YTMusicWP\Services\InnerTubeAuthRules.cs`, `YTMusicWP\Services\InnerTubeClient.Accounts.cs`, `YTMusicWP\Services\InnerTubeClient.Browse.cs`, `YTMusicWP\Services\InnerTubeClient.Comments.cs`, `YTMusicWP\Services\InnerTubeClient.Moods.cs`, `YTMusicWP\Services\InnerTubeClient.Player.cs`, `YTMusicWP\Services\InnerTubeClient.Playlist.cs`, `YTMusicWP\Services\InnerTubeClient.RadioBuilder.cs`, `YTMusicWP\Services\InnerTubeClient.Search.cs`, `YTMusicWP\Services\InnerTubeClient.cs`, `YTMusicWP\Services\KuGouLyricsApi.cs`, `YTMusicWP\Services\KuGouLyricsParser.cs`, `YTMusicWP\Services\LastFmClient.cs`, `YTMusicWP\Services\LastFmCredentials.cs`, `YTMusicWP\Services\LastFmRules.cs`, `YTMusicWP\Services\ListenTogether\ListenTogetherClient.cs`, `YTMusicWP\Services\ListenTogether\ListenTogetherManager.cs`, `YTMusicWP\Services\ListenTogether\ProtobufCodec.cs`, `YTMusicWP\Services\ListenTogether\ServerClock.cs`, `YTMusicWP\Services\ListeningStatsCalculator.cs`, `YTMusicWP\Services\Loc.cs`, `YTMusicWP\Services\LocaleSupport.cs`, `YTMusicWP\Services\LrcParser.cs`, `YTMusicWP\Services\LumiaBlurHelper.cs`, `YTMusicWP\Services\LyricsMotionMath.cs`, `YTMusicWP\Services\M4aMetadataWriter.cs`, `YTMusicWP\Services\MemoryHelper.cs`, `YTMusicWP\Services\MixForYouRules.cs`, `YTMusicWP\Services\MotionHelper.cs`, `YTMusicWP\Services\Mp4KeyframeParser.cs`, `YTMusicWP\Services\NewReleaseRules.cs`, `YTMusicWP\Services\NewReleasesTracker.cs`, `YTMusicWP\Services\PlaybackTrackingHelper.cs`, `YTMusicWP\Services\QrCodeGenerator.cs`, `YTMusicWP\Services\RadioBuilderRules.cs`, `YTMusicWP\Services\ReturnYouTubeDislikeApi.cs`, `YTMusicWP\Services\SecureDnsResolver.cs`, `YTMusicWP\Services\SponsorBlockApi.cs`, `YTMusicWP\Services\SponsorBlockFilter.cs`, `YTMusicWP\Services\SpotifyCanvas\BouncyCastleTlsHttpClient.cs`, `YTMusicWP\Services\SpotifyCanvas\SpotifyCanvasProto.cs`, `YTMusicWP\Services\SpotifyCanvas\SpotifyCanvasService.cs`, `YTMusicWP\Services\SpotifyCanvas\SpotifyTotpGenerator.cs`, `YTMusicWP\Services\SpotifyCanvas\SpotifyTrackMatcher.cs`, `YTMusicWP\Services\TileService.cs`, `YTMusicWP\Services\TrackDurationParser.cs`, `website\src\main.js`, `website\vite.config.js`
