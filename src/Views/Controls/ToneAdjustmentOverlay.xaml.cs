using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using quick_image_viewer.Common;
using quick_image_viewer.Helpers;
using quick_image_viewer.Interfaces;
using quick_image_viewer.ViewModels;
using SkiaSharp;
using System;
using System.Threading.Tasks;

namespace quick_image_viewer.Views.Controls
{
    public sealed partial class ToneAdjustmentOverlay : UserControl
    {
        private readonly IOverlayHost _window;
        private readonly string _sourcePath;
        private readonly SKBitmap? _baseBmp;
        private readonly DispatcherTimer _updateTimer;
        private bool _isFirstEdit = true;
        private bool _isClosed = false;
        private int _updateVersion = 0;

        public ToneAdjustmentOverlay(IOverlayHost window, string sourcePath, SKBitmap? baseBmp)
        {
            this.InitializeComponent();
            _window = window;
            _sourcePath = sourcePath;
            _baseBmp = baseBmp;

            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _updateTimer.Tick += OnUpdateTimerTick;

            // Initial focus
            BtnClose.Focus(FocusState.Programmatic);
        }

        private async void OnUpdateTimerTick(object? sender, object e)
        {
            _updateTimer.Stop();
            if (_isClosed) return;

            int version = ++_updateVersion;
            float b = (float)SliderBrightness.Value;
            float c = (float)SliderContrast.Value;
            float sVal = (float)SliderSaturation.Value;

            // Clone on UI thread so background work never races with Close() disposing _baseBmp
            SKBitmap? inputCopy = _baseBmp?.Copy();

            await Task.Run(() =>
            {
                try
                {
                    var newBmp = ImageProcessor.ApplyToneAdjustment(_sourcePath, b, c, sVal, inputCopy);
                    if (newBmp != null)
                    {
                        bool enqueued = _window.DispatcherQueue.TryEnqueue(() =>
                        {
                            if (_isClosed || version != _updateVersion)
                            {
                                newBmp.Dispose();
                                return;
                            }

                            if (_isFirstEdit)
                            {
                                if (_window.ImageEditService.GetSession(_sourcePath) == null && _baseBmp != null)
                                {
                                    _window.ImageEditService.AddPendingEdit(_sourcePath, _baseBmp.Copy());
                                }
                                _window.ImageEditService.AddPendingEdit(_sourcePath, newBmp);
                                _isFirstEdit = false;
                            }
                            else
                            {
                                _window.ImageEditService.ReplaceCurrentEdit(_sourcePath, newBmp);
                            }

                            WeakReferenceMessenger.Default.Send(new EditActionCompletedMessage(_sourcePath, newBmp));
                        });

                        if (!enqueued)
                        {
                            newBmp.Dispose();
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Error("ToneAdjustmentOverlay", "Tone update failed", ex);
                }
                finally
                {
                    inputCopy?.Dispose();
                }
            });
        }

        private void OnValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isClosed) return;
            if (TextContrast != null) TextContrast.Text = SliderContrast.Value.ToString("F2");
            if (TextSaturation != null) TextSaturation.Text = SliderSaturation.Value.ToString("F2");

            _updateTimer?.Stop();
            _updateTimer?.Start();
        }

        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            SliderBrightness.Value = 0;
            SliderContrast.Value = 1.0;
            SliderSaturation.Value = 1.0;
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Overlay_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        private void Close()
        {
            if (_isClosed) return;
            _isClosed = true;
            _updateTimer.Stop();
            _updateTimer.Tick -= OnUpdateTimerTick;

            var parent = this.Parent as Panel;
            parent?.Children.Remove(this);
            _baseBmp?.Dispose();
            _window.DispatcherQueue.TryEnqueue(() => _window.IsDialogOpen = false);
        }
    }
}
