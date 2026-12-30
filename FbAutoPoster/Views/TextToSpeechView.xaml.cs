using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FbAutoPoster.Models;
using FbAutoPoster.Services;
using Microsoft.Win32;

namespace FbAutoPoster.Views
{
    public partial class TextToSpeechView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly TextToSpeechService _ttsService = new();
        private readonly MediaPlayer _player = new();
        private readonly DispatcherTimer _progressTimer;

        private CancellationTokenSource? _cts;
        private string? _currentAudioPath;
        private bool _bakedSpeedInAudio;
        private bool _isPlaying;
        private bool _isDraggingSlider;
        private bool _isInitializing = true;

        public bool IsBusy { get; private set; }
        public int GeneratedCount { get; private set; }
        public event Action<bool>? BusyStateChanged;

        public TextToSpeechView()
        {
            InitializeComponent();

            _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _progressTimer.Tick += ProgressTimer_Tick;

            _player.MediaOpened += Player_MediaOpened;
            _player.MediaEnded += Player_MediaEnded;
            _player.MediaFailed += Player_MediaFailed;

            LoadConfig();
            _isInitializing = false;
            AppendLog("Tiện ích Text to Speech sẵn sàng. Nhập văn bản và bấm 'TẠO & NGHE' hoặc 'XUẤT FILE'.");
        }

        public void CancelRunningOperation()
        {
            _cts?.Cancel();
            StopPlayback();
        }

        private string GetDefaultOutputFolder()
        {
            string dir = Path.Combine(AppPaths.DataDirectory, "tts_output");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private void LoadConfig()
        {
            var cfg = _storage.LoadTtsConfig();

            // Tự động chuyển sang Gemini AI TTS nếu người dùng chưa cấu hình riêng khác (đang ở mặc định cũ)
            string engine = string.IsNullOrWhiteSpace(cfg.Engine) ? "gemini" : cfg.Engine;
            string voiceId = cfg.SelectedVoiceId;
            if ((string.Equals(engine, "online", StringComparison.OrdinalIgnoreCase) && string.Equals(voiceId, "vi", StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(engine, "edge", StringComparison.OrdinalIgnoreCase) && string.Equals(voiceId, "vi-VN-HoaiMyNeural", StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(engine, "piper", StringComparison.OrdinalIgnoreCase) && string.Equals(voiceId, "vi_VN-vais1000-medium", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(cfg.GeminiApiKey)))
            {
                engine = "gemini";
                voiceId = "Leda";
            }

            SelectEngineCombo(engine);
            PopulateVoicesForCurrentEngine(voiceId);

            SldSpeed.Value = Math.Clamp(cfg.Speed, 0.5, 2.0);
            SldPitch.Value = Math.Clamp(cfg.PitchHz, -30, 30);
            SldVolume.Value = Math.Clamp(cfg.Volume, 0, 100);
            TxtSpeedValue.Text = $"{SldSpeed.Value:0.0}x";
            TxtPitchValue.Text = FormatPitchLabel((int)Math.Round(SldPitch.Value));
            TxtVolumeValue.Text = $"{(int)SldVolume.Value}%";
            TxtFptApiKey.Text = cfg.FptApiKey ?? string.Empty;
            TxtGeminiApiKey.Text = cfg.GeminiApiKey ?? string.Empty;
            SelectGeminiModelCombo(string.IsNullOrWhiteSpace(cfg.GeminiModel) ? GeminiTtsClient.DefaultModel : cfg.GeminiModel);
            TxtGeminiStyle.Text = string.IsNullOrWhiteSpace(cfg.GeminiStylePrompt)
                ? "giọng trẻ trung, chỉnh chu, tự nhiên, phát âm tiếng Việt rõ ràng"
                : cfg.GeminiStylePrompt;

            ChkSplitBySentence.IsChecked = cfg.SplitToMultipleFiles;
            ChkSplitByComma.IsChecked = cfg.SplitAlsoByComma;
            ChkSplitByComma.Visibility = cfg.SplitToMultipleFiles ? Visibility.Visible : Visibility.Collapsed;

            UpdateEngineSpecificUi();

            TxtOutputFolder.Text = !string.IsNullOrWhiteSpace(cfg.OutputDirectory) && Directory.Exists(cfg.OutputDirectory)
                ? cfg.OutputDirectory
                : GetDefaultOutputFolder();

            TxtInput.Text = cfg.LastText ?? string.Empty;
            UpdateTextStats();
        }

        private void SaveCurrentConfig()
        {
            var cfg = new TextToSpeechConfig
            {
                Engine = GetSelectedEngine(),
                SelectedVoiceId = (CboVoice.SelectedItem as TtsVoiceOption)?.Id ?? "Leda",
                Speed = Math.Round(SldSpeed.Value, 1),
                PitchHz = (int)Math.Round(SldPitch.Value),
                Volume = (int)Math.Round(SldVolume.Value),
                FptApiKey = (TxtFptApiKey.Text ?? string.Empty).Trim(),
                GeminiApiKey = (TxtGeminiApiKey.Text ?? string.Empty).Trim(),
                GeminiModel = GetSelectedGeminiModel(),
                GeminiStylePrompt = (TxtGeminiStyle.Text ?? string.Empty).Trim(),
                SplitToMultipleFiles = ChkSplitBySentence.IsChecked == true,
                SplitAlsoByComma = ChkSplitByComma.IsChecked == true,
                OutputDirectory = TxtOutputFolder.Text,
                LastText = TxtInput.Text
            };
            _storage.SaveTtsConfig(cfg);
        }

        private string GetSelectedEngine()
            => (CboEngine.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "gemini";

        private string GetSelectedGeminiModel()
            => (CboGeminiModel.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? GeminiTtsClient.DefaultModel;

        private void SelectGeminiModelCombo(string model)
        {
            foreach (ComboBoxItem item in CboGeminiModel.Items)
            {
                if (string.Equals(item.Tag?.ToString(), model, StringComparison.OrdinalIgnoreCase))
                {
                    CboGeminiModel.SelectedItem = item;
                    return;
                }
            }
            CboGeminiModel.SelectedIndex = 0;
        }

        private void SelectEngineCombo(string engine)
        {
            foreach (ComboBoxItem item in CboEngine.Items)
            {
                if (string.Equals(item.Tag?.ToString(), engine, StringComparison.OrdinalIgnoreCase))
                {
                    CboEngine.SelectedItem = item;
                    return;
                }
            }
            CboEngine.SelectedIndex = 0;
        }

        private void PopulateVoicesForCurrentEngine(string? preferredVoiceId = null)
        {
            string engine = GetSelectedEngine();
            List<TtsVoiceOption> voices = engine switch
            {
                "gemini" => TextToSpeechService.GetGeminiVoices(),
                "piper" => TextToSpeechService.GetPiperOfflineVoices(),
                "edge" => TextToSpeechService.GetEdgeNeuralVoices(),
                "fpt" => TextToSpeechService.GetFptAiVoices(),
                "sapi" => TextToSpeechService.GetWindowsSapiVoices(),
                _ => TextToSpeechService.GetOnlineVoices()
            };

            if (voices.Count == 0 && engine == "sapi")
            {
                voices.Add(new TtsVoiceOption
                {
                    Id = string.Empty,
                    DisplayName = "(Không tìm thấy giọng Windows Offline trên máy)",
                    Engine = "sapi"
                });
            }

            CboVoice.ItemsSource = voices;
            var chosen = !string.IsNullOrWhiteSpace(preferredVoiceId)
                ? voices.FirstOrDefault(v => string.Equals(v.Id, preferredVoiceId, StringComparison.OrdinalIgnoreCase))
                : null;
            CboVoice.SelectedItem = chosen ?? voices.FirstOrDefault();
            RefreshPiperStatusBadge();
        }

        private void UpdateEngineSpecificUi()
        {
            string engine = GetSelectedEngine();
            PnlGeminiConfig.Visibility = engine == "gemini" ? Visibility.Visible : Visibility.Collapsed;
            PnlPiperStatus.Visibility = engine == "piper" ? Visibility.Visible : Visibility.Collapsed;
            PnlPitch.Visibility = engine == "edge" ? Visibility.Visible : Visibility.Collapsed;
            PnlFptApiKey.Visibility = engine == "fpt" ? Visibility.Visible : Visibility.Collapsed;

            TxtEngineTip.Text = engine switch
            {
                "gemini" => "Gemini 3.8 AI TTS: Giọng đọc cực chỉnh chu, trẻ trung & tự nhiên nhất. Bạn có thể tự mô tả phong cách đọc (vd: review sản phẩm, vui tươi, miền Nam...) và dùng thẻ <short pause>, <laugh> trong câu.",
                "piper" => "AI Offline (Piper ONNX): Chỉ tải model 1 lần duy nhất, từ đó chạy hoàn toàn trên máy trong ~1 giây, không cần Internet, không cần Key, không bao giờ báo bận.",
                "edge" => "Edge Neural AI: Có giọng Hoài My/Nam Minh & 4 giọng Đa ngôn ngữ (Ava, Emma, Andrew, Brian — ít bị bận hơn). Chỉnh được cả tốc độ và cao độ.",
                "fpt" => "FPT.AI có 8 giọng Tiếng Việt 3 miền Bắc – Trung – Nam rất tự nhiên. Đăng ký tài khoản tại console.fpt.ai để lấy API Key miễn phí 100.000 ký tự/tháng.",
                "sapi" => "Windows SAPI chạy hoàn toàn Offline không cần Internet, xuất ra file WAV bằng các gói giọng đọc cài sẵn trên Windows.",
                _ => "Google Translate Online dùng làm nguồn dự phòng (không cần API key)."
            };

            RefreshPiperStatusBadge();
        }

        private void BtnOpenGeminiKeyPage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppendLog($"Không mở được trình duyệt: {ex.Message}");
            }
        }

        private void SplitOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            ChkSplitByComma.Visibility = ChkSplitBySentence.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UpdateTextStats();
        }

        private void RefreshPiperStatusBadge(string? overrideText = null)
        {
            if (PnlPiperStatus == null || GetSelectedEngine() != "piper") return;

            if (!string.IsNullOrWhiteSpace(overrideText))
            {
                PnlPiperStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EFF6FF"));
                PnlPiperStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#BFDBFE"));
                TxtPiperStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D4ED8"));
                TxtPiperStatus.Text = overrideText;
                BtnDownloadPiper.Visibility = Visibility.Collapsed;
                return;
            }

            string voiceId = (CboVoice.SelectedItem as TtsVoiceOption)?.Id ?? "vi_VN-vais1000-medium";
            bool ready = PiperTtsService.IsEngineInstalled() && PiperTtsService.IsVoiceInstalled(voiceId);

            if (ready)
            {
                PnlPiperStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ECFDF5"));
                PnlPiperStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A7F3D0"));
                TxtPiperStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#065F46"));
                TxtPiperStatus.Text = "✓ Gói giọng đã sẵn sàng Offline trên máy";
                BtnDownloadPiper.Visibility = Visibility.Collapsed;
            }
            else
            {
                double mb = PiperTtsService.EstimateDownloadSizeMb(voiceId);
                PnlPiperStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFBEB"));
                PnlPiperStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE68A"));
                TxtPiperStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#92400E"));
                TxtPiperStatus.Text = $"Chưa tải gói giọng (~{mb:0.0} MB lần đầu — bấm TẠO & NGHE sẽ tự tải)";
                BtnDownloadPiper.Visibility = Visibility.Visible;
            }
        }

        private void CboVoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            RefreshPiperStatusBadge();
        }

        private async void BtnDownloadPiper_Click(object sender, RoutedEventArgs e)
        {
            if (IsBusy) return;
            string voiceId = (CboVoice.SelectedItem as TtsVoiceOption)?.Id ?? "vi_VN-vais1000-medium";
            SetBusyState(true);
            _cts = new CancellationTokenSource();

            try
            {
                await PiperTtsService.EnsureReadyAsync(
                    voiceId,
                    AppendLog,
                    status => Dispatcher.Invoke(() => RefreshPiperStatusBadge(status)),
                    _cts.Token);
                RefreshPiperStatusBadge();
            }
            catch (OperationCanceledException)
            {
                AppendLog("=== ĐÃ HỦY TẢI GÓI GIỌNG OFFLINE ===");
                RefreshPiperStatusBadge();
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI TẢI GÓI GIỌNG: {ex.Message}");
                RefreshPiperStatusBadge();
                MessageBox.Show(ex.Message, "Lỗi tải gói giọng Offline", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private static string FormatPitchLabel(int pitchHz)
            => pitchHz >= 0 ? $"+{pitchHz} Hz" : $"{pitchHz} Hz";

        private void CboEngine_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            PopulateVoicesForCurrentEngine();
            UpdateEngineSpecificUi();
            UpdateTextStats();
        }

        private void TxtInput_TextChanged(object sender, TextChangedEventArgs e) => UpdateTextStats();

        private void UpdateTextStats()
        {
            string text = TxtInput.Text ?? string.Empty;
            int chars = text.Length;
            if (ChkSplitBySentence.IsChecked == true)
            {
                int files = TextToSpeechService.SplitTextByPunctuation(text, ChkSplitByComma.IsChecked == true).Count;
                TxtTextStats.Text = $"{chars} ký tự • tách thành {files} file";
                return;
            }

            string engine = GetSelectedEngine();
            int chunkLen = engine switch
            {
                "gemini" => TextToSpeechService.GetGeminiMaxCharsPerChunk(SldSpeed.Value),
                "piper" => int.MaxValue,
                "edge" => 1500,
                "fpt" => 600,
                "sapi" => int.MaxValue,
                _ => 180
            };
            int chunks = string.IsNullOrWhiteSpace(text)
                ? 0
                : (chunkLen == int.MaxValue ? 1 : TextToSpeechService.SplitTextIntoChunks(text, chunkLen).Count);
            TxtTextStats.Text = engine == "gemini"
                ? $"{chars} ký tự • {chunks} lần gọi API (tối đa ~10 phút/lần)"
                : $"{chars} ký tự • {chunks} đoạn (gộp 1 file)";
        }

        private void SldSpeed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtSpeedValue == null) return;
            TxtSpeedValue.Text = $"{SldSpeed.Value:0.0}x";
            if (!_isInitializing && GetSelectedEngine() == "gemini")
            {
                UpdateTextStats();
            }
            if (_currentAudioPath != null && !_bakedSpeedInAudio)
            {
                try { _player.SpeedRatio = SldSpeed.Value; } catch { }
            }
        }

        private void SldPitch_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtPitchValue == null) return;
            TxtPitchValue.Text = FormatPitchLabel((int)Math.Round(SldPitch.Value));
        }

        private void SldVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtVolumeValue == null) return;
            TxtVolumeValue.Text = $"{(int)Math.Round(SldVolume.Value)}%";
            _player.Volume = Math.Clamp(SldVolume.Value / 100.0, 0.0, 1.0);
        }

        private void BtnOpenTextFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Chọn tệp văn bản (.txt)",
                Filter = "Tệp văn bản (*.txt)|*.txt|Tất cả tệp (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    TxtInput.Text = File.ReadAllText(dlg.FileName);
                    AppendLog($"Đã nạp văn bản từ: {dlg.FileName}");
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Không đọc được tệp: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnPasteText_Click(object sender, RoutedEventArgs e)
        {
            if (Clipboard.ContainsText())
            {
                TxtInput.Text = Clipboard.GetText();
                AppendLog("Đã dán văn bản từ Clipboard.");
            }
        }

        private void BtnClearText_Click(object sender, RoutedEventArgs e) => TxtInput.Clear();

        private void BtnPickOutputFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Chọn thư mục lưu file âm thanh Text to Speech",
                InitialDirectory = Directory.Exists(TxtOutputFolder.Text) ? TxtOutputFolder.Text : GetDefaultOutputFolder()
            };
            if (dlg.ShowDialog() == true)
            {
                TxtOutputFolder.Text = dlg.FolderName;
                SaveCurrentConfig();
            }
        }

        private void BtnOpenOutputFolder_Click(object sender, RoutedEventArgs e)
        {
            string folder = !string.IsNullOrWhiteSpace(_currentAudioPath) && File.Exists(_currentAudioPath)
                ? Path.GetDirectoryName(_currentAudioPath)!
                : (Directory.Exists(TxtOutputFolder.Text) ? TxtOutputFolder.Text : GetDefaultOutputFolder());

            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppendLog($"Không mở được thư mục: {ex.Message}");
            }
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình Text to Speech.");
        }

        private async void BtnSynthesizePlay_Click(object sender, RoutedEventArgs e)
        {
            string engine = GetSelectedEngine();
            string ext = engine is "gemini" or "piper" or "sapi" ? ".wav" : ".mp3";
            string outDir = Directory.Exists(TxtOutputFolder.Text) ? TxtOutputFolder.Text : GetDefaultOutputFolder();

            if (ChkSplitBySentence.IsChecked == true)
            {
                string batchDir = Path.Combine(outDir, $"tts_split_{DateTime.Now:yyyyMMdd_HHmmss}");
                string? firstFile = await RunSplitSynthesisAsync(batchDir, ext);
                if (firstFile != null)
                {
                    LoadAndPlayAudio(firstFile);
                }
                return;
            }

            string filePath = Path.Combine(outDir, $"tts_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
            string? created = await RunSynthesisAsync(filePath);
            if (created != null)
            {
                LoadAndPlayAudio(created);
            }
        }

        private async void BtnExportAudio_Click(object sender, RoutedEventArgs e)
        {
            string engine = GetSelectedEngine();
            bool isWav = engine is "gemini" or "piper" or "sapi";
            string ext = isWav ? ".wav" : ".mp3";

            if (ChkSplitBySentence.IsChecked == true)
            {
                var folderDlg = new OpenFolderDialog
                {
                    Title = "Chọn thư mục chứa các file âm thanh tách theo câu",
                    InitialDirectory = Directory.Exists(TxtOutputFolder.Text) ? TxtOutputFolder.Text : GetDefaultOutputFolder()
                };
                if (folderDlg.ShowDialog() != true) return;

                string batchDir = Path.Combine(folderDlg.FolderName, $"tts_split_{DateTime.Now:yyyyMMdd_HHmmss}");
                string? firstFile = await RunSplitSynthesisAsync(batchDir, ext);
                if (firstFile != null)
                {
                    LoadAudioWithoutAutoplay(firstFile);
                    MessageBox.Show($"Đã xuất xong các file âm thanh tách theo câu vào thư mục:\n{batchDir}",
                        "Xuất nhiều file hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            var dlg = new SaveFileDialog
            {
                Title = "Xuất file âm thanh Text to Speech",
                InitialDirectory = Directory.Exists(TxtOutputFolder.Text) ? TxtOutputFolder.Text : GetDefaultOutputFolder(),
                FileName = $"tts_{DateTime.Now:yyyyMMdd_HHmmss}{ext}",
                Filter = isWav ? "Âm thanh WAV (*.wav)|*.wav" : "Âm thanh MP3 (*.mp3)|*.mp3"
            };

            if (dlg.ShowDialog() != true) return;

            string? created = await RunSynthesisAsync(dlg.FileName);
            if (created != null)
            {
                LoadAudioWithoutAutoplay(created);
                MessageBox.Show($"Đã xuất file âm thanh thành công:\n{created}", "Xuất file hoàn tất",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private static string FormatCountdownText(int seconds)
        {
            if (seconds >= 60)
                return $"Chờ {seconds / 60:D2}:{seconds % 60:D2}";
            return $"Chờ {seconds}s";
        }

        private static string ShortenStatusMessage(string text, int maxLen = 110)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string clean = text.Replace("\r", " ").Replace("\n", " ").Trim();
            return clean.Length <= maxLen ? clean : clean[..maxLen].TrimEnd() + "...";
        }

        private void UpdateSynthStatusBanner(string message, int current, int total, int? countdownSeconds, bool isError = false, bool isSuccess = false)
        {
            Dispatcher.Invoke(() =>
            {
                PnlSynthStatus.Visibility = Visibility.Visible;
                TxtSynthStatus.Text = ShortenStatusMessage(message);

                if (isError)
                {
                    PnlSynthStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF2F2"));
                    PnlSynthStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FECACA"));
                    TxtSynthStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C"));
                    TxtSynthCountdown.Text = string.Empty;
                }
                else if (countdownSeconds.HasValue && countdownSeconds.Value > 0)
                {
                    PnlSynthStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFBEB"));
                    PnlSynthStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCD34D"));
                    TxtSynthStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B45309"));
                    TxtSynthCountdown.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B45309"));
                    TxtSynthCountdown.Text = FormatCountdownText(countdownSeconds.Value);
                }
                else if (isSuccess)
                {
                    PnlSynthStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ECFDF5"));
                    PnlSynthStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A7F3D0"));
                    TxtSynthStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#065F46"));
                    TxtSynthCountdown.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#065F46"));
                    TxtSynthCountdown.Text = "Xong";
                }
                else
                {
                    PnlSynthStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EFF6FF"));
                    PnlSynthStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#BFDBFE"));
                    TxtSynthStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D4ED8"));
                    TxtSynthCountdown.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D4ED8"));
                    TxtSynthCountdown.Text = total > 0 ? $"{Math.Min(current + 1, total)}/{total}" : string.Empty;
                }
            });
        }

        private Task<string> SynthesizeSingleByEngineAsync(
            string engine,
            string text,
            string voiceId,
            double speed,
            int pitchHz,
            int volume,
            string fptKey,
            string geminiKey,
            string geminiModel,
            string geminiStyle,
            string outputPath,
            CancellationToken ct,
            Action<string, int, int, int?>? progressCallback = null)
        {
            return engine switch
            {
                "gemini" => _ttsService.SynthesizeGeminiWavAsync(text, voiceId, geminiModel, geminiStyle, speed, geminiKey, outputPath, AppendLog, ct, progressCallback),
                "piper" => _ttsService.SynthesizePiperOfflineWavAsync(
                    text,
                    voiceId,
                    speed,
                    outputPath,
                    AppendLog,
                    status =>
                    {
                        Dispatcher.Invoke(() => RefreshPiperStatusBadge(status));
                        progressCallback?.Invoke(status, 0, 0, null);
                    },
                    ct),
                "edge" => _ttsService.SynthesizeEdgeNeuralMp3Async(text, voiceId, speed, pitchHz, outputPath, AppendLog, ct),
                "fpt" => _ttsService.SynthesizeFptAiMp3Async(text, voiceId, speed, fptKey, outputPath, AppendLog, ct, progressCallback),
                "sapi" => _ttsService.SynthesizeWindowsSapiWavAsync(text, voiceId, speed, volume, outputPath, AppendLog, ct),
                _ => _ttsService.SynthesizeOnlineMp3Async(text, voiceId, outputPath, AppendLog, ct)
            };
        }

        private async Task<string?> RunSplitSynthesisAsync(string batchDir, string ext)
        {
            string text = (TxtInput.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                MessageBox.Show("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.", "Thiếu nội dung",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtInput.Focus();
                return null;
            }

            bool includeComma = ChkSplitByComma.IsChecked == true;
            var parts = TextToSpeechService.SplitTextByPunctuation(text, includeComma);
            if (parts.Count == 0)
            {
                MessageBox.Show("Không tìm thấy câu hợp lệ để tách.", "Thiếu nội dung", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            string engine = GetSelectedEngine();
            string voiceId = (CboVoice.SelectedItem as TtsVoiceOption)?.Id ?? "Leda";
            double speed = Math.Round(SldSpeed.Value, 1);
            int pitchHz = (int)Math.Round(SldPitch.Value);
            int volume = (int)Math.Round(SldVolume.Value);
            string fptKey = (TxtFptApiKey.Text ?? string.Empty).Trim();
            string geminiKey = (TxtGeminiApiKey.Text ?? string.Empty).Trim();
            string geminiModel = GetSelectedGeminiModel();
            string geminiStyle = (TxtGeminiStyle.Text ?? string.Empty).Trim();

            SaveCurrentConfig();
            StopPlayback();
            SetBusyState(true);
            _cts = new CancellationTokenSource();

            var createdFiles = new List<string>();
            var manifestLines = new List<string>();
            int failed = 0;

            try
            {
                Directory.CreateDirectory(batchDir);
                AppendLog($"=== BẮT ĐẦU TÁCH {parts.Count} FILE THEO CÂU ({(includeComma ? "dấu . ! ? , ;" : "dấu . ! ? xuống dòng")}) → {batchDir} ===");

                for (int i = 0; i < parts.Count; i++)
                {
                    _cts.Token.ThrowIfCancellationRequested();
                    string sentence = parts[i];
                    string fileName = $"{(i + 1):D3}{ext}";
                    string filePath = Path.Combine(batchDir, fileName);
                    int idx = i;
                    UpdateSynthStatusBanner($"Đang tách file {i + 1}/{parts.Count} ({fileName})...", i, parts.Count, null);
                    AppendLog($"[{i + 1}/{parts.Count}] Tạo {fileName}: \"{sentence}\"");

                    try
                    {
                        await SynthesizeSingleByEngineAsync(
                            engine, sentence, voiceId, speed, pitchHz, volume,
                            fptKey, geminiKey, geminiModel, geminiStyle, filePath, _cts.Token,
                            (msg, _, _, countdownSec) => UpdateSynthStatusBanner($"[File {idx + 1}/{parts.Count}] {msg}", idx, parts.Count, countdownSec));

                        createdFiles.Add(filePath);
                        manifestLines.Add($"{fileName}\t[OK]\t{sentence}");
                        GeneratedCount++;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        manifestLines.Add($"{fileName}\t[LỖI: {ex.Message}]\t{sentence}");
                        AppendLog($"  ⚠ Lỗi ở câu {i + 1}/{parts.Count} ({fileName}): {ex.Message} — tiếp tục câu kế tiếp...");

                        // Nếu lỗi API key không hợp lệ thì dừng ngay để người dùng sửa
                        if (ex.Message.Contains("API Key", StringComparison.OrdinalIgnoreCase))
                            throw;
                    }

                    if (i < parts.Count - 1 && engine is "edge" or "gemini" or "fpt")
                    {
                        await Task.Delay(engine == "edge" ? 1200 : 400, _cts.Token);
                    }
                }

                string manifestPath = Path.Combine(batchDir, "danh_sach_cau.txt");
                await File.WriteAllLinesAsync(manifestPath, manifestLines, _cts.Token);

                _bakedSpeedInAudio = engine is "gemini" or "piper" or "edge" or "fpt" or "sapi";
                RefreshPiperStatusBadge();
                UpdateSynthStatusBanner($"✓ Hoàn tất: {createdFiles.Count}/{parts.Count} file{(failed > 0 ? $" (lỗi {failed})" : "")}", parts.Count, parts.Count, null, isSuccess: true);
                AppendLog($"=== HOÀN TẤT TÁCH FILE: Thành công {createdFiles.Count}/{parts.Count} file{(failed > 0 ? $", lỗi {failed}" : "")} | Thư mục: {batchDir} ===");

                if (createdFiles.Count == 0)
                {
                    MessageBox.Show("Không tạo được file nào. Xem chi tiết tại phần Nhật ký.", "Lỗi Text to Speech",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return null;
                }

                return createdFiles[0];
            }
            catch (OperationCanceledException)
            {
                UpdateSynthStatusBanner($"Đã hủy (đã lưu {createdFiles.Count}/{parts.Count} file).", createdFiles.Count, parts.Count, null, isError: true);
                AppendLog($"=== ĐÃ HỦY TÁCH FILE (đã lưu sẵn {createdFiles.Count}/{parts.Count} file trong {batchDir}) ===");
                RefreshPiperStatusBadge();
                return createdFiles.FirstOrDefault();
            }
            catch (Exception ex)
            {
                UpdateSynthStatusBanner($"Lỗi: {ex.Message}", 0, 1, null, isError: true);
                AppendLog($"LỖI: {ex.Message}");
                RefreshPiperStatusBadge();
                MessageBox.Show(ex.Message, "Lỗi Text to Speech", MessageBoxButton.OK, MessageBoxImage.Error);
                return createdFiles.FirstOrDefault();
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private async Task<string?> RunSynthesisAsync(string outputPath)
        {
            string text = (TxtInput.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                MessageBox.Show("Vui lòng nhập nội dung văn bản cần chuyển thành giọng nói.", "Thiếu nội dung",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtInput.Focus();
                return null;
            }

            string engine = GetSelectedEngine();
            string voiceId = (CboVoice.SelectedItem as TtsVoiceOption)?.Id ?? "Leda";
            double speed = Math.Round(SldSpeed.Value, 1);
            int pitchHz = (int)Math.Round(SldPitch.Value);
            int volume = (int)Math.Round(SldVolume.Value);
            string fptKey = (TxtFptApiKey.Text ?? string.Empty).Trim();
            string geminiKey = (TxtGeminiApiKey.Text ?? string.Empty).Trim();
            string geminiModel = GetSelectedGeminiModel();
            string geminiStyle = (TxtGeminiStyle.Text ?? string.Empty).Trim();

            SaveCurrentConfig();
            StopPlayback();

            SetBusyState(true);
            _cts = new CancellationTokenSource();

            try
            {
                UpdateSynthStatusBanner("Đang tổng hợp giọng nói...", 0, 0, null);
                string resultPath = await SynthesizeSingleByEngineAsync(
                    engine, text, voiceId, speed, pitchHz, volume,
                    fptKey, geminiKey, geminiModel, geminiStyle, outputPath, _cts.Token,
                    (msg, cur, tot, countdownSec) => UpdateSynthStatusBanner(msg, cur, tot, countdownSec));

                _bakedSpeedInAudio = engine is "gemini" or "piper" or "edge" or "fpt" or "sapi";
                RefreshPiperStatusBadge();
                UpdateSynthStatusBanner($"✓ Hoàn tất: {Path.GetFileName(resultPath)}", 1, 1, null, isSuccess: true);
                GeneratedCount++;
                return resultPath;
            }
            catch (OperationCanceledException)
            {
                UpdateSynthStatusBanner("Đã hủy tổng hợp giọng nói.", 0, 1, null, isError: true);
                AppendLog("=== ĐÃ HỦY TỔNG HỢP GIỌNG NÓI ===");
                RefreshPiperStatusBadge();
                return null;
            }
            catch (Exception ex)
            {
                UpdateSynthStatusBanner($"Lỗi: {ex.Message}", 0, 1, null, isError: true);
                AppendLog($"LỖI: {ex.Message}");
                RefreshPiperStatusBadge();
                MessageBox.Show(ex.Message, "Lỗi Text to Speech", MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private void BtnCancelSynth_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            AppendLog("Đang hủy tổng hợp giọng nói...");
        }

        private void LoadAndPlayAudio(string filePath)
        {
            LoadAudioWithoutAutoplay(filePath);
            _player.Play();
            _isPlaying = true;
            BtnPlayPause.Content = "⏸ Tạm dừng";
            _progressTimer.Start();
            AppendLog($"Đang phát: {Path.GetFileName(filePath)}");
        }

        private void LoadAudioWithoutAutoplay(string filePath)
        {
            StopPlayback();
            _currentAudioPath = filePath;
            _player.Open(new Uri(filePath, UriKind.Absolute));
            _player.Volume = Math.Clamp(SldVolume.Value / 100.0, 0.0, 1.0);
            _player.SpeedRatio = _bakedSpeedInAudio ? 1.0 : SldSpeed.Value;

            TxtCurrentAudioFile.Text = $"File hiện tại: {filePath}";
            BtnPlayPause.IsEnabled = true;
            BtnStopAudio.IsEnabled = true;
            BtnPlayPause.Content = "▶ Nghe";
        }

        private void StopPlayback()
        {
            _progressTimer.Stop();
            try
            {
                _player.Stop();
                _player.Close();
            }
            catch { }

            _isPlaying = false;
            BtnPlayPause.Content = "▶ Nghe";
            SldProgress.Value = 0;
            TxtPlaybackTime.Text = "00:00 / 00:00";
        }

        private void BtnPlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentAudioPath) || !File.Exists(_currentAudioPath))
                return;

            if (_isPlaying)
            {
                _player.Pause();
                _isPlaying = false;
                _progressTimer.Stop();
                BtnPlayPause.Content = "▶ Tiếp tục";
            }
            else
            {
                if (_player.Source == null)
                {
                    _player.Open(new Uri(_currentAudioPath, UriKind.Absolute));
                }
                _player.Volume = Math.Clamp(SldVolume.Value / 100.0, 0.0, 1.0);
                _player.SpeedRatio = _bakedSpeedInAudio ? 1.0 : SldSpeed.Value;
                _player.Play();
                _isPlaying = true;
                _progressTimer.Start();
                BtnPlayPause.Content = "⏸ Tạm dừng";
            }
        }

        private void BtnStopAudio_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentAudioPath)) return;
            _progressTimer.Stop();
            _player.Stop();
            _player.Position = TimeSpan.Zero;
            _isPlaying = false;
            BtnPlayPause.Content = "▶ Nghe";
            SldProgress.Value = 0;
            UpdatePlaybackTimeLabel();
        }

        private void Player_MediaOpened(object? sender, EventArgs e)
        {
            if (_player.NaturalDuration.HasTimeSpan)
            {
                SldProgress.Maximum = Math.Max(1, _player.NaturalDuration.TimeSpan.TotalSeconds);
                UpdatePlaybackTimeLabel();
            }
        }

        private void Player_MediaEnded(object? sender, EventArgs e)
        {
            _progressTimer.Stop();
            _isPlaying = false;
            _player.Position = TimeSpan.Zero;
            SldProgress.Value = 0;
            BtnPlayPause.Content = "▶ Nghe";
            UpdatePlaybackTimeLabel();
        }

        private void Player_MediaFailed(object? sender, ExceptionEventArgs e)
        {
            _progressTimer.Stop();
            _isPlaying = false;
            BtnPlayPause.Content = "▶ Nghe";
            AppendLog($"Lỗi phát âm thanh: {e.ErrorException?.Message}");
        }

        private void ProgressTimer_Tick(object? sender, EventArgs e)
        {
            if (_isDraggingSlider || !_player.NaturalDuration.HasTimeSpan) return;
            SldProgress.Value = _player.Position.TotalSeconds;
            UpdatePlaybackTimeLabel();
        }

        private void SldProgress_MouseDown(object sender, MouseButtonEventArgs e) => _isDraggingSlider = true;

        private void SldProgress_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _isDraggingSlider = false;
            if (_player.NaturalDuration.HasTimeSpan)
            {
                _player.Position = TimeSpan.FromSeconds(SldProgress.Value);
                UpdatePlaybackTimeLabel();
            }
        }

        private void UpdatePlaybackTimeLabel()
        {
            TimeSpan pos = _player.Position;
            TimeSpan total = _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;
            TxtPlaybackTime.Text = $"{FormatTs(pos)} / {FormatTs(total)}";
        }

        private static string FormatTs(TimeSpan ts)
            => $"{(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnSynthesizePlay.IsEnabled = !isBusy;
            BtnExportAudio.IsEnabled = !isBusy;
            BtnDownloadPiper.IsEnabled = !isBusy;
            BtnCancelSynth.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
            BusyStateChanged?.Invoke(isBusy);
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e) => TxtLog.Clear();

        private void AppendLog(string message)
        {
            Dispatcher.Invoke(() =>
            {
                TxtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
                TxtLog.ScrollToEnd();
            });
        }
    }
}
