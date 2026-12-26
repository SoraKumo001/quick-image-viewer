using Microsoft.UI.Xaml;
using quick_image_viewer.Common;
using quick_image_viewer.Helpers;
using quick_image_viewer.Interfaces;
using quick_image_viewer.Managers;
using quick_image_viewer.Views.Controls;
using SkiaSharp;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace quick_image_viewer.Services.LoaderStrategies
{
    internal class PdfLoaderStrategy : BaseLoaderStrategy, ILoaderStrategy
    {
        public PdfLoaderStrategy(IViewerLoaderHost window) : base(window) { }

        public bool CanHandle(string filePath)
        {
            return PdfManager.IsPdfPath(filePath);
        }

        public async Task LoadAsync(
            string filePath,
            ViewerPageControl pageControl,
            PageRenderer renderer,
            int pageIndex,
            CancellationToken token,
            IViewerCacheManager cacheManager)
        {
            try
            {
                var (actualPath, pdfPageIndex) = PdfManager.SplitVirtualPath(filePath);

                await Task.Run(async () =>
                {
                    using var stream = await PdfManager.RenderPageToStreamAsync(actualPath, pdfPageIndex);
                    if (stream == null || token.IsCancellationRequested) return;

                    using var netStream = stream.AsStreamForRead();
                    using var ms = new MemoryStream();
                    await netStream.CopyToAsync(ms);
                    byte[] bytes = ms.ToArray();

                    using var skData = SKData.CreateCopy(bytes);
                    if (skData == null) return;

                    var bitmap = SKBitmap.Decode(skData);
                    if (bitmap == null) return;

                    if (!token.IsCancellationRequested)
                    {
                        renderer.AssignBitmap(bitmap, filePath);
                    }
                    else
                    {
                        bitmap.Dispose();
                    }
                }, token);

                if (token.IsCancellationRequested) return;

                pageControl.DispatcherQueue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested) return;
                    pageControl.PageImage.Visibility = Visibility.Collapsed;
                    pageControl.PageCanvas.Visibility = Visibility.Visible;
                    pageControl.PageCanvas.Invalidate();
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("PdfLoaderStrategy", $"LoadAsync failed for '{filePath}'", ex);
            }
        }
    }
}
