using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FbAutoPoster.Models;

namespace FbAutoPoster.Services
{
    /// <summary>
    /// Client thuần C# gọi trực tiếp Gemini 3.8 TTS qua Interactions REST API (v1beta/interactions).
    /// Hỗ trợ giọng trẻ trung, chỉnh chu, hướng dẫn phong cách đọc (speech_metadata.style) và xuất trực tiếp file WAV 24kHz.
    /// </summary>
    public static class GeminiTtsClient
    {
        private const string InteractionsEndpoint = "https://generativelanguage.googleapis.com/v1beta/interactions";
        public const string DefaultModel = "gemini-3.8-flash-tts";
        public const string LiteModel = "gemini-3.8-flash-lite-tts";

        private static readonly HttpClient SharedClient = new()
        {
            // Cho phép tổng hợp mỗi đoạn dài tối đa ~10 phút audio mà không bị timeout HTTP sớm
            Timeout = TimeSpan.FromMinutes(6)
        };

        public static List<TtsVoiceOption> GetStudioVoices()
        {
            return new List<TtsVoiceOption>
            {
                new() { Id = "Leda", DisplayName = "Leda — Trẻ trung, tươi mới (Youthful — Khuyên dùng)", Engine = "gemini" },
                new() { Id = "Zephyr", DisplayName = "Zephyr — Sáng, năng động (Bright)", Engine = "gemini" },
                new() { Id = "Kore", DisplayName = "Kore — Chỉnh chu, chắc giọng (Firm)", Engine = "gemini" },
                new() { Id = "Aoede", DisplayName = "Aoede — Nhẹ nhàng, tự nhiên (Breezy)", Engine = "gemini" },
                new() { Id = "Puck", DisplayName = "Puck — Vui tươi, sôi nổi (Upbeat)", Engine = "gemini" },
                new() { Id = "Sulafat", DisplayName = "Sulafat — Ấm áp, truyền cảm (Warm)", Engine = "gemini" },
                new() { Id = "Charon", DisplayName = "Charon — Chỉnh chu, thuyết minh (Informative)", Engine = "gemini" },
                new() { Id = "Iapetus", DisplayName = "Iapetus — Rõ ràng, mạch lạc (Clear)", Engine = "gemini" },
                new() { Id = "Fenrir", DisplayName = "Fenrir — Nhiệt huyết, review năng động (Excitable)", Engine = "gemini" },
                new() { Id = "Laomedeia", DisplayName = "Laomedeia — Tươi vui, trẻ trung (Upbeat)", Engine = "gemini" },
                new() { Id = "Sadachbia", DisplayName = "Sadachbia — Sống động, tự nhiên (Lively)", Engine = "gemini" },
                new() { Id = "Achird", DisplayName = "Achird — Thân thiện, gần gũi (Friendly)", Engine = "gemini" },
                new() { Id = "Vindemiatrix", DisplayName = "Vindemiatrix — Dịu dàng, kể chuyện (Gentle)", Engine = "gemini" },
                new() { Id = "Gacrux", DisplayName = "Gacrux — Chững chạc, điềm đạm (Mature)", Engine = "gemini" }
            };
        }

        /// <summary>
        /// Gọi Gemini 3.8 TTS tổng hợp 1 đoạn văn bản thành dữ liệu WAV hoàn chỉnh (24kHz mono 16-bit PCM).
        /// Tự động chờ (đọc Retry-After / retryDelay từ Google) và làm lại tối đa 6 lần khi gặp lỗi giới hạn tốc độ (429) hoặc server quá tải (503).
        /// </summary>
        public static async Task<byte[]> SynthesizeChunkWavAsync(
            string text,
            string voiceName,
            string model,
            string? stylePrompt,
            double speedMultiplier,
            string apiKey,
            CancellationToken ct,
            Action<string>? log = null,
            Action<string, int?>? statusCallback = null)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("Vui lòng nhập Gemini API Key (tạo miễn phí tại aistudio.google.com/apikey) trước khi dùng Gemini AI TTS.");

            string chosenModel = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
            string chosenVoice = string.IsNullOrWhiteSpace(voiceName) ? "Leda" : voiceName.Trim();
            string effectiveStyle = BuildEffectiveStyle(stylePrompt, speedMultiplier);

            object contentItem = string.IsNullOrWhiteSpace(effectiveStyle)
                ? new
                {
                    type = "text",
                    text
                }
                : new
                {
                    type = "text",
                    text,
                    annotations = new object[]
                    {
                        new
                        {
                            type = "speech_metadata",
                            style = effectiveStyle
                        }
                    }
                };

            var payload = new
            {
                model = chosenModel,
                input = new object[]
                {
                    new
                    {
                        type = "user_input",
                        content = new[] { contentItem }
                    }
                },
                response_format = new
                {
                    type = "audio"
                },
                generation_config = new
                {
                    speech_config = new object[]
                    {
                        new { voice = chosenVoice }
                    }
                }
            };

            string jsonBody = JsonSerializer.Serialize(payload);
            const int maxAttempts = 6;
            Exception? lastEx = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, InteractionsEndpoint);
                    req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                    using var resp = await SharedClient.SendAsync(req, ct);
                    string respText = await resp.Content.ReadAsStringAsync(ct);

                    if (!resp.IsSuccessStatusCode)
                    {
                        string detail = ExtractApiErrorMessage(respText);
                        string shortDetail = TrimShort(detail, 90);
                        int statusCode = (int)resp.StatusCode;

                        if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                        {
                            throw new InvalidOperationException($"Sai Gemini API Key hoặc không có quyền ({statusCode}).");
                        }
                        if (resp.StatusCode == HttpStatusCode.BadRequest)
                        {
                            throw new InvalidOperationException($"Yêu cầu không hợp lệ (400): {shortDetail}");
                        }

                        // Lỗi giới hạn tốc độ / quota (429) hoặc server bận tạm thời (500/502/503/504)
                        bool isRateLimit = statusCode == 429 ||
                            detail.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
                            detail.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                            detail.Contains("rate limit", StringComparison.OrdinalIgnoreCase);

                        bool isTransientServer = statusCode is 500 or 502 or 503 or 504;

                        if (isRateLimit)
                        {
                            // Nếu hết sạch hạn mức cả ngày (RPD) thì báo thẳng, tránh chờ vô ích
                            if (IsDailyQuotaExhausted(respText, detail))
                            {
                                throw new InvalidOperationException("Hết hạn mức miễn phí trong ngày (RPD). Đổi sang bản Lite hoặc thử lại ngày mai.");
                            }

                            lastEx = new InvalidOperationException("Vượt giới hạn tốc độ Gemini (429).");
                            if (attempt < maxAttempts)
                            {
                                int waitSec = ResolveRetryDelaySeconds(resp, respText, attempt, isRateLimit: true);
                                await WaitWithCountdownAsync(
                                    waitSec,
                                    $"⏳ Giới hạn tốc độ (429) — chờ {waitSec}s, thử lại ({attempt + 1}/{maxAttempts})",
                                    $"⏳ Giới hạn tốc độ (429) • Thử lại {attempt + 1}/{maxAttempts}",
                                    log,
                                    statusCallback,
                                    ct);
                                continue;
                            }
                            throw lastEx;
                        }

                        if (isTransientServer && attempt < maxAttempts)
                        {
                            lastEx = new InvalidOperationException($"Server Gemini bận (HTTP {statusCode}).");
                            int waitSec = ResolveRetryDelaySeconds(resp, respText, attempt, isRateLimit: false);
                            await WaitWithCountdownAsync(
                                waitSec,
                                $"⏳ Server bận ({statusCode}) — chờ {waitSec}s, thử lại ({attempt + 1}/{maxAttempts})",
                                $"⏳ Server bận ({statusCode}) • Thử lại {attempt + 1}/{maxAttempts}",
                                log,
                                statusCallback,
                                ct);
                            continue;
                        }

                        throw new InvalidOperationException($"Lỗi Gemini ({statusCode}): {shortDetail}");
                    }

                    byte[] audioBytes = ExtractAudioBytesFromInteraction(respText);
                    if (audioBytes.Length < 44)
                        throw new InvalidOperationException("Gemini không trả về dữ liệu âm thanh.");

                    return EnsureWavContainer(audioBytes);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    if (attempt < maxAttempts)
                    {
                        int waitSec = Math.Min(30, 4 * attempt);
                        await WaitWithCountdownAsync(
                            waitSec,
                            $"⏳ Lỗi kết nối — chờ {waitSec}s, thử lại ({attempt + 1}/{maxAttempts})",
                            $"⏳ Mất kết nối tạm thời • Thử lại {attempt + 1}/{maxAttempts}",
                            log,
                            statusCallback,
                            ct);
                    }
                }
            }

            throw new InvalidOperationException($"Thất bại sau {maxAttempts} lần thử: {TrimShort(lastEx?.Message ?? "Lỗi không xác định", 90)}", lastEx);
        }

        private static string TrimShort(string text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string singleLine = System.Text.RegularExpressions.Regex.Replace(text.Trim(), @"\s+", " ");
            return singleLine.Length <= maxLen ? singleLine : singleLine[..maxLen].TrimEnd() + "...";
        }

        private static bool IsDailyQuotaExhausted(string rawBody, string detail)
        {
            string combined = (rawBody + " " + detail).ToLowerInvariant();
            bool mentionsDay = combined.Contains("per day") ||
                               combined.Contains("per_day") ||
                               combined.Contains("perday") ||
                               combined.Contains("requestsperday") ||
                               combined.Contains("daily limit");
            bool mentionsMinute = combined.Contains("per minute") ||
                                  combined.Contains("per_minute") ||
                                  combined.Contains("requestsperminute");
            return mentionsDay && !mentionsMinute;
        }

        private static int ResolveRetryDelaySeconds(HttpResponseMessage resp, string respText, int attempt, bool isRateLimit)
        {
            // 1. Ưu tiên HTTP Retry-After header nếu server trả về
            if (resp.Headers.RetryAfter != null)
            {
                if (resp.Headers.RetryAfter.Delta.HasValue)
                {
                    int sec = (int)Math.Ceiling(resp.Headers.RetryAfter.Delta.Value.TotalSeconds);
                    if (sec >= 1 && sec <= 180) return sec + 2;
                }
                else if (resp.Headers.RetryAfter.Date.HasValue)
                {
                    int sec = (int)Math.Ceiling((resp.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds);
                    if (sec >= 1 && sec <= 180) return sec + 2;
                }
            }

            // 2. Parse gợi ý thời gian chờ trong JSON error của Google (vd: "retryDelay": "42s" hoặc "Please retry in 34.5s")
            try
            {
                var retryInMatch = System.Text.RegularExpressions.Regex.Match(
                    respText,
                    @"(?:retry\s+in|retryDelay""\s*:\s*"")\s*(\d+(?:\.\d+)?)\s*s",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (retryInMatch.Success &&
                    double.TryParse(retryInMatch.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedSec))
                {
                    int sec = (int)Math.Ceiling(parsedSec) + 2;
                    if (sec >= 2 && sec <= 180) return sec;
                }
            }
            catch { }

            // 3. Bậc thang chờ mặc định: RPM Google tính theo khung 60s nên chờ đủ dài để vượt cửa sổ giới hạn
            if (isRateLimit)
            {
                return attempt switch
                {
                    1 => 20,
                    2 => 40,
                    3 => 65,
                    4 => 90,
                    _ => 120
                };
            }

            return attempt switch
            {
                1 => 5,
                2 => 10,
                3 => 20,
                _ => 30
            };
        }

        private static async Task WaitWithCountdownAsync(
            int totalSeconds,
            string startMessage,
            string statusLabel,
            Action<string>? log,
            Action<string, int?>? statusCallback,
            CancellationToken ct)
        {
            log?.Invoke("  " + startMessage);
            for (int remain = totalSeconds; remain > 0; remain--)
            {
                ct.ThrowIfCancellationRequested();
                statusCallback?.Invoke(statusLabel, remain);
                await Task.Delay(1000, ct);
            }
            statusCallback?.Invoke("↻ Đang gửi lại yêu cầu...", null);
        }

        private static string BuildEffectiveStyle(string? userStyle, double speedMultiplier)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(userStyle))
                parts.Add(userStyle.Trim());

            if (speedMultiplier <= 0.85)
                parts.Add("speaking slowly and clearly");
            else if (speedMultiplier >= 1.35)
                parts.Add("speaking briskly and energetically");
            else if (speedMultiplier >= 1.15)
                parts.Add("speaking at a slightly lively pace");

            return string.Join(", ", parts);
        }

        private static byte[] ExtractAudioBytesFromInteraction(string responseJson)
        {
            using var doc = JsonDocument.Parse(responseJson);
            var root = doc.RootElement;

            // Interactions API: steps[].content[].data (với type == "audio")
            if (root.TryGetProperty("steps", out var stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
            {
                string? lastAudioB64 = null;
                foreach (var step in stepsEl.EnumerateArray())
                {
                    if (step.TryGetProperty("type", out var stepType) &&
                        !string.Equals(stepType.GetString(), "model_output", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (step.TryGetProperty("content", out var contentArr) && contentArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in contentArr.EnumerateArray())
                        {
                            if (item.TryGetProperty("type", out var itemType) &&
                                string.Equals(itemType.GetString(), "audio", StringComparison.OrdinalIgnoreCase) &&
                                item.TryGetProperty("data", out var dataProp))
                            {
                                string? b64 = dataProp.GetString();
                                if (!string.IsNullOrWhiteSpace(b64))
                                    lastAudioB64 = b64;
                            }
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(lastAudioB64))
                    return Convert.FromBase64String(lastAudioB64);
            }

            // Dự phòng nếu API trả về outputs[].data
            if (root.TryGetProperty("outputs", out var outputsEl) && outputsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in outputsEl.EnumerateArray())
                {
                    if (item.TryGetProperty("type", out var itemType) &&
                        string.Equals(itemType.GetString(), "audio", StringComparison.OrdinalIgnoreCase) &&
                        item.TryGetProperty("data", out var dataProp))
                    {
                        string? b64 = dataProp.GetString();
                        if (!string.IsNullOrWhiteSpace(b64))
                            return Convert.FromBase64String(b64);
                    }
                }
            }

            throw new InvalidOperationException("Phản hồi từ Gemini API không chứa dữ liệu âm thanh.");
        }

        private static string ExtractApiErrorMessage(string respText)
        {
            try
            {
                using var doc = JsonDocument.Parse(respText);
                if (doc.RootElement.TryGetProperty("error", out var errEl))
                {
                    if (errEl.TryGetProperty("message", out var msgEl) && !string.IsNullOrWhiteSpace(msgEl.GetString()))
                        return msgEl.GetString()!;
                }
            }
            catch { }

            return respText.Length > 300 ? respText[..300] + "..." : respText;
        }

        /// <summary>
        /// Đảm bảo dữ liệu âm thanh có header RIFF/WAVE hợp lệ (Gemini 3.8 unary trả sẵn audio/wav; nếu gặp raw PCM 24kHz 16-bit mono thì tự bọc RIFF).
        /// </summary>
        private static byte[] EnsureWavContainer(byte[] bytes)
        {
            if (bytes.Length >= 12 &&
                bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F')
            {
                return bytes;
            }

            return WrapPcmAsWav(bytes, sampleRate: 24000, channels: 1, bitsPerSample: 16);
        }

        /// <summary>
        /// Ghép nhiều file WAV cùng định dạng PCM (24kHz 16-bit mono) thành 1 file WAV chuẩn duy nhất, có thêm khoảng lặng ngắn giữa các đoạn.
        /// </summary>
        public static byte[] MergeWavChunks(IReadOnlyList<byte[]> wavChunks, int silenceGapMs = 180)
        {
            if (wavChunks.Count == 0) return Array.Empty<byte>();
            if (wavChunks.Count == 1) return wavChunks[0];

            int sampleRate = 24000;
            short channels = 1;
            short bitsPerSample = 16;

            using var pcmStream = new MemoryStream();
            for (int i = 0; i < wavChunks.Count; i++)
            {
                byte[] chunk = wavChunks[i];
                if (TryExtractWavPcm(chunk, out int sr, out short ch, out short bps, out int dataOffset, out int dataLength))
                {
                    if (i == 0)
                    {
                        sampleRate = sr;
                        channels = ch;
                        bitsPerSample = bps;
                    }
                    pcmStream.Write(chunk, dataOffset, dataLength);
                }
                else
                {
                    pcmStream.Write(chunk, 0, chunk.Length);
                }

                if (i < wavChunks.Count - 1 && silenceGapMs > 0)
                {
                    int bytesPerSample = Math.Max(1, (bitsPerSample / 8) * channels);
                    int silenceBytes = (sampleRate * silenceGapMs / 1000) * bytesPerSample;
                    if (silenceBytes > 0)
                        pcmStream.Write(new byte[silenceBytes], 0, silenceBytes);
                }
            }

            return WrapPcmAsWav(pcmStream.ToArray(), sampleRate, channels, bitsPerSample);
        }

        private static bool TryExtractWavPcm(
            byte[] wav,
            out int sampleRate,
            out short channels,
            out short bitsPerSample,
            out int dataOffset,
            out int dataLength)
        {
            sampleRate = 24000;
            channels = 1;
            bitsPerSample = 16;
            dataOffset = 0;
            dataLength = wav.Length;

            if (wav.Length < 44 ||
                wav[0] != (byte)'R' || wav[1] != (byte)'I' || wav[2] != (byte)'F' || wav[3] != (byte)'F' ||
                wav[8] != (byte)'W' || wav[9] != (byte)'A' || wav[10] != (byte)'V' || wav[11] != (byte)'E')
            {
                return false;
            }

            int pos = 12;
            while (pos + 8 <= wav.Length)
            {
                string chunkId = Encoding.ASCII.GetString(wav, pos, 4);
                int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 4, 4));
                pos += 8;

                if (chunkSize < 0 || pos + chunkSize > wav.Length)
                    chunkSize = Math.Max(0, wav.Length - pos);

                if (chunkId == "fmt " && chunkSize >= 16)
                {
                    channels = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(pos + 2, 2));
                    sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 4, 4));
                    bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(pos + 14, 2));
                }
                else if (chunkId == "data")
                {
                    dataOffset = pos;
                    dataLength = chunkSize;
                    return true;
                }

                pos += chunkSize + (chunkSize % 2);
            }

            return false;
        }

        private static byte[] WrapPcmAsWav(byte[] pcmData, int sampleRate, short channels, short bitsPerSample)
        {
            int byteRate = sampleRate * channels * (bitsPerSample / 8);
            short blockAlign = (short)(channels * (bitsPerSample / 8));
            int riffSize = 36 + pcmData.Length;

            var wav = new byte[44 + pcmData.Length];
            Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), riffSize);
            Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
            Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), channels);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), byteRate);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), blockAlign);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), bitsPerSample);
            Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), pcmData.Length);
            Buffer.BlockCopy(pcmData, 0, wav, 44, pcmData.Length);
            return wav;
        }
    }
}
