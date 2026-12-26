using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using quick_image_viewer.Common;
using quick_image_viewer.Helpers;
using quick_image_viewer.Interfaces;
using System;

namespace quick_image_viewer.Views.Controls
{
    public sealed partial class ResizeOverlay : UserControl
    {
        private readonly IOverlayHost _window;
        private readonly string _sourcePath;
        private bool _isApplying = false;

        public ResizeOverlay(IOverlayHost window, string sourcePath, int initialWidth, int initialHeight)
        {
            this.InitializeComponent();
            _window = window;
            _sourcePath = sourcePath;

            BoxWidth.Value = Math.Clamp(initialWidth, 1, 16384);
            BoxHeight.Value = Math.Clamp(initialHeight, 1, 16384);

            // Focus on width box
            BoxWidth.Focus(FocusState.Programmatic);
        }

        private async void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            if (_isApplying) return;

            if (double.IsNaN(BoxWidth.Value) || double.IsNaN(BoxHeight.Value)) return;
            int newWidth = (int)Math.Round(BoxWidth.Value);
            int newHeight = (int)Math.Round(BoxHeight.Value);

            if (newWidth < 1 || newHeight < 1 || newWidth > 16384 || newHeight > 16384) return;

            _isApplying = true;
            if (BtnApply != null) BtnApply.IsEnabled = false;
            try
            {
                await _window.ImageEditService.ApplyTransformationAsync(_sourcePath,
                    (current) => ImageProcessor.GetResizedBitmap(_sourcePath, newWidth, newHeight, current));

                Close();
            }
            catch (Exception ex)
            {
                AppLog.Error("ResizeOverlay", "Resize failed", ex);
                _isApplying = false;
                if (BtnApply != null) BtnApply.IsEnabled = true;
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

        private void Overlay_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Windows.System.VirtualKey.Enter)
            {
                BtnApply_Click(null!, null!);
                e.Handled = true;
            }
        }

        private void Close()
        {
            var parent = this.Parent as Panel;
            parent?.Children.Remove(this);
            _window.DispatcherQueue.TryEnqueue(() => _window.IsDialogOpen = false);
        }
    }
}
