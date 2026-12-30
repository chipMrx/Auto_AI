using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FbAutoPoster.Services
{
    /// <summary>
    /// Client thuần C# kết nối trực tiếp Microsoft Edge Neural TTS (Azure Neural Voices) qua WebSocket.
    /// Hỗ trợ đầy đủ thuật toán xác thực Sec-MS-GEC v2 (SHA-256 + CS64), MUID cookie và tự đồng bộ lệch giờ hệ thống.
    /// </summary>
    public static class EdgeTtsClient
    {
        private const string BaseUrl = "speech.platform.bing.com/consumer/speech/synthesize/readaloud";
        private const string TrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";
        private const string ChromiumFullVersion = "143.0.3650.75";
        private const string ChromiumMajorVersion = "143";
        private const string SecMsGecVersion = "2-" + ChromiumFullVersion;
        private const double WinEpoch = 11644473600.0;
        private const double SecondsToNs = 1e9;

        private static double _clockSkewSeconds = 0.0;

        private static readonly uint[] Sha256Initial =
        {
            0x6A09E667u, 0xBB67AE85u, 0x3C6EF372u, 0xA54FF53Au,
            0x510E527Fu, 0x9B05688Cu, 0x1F83D9ABu, 0x5BE0CD19u
        };

        private static readonly uint[] Sha256State =
        {
            0xFD9FBEA2u, 0x91243CE7u, 0xBE499094u, 0xCD2E1E0Au,
            0x6C006F49u, 0x04BD35ABu, 0xFEB0A7E4u, 0x03EFFBD2u
        };

        private static readonly uint[] Sha256Schedule =
        {
            0xEB24BF9Eu, 0x1558691Fu, 0xA0C09EE2u, 0x0CFA32BAu,
            0xA622EE8Cu, 0xD1DD9491u, 0xC0DD25A0u, 0xF9E70AB6u,
            0xF0C31573u, 0x7058CE4Eu, 0x7188E606u, 0x00E5AB33u,
            0xD258B060u, 0x72766564u
        };

        private static readonly uint[] Sha256RoundConstants =
        {
            0x428A2F98u, 0x71374491u, 0xB5C0FBCFu, 0xE9B5DBA5u,
            0x3956C25Bu, 0x59F111F1u, 0x923F82A4u, 0xAB1C5ED5u,
            0xD807AA98u, 0x12835B01u, 0x243185BEu, 0x550C7DC3u,
            0x72BE5D74u, 0x80DEB1FEu, 0x9BDC06A7u, 0xC19BF174u,
            0xE49B69C1u, 0xEFBE4786u, 0x0FC19DC6u, 0x240CA1CCu,
            0x2DE92C6Fu, 0x4A7484AAu, 0x5CB0A9DCu, 0x76F988DAu,
            0x983E5152u, 0xA831C66Du, 0xB00327C8u, 0xBF597FC7u,
            0xC6E00BF3u, 0xD5A79147u, 0x06CA6351u, 0x14292967u,
            0x27B70A85u, 0x2E1B2138u, 0x4D2C6DFCu, 0x53380D13u,
            0x650A7354u, 0x766A0ABBu, 0x81C2C92Eu, 0x92722C85u,
            0xA2BFE8A1u, 0xA81A664Bu, 0xC24B8B70u, 0xC76C51A3u,
            0xD192E819u, 0xD6990624u, 0xF40E3585u, 0x106AA070u,
            0x19A4C116u, 0x1E376C08u, 0x2748774Cu, 0x34B0BCB5u,
            0x391C0CB3u, 0x4ED8AA4Au, 0x5B9CCA4Fu, 0x682E6FF3u,
            0x748F82EEu, 0x78A5636Fu, 0x84C87814u, 0x8CC70208u,
            0x90BEFFFAu, 0xA4506CEBu, 0xBEF9A3F7u, 0xC67178F2u
        };

        private const uint Sha256Adjustment = 0xC9DC06A7u;
        private const uint Sha256Sigma0Adjustment = 0x059C0B80u;
        private const uint Sha256Sigma1Adjustment = 0x000B92C0u;

        private static readonly uint[] Sha256BlockConstants = BuildBlockConstants();

        private static readonly (uint Coefficient, uint Offset)[] Cs64Coefficients =
        {
            (0xE82E91B1u, 0xB32700D0u),
            (0x44DE24C6u, 0x88DFF51Du),
            (0x3BEB65BCu, 0x29514038u),
            (0xC89C5933u, 0xB328CBDFu),
            (0x8D1EC211u, 0xD405B4D5u),
            (0x314EF5D5u, 0x26E55F3Cu),
            (0xE92491B1u, 0x607801C6u),
            (0xF0A5B9D5u, 0x82B2C1FBu),
            (0x06064CF3u, 0xFA51A3DAu),
            (0xDA79FA60u, 0x207CC464u),
            (0xBED20560u, 0x3C3C74F3u),
            (0x89F9C9F8u, 0xD2D14B61u),
            (0x35FA38C6u, 0xBB04A2C1u),
            (0xCB49E3C6u, 0xC5626167u)
        };

        private const uint Cs64Factor = 0x82893933u;
        private const uint Cs64Adjustment0 = 0xF2F90B1Au;
        private const uint Cs64Adjustment1 = 0x0B1A0000u;

        private static readonly string[] Days = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
        private static readonly string[] Months =
        {
            "Jan", "Feb", "Mar", "Apr", "May", "Jun",
            "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"
        };

        private static uint[] BuildBlockConstants()
        {
            var arr = (uint[])Sha256RoundConstants.Clone();
            arr[14] = Sha256Adjustment;
            return arr;
        }

        private static uint Rol16(uint value) => (value << 16) | (value >> 16);

        private static uint Rotr(uint value, int shift) => (value >> shift) | (value << (32 - shift));

        private static uint Sigma0(uint value) => Rotr(value, 7) ^ Rotr(value, 18) ^ (value >> 3);

        private static uint Sigma1(uint value) => Rotr(value, 17) ^ Rotr(value, 19) ^ (value >> 10);

        private static uint[] Sha256Rounds(uint[] state, uint[] words, int firstRound = 0)
        {
            unchecked
            {
                uint a = state[0], b = state[1], c = state[2], d = state[3];
                uint e = state[4], f = state[5], g = state[6], h = state[7];
                uint[] constants = firstRound == 14 ? Sha256BlockConstants : Sha256RoundConstants;

                for (int i = firstRound; i < 64; i++)
                {
                    uint s1 = Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25);
                    uint ch = g ^ (e & (f ^ g));
                    uint t1 = h + s1 + ch + constants[i] + words[i];
                    uint s0 = Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22);
                    uint maj = (a & b) | (c & (a | b));
                    uint t2 = s0 + maj;

                    h = g;
                    g = f;
                    f = e;
                    e = d + t1;
                    d = c;
                    c = b;
                    b = a;
                    a = t1 + t2;
                }

                return new[] { a, b, c, d, e, f, g, h };
            }
        }

        private static void ExpandSha256Schedule(uint[] words, int firstWord = 16)
        {
            unchecked
            {
                for (int i = firstWord; i < 64; i++)
                {
                    words[i] = Sigma1(words[i - 2]) + words[i - 7] + Sigma0(words[i - 15]) + words[i - 16];
                }
            }
        }

        private static uint[] Sha256Init(byte[] firstSevenBytes)
        {
            unchecked
            {
                var words = new uint[64];
                words[14] = ((uint)firstSevenBytes[0] << 16)
                          | ((uint)firstSevenBytes[1] << 8)
                          | firstSevenBytes[2];
                words[15] = BinaryPrimitives.ReadUInt32BigEndian(firstSevenBytes.AsSpan(3, 4));

                for (int index = 16; index < 30; index++)
                {
                    uint value = Sha256Schedule[index - 16];
                    if (index - 2 >= 14)
                    {
                        uint s1 = Sigma1(words[index - 2]);
                        value += index == 16 ? (s1 ^ Sha256Sigma1Adjustment) : s1;
                    }
                    if (index - 7 >= 14)
                    {
                        value += words[index - 7];
                    }
                    if (index - 15 >= 14)
                    {
                        uint s0 = Sigma0(words[index - 15]);
                        value += index == 29 ? (s0 ^ Sha256Sigma0Adjustment) : s0;
                    }
                    words[index] = value;
                }

                words[30] = Sigma1(words[28])
                          + words[23]
                          + Sigma0(words[15])
                          + words[14]
                          + Sha256Adjustment
                          - Sha256RoundConstants[14];

                ExpandSha256Schedule(words, 31);
                var working = Sha256Rounds(Sha256State, words, 14);
                var result = new uint[8];
                for (int i = 0; i < 8; i++)
                    result[i] = Sha256Initial[i] + working[i];
                return result;
            }
        }

        private static byte[] Sha256Digest(byte[] data)
        {
            if (data.Length < 7)
                throw new ArgumentException("Token data must contain at least 7 bytes.", nameof(data));

            unchecked
            {
                ulong totalLength = (ulong)(57 + data.Length);
                int remaining = data.Length - 7;
                int zeroPadLen = (int)((55 - (long)totalLength) % 64);
                if (zeroPadLen < 0) zeroPadLen += 64;

                var padded = new byte[remaining + 1 + zeroPadLen + 8];
                Buffer.BlockCopy(data, 7, padded, 0, remaining);
                padded[remaining] = 0x80;
                BinaryPrimitives.WriteUInt64BigEndian(padded.AsSpan(padded.Length - 8, 8), totalLength * 8UL);

                var state = Sha256Init(data[..7]);
                var words = new uint[64];
                for (int offset = 0; offset < padded.Length; offset += 64)
                {
                    for (int i = 0; i < 16; i++)
                    {
                        words[i] = BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(offset + i * 4, 4));
                    }
                    ExpandSha256Schedule(words, 16);
                    var working = Sha256Rounds(state, words, 0);
                    for (int i = 0; i < 8; i++)
                        state[i] += working[i];
                }

                var digest = new byte[32];
                for (int i = 0; i < 8; i++)
                    BinaryPrimitives.WriteUInt32BigEndian(digest.AsSpan(i * 4, 4), state[i]);
                return digest;
            }
        }

        private static List<uint> WordsLe4Even(byte[] data)
        {
            int padLen = (-data.Length) % 4;
            if (padLen < 0) padLen += 4;
            var padded = new byte[data.Length + padLen];
            Buffer.BlockCopy(data, 0, padded, 0, data.Length);

            var words = new List<uint>(padded.Length / 4 + 1);
            for (int i = 0; i < padded.Length; i += 4)
            {
                words.Add(BinaryPrimitives.ReadUInt32LittleEndian(padded.AsSpan(i, 4)));
            }
            if (words.Count % 2 != 0)
                words.Add(0u);
            return words;
        }

        private static (uint Low, uint High) Cs64Digest(byte[] data, byte[] digest)
        {
            unchecked
            {
                uint keyA = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(0, 4)) | 1u;
                uint keyB = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(4, 4)) | 1u;
                uint factor0 = keyA * Cs64Factor;
                uint factor1 = keyB * Cs64Factor;

                var terms = new List<uint>(Cs64Coefficients.Length + data.Length / 4 + 4);
                var offsets = new List<uint>(Cs64Coefficients.Length + data.Length / 4 + 4);

                for (int i = 0; i < Cs64Coefficients.Length; i++)
                {
                    terms.Add(Cs64Coefficients[i].Coefficient * (i % 2 == 0 ? factor0 : factor1));
                    offsets.Add(Cs64Coefficients[i].Offset);
                }

                var prefixed = new byte[data.Length + 1];
                prefixed[0] = 0;
                Buffer.BlockCopy(data, 0, prefixed, 1, data.Length);
                var dataWords = WordsLe4Even(prefixed);

                for (int i = 0; i < dataWords.Count; i++)
                {
                    uint word = dataWords[i];
                    uint term = word * (i % 2 == 0 ? keyA : keyB);
                    uint offset = Rol16(word) * (i % 2 == 0 ? 0xEF0569FBu : 0xC31713DBu);
                    if (i == 0)
                    {
                        term += Cs64Adjustment0 * factor0;
                        offset += Cs64Adjustment1;
                    }
                    terms.Add(term);
                    offsets.Add(offset);
                }

                uint swapAcc = 0u, swapLast = 0u, state = 0u, acc = 0u;
                for (int i = 0; i < terms.Count; i += 2)
                {
                    uint x = terms[i];
                    uint y = terms[i + 1];

                    uint t = Rol16(offsets[i] + x);
                    uint q = t * 0x76F50F34u;
                    swapAcc += Rol16(q) * 0xC3EFEA97u + q;

                    t = Rol16(offsets[i + 1] + y);
                    q = t * 0x1881CE3Cu;
                    swapLast = Rol16(q) * 0x35BD1EC9u + q;
                    swapAcc += swapLast;

                    state = state * keyA + x;
                    state = Rol16(state) * 0xCF98B111u;
                    state = Rol16(state) * 0x87085B9Fu;
                    state = Rol16(state) * 0x12CEB96Du;
                    state = Rol16(state) * 0x257E1D83u;
                    acc += state;

                    t = state * keyB + y;
                    t = Rol16(t) * 0xA27416F5u;
                    t = Rol16(t) * 0xD38396FFu;
                    state = Rol16(Rol16(t) * 0x7C932B89u) * 0xBFA49F69u;
                    acc += state;
                }

                return (swapLast ^ state, swapAcc ^ acc);
            }
        }

        public static string GenerateSecMsGecV2(double? unixTimestamp = null)
        {
            double ticks = unixTimestamp ?? (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 + _clockSkewSeconds);
            ticks += WinEpoch;
            ticks -= ticks % 300.0;
            ticks *= SecondsToNs / 100.0;

            string strToHash = ticks.ToString("F0", CultureInfo.InvariantCulture) + TrustedClientToken;
            byte[] data = Encoding.ASCII.GetBytes(strToHash);

            byte[] shaDigest = Sha256Digest(data);
            var (csLow, csHigh) = Cs64Digest(data, shaDigest);

            var csBytes = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(csBytes.AsSpan(0, 4), csLow);
            BinaryPrimitives.WriteUInt32LittleEndian(csBytes.AsSpan(4, 4), csHigh);

            string csHex = Convert.ToHexString(csBytes);
            string shaHex = Convert.ToHexString(shaDigest);
            return $"{csHex}-{shaHex}";
        }

        private static string GenerateMuid()
        {
            Span<byte> bytes = stackalloc byte[16];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToHexString(bytes);
        }

        private static string FormatJsUtcDate()
        {
            DateTime utc = DateTime.UtcNow;
            return $"{Days[(int)utc.DayOfWeek]} {Months[utc.Month - 1]} {utc.Day:00} {utc.Year:0000} " +
                   $"{utc.Hour:00}:{utc.Minute:00}:{utc.Second:00} GMT+0000 (Coordinated Universal Time)";
        }

        /// <summary>
        /// Chuyển short voice name (vd: vi-VN-HoaiMyNeural) sang tên đầy đủ Microsoft Edge yêu cầu trong SSML.
        /// </summary>
        public static string NormalizeVoiceName(string voice)
        {
            string trimmed = (voice ?? "vi-VN-HoaiMyNeural").Trim();
            if (trimmed.StartsWith("Microsoft Server Speech Text to Speech Voice", StringComparison.OrdinalIgnoreCase))
                return trimmed;

            var match = Regex.Match(trimmed, @"^([a-z]{2,}(?:-[A-Z][a-z]{3})?)-([A-Z]{2,})-(.+Neural)$");
            if (match.Success)
            {
                string lang = match.Groups[1].Value;
                string region = match.Groups[2].Value;
                string name = match.Groups[3].Value;
                int dash = name.IndexOf('-');
                if (dash >= 0)
                {
                    region = $"{region}-{name[..dash]}";
                    name = name[(dash + 1)..];
                }
                return $"Microsoft Server Speech Text to Speech Voice ({lang}-{region}, {name})";
            }

            return "Microsoft Server Speech Text to Speech Voice (vi-VN, HoaiMyNeural)";
        }

        private static string SanitizeTextForSsml(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text)
            {
                // Bỏ các ký tự điều khiển XML không hợp lệ
                if ((ch >= 0x00 && ch <= 0x08) || ch == 0x0B || ch == 0x0C || (ch >= 0x0E && ch <= 0x1F))
                {
                    sb.Append(' ');
                }
                else
                {
                    sb.Append(ch);
                }
            }
            return SecurityElement.Escape(sb.ToString()) ?? string.Empty;
        }

        /// <summary>
        /// Đồng bộ độ lệch đồng hồ từ server Microsoft (phòng trường hợp máy tính người dùng lệch giờ gây lỗi 403).
        /// </summary>
        private static async Task TrySyncClockSkewAsync(CancellationToken ct)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                using var req = new HttpRequestMessage(HttpMethod.Head, "https://speech.platform.bing.com/");
                using var resp = await http.SendAsync(req, ct);
                if (resp.Headers.Date.HasValue)
                {
                    double serverUnix = resp.Headers.Date.Value.ToUnixTimeMilliseconds() / 1000.0;
                    double localUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                    _clockSkewSeconds = serverUnix - localUnix;
                }
            }
            catch
            {
                // Không chặn nếu không lấy được Date header
            }
        }

        /// <summary>
        /// Tổng hợp 1 đoạn văn bản thành dữ liệu âm thanh MP3 (24kHz 48kbps) bằng Microsoft Edge Neural TTS.
        /// Tự động retry tối đa 5 lần với ConnectionId/MUID mới nếu node Microsoft reset kết nối tạm thời.
        /// </summary>
        public static async Task<byte[]> SynthesizeChunkAsync(
            string text,
            string voiceShortName,
            double speedMultiplier,
            int pitchHz,
            CancellationToken ct,
            Action<string>? log = null)
        {
            const int maxAttempts = 6;
            Exception? lastEx = null;
            bool clockSynced = false;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await SynthesizeSingleAttemptAsync(text, voiceShortName, speedMultiplier, pitchHz, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (WebSocketException wsEx)
                {
                    lastEx = wsEx;
                    if (!clockSynced && wsEx.Message.Contains("403", StringComparison.OrdinalIgnoreCase))
                    {
                        clockSynced = true;
                        await TrySyncClockSkewAsync(ct);
                    }
                    if (attempt < maxAttempts)
                    {
                        int waitMs = attempt switch
                        {
                            1 => 900,
                            2 => 1600,
                            3 => 2400,
                            4 => 3200,
                            _ => 4200
                        };
                        log?.Invoke($"    ↻ Server Edge đang bận/giới hạn tạm thời, đợi {waitMs / 1000.0:0.0}s rồi thử lại ({attempt + 1}/{maxAttempts})...");
                        await Task.Delay(waitMs, ct);
                    }
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    if (attempt < maxAttempts)
                    {
                        int waitMs = attempt * 1500;
                        log?.Invoke($"    ↻ Lỗi tạm thời, đợi {waitMs / 1000.0:0.0}s rồi thử lại ({attempt + 1}/{maxAttempts})...");
                        await Task.Delay(waitMs, ct);
                    }
                }
            }

            throw new InvalidOperationException(
                $"Không thể kết nối Microsoft Edge Neural TTS sau {maxAttempts} lần thử. Hãy thử bấm lại hoặc chuyển sang bộ đọc khác. Chi tiết: {lastEx?.Message}",
                lastEx);
        }

        private static async Task<byte[]> SynthesizeSingleAttemptAsync(
            string text,
            string voiceShortName,
            double speedMultiplier,
            int pitchHz,
            CancellationToken ct)
        {
            string connId = Guid.NewGuid().ToString("N");
            string secMsGec = GenerateSecMsGecV2();
            string wsUri = $"wss://{BaseUrl}/edge/v1?TrustedClientToken={TrustedClientToken}" +
                           $"&ConnectionId={connId}&Sec-MS-GEC={secMsGec}&Sec-MS-GEC-Version={SecMsGecVersion}";

            using var ws = new ClientWebSocket();
            ws.Options.DangerousDeflateOptions = new WebSocketDeflateOptions();
            ws.Options.KeepAliveInterval = TimeSpan.Zero;
            ws.Options.SetRequestHeader("Pragma", "no-cache");
            ws.Options.SetRequestHeader("Cache-Control", "no-cache");
            ws.Options.SetRequestHeader("Origin", "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold");
            ws.Options.SetRequestHeader(
                "User-Agent",
                $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{ChromiumMajorVersion}.0.0.0 Safari/537.36 Edg/{ChromiumMajorVersion}.0.0.0");
            ws.Options.SetRequestHeader("Accept-Encoding", "gzip, deflate, br, zstd");
            ws.Options.SetRequestHeader("Accept-Language", "en-US,en;q=0.9");
            ws.Options.SetRequestHeader("Cookie", $"muid={GenerateMuid()};");

            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(15));
            await ws.ConnectAsync(new Uri(wsUri), connectCts.Token);

            string timestamp = FormatJsUtcDate();

            // 1. Gửi speech.config yêu cầu output MP3 24kHz 48kbps
            string configPayload =
                $"X-Timestamp:{timestamp}\r\n" +
                "Content-Type:application/json; charset=utf-8\r\n" +
                "Path:speech.config\r\n\r\n" +
                "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{" +
                "\"sentenceBoundaryEnabled\":\"true\",\"wordBoundaryEnabled\":\"false\"}," +
                "\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}}}\r\n";

            await SendTextFrameAsync(ws, configPayload, ct);

            // 2. Gửi SSML với giọng, tốc độ và cao độ
            string fullVoice = NormalizeVoiceName(voiceShortName);
            int ratePct = (int)Math.Round(Math.Clamp((speedMultiplier - 1.0) * 100.0, -50.0, 100.0));
            string rateStr = ratePct >= 0 ? $"+{ratePct}%" : $"{ratePct}%";
            int clampedPitch = Math.Clamp(pitchHz, -50, 50);
            string pitchStr = clampedPitch >= 0 ? $"+{clampedPitch}Hz" : $"{clampedPitch}Hz";
            string escapedText = SanitizeTextForSsml(text);

            string ssml =
                "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='en-US'>" +
                $"<voice name='{fullVoice}'>" +
                $"<prosody pitch='{pitchStr}' rate='{rateStr}' volume='+0%'>" +
                escapedText +
                "</prosody></voice></speak>";

            string ssmlPayload =
                $"X-RequestId:{Guid.NewGuid():N}\r\n" +
                "Content-Type:application/ssml+xml\r\n" +
                $"X-Timestamp:{timestamp}Z\r\n" +
                "Path:ssml\r\n\r\n" +
                ssml;

            await SendTextFrameAsync(ws, ssmlPayload, ct);

            // 3. Nhận dữ liệu âm thanh cho tới khi thấy Path:turn.end
            using var audioStream = new MemoryStream();
            var recvBuffer = new byte[16 * 1024];
            bool turnEnded = false;

            while (ws.State == WebSocketState.Open)
            {
                using var msgStream = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(TimeSpan.FromSeconds(45));
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(recvBuffer), readCts.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                        break;
                    if (result.Count > 0)
                        msgStream.Write(recvBuffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                byte[] frameBytes = msgStream.ToArray();
                if (result.MessageType == WebSocketMessageType.Text)
                {
                    string msgText = Encoding.UTF8.GetString(frameBytes);
                    if (msgText.Contains("Path:turn.end", StringComparison.OrdinalIgnoreCase))
                    {
                        turnEnded = true;
                        break;
                    }
                }
                else if (result.MessageType == WebSocketMessageType.Binary && frameBytes.Length >= 2)
                {
                    int headerLen = BinaryPrimitives.ReadUInt16BigEndian(frameBytes.AsSpan(0, 2));
                    if (2 + headerLen <= frameBytes.Length)
                    {
                        string headerText = Encoding.ASCII.GetString(frameBytes, 2, headerLen);
                        int audioOffset = 2 + headerLen;
                        int audioLen = frameBytes.Length - audioOffset;
                        if (audioLen > 0 && headerText.Contains("Path:audio", StringComparison.OrdinalIgnoreCase))
                        {
                            audioStream.Write(frameBytes, audioOffset, audioLen);
                        }
                    }
                }
            }

            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            }
            catch { }

            if (!turnEnded && audioStream.Length == 0)
                throw new InvalidOperationException("Server Edge TTS đóng kết nối trước khi gửi dữ liệu âm thanh.");

            if (audioStream.Length == 0)
                throw new InvalidOperationException("Edge TTS không trả về âm thanh cho đoạn văn bản này.");

            return audioStream.ToArray();
        }

        private static Task SendTextFrameAsync(ClientWebSocket ws, string payload, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            return ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, ct);
        }
    }
}
