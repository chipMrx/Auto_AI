using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FbAutoPoster.Models;

namespace FbAutoPoster.Services
{
    public class TextToSpeechService
    {
        private static readonly HttpClient SharedHttpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            return client;
        }

        public static List<TtsVoiceOption> GetOnlineVoices()
        {
            return new List<TtsVoiceOption>
            {
                new() { Id = "vi", DisplayName = "Tiếng Việt (vi)", Engine = "online" },
                new() { Id = "en", DisplayName = "Tiếng Anh — Mỹ (en)", Engine = "online" },
                new() { Id = "en-GB", DisplayName = "Tiếng Anh — Anh (en-GB)", Engine = "online" },
                new() { Id = "ja", DisplayName = "Tiếng Nhật (ja)", Engine = "online" },
                new() { Id = "ko", DisplayName = "Tiếng Hàn (ko)", Engine = "online" },
                new() { Id = "zh-CN", DisplayName = "Tiếng Trung — Giản thể (zh-CN)", Engine = "online" },
                new() { Id = "fr", DisplayName = "Tiếng Pháp (fr)", Engine = "online" },
                new() { Id = "th", DisplayName = "Tiếng Thái (th)", Engine = "online" }
            };
        }

        /// <summary>
        /// Liệt kê các giọng đọc Windows SAPI đã cài sẵn trên máy (chạy offline).
        /// </summary>
        public static List<TtsVoiceOption> GetWindowsSapiVoices()
        {
            var list = new List<TtsVoiceOption>();
            try
            {
                var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (voiceType == null) return list;

                dynamic? spVoice = Activator.CreateInstance(voiceType);
                if (spVoice == null) return list;

                dynamic voices = spVoice.GetVoices();
                int count = (int)voices.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic v = voices.Item(i);
                    string desc = Convert.ToString(v.GetDescription()) ?? $"Windows Voice #{i + 1}";
                    list.Add(new TtsVoiceOption
                    {
                        Id = desc,
                        DisplayName = desc,
                        Engine = "sapi"
                    });
                }
            }
            catch
            {
                // Máy chưa cài giọng SAPI hoặc không truy cập được COM
            }

            return list;
        }

        /// <summary>
        /// Tách văn bản dài thành các đoạn ngắn tự nhiên (<= maxChunkLength ký tự) theo dấu câu để đọc mượt và không bị cắt chữ.
        /// </summary>
        public static List<string> SplitTextIntoChunks(string text, int maxChunkLength = 180)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            string normalized = text.Replace("\r\n", "\n").Trim();
            var paragraphs = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries);

            foreach (var rawPara in paragraphs)
            {
                string para = Regex.Replace(rawPara.Trim(), @"\s+", " ");
                if (string.IsNullOrEmpty(para)) continue;

                if (para.Length <= maxChunkLength)
                {
                    result.Add(para);
                    continue;
                }

                // Tách theo câu (. ! ? ; :) trước
                var sentences = Regex.Split(para, @"(?<=[\.\!\?\;\:…])\s+");
                var current = new StringBuilder();

                foreach (var sentence in sentences)
                {
                    string s = sentence.Trim();
                    if (string.IsNullOrEmpty(s)) continue;

                    if (s.Length > maxChunkLength)
                    {
                        if (current.Length > 0)
                        {
                            result.Add(current.ToString().Trim());
                            current.Clear();
                        }

                        // Tách tiếp theo dấu phẩy hoặc khoảng trắng
                        var subParts = SplitLongSentence(s, maxChunkLength);
                        result.AddRange(subParts);
                        continue;
                    }

                    if (current.Length + s.Length + 1 > maxChunkLength && current.Length > 0)
                    {
                        result.Add(current.ToString().Trim());
                        current.Clear();
                    }

                    if (current.Length > 0) current.Append(' ');
                    current.Append(s);
                }

                if (current.Length > 0)
                {
                    result.Add(current.ToString().Trim());
                }
            }

            return result;
        }

        private static List<string> SplitLongSentence(string sentence, int maxLen)
        {
            var chunks = new List<string>();
            var clauses = Regex.Split(sentence, @"(?<=,)\s+");
            var current = new StringBuilder();

            foreach (var clause in clauses)
            {
                string c = clause.Trim();
                if (string.IsNullOrEmpty(c)) continue;

                if (c.Length > maxLen)
                {
                    if (current.Length > 0)
                    {
                        chunks.Add(current.ToString().Trim());
                        current.Clear();
                    }

                    var words = c.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var w in words)
                    {
                        if (w.Length > maxLen)
                        {
                            if (current.Length > 0)
                            {
                                chunks.Add(current.ToString().Trim());
                                current.Clear();
                            }
                            for (int i = 0; i < w.Length; i += maxLen)
                                chunks.Add(w.Substring(i, Math.Min(maxLen, w.Length - i)));
                            continue;
                        }

                        if (current.Length + w.Length + 1 > maxLen && current.Length > 0)
                        {
                            chunks.Add(current.ToString().Trim());
                            current.Clear();
                        }

                        if (current.Length > 0) current.Append(' ');
                        current.Append(w);
                    }
                    continue;
                }

                if (current.Length + c.Length + 1 > maxLen && current.Length > 0)
                {
                    chunks.Add(current.ToString().Trim());
                    current.Clear();
                }

                if (current.Length > 0) current.Append(' ');
                current.Append(c);
            }

            if (current.Length > 0)
                chunks.Add(current.ToString().Trim());

            return chunks;
        }

        /// <summary>
        /// Tạo file âm thanh MP3 từ văn bản bằng giọng đọc Online (hỗ trợ Tiếng Việt & đa ngôn ngữ, không cần API key).
        /// </summary>
        public async Task<string> SynthesizeOnlineMp3Async(
            string text,
            string langCode,
            string outputMp3Path,
            Action<string> log,
            CancellationToken ct)
        {
            var chunks = SplitTextIntoChunks(text, 180);
            if (chunks.Count == 0)
                throw new InvalidOperationException("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.");

            string lang = string.IsNullOrWhiteSpace(langCode) ? "vi" : langCode.Trim();
            string? dir = Path.GetDirectoryName(outputMp3Path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            log($"Đang tổng hợp giọng đọc Online ({lang}) gồm {chunks.Count} đoạn...");

            using var combined = new MemoryStream();
            for (int i = 0; i < chunks.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string chunk = chunks[i];
                log($"  → Đang xử lý đoạn {i + 1}/{chunks.Count} ({chunk.Length} ký tự)...");

                byte[] mp3Bytes = await DownloadGoogleTtsChunkAsync(chunk, lang, ct);
                if (mp3Bytes.Length == 0)
                    throw new InvalidOperationException($"Không nhận được dữ liệu âm thanh ở đoạn {i + 1}.");

                // Bỏ header ID3v2 ở các đoạn nối tiếp để file MP3 ghép chuẩn xác
                int offset = i > 0 ? GetId3v2HeaderLength(mp3Bytes) : 0;
                if (offset < mp3Bytes.Length)
                {
                    combined.Write(mp3Bytes, offset, mp3Bytes.Length - offset);
                }

                if (i < chunks.Count - 1)
                {
                    await Task.Delay(180, ct);
                }
            }

            await File.WriteAllBytesAsync(outputMp3Path, combined.ToArray(), ct);
            log($"✓ Đã tạo xong file MP3 ({Math.Round(combined.Length / 1024.0, 1)} KB): {outputMp3Path}");
            return outputMp3Path;
        }

        private static async Task<byte[]> DownloadGoogleTtsChunkAsync(string chunk, string lang, CancellationToken ct)
        {
            string encoded = Uri.EscapeDataString(chunk);
            string[] urls =
            {
                $"https://translate.google.com/translate_tts?ie=UTF-8&client=tw-ob&tl={Uri.EscapeDataString(lang)}&q={encoded}",
                $"https://translate.googleapis.com/translate_tts?ie=UTF-8&client=gtx&tl={Uri.EscapeDataString(lang)}&q={encoded}"
            };

            Exception? lastEx = null;
            foreach (var url in urls)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("Referer", "https://translate.google.com/");
                    using var resp = await SharedHttpClient.SendAsync(req, ct);
                    if (!resp.IsSuccessStatusCode)
                    {
                        lastEx = new HttpRequestException($"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})");
                        continue;
                    }

                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                    if (bytes.Length > 100)
                        return bytes;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                }
            }

            throw new InvalidOperationException(
                $"Không tải được giọng đọc Online (hãy kiểm tra kết nối Internet hoặc chuyển sang chế độ Windows Offline). Chi tiết: {lastEx?.Message}",
                lastEx);
        }

        private static int GetId3v2HeaderLength(byte[] data)
        {
            if (data.Length < 10) return 0;
            if (data[0] == (byte)'I' && data[1] == (byte)'D' && data[2] == (byte)'3')
            {
                int size = ((data[6] & 0x7F) << 21)
                         | ((data[7] & 0x7F) << 14)
                         | ((data[8] & 0x7F) << 7)
                         | (data[9] & 0x7F);
                return Math.Min(data.Length, 10 + size);
            }
            return 0;
        }

        /// <summary>
        /// Tạo file âm thanh WAV offline bằng Windows SAPI (không cần Internet).
        /// </summary>
        public Task<string> SynthesizeWindowsSapiWavAsync(
            string text,
            string? voiceDescription,
            double speedMultiplier,
            int volume,
            string outputWavPath,
            Action<string> log,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.");

            string? dir = Path.GetDirectoryName(outputWavPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice")
                    ?? throw new InvalidOperationException("Máy Windows không hỗ trợ SAPI.SpVoice.");
                var streamType = Type.GetTypeFromProgID("SAPI.SpFileStream")
                    ?? throw new InvalidOperationException("Máy Windows không hỗ trợ SAPI.SpFileStream.");

                dynamic spVoice = Activator.CreateInstance(voiceType)
                    ?? throw new InvalidOperationException("Không khởi tạo được bộ đọc SAPI.SpVoice.");
                dynamic spStream = Activator.CreateInstance(streamType)
                    ?? throw new InvalidOperationException("Không khởi tạo được luồng ghi WAV.");

                try
                {
                    dynamic voices = spVoice.GetVoices();
                    int count = (int)voices.Count;
                    if (count == 0)
                        throw new InvalidOperationException("Máy chưa cài gói giọng đọc Windows Offline nào. Hãy dùng chế độ 'Online (MP3)'.");

                    if (!string.IsNullOrWhiteSpace(voiceDescription))
                    {
                        for (int i = 0; i < count; i++)
                        {
                            dynamic candidate = voices.Item(i);
                            string desc = Convert.ToString(candidate.GetDescription()) ?? string.Empty;
                            if (string.Equals(desc, voiceDescription, StringComparison.OrdinalIgnoreCase))
                            {
                                spVoice.Voice = candidate;
                                break;
                            }
                        }
                    }

                    // Quy đổi hệ số tốc độ (0.5x..2.0x) sang SAPI Rate (-10..+10)
                    int sapiRate = (int)Math.Round(Math.Clamp((speedMultiplier - 1.0) * 10.0, -8.0, 8.0));
                    spVoice.Rate = sapiRate;
                    spVoice.Volume = Math.Clamp(volume, 0, 100);

                    log($"Đang tạo file WAV offline bằng Windows SAPI (tốc độ {speedMultiplier:0.0}x, âm lượng {volume}%)...");

                    // SSFMCreateForWrite = 3
                    spStream.Open(outputWavPath, 3, false);
                    spVoice.AudioOutputStream = spStream;
                    spVoice.Speak(text, 0);
                    spStream.Close();

                    var fi = new FileInfo(outputWavPath);
                    log($"✓ Đã tạo xong file WAV offline ({Math.Round(fi.Length / 1024.0, 1)} KB): {outputWavPath}");
                    return outputWavPath;
                }
                catch (Exception ex) when (ex is not InvalidOperationException)
                {
                    try { spStream.Close(); } catch { }
                    throw new InvalidOperationException($"Lỗi Windows SAPI Offline: {ex.Message}", ex);
                }
            }, ct);
        }
    }
}
