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

            SelectEngineCombo(string.IsNullOrWhiteSpace(cfg.Engine) ? "online" : cfg.Engine);
            PopulateVoicesForCurrentEngine(cfg.SelectedVoiceId);

            SldSpeed.Value = Math.Clamp(cfg.Speed, 0.5, 2.0);
            SldVolume.Value = Math.Clamp(cfg.Volume, 0, 100);
            TxtSpeedValue.Text = $"{SldSpeed.Value:0.0}x";
            TxtVolumeValue.Text = $"{(int)SldVolume.Value}%";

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
                SelectedVoiceId = (CboVoice.SelectedItem as TtsVoiceOption)?.Id ?? "vi",
                Speed = Math.Round(SldSpeed.Value, 1),
                Volume = (int)Math.Round(SldVolume.Value),
                OutputDirectory = TxtOutputFolder.Text,
                LastText = TxtInput.Text
            };
            _storage.SaveTtsConfig(cfg);
        }

        private string GetSelectedEngine()
            => (CboEngine.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "online";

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
            List<TtsVoiceOption> voices = engine == "sapi"
                ? TextToSpeechService.GetWindowsSapiVoices()
                : TextToSpeechService.GetOnlineVoices();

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
        }

        private void CboEngine_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            PopulateVoicesForCurrentEngine();
        }

        private void TxtInput_TextChanged(object sender, TextChangedEventArgs e) => UpdateTextStats();

        private void UpdateTextStats()
        {
            string text = TxtInput.Text ?? string.Empty;
            int chars = text.Length;
            int chunks = TextToSpeechService.SplitTextIntoChunks(text, 180).Count;
            TxtTextStats.Text = $"{chars} ký tự • {chunks} đoạn";
        }

        private void SldSpeed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtSpeedValue == null) return;
            TxtSpeedValue.Text = $"{SldSpeed.Value:0.0}x";
            if (_currentAudioPath != null)
            {
                try { _player.SpeedRatio = SldSpeed.Value; } catch { }
            }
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
            string ext = engine == "sapi" ? ".wav" : ".mp3";
            string outDir = Directory.Exists(TxtOutputFolder.Text) ? TxtOutputFolder.Text : GetDefaultOutputFolder();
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
            bool isWav = engine == "sapi";

            var dlg = new SaveFileDialog
            {
                Title = "Xuất file âm thanh Text to Speech",
                InitialDirectory = Directory.Exists(TxtOutputFolder.Text) ? TxtOutputFolder.Text : GetDefaultOutputFolder(),
                FileName = $"tts_{DateTime.Now:yyyyMMdd_HHmmss}{(isWav ? ".wav" : ".mp3")}",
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
            string voiceId = (CboVoice.SelectedItem as TtsVoiceOption)?.Id ?? "vi";
            double speed = Math.Round(SldSpeed.Value, 1);
            int volume = (int)Math.Round(SldVolume.Value);

            SaveCurrentConfig();
            StopPlayback();

            SetBusyState(true);
            _cts = new CancellationTokenSource();

            try
            {
                string resultPath = engine == "sapi"
                    ? await _ttsService.SynthesizeWindowsSapiWavAsync(text, voiceId, speed, volume, outputPath, AppendLog, _cts.Token)
                    : await _ttsService.SynthesizeOnlineMp3Async(text, voiceId, outputPath, AppendLog, _cts.Token);

                GeneratedCount++;
                return resultPath;
            }
            catch (OperationCanceledException)
            {
                AppendLog("=== ĐÃ HỦY TỔNG HỢP GIỌNG NÓI ===");
                return null;
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI: {ex.Message}");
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
            AppendLog($"Đang phát: {Path.GetFileName(filePath)} (tốc độ {SldSpeed.Value:0.0}x)");
        }

        private void LoadAudioWithoutAutoplay(string filePath)
        {
            StopPlayback();
            _currentAudioPath = filePath;
            _player.Open(new Uri(filePath, UriKind.Absolute));
            _player.Volume = Math.Clamp(SldVolume.Value / 100.0, 0.0, 1.0);
            _player.SpeedRatio = SldSpeed.Value;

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
                _player.SpeedRatio = SldSpeed.Value;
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
