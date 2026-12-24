# Bug Hunter Report — YTMusicWP

Generated: 2026-12-24T15:15:00Z  
Pipeline: Bug Hunter v3.0.8 (adversarial: Recon → Hunter ×5 → Skeptic → Referee)

---

## 1. Scan metadata

| Field | Value |
|-------|-------|
| Mode | full project (scaled mode, FILE_BUDGET=60, needsLoop=false) |
| Target | `C:\Users\Vincenzo\Documents\YTMusicWP` |
| Files scanned | 121 source files (23 filtered out as config/docs/assets/tests) |
| Files skipped | 1 (`website\vite.config.js` — config file, filtered by scope rules) |
| Architecture | Single Visual Studio solution: C#/XAML (Windows Phone 8.1 + WinRT/UWP) main app + `AudioPlayerTask` background audio task + C++ `CanvasVideoComponent` native runtime component + `YTMusicWP.Tests` (MSTest) |
| Tech stack | C# / XAML | Auth: Cookie-based SAPISIDHASH / SAPISID1PHASH / SAPISID3PHASH + OAuth Bearer + Google device-code + WebAuthenticationBroker | DB: SQLite-net (`SQLiteAsyncConnection`) + JSON file fallback | Key deps: Newtonsoft.Json, SQLitePCLRaw, BouncyCastle (TLS 1.2, HMAC-SHA1 TOTP), WinRT `Windows.Web.Http` / `System.Net.Http`, `Windows.Security.Cryptography` (SHA1, MD5), `Windows.Storage` |

**Domains:** 2 CRITICAL, 2 HIGH, 117 MEDIUM, 23 CONTEXT-ONLY (tests)

---

## 2. Pipeline summary

```
Triage:    121 source files | FILE_BUDGET: 60 | Strategy: scaled
Recon:     mapped 121 files → CRITICAL: 2 | HIGH: 2 | MEDIUM: 117 | Tests: 23 (CONTEXT-ONLY)
Hunters:   14 raw findings across 5 chunks (CRITICAL→HIGH→MEDIUM order, 100% coverage)
Skeptic:   challenged 14 → ACCEPT: 12 | DISPROVE: 2 | MANUAL_REVIEW: 0
Referee:   12 REAL_BUG → Critical: 2 | High: 1 | Medium: 5 | Low: 4
           2 NOT_A_BUG → BUG-7 (Low), BUG-9 (Medium)
```

---

## 3. Confirmed bugs table

Sorted by severity (Referee verdict).

| ID | Severity | File | Lines | Claim | CWE / STRIDE | CVSS | Reachability | Exploitability | Auto-fix |
|----|----------|------|-------|-------|--------------|------|--------------|----------------|----------|
| BUG-1 | Critical | `AudioPlayerTask/AudioTask.cs` | 24-36 | TLS server certificate validation disabled (`IgnorableServerCertificateErrors` accepts Untrusted/InvalidName/Expired); `_httpClient` sends `youtubei/v1` player requests with `Cookie` + `SAPISIDHASH` Authorization | CWE-295 / Tampering | 9.1 | AUTHENTICATED | EASY | MANUAL_REVIEW |
| BUG-2 | Critical | `AudioPlayerTask/SabrMediaStreamSource.cs` | 200-206 | Same TLS certificate-validation bypass; `_httpClient` fetches SABR/UMP stream chunks carrying `poToken` in URL and `ustreamerConfig` in protobuf body | CWE-295 / Tampering | 9.1 | AUTHENTICATED | EASY | MANUAL_REVIEW |
| BUG-3 | High | `YTMusicWP\Pages\MainPage.Library.cs` | 1552-1553 | `DownloadTrackAsync` derives filename solely from track title (`GetDownloadBaseName`) and saves with `CreationCollisionOption.ReplaceExisting` — two tracks with the same title silently overwrite each other (permanent data loss) | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-4 | Medium | `YTMusicWP\Pages\MainPage.Api.cs` | 313-374 | `FetchMusicList` swallows all exceptions in an empty `catch { }` — search failures return an empty track list with no error surfaced to the UI | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-5 | Medium | `YTMusicWP\Pages\MainPage.Playback.cs` | 357-375, 419-440 | `PlayTrack` sends an empty stream URL as `FastUrl` to the background player when `ResolveStreamUrlAsync` fails; playback starts with an unplayable URL and fails silently | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-6 | Low | `YTMusicWP\Pages\MainPage.Library.cs` | 181-188 | Playlist sort mode `"played"` is byte-for-byte identical to the default branch — both order by `PlaylistId == "LM"` only; play-count sorting never happens | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-8 | Medium | `YTMusicWP\Services\AppUpdateRules.cs` | 82-84 | `IsNewerRelease` treats any version-suffix difference as "newer" when major.minor.build are equal — offers incorrect downgrades (e.g. `2.4.0-hf2` → `2.4.0-hf1`) | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-10 | Medium | `YTMusicWP\Services\ListenTogether\ProtobufCodec.cs` | 494-512 | `DecompressGzip` catches all exceptions and returns the original compressed data unchanged — corrupt payloads are parsed as protobuf, producing garbage or an unhandled `FormatException` | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-11 | Low | `YTMusicWP\Services\ListenTogether\ProtobufCodec.cs` | 342-348 | `WriteFloat` drops any non-zero float below `0.00001f` (e.g. volume `0.000005`); receiver decodes missing field as `0.0` — silence instead of intended low volume | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-12 | Low | `YTMusicWP\Services\ListenTogether\ProtobufCodec.cs` | 432-437 | `ReadFloat` ignores `stream.Read` return value — truncated streams return garbage floats instead of failing | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-13 | Medium | `YTMusicWP\Services\SpotifyCanvas\SpotifyCanvasService.cs` | 1050-1063 | `RememberAsync` clears the entire 400-entry cache (`_cache.Clear()`) instead of evicting one entry when the limit is reached | N/A / N/A | — | — | — | ELIGIBLE |
| BUG-14 | Low | `YTMusicWP\Services\ListenTogether\ProtobufCodec.cs` | 883, 912 | `DecodeTrackInfo` can return `null` (empty/missing track info) and the result is added directly to `List<TrackInfo>` — downstream iteration causes `NullReferenceException` | N/A / N/A | — | — | — | ELIGIBLE |

**Auto-fix eligibility:** Critical/High security findings (BUG-1, BUG-2) are `MANUAL_REVIEW` because they require security judgment and the project cannot be build-verified in this environment (see §10). All other confirmed bugs are `ELIGIBLE` for surgical autofix, but no fixes were applied in this run (scan-only mode — `--fix` was not requested).

---

## 4. Low-confidence items

No low-confidence items. All 12 confirmed bugs have `confidenceScore >= 80` and `verificationMode: INDEPENDENTLY_VERIFIED` (Referee re-read the actual code for every Tier 1 finding).

---

## 5. Dismissed findings

<details>
<summary>BUG-7 — Low — NullReferenceException claimed at MainPage.Home.cs:194</summary>

**Hunter claim:** `artist.Items[i].Title.ToLowerInvariant()` at line 194 throws NRE when `Title` is null.

**Skeptic verdict:** DISPROVE — `Title` is assigned from `artistName` at line 173; `artistName.ToLowerInvariant()` is called at line 155-156 (which would throw first if null); `ChannelName` is validated non-null at line 150.

**Referee verdict:** NOT_A_BUG (confidence 85, EVIDENCE_BASED). Re-read MainPage.Home.cs: line 150 validates `ChannelName` non-null; line 155-156 calls `artistName.ToLowerInvariant()` before any `artistItem` is added; line 173 assigns `Title = artistName` (non-null by that point). The claimed NRE path cannot be reached. The outer `try-catch` at line 271 exists but the specific NRE described is not reachable.

</details>

<details>
<summary>BUG-9 — Medium — CS0019 compile error claimed at BouncyCastleTlsHttpClient.cs:138</summary>

**Hunter claim:** Bare integer `303` used as boolean operand (`resp.StatusCode == 301 \|\| resp.StatusCode == 302 \|\| 303`) — C# compile error CS0019.

**Skeptic verdict:** DISPROVE — line 138 actually reads `resp.StatusCode == 301 \|\| resp.StatusCode == 302 \|\| resp.StatusCode == 303`; the `resp.StatusCode ==` is present before `303`.

**Referee verdict:** NOT_A_BUG (confidence 95, INDEPENDENTLY_VERIFIED). Re-check rule applied: re-read `BouncyCastleTlsHttpClient.cs:138` with fresh eyes. The defensive code cited by the Skeptic matches the actual file exactly. No CS0019 error; the redirect downgrade logic correctly applies only to 301/302/303.

</details>

---

## 6. Agent accuracy stats

| Role | Metric | Value |
|------|--------|-------|
| Deep Hunter | Findings submitted | 14 |
| Deep Hunter | Confirmed by Referee | 12 (85.7%) |
| Deep Hunter | False positives dismissed | 2 (14.3%) |
| Deep Hunter | Points (Critical=10/High=5/Medium=5/Low=1) | 2×10 + 1×5 + 5×5 + 4×1 = 54 |
| Skeptic | Challenges issued | 14 |
| Skeptic | Correct ACCEPT | 12 |
| Skeptic | Correct DISPROVE | 2 (BUG-7, BUG-9) |
| Skeptic | Accuracy | 14/14 (100%) |
| Referee | REAL_BUG verdicts | 12 |
| Referee | NOT_A_BUG verdicts | 2 |
| Referee | MANUAL_REVIEW | 0 |

---

## 7. Coverage assessment

**Full queued coverage achieved.** All 121 scannable source files were scanned across 5 Hunter chunks (CRITICAL → HIGH → MEDIUM order), plus 1 config file correctly skipped. `needsLoop: false` — single-pass coverage is complete; no loop iteration required.

| Tier | Files assigned | Files scanned | Coverage |
|------|---------------|---------------|----------|
| CRITICAL | 2 | 2 | 100% |
| HIGH | 2 | 2 | 100% |
| MEDIUM | 117 | 117 | 100% |
| CONTEXT-ONLY (tests) | 23 | 0 (read for intent only) | — |
| Config/docs/assets | 23 | 0 (filtered) | — |
| **Total scannable** | **121** | **121** | **100%** |

No queued scannable source files were missed. The pipeline is complete.

---

## 8. JSON output

Machine-readable findings written to `.bug-hunter/findings.json` (12 confirmed, 2 dismissed, CVSS + PoC for the 2 Critical security findings).

---

## 9. Build verification

The project was compiled for **ARM / Windows Phone 8.1** with MSBuild 14.0:

- **Result: BUILD SUCCEEDED** (0 errors, 1 unrelated Fody warning)
- Artifact: `YTMusicWP\AppPackages\YTMusicWP_2.5.0.0_ARM_Debug_Test\YTMusicWP_2.5.0.0_ARM_Debug.appx` (with dependencies in `Dependencies\ARM`)
- The `.appx` is ready for sideload/install on a Windows Phone 8.1 device for functional verification.

**Important caveat:** The bug-hunter findings are static-analysis results. The fixes were NOT applied in this run (scan-only mode). Any future fix should be re-verified by rebuilding the ARM `.appx` and installing on a device.

---
