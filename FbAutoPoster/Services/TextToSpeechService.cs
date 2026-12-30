using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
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
                Timeout = TimeSpan.FromSeconds(45)
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            return client;
        }

        /// <summary>
        /// Danh sách giọng đọc Studio trẻ trung, chỉnh chu của Gemini 3.8 AI TTS (dùng API Key Google AI Studio).
        /// </summary>
        public static List<TtsVoiceOption> GetGeminiVoices() => GeminiTtsClient.GetStudioVoices();

        /// <summary>
        /// Tách văn bản thành từng câu nhỏ theo dấu kết câu (. ! ? … xuống dòng), tùy chọn tách thêm theo dấu phẩy (, ;).
        /// Không tách nhầm các số thập phân / tiền tệ như 3.8 hoặc 1,500.
        /// </summary>
        public static List<string> SplitTextByPunctuation(string text, bool includeComma)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            string normalized = text.Replace("\r\n", "\n").Trim();
            string pattern = includeComma
                ? @"(?:(?<!\d)[\.\!\?…;](?!\d)|(?<!\d),(?!\d)|\n)+"
                : @"(?:(?<!\d)[\.\!\?…](?!\d)|\n)+";

            var rawParts = Regex.Split(normalized, pattern);
            foreach (var raw in rawParts)
            {
                string cleaned = Regex.Replace(raw.Trim(), @"\s+", " ");
                cleaned = cleaned.Trim(' ', '\t', '-', '–', '—');
                if (!string.IsNullOrWhiteSpace(cleaned))
                    result.Add(cleaned);
            }

            return result;
        }

        /// <summary>
        /// Tính số ký tự tối đa cho 1 lần gọi Gemini 3.8 TTS sao cho thời lượng đọc tối đa ~10 phút
        /// (luôn dưới trần 10:55 / 16.384 output tokens và dưới 8.192 input tokens để tiết kiệm số lần gọi API).
        /// </summary>
        public static int GetGeminiMaxCharsPerChunk(double speedMultiplier)
        {
            if (speedMultiplier <= 0.85) return 5600;
            if (speedMultiplier >= 1.25) return 8000;
            return 7000;
        }

        /// <summary>
        /// Tạo file âm thanh WAV bằng Gemini 3.8 AI TTS (giọng trẻ trung, chỉnh chu, điều khiển phong cách bằng prompt).
        /// </summary>
        public async Task<string> SynthesizeGeminiWavAsync(
            string text,
            string voiceName,
            string model,
            string? stylePrompt,
            double speedMultiplier,
            string apiKey,
            string outputWavPath,
            Action<string> log,
            CancellationToken ct,
            Action<string, int, int, int?>? progressCallback = null)
        {
            int maxChars = GetGeminiMaxCharsPerChunk(speedMultiplier);
            var chunks = SplitTextIntoChunks(text, maxChars);
            if (chunks.Count == 0)
                throw new InvalidOperationException("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.");

            string chosenModel = string.IsNullOrWhiteSpace(model) ? GeminiTtsClient.DefaultModel : model.Trim();
            string chosenVoice = string.IsNullOrWhiteSpace(voiceName) ? "Leda" : voiceName.Trim();

            string? dir = Path.GetDirectoryName(outputWavPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            log($"Đang tổng hợp giọng Gemini AI TTS ({chosenModel} | giọng {chosenVoice} | tối đa {maxChars:N0} ký tự ≈ 10 phút/lần) gồm {chunks.Count} lần gọi...");

            var wavChunks = new List<byte[]>(chunks.Count);
            try
            {
                for (int i = 0; i < chunks.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string chunk = chunks[i];
                    int currentIdx = i;
                    progressCallback?.Invoke($"Đang tạo giọng Gemini — đoạn {i + 1}/{chunks.Count} ({chunk.Length:N0} ký tự)...", i, chunks.Count, null);
                    log($"  → Đang xử lý đoạn {i + 1}/{chunks.Count} ({chunk.Length:N0} ký tự, kết thúc tròn câu)...");

                    byte[] wavBytes = await GeminiTtsClient.SynthesizeChunkWavAsync(
                        chunk,
                        chosenVoice,
                        chosenModel,
                        stylePrompt,
                        speedMultiplier,
                        apiKey,
                        ct,
                        log,
                        (msg, countdownSec) => progressCallback?.Invoke($"[Đoạn {currentIdx + 1}/{chunks.Count}] {msg}", currentIdx, chunks.Count, countdownSec));
                    wavChunks.Add(wavBytes);
                    progressCallback?.Invoke($"✓ Xong đoạn {i + 1}/{chunks.Count}", i + 1, chunks.Count, null);
                    log($"  ✓ Xong đoạn {i + 1}/{chunks.Count} ({Math.Round(wavBytes.Length / 1024.0, 1)} KB).");

                    if (i < chunks.Count - 1)
                    {
                        // Nghỉ ngắn giữa các đoạn dài để tránh chạm giới hạn tốc độ liên tiếp
                        await Task.Delay(1500, ct);
                    }
                }
            }
            catch
            {
                // Nếu đã tạo được ít nhất 1 đoạn mà gặp lỗi/hủy ở đoạn sau -> tự lưu phần đã tạo để không mất công
                if (wavChunks.Count > 0)
                {
                    try
                    {
                        string baseName = Path.GetFileNameWithoutExtension(outputWavPath);
                        string partialPath = Path.Combine(
                            Path.GetDirectoryName(outputWavPath) ?? AppPaths.DataDirectory,
                            $"{baseName}_da_tao_{wavChunks.Count}_doan.wav");
                        byte[] partialWav = GeminiTtsClient.MergeWavChunks(wavChunks);
                        await File.WriteAllBytesAsync(partialPath, partialWav, CancellationToken.None);
                        log($"💾 Đã tự lưu tạm {wavChunks.Count}/{chunks.Count} đoạn đã tạo thành công tại: {partialPath}");
                    }
                    catch { }
                }
                throw;
            }

            byte[] finalWav = GeminiTtsClient.MergeWavChunks(wavChunks);
            await File.WriteAllBytesAsync(outputWavPath, finalWav, ct);
            log($"✓ Đã tạo xong file WAV Gemini AI TTS ({Math.Round(finalWav.Length / 1024.0, 1)} KB): {outputWavPath}");
            return outputWavPath;
        }

        /// <summary>
        /// Danh sách giọng đọc AI Neural chạy 100% Offline bằng Piper ONNX (miễn phí, không cần mạng, không bao giờ báo bận).
        /// </summary>
        public static List<TtsVoiceOption> GetPiperOfflineVoices() => PiperTtsService.GetOfflineNeuralVoices();

        public Task<string> SynthesizePiperOfflineWavAsync(
            string text,
            string voiceId,
            double speedMultiplier,
            string outputWavPath,
            Action<string> log,
            Action<string>? statusCallback,
            CancellationToken ct)
            => PiperTtsService.SynthesizeOfflineWavAsync(text, voiceId, speedMultiplier, outputWavPath, log, statusCallback, ct);

        /// <summary>
        /// Danh sách giọng đọc AI tự nhiên của Microsoft Edge Neural (miễn phí, không cần API Key).
        /// </summary>
        public static List<TtsVoiceOption> GetEdgeNeuralVoices()
        {
            return new List<TtsVoiceOption>
            {
                new() { Id = "vi-VN-HoaiMyNeural", DisplayName = "Tiếng Việt — Hoài My (Nữ, tự nhiên)", Engine = "edge" },
                new() { Id = "vi-VN-NamMinhNeural", DisplayName = "Tiếng Việt — Nam Minh (Nam, trầm ấm)", Engine = "edge" },
                new() { Id = "en-US-AndrewMultilingualNeural", DisplayName = "Đa ngôn ngữ (Việt/Anh) — Andrew (Nam)", Engine = "edge" },
                new() { Id = "en-US-AvaMultilingualNeural", DisplayName = "Đa ngôn ngữ (Việt/Anh) — Ava (Nữ)", Engine = "edge" },
                new() { Id = "en-US-EmmaMultilingualNeural", DisplayName = "Đa ngôn ngữ (Việt/Anh) — Emma (Nữ)", Engine = "edge" },
                new() { Id = "en-US-BrianMultilingualNeural", DisplayName = "Đa ngôn ngữ (Việt/Anh) — Brian (Nam)", Engine = "edge" },
                new() { Id = "ja-JP-NanamiNeural", DisplayName = "Tiếng Nhật — Nanami (Nữ)", Engine = "edge" },
                new() { Id = "ko-KR-SunHiNeural", DisplayName = "Tiếng Hàn — SunHi (Nữ)", Engine = "edge" },
                new() { Id = "zh-CN-XiaoxiaoNeural", DisplayName = "Tiếng Trung — Xiaoxiao (Nữ)", Engine = "edge" },
                new() { Id = "th-TH-PremwadeeNeural", DisplayName = "Tiếng Thái — Premwadee (Nữ)", Engine = "edge" }
            };
        }

        /// <summary>
        /// Danh sách giọng đọc Tiếng Việt 3 miền Bắc – Trung – Nam của FPT.AI (dùng API Key).
        /// </summary>
        public static List<TtsVoiceOption> GetFptAiVoices()
        {
            return new List<TtsVoiceOption>
            {
                new() { Id = "banmai", DisplayName = "Ban Mai (Nữ — Miền Bắc)", Engine = "fpt" },
                new() { Id = "thuminh", DisplayName = "Thu Minh (Nữ — Miền Bắc, ngọt ngào)", Engine = "fpt" },
                new() { Id = "leminh", DisplayName = "Lê Minh (Nam — Miền Bắc)", Engine = "fpt" },
                new() { Id = "minhquang", DisplayName = "Minh Quang (Nam — Miền Bắc)", Engine = "fpt" },
                new() { Id = "lannhi", DisplayName = "Lan Nhi (Nữ — Miền Nam)", Engine = "fpt" },
                new() { Id = "linhsan", DisplayName = "Linh San (Nữ — Miền Nam)", Engine = "fpt" },
                new() { Id = "myan", DisplayName = "Mỹ An (Nữ — Miền Trung)", Engine = "fpt" },
                new() { Id = "giahuy", DisplayName = "Gia Huy (Nam — Miền Trung)", Engine = "fpt" }
            };
        }

        public static List<TtsVoiceOption> GetOnlineVoices()
        {
            return new List<TtsVoiceOption>
            {
                new() { Id = "vi", DisplayName = "Tiếng Việt — Google (vi)", Engine = "online" },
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
        /// Tách văn bản dài thông minh theo đúng ranh giới đoạn văn & câu hoàn chỉnh (<= maxChunkLength ký tự).
        /// - Tự gom nhiều đoạn văn / câu liên tiếp vào chung 1 đoạn tối ưu để tiết kiệm số lần gọi API.
        /// - Không bao giờ cắt ngang giữa câu hay cắt nhầm số thập phân / tiền tệ (vd: 3.8, 1.000.000).
        /// - Chỉ khi 1 câu đơn lẻ dài vượt maxChunkLength mới tách tiếp theo dấu chấm phẩy/hai chấm/phẩy.
        /// </summary>
        public static List<string> SplitTextIntoChunks(string text, int maxChunkLength = 180)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            int limit = Math.Max(40, maxChunkLength);
            string normalized = text.Replace("\r\n", "\n").Trim();
            var paragraphs = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries);

            var current = new StringBuilder();

            void FlushCurrent()
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString().Trim());
                    current.Clear();
                }
            }

            foreach (var rawPara in paragraphs)
            {
                string para = Regex.Replace(rawPara.Trim(), @"\s+", " ");
                if (string.IsNullOrEmpty(para)) continue;

                // Nếu cả đoạn văn vừa vặn gom tiếp vào chunk hiện tại -> gom chung (giữ xuống dòng để AI ngắt hơi tự nhiên)
                if (current.Length == 0 && para.Length <= limit)
                {
                    current.Append(para);
                    continue;
                }

                if (current.Length > 0 && current.Length + 1 + para.Length <= limit)
                {
                    current.Append('\n').Append(para);
                    continue;
                }

                // Nếu chunk hiện tại đã khá đầy (>= 60% giới hạn) và đoạn văn mới tự nó <= limit -> ngắt đẹp ngay hết đoạn văn!
                if (current.Length >= (int)(limit * 0.6) && para.Length <= limit)
                {
                    FlushCurrent();
                    current.Append(para);
                    continue;
                }

                // Ngược lại, tách đoạn văn thành từng câu hoàn chỉnh (không cắt nhầm số 3.8 / 1.000) để nhồi tròn câu
                var sentences = SplitParagraphIntoSentences(para);
                bool startedNewParaInCurrent = current.Length > 0;

                foreach (var sentence in sentences)
                {
                    string s = sentence.Trim();
                    if (string.IsNullOrEmpty(s)) continue;

                    if (s.Length > limit)
                    {
                        FlushCurrent();
                        startedNewParaInCurrent = false;
                        result.AddRange(SplitLongSentence(s, limit));
                        continue;
                    }

                    string sep = current.Length == 0 ? string.Empty : (startedNewParaInCurrent ? "\n" : " ");
                    if (current.Length + sep.Length + s.Length > limit && current.Length > 0)
                    {
                        FlushCurrent();
                        sep = string.Empty;
                    }

                    if (sep.Length > 0) current.Append(sep);
                    current.Append(s);
                    startedNewParaInCurrent = false;
                }
            }

            FlushCurrent();
            return result;
        }

        /// <summary>
        /// Tách 1 đoạn văn thành các câu hoàn chỉnh theo dấu kết câu (. ! ? … kèm dấu ngoặc đóng nếu có),
        /// không cắt nhầm số thập phân / hàng nghìn (3.8, 1.000.000) hay viết tắt phổ biến (Tp., ThS., TS., Mr., Dr.).
        /// </summary>
        private static List<string> SplitParagraphIntoSentences(string paragraph)
        {
            var sentences = new List<string>();
            if (string.IsNullOrWhiteSpace(paragraph)) return sentences;

            // Tách tại khoảng trắng đứng ngay sau dấu kết câu không nằm giữa chữ số
            var raw = Regex.Split(paragraph, @"(?<=(?<!\d)(?:\.\.\.|…|[!\?]|(?<!\b(?:Tp|TP|ThS|TS|PGS|GS|Mr|Mrs|Ms|Dr|St|vs))\.)[""'”’\)\]]*)\s+");
            foreach (var part in raw)
            {
                string trimmed = part.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    sentences.Add(trimmed);
            }

            return sentences.Count > 0 ? sentences : new List<string> { paragraph };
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
        /// Tạo file âm thanh MP3 giọng AI tự nhiên bằng Microsoft Edge Neural TTS (miễn phí, không cần API Key).
        /// Hỗ trợ áp trực tiếp tốc độ đọc và cao độ giọng (pitch) vào file MP3 xuất ra.
        /// </summary>
        public async Task<string> SynthesizeEdgeNeuralMp3Async(
            string text,
            string voiceShortName,
            double speedMultiplier,
            int pitchHz,
            string outputMp3Path,
            Action<string> log,
            CancellationToken ct)
        {
            var chunks = SplitTextIntoChunks(text, 1500);
            if (chunks.Count == 0)
                throw new InvalidOperationException("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.");

            string voice = string.IsNullOrWhiteSpace(voiceShortName) ? "vi-VN-HoaiMyNeural" : voiceShortName.Trim();
            string? dir = Path.GetDirectoryName(outputMp3Path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string pitchLabel = pitchHz >= 0 ? $"+{pitchHz}Hz" : $"{pitchHz}Hz";
            log($"Đang tổng hợp giọng AI Edge Neural ({voice}, tốc độ {speedMultiplier:0.0}x, cao độ {pitchLabel}) gồm {chunks.Count} đoạn...");

            using var combined = new MemoryStream();
            for (int i = 0; i < chunks.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string chunk = chunks[i];
                log($"  → Đang xử lý đoạn {i + 1}/{chunks.Count} ({chunk.Length} ký tự)...");

                byte[] mp3Bytes = await EdgeTtsClient.SynthesizeChunkAsync(chunk, voice, speedMultiplier, pitchHz, ct, log);
                if (mp3Bytes.Length == 0)
                    throw new InvalidOperationException($"Không nhận được dữ liệu âm thanh ở đoạn {i + 1}.");

                int offset = i > 0 ? GetId3v2HeaderLength(mp3Bytes) : 0;
                if (offset < mp3Bytes.Length)
                {
                    combined.Write(mp3Bytes, offset, mp3Bytes.Length - offset);
                }

                if (i < chunks.Count - 1)
                {
                    await Task.Delay(900, ct);
                }
            }

            await File.WriteAllBytesAsync(outputMp3Path, combined.ToArray(), ct);
            log($"✓ Đã tạo xong file MP3 Edge Neural ({Math.Round(combined.Length / 1024.0, 1)} KB): {outputMp3Path}");
            return outputMp3Path;
        }

        /// <summary>
        /// Tạo file âm thanh MP3 Tiếng Việt 3 miền bằng FPT.AI TTS v5 (dùng API Key của người dùng).
        /// </summary>
        public async Task<string> SynthesizeFptAiMp3Async(
            string text,
            string voiceId,
            double speedMultiplier,
            string apiKey,
            string outputMp3Path,
            Action<string> log,
            CancellationToken ct,
            Action<string, int, int, int?>? progressCallback = null)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("Vui lòng nhập FPT.AI API Key (đăng ký miễn phí tại console.fpt.ai) trước khi dùng bộ đọc FPT.AI.");

            var chunks = SplitTextIntoChunks(text, 600);
            if (chunks.Count == 0)
                throw new InvalidOperationException("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.");

            string voice = string.IsNullOrWhiteSpace(voiceId) ? "banmai" : voiceId.Trim();
            // Quy đổi tốc độ 0.5x..2.0x sang thang speed của FPT.AI (-3..+3)
            int fptSpeed = (int)Math.Round(Math.Clamp((speedMultiplier - 1.0) * 3.0, -3.0, 3.0));

            string? dir = Path.GetDirectoryName(outputMp3Path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            log($"Đang tổng hợp giọng FPT.AI ({voice}, speed={fptSpeed}) gồm {chunks.Count} đoạn...");

            using var combined = new MemoryStream();
            for (int i = 0; i < chunks.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string chunk = chunks[i];
                progressCallback?.Invoke($"Đang gửi đoạn {i + 1}/{chunks.Count} tới FPT.AI...", i, chunks.Count, null);
                log($"  → Gửi đoạn {i + 1}/{chunks.Count} ({chunk.Length} ký tự) tới FPT.AI...");

                string body = string.Empty;
                const int fptMaxAttempts = 5;
                for (int attempt = 1; attempt <= fptMaxAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.fpt.ai/hmi/tts/v5");
                    req.Headers.TryAddWithoutValidation("api-key", apiKey.Trim());
                    req.Headers.TryAddWithoutValidation("voice", voice);
                    req.Headers.TryAddWithoutValidation("speed", fptSpeed.ToString());
                    req.Headers.TryAddWithoutValidation("format", "mp3");
                    req.Content = new StringContent(chunk, Encoding.UTF8, "text/plain");

                    using var resp = await SharedHttpClient.SendAsync(req, ct);
                    body = await resp.Content.ReadAsStringAsync(ct);

                    if (resp.IsSuccessStatusCode) break;

                    int code = (int)resp.StatusCode;
                    if ((code == 429 || code is 500 or 502 or 503 or 504) && attempt < fptMaxAttempts)
                    {
                        int waitSec = code == 429 ? 15 * attempt : 5 * attempt;
                        log($"  ⏳ FPT.AI báo giới hạn ({code}) — chờ {waitSec}s, thử lại ({attempt + 1}/{fptMaxAttempts})");
                        for (int s = waitSec; s > 0; s--)
                        {
                            ct.ThrowIfCancellationRequested();
                            progressCallback?.Invoke($"[Đoạn {i + 1}/{chunks.Count}] ⏳ FPT.AI giới hạn ({code}) • Thử lại {attempt + 1}/{fptMaxAttempts}", i, chunks.Count, s);
                            await Task.Delay(1000, ct);
                        }
                        progressCallback?.Invoke($"[Đoạn {i + 1}/{chunks.Count}] ↻ Đang gửi lại FPT.AI...", i, chunks.Count, null);
                        continue;
                    }

                    throw new InvalidOperationException($"FPT.AI từ chối yêu cầu ({code}). Hãy kiểm tra API Key.");
                }

                string? asyncUrl = null;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.GetInt32() != 0)
                    {
                        string msg = doc.RootElement.TryGetProperty("message", out var msgProp) ? msgProp.GetString() ?? body : body;
                        throw new InvalidOperationException($"FPT.AI báo lỗi: {msg}");
                    }
                    if (doc.RootElement.TryGetProperty("async", out var asyncProp))
                        asyncUrl = asyncProp.GetString();
                }
                catch (JsonException)
                {
                    throw new InvalidOperationException($"Phản hồi từ FPT.AI không hợp lệ: {body}");
                }

                if (string.IsNullOrWhiteSpace(asyncUrl))
                    throw new InvalidOperationException($"FPT.AI không trả về đường dẫn tải audio: {body}");

                // FPT.AI xử lý bất đồng bộ, đợi và tải file MP3 từ link async
                byte[]? mp3Bytes = null;
                for (int poll = 0; poll < 20; poll++)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Delay(poll == 0 ? 1200 : 1000, ct);
                    using var dlResp = await SharedHttpClient.GetAsync(asyncUrl, ct);
                    if (dlResp.IsSuccessStatusCode)
                    {
                        byte[] data = await dlResp.Content.ReadAsByteArrayAsync(ct);
                        if (data.Length > 200)
                        {
                            mp3Bytes = data;
                            break;
                        }
                    }
                }

                if (mp3Bytes == null || mp3Bytes.Length == 0)
                    throw new InvalidOperationException($"Hết thời gian chờ tải âm thanh từ FPT.AI ở đoạn {i + 1}.");

                int offset = i > 0 ? GetId3v2HeaderLength(mp3Bytes) : 0;
                if (offset < mp3Bytes.Length)
                {
                    combined.Write(mp3Bytes, offset, mp3Bytes.Length - offset);
                }
            }

            await File.WriteAllBytesAsync(outputMp3Path, combined.ToArray(), ct);
            log($"✓ Đã tạo xong file MP3 FPT.AI ({Math.Round(combined.Length / 1024.0, 1)} KB): {outputMp3Path}");
            return outputMp3Path;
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
