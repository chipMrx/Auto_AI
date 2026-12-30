using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FbAutoPoster.Models;

namespace FbAutoPoster.Services
{
    /// <summary>
    /// Engine Text-to-Speech AI Neural chạy 100% Offline trên CPU bằng Piper ONNX (Windows x64).
    /// Tự động tải 1 lần duy nhất (~21 MB engine + model giọng Việt 26–60 MB), sau đó chạy hoàn toàn không cần mạng và không bao giờ báo bận.
    /// </summary>
    public static class PiperTtsService
    {
        private const string PiperWindowsZipUrl =
            "https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip";

        private sealed record PiperModelDef(
            string ModelKey,
            string OnnxFileName,
            string OnnxUrl,
            string JsonUrl,
            double ApproxSizeMb);

        private static readonly Dictionary<string, PiperModelDef> ModelCatalog = new(StringComparer.OrdinalIgnoreCase)
        {
            ["vi_VN-vais1000-medium"] = new PiperModelDef(
                "vi_VN-vais1000-medium",
                "vi_VN-vais1000-medium.onnx",
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/vi/vi_VN/vais1000/medium/vi_VN-vais1000-medium.onnx",
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/vi/vi_VN/vais1000/medium/vi_VN-vais1000-medium.onnx.json",
                60.3),
            ["vi_VN-25hours_single-low"] = new PiperModelDef(
                "vi_VN-25hours_single-low",
                "vi_VN-25hours_single-low.onnx",
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/vi/vi_VN/25hours_single/low/vi_VN-25hours_single-low.onnx",
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/vi/vi_VN/25hours_single/low/vi_VN-25hours_single-low.onnx.json",
                60.2),
            ["vi_VN-vivos-x_low"] = new PiperModelDef(
                "vi_VN-vivos-x_low",
                "vi_VN-vivos-x_low.onnx",
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/vi/vi_VN/vivos/x_low/vi_VN-vivos-x_low.onnx",
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/vi/vi_VN/vivos/x_low/vi_VN-vivos-x_low.onnx.json",
                26.5)
        };

        private static readonly HttpClient DownloadClient = CreateDownloadClient();

        private static HttpClient CreateDownloadClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "AutoPoster-PiperTTS/1.0");
            return client;
        }

        public static string EngineRootDir => Path.Combine(AppPaths.PiperDirectory, "engine");
        public static string ModelsDir => Path.Combine(AppPaths.PiperDirectory, "models");

        public static string? FindPiperExePath()
        {
            string nested = Path.Combine(EngineRootDir, "piper", "piper.exe");
            if (File.Exists(nested)) return nested;
            string direct = Path.Combine(EngineRootDir, "piper.exe");
            if (File.Exists(direct)) return direct;
            return null;
        }

        public static bool IsEngineInstalled() => FindPiperExePath() != null;

        public static (string ModelKey, int? SpeakerId) ParseVoiceId(string? voiceId)
        {
            string raw = string.IsNullOrWhiteSpace(voiceId) ? "vi_VN-vais1000-medium" : voiceId.Trim();
            int hashIdx = raw.IndexOf('#');
            if (hashIdx > 0)
            {
                string key = raw[..hashIdx];
                int? spk = int.TryParse(raw[(hashIdx + 1)..], out int parsed) ? parsed : null;
                return (ModelCatalog.ContainsKey(key) ? key : "vi_VN-vais1000-medium", spk);
            }
            return (ModelCatalog.ContainsKey(raw) ? raw : "vi_VN-vais1000-medium", null);
        }

        public static string GetModelPath(string modelKey)
        {
            var def = ModelCatalog.TryGetValue(modelKey, out var found) ? found : ModelCatalog["vi_VN-vais1000-medium"];
            return Path.Combine(ModelsDir, def.OnnxFileName);
        }

        public static bool IsVoiceInstalled(string? voiceId)
        {
            var (modelKey, _) = ParseVoiceId(voiceId);
            string onnx = GetModelPath(modelKey);
            return File.Exists(onnx) && File.Exists(onnx + ".json") && new FileInfo(onnx).Length > 1024 * 1024;
        }

        public static double EstimateDownloadSizeMb(string? voiceId)
        {
            var (modelKey, _) = ParseVoiceId(voiceId);
            double total = 0;
            if (!IsEngineInstalled()) total += 21.5;
            if (!IsVoiceInstalled(voiceId) && ModelCatalog.TryGetValue(modelKey, out var def))
                total += def.ApproxSizeMb;
            return Math.Round(total, 1);
        }

        public static List<TtsVoiceOption> GetOfflineNeuralVoices()
        {
            return new List<TtsVoiceOption>
            {
                new() { Id = "vi_VN-vais1000-medium", DisplayName = "Tiếng Việt — VAIS1000 (Nữ, rõ nét 22kHz — Khuyên dùng)", Engine = "piper" },
                new() { Id = "vi_VN-25hours_single-low", DisplayName = "Tiếng Việt — 25Hours (Nữ, đọc tin tức / truyện)", Engine = "piper" },
                new() { Id = "vi_VN-vivos-x_low#0", DisplayName = "Tiếng Việt — VIVOS #1 (Nhẹ 26MB — Giọng 1)", Engine = "piper" },
                new() { Id = "vi_VN-vivos-x_low#1", DisplayName = "Tiếng Việt — VIVOS #2 (Nhẹ 26MB — Giọng 2)", Engine = "piper" },
                new() { Id = "vi_VN-vivos-x_low#22", DisplayName = "Tiếng Việt — VIVOS #3 (Nhẹ 26MB — Giọng 3)", Engine = "piper" },
                new() { Id = "vi_VN-vivos-x_low#46", DisplayName = "Tiếng Việt — VIVOS #4 (Nhẹ 26MB — Giọng 4)", Engine = "piper" }
            };
        }

        /// <summary>
        /// Đảm bảo Piper engine và model giọng đọc đã được tải về máy (chỉ tải 1 lần duy nhất).
        /// </summary>
        public static async Task EnsureReadyAsync(
            string voiceId,
            Action<string> log,
            Action<string>? statusCallback,
            CancellationToken ct)
        {
            Directory.CreateDirectory(AppPaths.PiperDirectory);
            Directory.CreateDirectory(EngineRootDir);
            Directory.CreateDirectory(ModelsDir);

            // 1. Tải Piper Windows binary nếu chưa có
            if (!IsEngineInstalled())
            {
                string zipPath = Path.Combine(AppPaths.PiperDirectory, "piper_windows_amd64.zip.tmp");
                log("Lần đầu dùng AI Offline — đang tải bộ máy Piper Windows (~21.5 MB)...");
                statusCallback?.Invoke("Đang tải engine Piper (~21.5 MB)...");

                await DownloadFileWithProgressAsync(
                    PiperWindowsZipUrl,
                    zipPath,
                    "Piper Engine",
                    log,
                    statusCallback,
                    ct);

                log("Đang giải nén bộ máy Piper...");
                statusCallback?.Invoke("Đang giải nén Piper...");
                await Task.Run(() =>
                {
                    if (Directory.Exists(EngineRootDir))
                        Directory.Delete(EngineRootDir, true);
                    Directory.CreateDirectory(EngineRootDir);
                    ZipFile.ExtractToDirectory(zipPath, EngineRootDir, overwriteFiles: true);
                }, ct);

                try { File.Delete(zipPath); } catch { }

                if (!IsEngineInstalled())
                    throw new InvalidOperationException("Giải nén Piper hoàn tất nhưng không tìm thấy piper.exe.");

                log("✓ Đã cài đặt xong bộ máy Piper Offline.");
            }

            // 2. Tải model giọng Việt (.onnx + .onnx.json) nếu chưa có
            var (modelKey, _) = ParseVoiceId(voiceId);
            var def = ModelCatalog[modelKey];
            string onnxPath = Path.Combine(ModelsDir, def.OnnxFileName);
            string jsonPath = onnxPath + ".json";

            if (!File.Exists(jsonPath) || new FileInfo(jsonPath).Length < 50)
            {
                log($"Đang tải cấu hình giọng đọc ({def.OnnxFileName}.json)...");
                await DownloadFileWithProgressAsync(def.JsonUrl, jsonPath, def.ModelKey + " config", log, null, ct);
            }

            if (!File.Exists(onnxPath) || new FileInfo(onnxPath).Length < 1024 * 1024)
            {
                log($"Đang tải model giọng AI Tiếng Việt '{def.ModelKey}' (~{def.ApproxSizeMb:0.0} MB, chỉ tải 1 lần)...");
                statusCallback?.Invoke($"Đang tải model {def.ModelKey} (~{def.ApproxSizeMb:0.0} MB)...");
                await DownloadFileWithProgressAsync(def.OnnxUrl, onnxPath, def.ModelKey, log, statusCallback, ct);
                log($"✓ Đã tải xong model giọng '{def.ModelKey}'. Từ giờ chạy hoàn toàn Offline!");
            }
        }

        private static async Task DownloadFileWithProgressAsync(
            string url,
            string destinationPath,
            string label,
            Action<string> log,
            Action<string>? statusCallback,
            CancellationToken ct)
        {
            string tmpPath = destinationPath + ".downloading";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using var resp = await DownloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();

                long totalBytes = resp.Content.Headers.ContentLength ?? -1;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int lastReportedPct = -10;
                    int read;

                    while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                        downloaded += read;

                        if (totalBytes > 0)
                        {
                            int pct = (int)(downloaded * 100 / totalBytes);
                            if (pct >= lastReportedPct + 15 || pct == 100)
                            {
                                lastReportedPct = pct;
                                double dlMb = downloaded / (1024.0 * 1024.0);
                                double totMb = totalBytes / (1024.0 * 1024.0);
                                string msg = $"Đang tải {label}: {pct}% ({dlMb:F1}/{totMb:F1} MB)";
                                statusCallback?.Invoke(msg);
                                log("  → " + msg);
                            }
                        }
                    }
                }

                if (File.Exists(destinationPath))
                    File.Delete(destinationPath);
                File.Move(tmpPath, destinationPath);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }

        /// <summary>
        /// Tổng hợp văn bản Tiếng Việt thành file WAV hoàn toàn Offline bằng Piper ONNX.
        /// </summary>
        public static async Task<string> SynthesizeOfflineWavAsync(
            string text,
            string voiceId,
            double speedMultiplier,
            string outputWavPath,
            Action<string> log,
            Action<string>? statusCallback,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.");

            await EnsureReadyAsync(voiceId, log, statusCallback, ct);

            string piperExe = FindPiperExePath()
                ?? throw new InvalidOperationException("Không tìm thấy piper.exe trong thư mục dữ liệu.");
            string piperDir = Path.GetDirectoryName(piperExe)!;
            string espeakDir = Path.Combine(piperDir, "espeak-ng-data");

            var (modelKey, speakerId) = ParseVoiceId(voiceId);
            string modelPath = GetModelPath(modelKey);

            string? outDir = Path.GetDirectoryName(outputWavPath);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);

            // Piper dùng length_scale nghịch đảo tốc độ: speed 1.2x => length_scale 0.83
            double clampedSpeed = Math.Clamp(speedMultiplier, 0.5, 2.0);
            double lengthScale = Math.Round(1.0 / clampedSpeed, 3);
            string lengthScaleStr = lengthScale.ToString("0.###", CultureInfo.InvariantCulture);

            log($"Đang tổng hợp AI Offline ({modelKey}{(speakerId.HasValue ? $" #{speakerId}" : "")}, tốc độ {clampedSpeed:0.0}x)...");
            statusCallback?.Invoke("Đang tạo giọng đọc Offline...");

            var args = new List<string>
            {
                "--model", $"\"{modelPath}\"",
                "--output_file", $"\"{outputWavPath}\"",
                "--length_scale", lengthScaleStr,
                "--sentence_silence", "0.25"
            };

            if (Directory.Exists(espeakDir))
            {
                args.Add("--espeak_data");
                args.Add($"\"{espeakDir}\"");
            }

            if (speakerId.HasValue)
            {
                args.Add("--speaker");
                args.Add(speakerId.Value.ToString(CultureInfo.InvariantCulture));
            }

            var psi = new ProcessStartInfo
            {
                FileName = piperExe,
                Arguments = string.Join(" ", args),
                WorkingDirectory = piperDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var sw = Stopwatch.StartNew();
            using var proc = new Process { StartInfo = psi };
            proc.Start();

            using var reg = ct.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            // Chuẩn hóa dòng để Piper đọc liền mạch, ngắt câu rõ ràng
            string normalizedText = text.Replace("\r\n", "\n").Trim();
            await proc.StandardInput.WriteLineAsync(normalizedText);
            await proc.StandardInput.FlushAsync();
            proc.StandardInput.Close();

            var stdOutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stdErrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            string stderr = await stdErrTask;
            _ = await stdOutTask;

            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException($"Piper Offline thoát với mã lỗi {proc.ExitCode}: {stderr}");
            }

            if (!File.Exists(outputWavPath) || new FileInfo(outputWavPath).Length < 100)
            {
                throw new InvalidOperationException($"Piper không xuất được dữ liệu âm thanh. Chi tiết: {stderr}");
            }

            sw.Stop();
            var fi = new FileInfo(outputWavPath);
            log($"✓ Đã tạo xong file WAV AI Offline trong {sw.Elapsed.TotalSeconds:F1}s ({Math.Round(fi.Length / 1024.0, 1)} KB): {outputWavPath}");
            return outputWavPath;
        }
    }
}
