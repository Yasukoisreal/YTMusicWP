using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto.Tls;
using Org.BouncyCastle.Security;
#if NETFX_CORE
using Windows.Networking;
using Windows.Networking.Sockets;
#else
using System.Net.Sockets;
#endif

namespace YTMusicWP.Services.SpotifyCanvas
{
    internal sealed class TlsHttpResponse
    {
        public int StatusCode { get; set; }
        public Dictionary<string, string> Headers { get; set; }
        public byte[] Body { get; set; }

        public string GetBodyString()
        {
            if (Body == null || Body.Length == 0) return string.Empty;
            return Encoding.UTF8.GetString(Body, 0, Body.Length);
        }

        public string GetHeader(string name)
        {
            if (Headers == null || string.IsNullOrEmpty(name)) return null;
            string val;
            return Headers.TryGetValue(name.ToLowerInvariant(), out val) ? val : null;
        }
    }

    /// <summary>
    /// Minimal HTTP/1.1 over BouncyCastle managed TLS 1.2 client.
    /// Bypasses WP8.1 SChannel limitations (such as missing TLS_ECDHE_RSA_WITH_AES_*_GCM_SHA*
    /// on open.spotify.com and accounts.spotify.com) while preserving direct device-IP traffic.
    /// </summary>
    internal static class BouncyCastleTlsHttpClient
    {
        private static readonly SecureRandom SharedRandom = new SecureRandom();
        private const int MaxRedirects = 3;
        private const int MaxHeaderBytes = 64 * 1024;
        private const int MaxBufferedBodyBytes = 16 * 1024 * 1024;

        public static Task<TlsHttpResponse> GetAsync(
            string url,
            IDictionary<string, string> headers,
            CancellationToken ct,
            int timeoutMs = 15000)
        {
            return SendAsync("GET", url, headers, null, null, ct, timeoutMs);
        }

        public static Task<TlsHttpResponse> DownloadToStreamAsync(
            string url,
            IDictionary<string, string> headers,
            Stream targetStream,
            long maxBytes,
            CancellationToken ct,
            int timeoutMs = 25000)
        {
            if (targetStream == null) throw new ArgumentNullException("targetStream");
            return SendInternalAsync("GET", url, headers, null, null, targetStream, maxBytes, ct, timeoutMs);
        }

        public static Task<TlsHttpResponse> PostAsync(
            string url,
            IDictionary<string, string> headers,
            byte[] body,
            string contentType,
            CancellationToken ct,
            int timeoutMs = 15000)
        {
            return SendAsync("POST", url, headers, body, contentType, ct, timeoutMs);
        }

        public static Task<TlsHttpResponse> SendAsync(
            string method,
            string url,
            IDictionary<string, string> headers,
            byte[] body,
            string contentType,
            CancellationToken ct,
            int timeoutMs = 15000)
        {
            return SendInternalAsync(method, url, headers, body, contentType, null, MaxBufferedBodyBytes, ct, timeoutMs);
        }

        private static async Task<TlsHttpResponse> SendInternalAsync(
            string method,
            string url,
            IDictionary<string, string> headers,
            byte[] body,
            string contentType,
            Stream targetStream,
            long maxBytes,
            CancellationToken ct,
            int timeoutMs)
        {
            string currentUrl = url;
            IDictionary<string, string> activeHeaders = headers;
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                var uri = new Uri(currentUrl, UriKind.Absolute);
                if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException("Only https URLs are supported: " + currentUrl);

                TlsHttpResponse resp = await SendSingleAsync(method, uri, activeHeaders, body, contentType, targetStream, maxBytes, ct, timeoutMs).ConfigureAwait(false);
                if (resp.StatusCode >= 300 && resp.StatusCode < 400)
                {
                    string location = resp.GetHeader("location");
                    if (!string.IsNullOrEmpty(location) && hop < MaxRedirects)
                    {
                        var nextUri = new Uri(uri, location);
                        if (!string.Equals(nextUri.Host, uri.Host, StringComparison.OrdinalIgnoreCase) && activeHeaders != null)
                        {
                            var stripped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var kv in activeHeaders)
                            {
                                if (string.Equals(kv.Key, "Authorization", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(kv.Key, "Cookie", StringComparison.OrdinalIgnoreCase))
                                    continue;
                                stripped[kv.Key] = kv.Value;
                            }
                            activeHeaders = stripped;
                        }
                        currentUrl = nextUri.ToString();
                        if (resp.StatusCode == 301 || resp.StatusCode == 302 || resp.StatusCode == 303)
                        {
                            method = "GET";
                            body = null;
                            contentType = null;
                        }
                        if (targetStream != null && targetStream.CanSeek)
                            targetStream.SetLength(0);
                        continue;
                    }
                }
                return resp;
            }
            throw new InvalidOperationException("Too many redirects");
        }

        private static async Task<TlsHttpResponse> SendSingleAsync(
            string method,
            Uri uri,
            IDictionary<string, string> headers,
            byte[] body,
            string contentType,
            Stream targetStream,
            long maxBytes,
            CancellationToken ct,
            int timeoutMs)
        {
            int port = uri.IsDefaultPort ? 443 : uri.Port;
            string host = uri.Host;
            string pathAndQuery = string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery;

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(timeoutMs);
                CancellationToken effectiveCt = timeoutCts.Token;

                try
                {
#if NETFX_CORE
                    using (var socket = new StreamSocket())
                    {
                        using (effectiveCt.Register(() => { try { socket.Dispose(); } catch { } }))
                        {
                            await socket.ConnectAsync(new HostName(host), port.ToString()).AsTask(effectiveCt).ConfigureAwait(false);
                            return await Task.Run(() =>
                            {
                                using (Stream inStream = socket.InputStream.AsStreamForRead(0))
                                using (Stream outStream = socket.OutputStream.AsStreamForWrite(0))
                                {
                                    return ExecuteTlsHttpExchange(host, method, pathAndQuery, headers, body, contentType, targetStream, maxBytes, inStream, outStream);
                                }
                            }, effectiveCt).ConfigureAwait(false);
                        }
                    }
#else
                    using (var tcp = new TcpClient())
                    {
                        using (effectiveCt.Register(() => { try { tcp.Close(); } catch { } }))
                        {
                            await tcp.ConnectAsync(host, port).ConfigureAwait(false);
                            effectiveCt.ThrowIfCancellationRequested();
                            return await Task.Run(() =>
                            {
                                using (NetworkStream netStream = tcp.GetStream())
                                {
                                    return ExecuteTlsHttpExchange(host, method, pathAndQuery, headers, body, contentType, targetStream, maxBytes, netStream, netStream);
                                }
                            }, effectiveCt).ConfigureAwait(false);
                        }
                    }
#endif
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested && !(ex is OperationCanceledException))
                        throw new OperationCanceledException(ct);
                    if (timeoutCts.IsCancellationRequested && !(ex is OperationCanceledException))
                        throw new TimeoutException("TLS HTTP request timed out after " + timeoutMs + "ms", ex);
                    throw;
                }
            }
        }

        private static TlsHttpResponse ExecuteTlsHttpExchange(
            string host,
            string method,
            string pathAndQuery,
            IDictionary<string, string> headers,
            byte[] body,
            string contentType,
            Stream targetStream,
            long maxBytes,
            Stream rawInStream,
            Stream rawOutStream)
        {
            var protocol = new TlsClientProtocol(rawInStream, rawOutStream, SharedRandom);
            try
            {
                var tlsClient = new ModernTlsClient(host);
                protocol.Connect(tlsClient);

                byte[] reqHeaderBytes = BuildHttpRequestHeaders(host, method, pathAndQuery, headers, body, contentType, targetStream != null);
                Stream tlsOut = protocol.Stream;
                tlsOut.Write(reqHeaderBytes, 0, reqHeaderBytes.Length);
                if (body != null && body.Length > 0)
                {
                    tlsOut.Write(body, 0, body.Length);
                }
                tlsOut.Flush();

                return ReadHttpResponse(protocol.Stream, method, targetStream, maxBytes);
            }
            finally
            {
                try { protocol.Close(); } catch { }
            }
        }

        private static byte[] BuildHttpRequestHeaders(
            string host,
            string method,
            string pathAndQuery,
            IDictionary<string, string> headers,
            byte[] body,
            string contentType,
            bool identityEncoding)
        {
            var sb = new StringBuilder(512);
            sb.Append(method).Append(' ').Append(pathAndQuery).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(host).Append("\r\n");
            sb.Append("Connection: close\r\n");
            sb.Append(identityEncoding ? "Accept-Encoding: identity\r\n" : "Accept-Encoding: gzip, deflate\r\n");

            bool hasUserAgent = false;
            bool hasAccept = false;
            if (headers != null)
            {
                foreach (var kv in headers)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    string lower = kv.Key.ToLowerInvariant();
                    if (lower == "host" || lower == "connection" || lower == "content-length" || lower == "accept-encoding")
                        continue;
                    if (lower == "user-agent") hasUserAgent = true;
                    if (lower == "accept") hasAccept = true;
                    sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
                }
            }

            if (!hasUserAgent)
                sb.Append("User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/135.0.0.0 Safari/537.36\r\n");
            if (!hasAccept)
                sb.Append("Accept: application/json\r\n");

            if (!string.IsNullOrEmpty(contentType))
                sb.Append("Content-Type: ").Append(contentType).Append("\r\n");

            int len = body != null ? body.Length : 0;
            if (len > 0 || string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                sb.Append("Content-Length: ").Append(len).Append("\r\n");

            sb.Append("\r\n");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static TlsHttpResponse ReadHttpResponse(Stream stream, string method, Stream targetStream, long maxBytes)
        {
            byte[] allSoFar = new byte[8192];
            int totalSoFar = 0;
            int headerEnd = -1;

            try
            {
                while (headerEnd < 0)
                {
                    if (totalSoFar == allSoFar.Length)
                    {
                        if (allSoFar.Length >= MaxHeaderBytes)
                            throw new InvalidDataException("HTTP response headers exceed 64 KB limit");
                        var bigger = new byte[Math.Min(MaxHeaderBytes, allSoFar.Length * 2)];
                        Buffer.BlockCopy(allSoFar, 0, bigger, 0, totalSoFar);
                        allSoFar = bigger;
                    }
                    int r = stream.Read(allSoFar, totalSoFar, allSoFar.Length - totalSoFar);
                    if (r <= 0) break;
                    totalSoFar += r;
                    headerEnd = FindHeaderEnd(allSoFar, totalSoFar);
                }
            }
            catch (TlsNoCloseNotifyException)
            {
                if (headerEnd < 0) throw;
            }

            if (headerEnd < 0)
                throw new InvalidDataException("Malformed HTTP response: missing header terminator");

            string headerBlock = Encoding.UTF8.GetString(allSoFar, 0, headerEnd);
            int bodyStart = headerEnd + 4;
            int leftoverLen = totalSoFar - bodyStart;

            string[] lines = headerBlock.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0)
                throw new InvalidDataException("Empty HTTP status line");

            int statusCode = ParseStatusCode(lines[0]);
            var respHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = lines[i].Substring(0, colon).Trim().ToLowerInvariant();
                string val = lines[i].Substring(colon + 1).Trim();
                respHeaders[key] = val;
            }

            bool noBody = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase)
                || statusCode == 204
                || statusCode == 304
                || (statusCode >= 100 && statusCode < 200);

            if (targetStream != null)
            {
                if (!noBody && statusCode >= 200 && statusCode < 300)
                {
                    string transferEncStr;
                    string contentLenS;
                    long contentL;
                    if (respHeaders.TryGetValue("transfer-encoding", out transferEncStr)
                        && transferEncStr.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        CopyChunkedBodyToStream(stream, allSoFar, bodyStart, leftoverLen, targetStream, maxBytes);
                    }
                    else if (respHeaders.TryGetValue("content-length", out contentLenS)
                        && long.TryParse(contentLenS, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentL)
                        && contentL >= 0)
                    {
                        CopyFixedLengthBodyToStream(stream, allSoFar, bodyStart, leftoverLen, contentL, targetStream, maxBytes);
                    }
                    else
                    {
                        CopyUntilCloseBodyToStream(stream, allSoFar, bodyStart, leftoverLen, targetStream, maxBytes);
                    }
                }
                return new TlsHttpResponse
                {
                    StatusCode = statusCode,
                    Headers = respHeaders,
                    Body = null
                };
            }

            byte[] payload;
            string transferEnc;
            string contentLenStr;
            long contentLen;

            if (noBody)
            {
                payload = new byte[0];
            }
            else if (respHeaders.TryGetValue("transfer-encoding", out transferEnc)
                && transferEnc.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                payload = ReadChunkedBody(stream, allSoFar, bodyStart, leftoverLen, maxBytes);
            }
            else if (respHeaders.TryGetValue("content-length", out contentLenStr)
                && long.TryParse(contentLenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLen)
                && contentLen >= 0)
            {
                payload = ReadFixedLengthBody(stream, allSoFar, bodyStart, leftoverLen, contentLen, maxBytes);
            }
            else
            {
                payload = ReadUntilCloseBody(stream, allSoFar, bodyStart, leftoverLen, maxBytes);
            }

            string contentEnc;
            if (respHeaders.TryGetValue("content-encoding", out contentEnc) && payload.Length > 0)
            {
                if (contentEnc.IndexOf("gzip", StringComparison.OrdinalIgnoreCase) >= 0)
                    payload = DecompressGzip(payload);
                else if (contentEnc.IndexOf("deflate", StringComparison.OrdinalIgnoreCase) >= 0)
                    payload = DecompressDeflate(payload);
            }

            return new TlsHttpResponse
            {
                StatusCode = statusCode,
                Headers = respHeaders,
                Body = payload
            };
        }

        private static void CopyFixedLengthBodyToStream(Stream stream, byte[] initialBuf, int initialOffset, int initialLen, long contentLength, Stream target, long maxBytes)
        {
            if (contentLength > maxBytes)
                throw new InvalidDataException("HTTP content-length exceeds max allowed bytes");
            if (contentLength == 0) return;

            long copied = 0;
            if (initialLen > 0)
            {
                int firstCopy = (int)Math.Min(initialLen, contentLength);
                target.Write(initialBuf, initialOffset, firstCopy);
                copied += firstCopy;
            }
            var buf = new byte[16384];
            while (copied < contentLength)
            {
                int toRead = (int)Math.Min(buf.Length, contentLength - copied);
                int r;
                try { r = stream.Read(buf, 0, toRead); }
                catch (TlsNoCloseNotifyException) { break; }
                if (r <= 0) break;
                target.Write(buf, 0, r);
                copied += r;
            }
        }

        private static void CopyUntilCloseBodyToStream(Stream stream, byte[] initialBuf, int initialOffset, int initialLen, Stream target, long maxBytes)
        {
            long copied = 0;
            if (initialLen > 0)
            {
                if (initialLen > maxBytes) throw new InvalidDataException("HTTP body exceeds max allowed bytes");
                target.Write(initialBuf, initialOffset, initialLen);
                copied += initialLen;
            }
            var buf = new byte[16384];
            while (true)
            {
                int r;
                try { r = stream.Read(buf, 0, buf.Length); }
                catch (TlsNoCloseNotifyException) { break; }
                if (r <= 0) break;
                if (copied + r > maxBytes) throw new InvalidDataException("HTTP body exceeds max allowed bytes");
                target.Write(buf, 0, r);
                copied += r;
            }
        }

        private static void CopyChunkedBodyToStream(Stream stream, byte[] initialBuf, int initialOffset, int initialLen, Stream target, long maxBytes)
        {
            var chunkStream = new BufferedChunkReader(stream, initialBuf, initialOffset, initialLen);
            long copied = 0;
            while (true)
            {
                string line = chunkStream.ReadLineAscii();
                if (line == null) break;
                int semi = line.IndexOf(';');
                if (semi >= 0) line = line.Substring(0, semi);
                int chunkSize;
                if (!int.TryParse(line.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out chunkSize))
                    break;
                if (chunkSize <= 0)
                    break;
                if (copied + chunkSize > maxBytes)
                    throw new InvalidDataException("HTTP chunked body exceeds max allowed bytes");
                chunkStream.CopyExactTo(target, chunkSize);
                copied += chunkSize;
                chunkStream.SkipCrlf();
            }
        }

        private static byte[] ReadFixedLengthBody(Stream stream, byte[] initialBuf, int initialOffset, int initialLen, long contentLength, long maxBytes)
        {
            if (contentLength > maxBytes)
                throw new InvalidDataException("HTTP content-length exceeds max allowed bytes");
            if (contentLength == 0) return new byte[0];
            var body = new byte[contentLength];
            int copied = 0;
            if (initialLen > 0)
            {
                int firstCopy = (int)Math.Min(initialLen, contentLength);
                Buffer.BlockCopy(initialBuf, initialOffset, body, 0, firstCopy);
                copied += firstCopy;
            }
            while (copied < contentLength)
            {
                int r;
                try
                {
                    r = stream.Read(body, copied, (int)(contentLength - copied));
                }
                catch (TlsNoCloseNotifyException)
                {
                    break;
                }
                if (r <= 0) break;
                copied += r;
            }
            if (copied == contentLength) return body;
            var trimmed = new byte[copied];
            Buffer.BlockCopy(body, 0, trimmed, 0, copied);
            return trimmed;
        }

        private static byte[] ReadUntilCloseBody(Stream stream, byte[] initialBuf, int initialOffset, int initialLen, long maxBytes)
        {
            using (var ms = new MemoryStream())
            {
                CopyUntilCloseBodyToStream(stream, initialBuf, initialOffset, initialLen, ms, maxBytes);
                return ms.ToArray();
            }
        }

        private static byte[] ReadChunkedBody(Stream stream, byte[] initialBuf, int initialOffset, int initialLen, long maxBytes)
        {
            using (var outMs = new MemoryStream())
            {
                CopyChunkedBodyToStream(stream, initialBuf, initialOffset, initialLen, outMs, maxBytes);
                return outMs.ToArray();
            }
        }

        private sealed class BufferedChunkReader
        {
            private readonly Stream _stream;
            private byte[] _buf = new byte[16384];
            private int _pos;
            private int _len;
            private bool _eof;

            public BufferedChunkReader(Stream stream, byte[] initialBuf, int initialOffset, int initialLen)
            {
                _stream = stream;
                if (initialLen > 0)
                {
                    if (initialLen > _buf.Length) _buf = new byte[initialLen];
                    Buffer.BlockCopy(initialBuf, initialOffset, _buf, 0, initialLen);
                    _len = initialLen;
                }
            }

            private bool EnsureBytes(int minBytes)
            {
                while (_len - _pos < minBytes && !_eof)
                {
                    if (_pos > 0)
                    {
                        int rem = _len - _pos;
                        if (rem > 0) Buffer.BlockCopy(_buf, _pos, _buf, 0, rem);
                        _pos = 0;
                        _len = rem;
                    }
                    if (_len == _buf.Length)
                    {
                        if (_buf.Length >= MaxHeaderBytes)
                            throw new InvalidDataException("Chunk line exceeds 64 KB limit");
                        var bigger = new byte[Math.Min(MaxHeaderBytes, _buf.Length * 2)];
                        Buffer.BlockCopy(_buf, 0, bigger, 0, _len);
                        _buf = bigger;
                    }
                    int r;
                    try
                    {
                        r = _stream.Read(_buf, _len, _buf.Length - _len);
                    }
                    catch (TlsNoCloseNotifyException)
                    {
                        _eof = true;
                        break;
                    }
                    if (r <= 0)
                    {
                        _eof = true;
                        break;
                    }
                    _len += r;
                }
                return _len - _pos >= minBytes;
            }

            public string ReadLineAscii()
            {
                while (true)
                {
                    for (int i = _pos; i <= _len - 2; i++)
                    {
                        if (_buf[i] == '\r' && _buf[i + 1] == '\n')
                        {
                            string line = Encoding.UTF8.GetString(_buf, _pos, i - _pos);
                            _pos = i + 2;
                            return line;
                        }
                    }
                    if (_eof) return null;
                    int prevAvailable = _len - _pos;
                    if (!EnsureBytes(prevAvailable + 1))
                    {
                        if (_len - _pos <= prevAvailable) return null;
                    }
                }
            }

            public void CopyExactTo(Stream target, int count)
            {
                int remaining = count;
                while (remaining > 0)
                {
                    if (_pos == _len && !EnsureBytes(1)) break;
                    int avail = _len - _pos;
                    if (avail <= 0) break;
                    int toCopy = Math.Min(remaining, avail);
                    target.Write(_buf, _pos, toCopy);
                    _pos += toCopy;
                    remaining -= toCopy;
                }
            }

            public void SkipCrlf()
            {
                if (!EnsureBytes(2)) return;
                if (_buf[_pos] == '\r' && _buf[_pos + 1] == '\n')
                    _pos += 2;
            }
        }

        private static int FindHeaderEnd(byte[] data, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static int ParseStatusCode(string statusLine)
        {
            int sp1 = statusLine.IndexOf(' ');
            if (sp1 < 0) return 0;
            int sp2 = statusLine.IndexOf(' ', sp1 + 1);
            string codeStr = sp2 > sp1 ? statusLine.Substring(sp1 + 1, sp2 - sp1 - 1) : statusLine.Substring(sp1 + 1);
            int code;
            return int.TryParse(codeStr.Trim(), out code) ? code : 0;
        }

        private static byte[] DecompressGzip(byte[] compressed)
        {
            using (var input = new MemoryStream(compressed))
            using (var gzip = new GZipStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                gzip.CopyTo(output);
                return output.ToArray();
            }
        }

        private static byte[] DecompressDeflate(byte[] compressed)
        {
            using (var input = new MemoryStream(compressed))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                deflate.CopyTo(output);
                return output.ToArray();
            }
        }

        private sealed class ModernTlsClient : DefaultTlsClient
        {
            private readonly string _host;

            public ModernTlsClient(string host)
            {
                _host = host;
            }

            public override ProtocolVersion MinimumVersion
            {
                get { return ProtocolVersion.TLSv12; }
            }

            public override ProtocolVersion ClientVersion
            {
                get { return ProtocolVersion.TLSv12; }
            }

            public override int[] GetCipherSuites()
            {
                return new int[]
                {
                    CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
                    CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
                    CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
                    CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
                    CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256,
                    CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA384,
                    CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA,
                    CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA256,
                    CipherSuite.TLS_RSA_WITH_AES_128_GCM_SHA256,
                    CipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA256,
                    CipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA
                };
            }

            public override IDictionary GetClientExtensions()
            {
                IDictionary ext = base.GetClientExtensions() ?? new Dictionary<object, object>();
                if (!string.IsNullOrEmpty(_host))
                {
                    var sni = new ServerNameList(new ServerName[]
                    {
                        new ServerName(NameType.host_name, _host)
                    });
                    TlsExtensionsUtilities.AddServerNameExtension(ext, sni);
                }
                return ext;
            }

            public override TlsAuthentication GetAuthentication()
            {
                return new HostnameVerifyingTlsAuthentication(_host);
            }
        }

        private sealed class HostnameVerifyingTlsAuthentication : TlsAuthentication
        {
            private readonly string _expectedHost;

            public HostnameVerifyingTlsAuthentication(string expectedHost)
            {
                _expectedHost = expectedHost;
            }

            public TlsCredentials GetClientCredentials(CertificateRequest certificateRequest)
            {
                return null;
            }

            public void NotifyServerCertificate(Certificate serverCertificate)
            {
                if (serverCertificate == null || serverCertificate.IsEmpty)
                    throw new TlsFatalAlert(AlertDescription.bad_certificate);

                X509CertificateStructure leaf = serverCertificate.GetCertificateAt(0);
                DateTime now = DateTime.UtcNow;
                if (now < leaf.StartDate.ToDateTime() || now > leaf.EndDate.ToDateTime())
                    throw new TlsFatalAlert(AlertDescription.certificate_expired);

                if (!MatchesHostname(leaf, _expectedHost))
                    throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }

            private static bool MatchesHostname(X509CertificateStructure cert, string expectedHost)
            {
                if (string.IsNullOrEmpty(expectedHost)) return false;

                X509Extensions exts = cert.TbsCertificate.Extensions;
                if (exts != null)
                {
                    X509Extension sanExt = exts.GetExtension(X509Extensions.SubjectAlternativeName);
                    if (sanExt != null)
                    {
                        GeneralNames gns = GeneralNames.GetInstance(Asn1Object.FromByteArray(sanExt.Value.GetOctets()));
                        foreach (GeneralName gn in gns.GetNames())
                        {
                            if (gn.TagNo == GeneralName.DnsName)
                            {
                                string dns = DerIA5String.GetInstance(gn.Name).GetString();
                                if (MatchHostPattern(dns, expectedHost)) return true;
                            }
                        }
                    }
                }

                // Fallback to CN if SAN absent
                IList cns = cert.Subject.GetValueList(X509Name.CN);
                if (cns != null)
                {
                    foreach (object cnObj in cns)
                    {
                        string cn = cnObj != null ? cnObj.ToString() : null;
                        if (MatchHostPattern(cn, expectedHost)) return true;
                    }
                }
                return false;
            }

            internal static bool MatchHostPattern(string pattern, string host)
            {
                if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(host)) return false;
                pattern = pattern.Trim().ToLowerInvariant();
                host = host.Trim().ToLowerInvariant();
                if (pattern == host) return true;
                if (pattern.StartsWith("*.", StringComparison.Ordinal))
                {
                    string suffix = pattern.Substring(1); // ".spotify.com"
                    if (!host.EndsWith(suffix, StringComparison.Ordinal)) return false;
                    int prefixLen = host.Length - suffix.Length;
                    // Single-label wildcard match: no dot before suffix
                    return prefixLen > 0 && host.IndexOf('.', 0, prefixLen) < 0;
                }
                return false;
            }
        }
    }
}
