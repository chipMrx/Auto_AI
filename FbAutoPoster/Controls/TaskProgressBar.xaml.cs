using System;
using System.Windows.Controls;
using System.Windows.Media;
using FbAutoPoster.Services;

namespace FbAutoPoster.Controls
{
    public partial class TaskProgressBar : UserControl
    {
        private static readonly Brush IdleBg = CreateBrush("#F3F4F6");
        private static readonly Brush IdleFg = CreateBrush("#6B7280");
        private static readonly Brush RunningBg = CreateBrush("#DBEAFE");
        private static readonly Brush RunningFg = CreateBrush("#1D4ED8");
        private static readonly Brush PausedBg = CreateBrush("#FEF3C7");
        private static readonly Brush PausedFg = CreateBrush("#B45309");
        private static readonly Brush DoneBg = CreateBrush("#DCFCE7");
        private static readonly Brush DoneFg = CreateBrush("#15803D");
        private static readonly Brush ErrorBg = CreateBrush("#FEE2E2");
        private static readonly Brush ErrorFg = CreateBrush("#B91C1C");

        private static readonly Brush BorderNormal = CreateBrush("#E5E7EB");
        private static readonly Brush BorderPaused = CreateBrush("#FCD34D");
        private static readonly Brush BorderRunning = CreateBrush("#93C5FD");

        public TaskProgressBar()
        {
            InitializeComponent();
        }

        public void SetIdle(string message = "Sẵn sàng.")
        {
            Dispatcher.Invoke(() =>
            {
                RootBorder.BorderBrush = BorderNormal;
                StateBadge.Background = IdleBg;
                TxtStateBadge.Foreground = IdleFg;
                TxtStateBadge.Text = "Sẵn sàng";
                TxtMessage.Text = message;
                PbProgress.IsIndeterminate = false;
                PbProgress.Value = 0;
                PbProgress.Foreground = RunningFg;
                TxtCounter.Text = "0%";
            });
        }

        public void UpdateFromSnapshot(TaskProgressSnapshot snap)
        {
            Dispatcher.Invoke(() =>
            {
                if (snap.IsPaused)
                {
                    RootBorder.BorderBrush = BorderPaused;
                    StateBadge.Background = PausedBg;
                    TxtStateBadge.Foreground = PausedFg;
                    TxtStateBadge.Text = "⏸ Tạm dừng";
                    PbProgress.IsIndeterminate = false;
                    PbProgress.Foreground = PausedFg;
                }
                else if (snap.IsRunning)
                {
                    RootBorder.BorderBrush = BorderRunning;
                    StateBadge.Background = RunningBg;
                    TxtStateBadge.Foreground = RunningFg;
                    TxtStateBadge.Text = "● Đang chạy";
                    PbProgress.IsIndeterminate = snap.IsIndeterminate;
                    PbProgress.Foreground = RunningFg;
                }
                else
                {
                    RootBorder.BorderBrush = BorderNormal;
                    StateBadge.Background = DoneBg;
                    TxtStateBadge.Foreground = DoneFg;
                    TxtStateBadge.Text = "✓ Hoàn tất";
                    PbProgress.IsIndeterminate = false;
                    PbProgress.Foreground = DoneFg;
                }

                TxtMessage.Text = snap.Message;

                if (snap.Total > 0)
                {
                    double pct = snap.Percent;
                    PbProgress.Value = pct;
                    TxtCounter.Text = $"{snap.Current}/{snap.Total} ({pct:0}%)";
                }
                else if (snap.Current > 0)
                {
                    PbProgress.Value = snap.IsRunning ? 0 : 100;
                    TxtCounter.Text = $"{snap.Current} mục";
                }
                else
                {
                    PbProgress.Value = snap.IsRunning ? 0 : 100;
                    TxtCounter.Text = snap.IsRunning ? "..." : "100%";
                }
            });
        }

        public void SetCompleted(string message, int current = 0, int total = 0)
        {
            Dispatcher.Invoke(() =>
            {
                RootBorder.BorderBrush = BorderNormal;
                StateBadge.Background = DoneBg;
                TxtStateBadge.Foreground = DoneFg;
                TxtStateBadge.Text = "✓ Hoàn tất";
                TxtMessage.Text = message;
                PbProgress.IsIndeterminate = false;
                PbProgress.Foreground = DoneFg;
                PbProgress.Value = 100;
                TxtCounter.Text = total > 0 ? $"{current}/{total} (100%)" : "100%";
            });
        }

        public void SetStopped(string message)
        {
            Dispatcher.Invoke(() =>
            {
                RootBorder.BorderBrush = BorderNormal;
                StateBadge.Background = PausedBg;
                TxtStateBadge.Foreground = PausedFg;
                TxtStateBadge.Text = "⏹ Đã dừng";
                TxtMessage.Text = message;
                PbProgress.IsIndeterminate = false;
                PbProgress.Foreground = PausedFg;
            });
        }

        public void SetError(string message)
        {
            Dispatcher.Invoke(() =>
            {
                RootBorder.BorderBrush = BorderNormal;
                StateBadge.Background = ErrorBg;
                TxtStateBadge.Foreground = ErrorFg;
                TxtStateBadge.Text = "✕ Lỗi";
                TxtMessage.Text = message;
                PbProgress.IsIndeterminate = false;
                PbProgress.Foreground = ErrorFg;
            });
        }

        private static Brush CreateBrush(string hex)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            brush.Freeze();
            return brush;
        }
    }
}
