using FFmpegInteropX;
using Microsoft.UI.Xaml;
using quick_image_viewer.Common;
using quick_image_viewer.Helpers;
using quick_image_viewer.Interfaces;
using quick_image_viewer.Managers;
using quick_image_viewer.Views.Controls;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Playback;

namespace quick_image_viewer.Services.LoaderStrategies
{
    internal class VideoLoaderStrategy : BaseLoaderStrategy, ILoaderStrategy
    {
        public VideoLoaderStrategy(IViewerLoaderHost window) : base(window) { }

        public bool CanHandle(string filePath)
        {
            return MediaHelper.IsVideo(filePath);
        }

        public async Task LoadAsync(
            string filePath,
            ViewerPageControl pageControl,
            PageRenderer renderer,
            int pageIndex,
            CancellationToken token,
            IViewerCacheManager cacheManager)
        {
            var uiToken = pageControl.GetNewLoadToken();
            using var combinedCts = CancellationTokenSource.CreateLinkedTokenSource(token, uiToken);
            var combinedToken = combinedCts.Token;

            try
            {
                await EnqueueOnDispatcherAsync(pageControl.DispatcherQueue, async () =>
                {
                    if (combinedToken.IsCancellationRequested) return;
                    pageControl.VideoPlayer.SetCurrentVideoPath(filePath);
                    var mp = pageControl.CreateNewMediaPlayer();

                    try
                    {
                        await ViewerPageControl.GetGlobalInitSemaphore().WaitAsync(combinedToken);
                        try
                        {
                            if (combinedToken.IsCancellationRequested) return;

                            var config = new MediaSourceConfig();
                            config.Video.VideoDecoderMode = VideoDecoderMode.Automatic;
                            config.General.FastSeek = true;
                            config.General.ReadAheadBufferDuration = TimeSpan.FromSeconds(1);

                            FFmpegMediaSource? ffmpegSource = await CreateFFmpegMediaSourceAsync(filePath, config);

                            if (ffmpegSource == null || combinedToken.IsCancellationRequested)
                            {
                                ffmpegSource?.Dispose();
                                pageControl.LoadingRing.IsActive = false;
                                return;
                            }

                            pageControl.FFmpegSource = ffmpegSource;
                        }
                        finally
                        {
                            ViewerPageControl.GetGlobalInitSemaphore().Release();
                        }

                        if (combinedToken.IsCancellationRequested) return;

                        ConfigureMediaPlayer(mp, pageControl, token, uiToken);

                        var fSource = pageControl.FFmpegSource;
                        if (fSource != null && !combinedToken.IsCancellationRequested)
                        {
                            var playbackItem = fSource.CreateMediaPlaybackItem();
                            if (!combinedToken.IsCancellationRequested)
                            {
                                try
                                {
                                    mp.IsLoopingEnabled = true;
                                    mp.Source = playbackItem;
                                }
                                catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "Assign media source failed", ex); }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is OperationCanceledException || ex is TaskCanceledException))
                        {
                            pageControl.LoadingRing.IsActive = false;
                            _window?.ShowNotification($"FFmpeg Error: {ex.Message}");
                        }
                    }
                }, combinedToken);
            }
            catch (Exception ex)
            {
                if (!(ex is OperationCanceledException || ex is TaskCanceledException))
                {
                    AppLog.Error("VideoLoaderStrategy", "LoadAsync failed", ex);
                    pageControl.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (combinedToken.IsCancellationRequested) return;
                        pageControl.LoadingRing.IsActive = false;
                    });
                }
            }

            if (!combinedToken.IsCancellationRequested)
            {
                renderer.Reset();
                renderer.CurrentFilePath = filePath;
            }
        }

        private async Task<FFmpegMediaSource?> CreateFFmpegMediaSourceAsync(string filePath, MediaSourceConfig config)
        {
            try
            {
                if (ArchiveManager.IsArchivePath(filePath))
                {
                    var (arc, entry) = ArchiveManager.SplitArchivePath(filePath);
                    var stream = ArchiveManager.GetEntryStream(arc, entry);
                    if (stream != null)
                    {
                        var ras = stream.AsRandomAccessStream();
                        try
                        {
                            return await FFmpegMediaSource.CreateFromStreamAsync(ras, config);
                        }
                        catch
                        {
                            ras.Dispose();
                            throw;
                        }
                    }
                }
                else
                {
                    return await FFmpegMediaSource.CreateFromFileAsync(filePath, config);
                }
            }
            catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "CreateFFmpegMediaSourceAsync failed", ex); }
            return null;
        }

        private void ConfigureMediaPlayer(MediaPlayer mp, ViewerPageControl pageControl, CancellationToken token, CancellationToken uiToken)
        {
            bool IsCancelled() => token.IsCancellationRequested || uiToken.IsCancellationRequested;

            void OnMediaOpened(MediaPlayer sender, object args)
            {
                if (IsCancelled()) return;

                pageControl.DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        if (IsCancelled()) return;
                        pageControl.IsMediaReady = true;

                        try
                        {
                            var session = sender.PlaybackSession;
                            if (session != null)
                            {
                                uint w = 0, h = 0;
                                try { w = session.NaturalVideoWidth; } catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "NaturalVideoWidth read failed", ex); }
                                try { h = session.NaturalVideoHeight; } catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "NaturalVideoHeight read failed", ex); }
                                if (w > 0 && h > 0)
                                {
                                    var size = new Windows.Foundation.Size(w, h);
                                    pageControl.InvokeVideoSizeChanged(size);
                                    pageControl.UpdateLayout();
                                }
                            }
                        }
                        catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "MediaOpened session handling failed", ex); }

                        pageControl.LoadingRing.IsActive = false;
                        pageControl.PageImage.Source = null;
                        pageControl.PageImage.Visibility = Visibility.Collapsed;
                        pageControl.PageImage.Opacity = 1.0;

                        pageControl.PagePlayer.Opacity = 1.0;
                        pageControl.PagePlayer.Visibility = Visibility.Visible;
                        pageControl.PageCanvas.Visibility = Visibility.Collapsed;

                        if (!IsCancelled())
                        {
                            try { sender.Play(); } catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "Auto-play failed", ex); }
                        }
                    }
                    catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "OnMediaOpened handler failed", ex); }
                });
            }

            void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
            {
                if (IsCancelled()) return;

                pageControl.DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        if (IsCancelled()) return;
                        pageControl.LoadingRing.IsActive = false;
                        pageControl.PageImage.Source = null;
                        pageControl.PageImage.Visibility = Visibility.Collapsed;
                        _window?.ShowNotification($"Video Error: {args.Error}");
                    }
                    catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "OnMediaFailed handler failed", ex); }
                });
            }

            pageControl.SetMediaHandlers(OnMediaOpened, OnMediaFailed);

            try { mp.Source = null; } catch (Exception ex) { AppLog.Error("VideoLoaderStrategy", "Clear media source failed", ex); }
        }
    }
}
