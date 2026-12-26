using quick_image_viewer.Common;
using quick_image_viewer.Managers;
using SkiaSharp;
using System;
using System.Threading;
using System.Threading.Tasks;
namespace quick_image_viewer.Helpers
{
    /// <summary>
    /// Manages SkiaSharp image data and animation state for a single page.
    /// </summary>
    public class PageRenderer : IDisposable
    {
        private readonly object _stateLock = new();
        private SKImage? _displayImage;
        private SKBitmap? _lastImageBitmap;
        private int _generation;
        private SKRect _lastDrawRect;
        private int _lastCanvasWidth;
        private int _lastCanvasHeight;
        private int _lastImageWidth;
        private int _lastImageHeight;

        public SKData? Data { get; internal set; }
        public SKCodec? Codec { get; internal set; }
        public SKBitmap? Bitmap { get; set; }
        public int CurrentFrame { get; set; } = -1;
        public int PriorFrame { get; set; } = -1;
        public string? CurrentFilePath { get; set; }
        public int StretchMode { get; set; } = 2; // 0: None, 2: Uniform, 3: UniformToFill
        public int FrameCount { get; internal set; } = 0;
        public int CurrentFrameDuration { get; internal set; } = 100;
        public bool UseHighQualityScaling { get; set; } = true;
        public bool EnableAnime4K { get; set; } = false;
        public double Anime4KStrength { get; set; } = 1.0;
        public bool EnablePanAnimation { get; set; } = false;
        public double PanAnimationSpeed { get; set; } = 1.0;

        // Slide Animation States
        private bool _panInitialized = false;
        private float _panStartX = 0.5f;
        private float _panStartY = 0.5f;
        private float _panEndX = 0.5f;
        private float _panEndY = 0.5f;
        private DateTime _panStartTime;
        private double _panDurationMs = 10000;
        private static readonly Random _panRand = new Random();

        public bool IsAnimated => Codec != null && FrameCount > 1;

        /// <summary>
        /// Loads a file for SkiaSharp and initializes codec and bitmap.
        /// Should be called from a background thread.
        /// </summary>
        public void LoadSkia(string filePath, CancellationToken token)
        {
            lock (_stateLock)
            {
                if (token.IsCancellationRequested) return;

                SKData? data = null;
                if (ArchiveManager.IsArchivePath(filePath))
                {
                    var (arc, entry) = ArchiveManager.SplitArchivePath(filePath);
                    byte[]? bytes = ArchiveManager.GetEntryBytes(arc, entry);
                    if (bytes != null) data = SKData.CreateCopy(bytes);
                }
                else
                {
                    data = SKData.Create(filePath);
                }

                if (data == null)
                {
                    var bmpBytes = ImageProcessor.DecodeToBmpBytes(filePath);
                    if (bmpBytes != null)
                    {
                        data = SKData.CreateCopy(bmpBytes);
                    }
                }

                if (data == null) return;
                if (token.IsCancellationRequested) { data.Dispose(); return; }

                var codec = SKCodec.Create(data);
                if (codec == null)
                {
                    data.Dispose();
                    return;
                }
                if (token.IsCancellationRequested) { codec.Dispose(); data.Dispose(); return; }

                int frameCount = codec.FrameCount;
                SKBitmap? bitmap;

                if (frameCount <= 1)
                {
                    bitmap = SKBitmap.Decode(codec);
                    if (bitmap == null)
                    {
                        codec.Dispose();
                        data.Dispose();
                        return;
                    }
                }
                else
                {
                    bitmap = new SKBitmap(codec.Info);
                    // For animated images, decode the first frame.
                    var imageInfo = new SKImageInfo(codec.Info.Width, codec.Info.Height, codec.Info.ColorType, codec.Info.AlphaType);
                    var options = new SKCodecOptions { FrameIndex = 0 };
                    codec.GetPixels(imageInfo, bitmap.GetPixels(), options);
                }

                Codec?.Dispose();
                Data?.Dispose();
                Bitmap?.Dispose();
                _displayImage?.Dispose();
                _displayImage = null;
                _lastImageBitmap = null;
                _generation++;

                Data = data;
                Codec = codec;
                Bitmap = bitmap;
                FrameCount = frameCount;

                if (frameCount <= 1)
                {
                    CurrentFrame = 0;
                    PriorFrame = -1;
                }
                else
                {
                    CurrentFrame = 0;
                    PriorFrame = 0;
                    CurrentFrameDuration = codec.FrameInfo[0].Duration > 0 ? codec.FrameInfo[0].Duration : 100;
                }

                // Initialize drawing buffer image
                var targetBitmap = EditedBitmap ?? Bitmap;
                if (targetBitmap != null)
                {
                    _displayImage = SKImage.FromBitmap(targetBitmap);
                    _lastImageBitmap = targetBitmap;
                }
            }
        }

        public void TransferFrom(PageRenderer source, string filePath)
        {
            lock (_stateLock)
            {
                lock (source._stateLock)
                {
                    Codec?.Dispose();
                    Data?.Dispose();
                    Bitmap?.Dispose();
                    _displayImage?.Dispose();

                    Data = source.Data;
                    Codec = source.Codec;
                    Bitmap = source.Bitmap;
                    _displayImage = source._displayImage;
                    _lastImageBitmap = source._lastImageBitmap;
                    _editedBitmap = null;
                    CurrentFilePath = filePath;
                    FrameCount = source.FrameCount;
                    CurrentFrame = source.CurrentFrame;
                    PriorFrame = source.PriorFrame;
                    CurrentFrameDuration = source.CurrentFrameDuration;
                    _panInitialized = false;
                    _generation++;

                    source.Data = null;
                    source.Codec = null;
                    source.Bitmap = null;
                    source._displayImage = null;
                    source._lastImageBitmap = null;
                    source.FrameCount = 0;
                    source.CurrentFrame = -1;
                    source.PriorFrame = -1;
                }
            }
        }

        public void AssignBitmap(SKBitmap bitmap, string filePath)
        {
            lock (_stateLock)
            {
                Codec?.Dispose(); Codec = null;
                Data?.Dispose(); Data = null;
                Bitmap?.Dispose();
                _displayImage?.Dispose();

                Bitmap = bitmap;
                _editedBitmap = null;
                _displayImage = SKImage.FromBitmap(bitmap);
                _lastImageBitmap = bitmap;
                CurrentFilePath = filePath;
                FrameCount = 1;
                CurrentFrame = 0;
                PriorFrame = -1;
                _panInitialized = false;
                _generation++;
            }
        }

        public double? GetContentAspectRatio()
        {
            lock (_stateLock)
            {
                var bmp = EditedBitmap ?? Bitmap;
                if (bmp != null && bmp.Height > 0)
                {
                    return (double)bmp.Width / bmp.Height;
                }
                return null;
            }
        }

        public bool TryMapControlRectToImageRect(Windows.Foundation.Rect controlRect, double controlWidth, double controlHeight, out SKRectI imageRect)
        {
            imageRect = SKRectI.Empty;
            if (controlWidth <= 0 || controlHeight <= 0) return false;

            lock (_stateLock)
            {
                if (_lastCanvasWidth <= 0 || _lastCanvasHeight <= 0 ||
                    _lastImageWidth <= 0 || _lastImageHeight <= 0 ||
                    _lastDrawRect.Width <= 0 || _lastDrawRect.Height <= 0)
                {
                    return false;
                }

                float scaleX = (float)(_lastCanvasWidth / controlWidth);
                float scaleY = (float)(_lastCanvasHeight / controlHeight);

                float selLeft = (float)controlRect.X * scaleX;
                float selTop = (float)controlRect.Y * scaleY;
                float selRight = (float)(controlRect.X + controlRect.Width) * scaleX;
                float selBottom = (float)(controlRect.Y + controlRect.Height) * scaleY;

                float interLeft = Math.Max(selLeft, _lastDrawRect.Left);
                float interTop = Math.Max(selTop, _lastDrawRect.Top);
                float interRight = Math.Min(selRight, _lastDrawRect.Right);
                float interBottom = Math.Min(selBottom, _lastDrawRect.Bottom);

                if (interRight <= interLeft || interBottom <= interTop) return false;

                int x1 = Math.Clamp((int)Math.Round((interLeft - _lastDrawRect.Left) / _lastDrawRect.Width * _lastImageWidth), 0, _lastImageWidth);
                int y1 = Math.Clamp((int)Math.Round((interTop - _lastDrawRect.Top) / _lastDrawRect.Height * _lastImageHeight), 0, _lastImageHeight);
                int x2 = Math.Clamp((int)Math.Round((interRight - _lastDrawRect.Left) / _lastDrawRect.Width * _lastImageWidth), 0, _lastImageWidth);
                int y2 = Math.Clamp((int)Math.Round((interBottom - _lastDrawRect.Top) / _lastDrawRect.Height * _lastImageHeight), 0, _lastImageHeight);

                if (x2 <= x1 || y2 <= y1) return false;

                imageRect = new SKRectI(x1, y1, x2, y2);
                return true;
            }
        }

        /// <summary>
        /// Advances the animation by one frame and returns the next frame's duration (ms).
        /// Decoding is done on a background thread to keep UI responsive.
        /// </summary>
        private int _isDecodingFrame = 0;

        public int AdvanceFrame()
        {
            if (Interlocked.CompareExchange(ref _isDecodingFrame, 1, 0) != 0)
                return CurrentFrameDuration > 0 ? CurrentFrameDuration : 100;

            int nextFrame;
            int duration;
            int generation;

            lock (_stateLock)
            {
                if (Codec == null || FrameCount <= 1 || Bitmap == null)
                {
                    Interlocked.Exchange(ref _isDecodingFrame, 0);
                    return CurrentFrameDuration > 0 ? CurrentFrameDuration : 100;
                }

                nextFrame = (CurrentFrame + 1) % FrameCount;
                var frameInfo = Codec.FrameInfo[nextFrame];
                duration = frameInfo.Duration > 0 ? frameInfo.Duration : 100;
                CurrentFrameDuration = duration;
                generation = _generation;
            }

            Task.Run(() =>
            {
                SKImage? oldImage = null;
                try
                {
                    lock (_stateLock)
                    {
                        if (_generation != generation || Codec == null || Bitmap == null) return;

                        CurrentFrame = nextFrame;
                        var imageInfo = new SKImageInfo(Codec.Info.Width, Codec.Info.Height, Codec.Info.ColorType, Codec.Info.AlphaType);

                        if (PriorFrame == -1 || CurrentFrame == 0)
                        {
                            Bitmap.Erase(SKColors.Transparent);
                            PriorFrame = -1;
                        }

                        var options = new SKCodecOptions
                        {
                            FrameIndex = CurrentFrame,
                            PriorFrame = PriorFrame
                        };

                        Codec.GetPixels(imageInfo, Bitmap.GetPixels(), options);

                        PriorFrame = CurrentFrame;
                        var newImage = SKImage.FromBitmap(Bitmap);
                        if (newImage != null)
                        {
                            oldImage = _displayImage;
                            _displayImage = newImage;
                            _lastImageBitmap = Bitmap;
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Error("PageRenderer", "AdvanceFrame decode failed", ex);
                }
                finally
                {
                    oldImage?.Dispose();
                    Interlocked.Exchange(ref _isDecodingFrame, 0);
                }
            });

            return duration;
        }

        /// <summary>
        /// Paints the bitmap onto the canvas.
        /// </summary>
        public void Paint(SKCanvas canvas, SKImageInfo info, int horizontalAlignment, int verticalAlignment = 1)
        {
            lock (_stateLock)
            {
                var expectedBitmap = EditedBitmap ?? Bitmap;
                if (expectedBitmap != null && (_displayImage == null || _lastImageBitmap != expectedBitmap))
                {
                    _displayImage?.Dispose();
                    _displayImage = SKImage.FromBitmap(expectedBitmap);
                    _lastImageBitmap = expectedBitmap;
                }
                var imgToDraw = _displayImage;

                if (imgToDraw != null)
                {
                    float scale;
                    if (StretchMode == 3) // UniformToFill
                        scale = Math.Max((float)info.Width / imgToDraw.Width, (float)info.Height / imgToDraw.Height);
                    else if (StretchMode == 2) // Uniform
                        scale = Math.Min((float)info.Width / imgToDraw.Width, (float)info.Height / imgToDraw.Height);
                    else // None (Original)
                        scale = 1.0f;

                    float x = 0;
                    float y = 0;

                    if (StretchMode == 3 && EnablePanAnimation)
                    {
                        float diffX = imgToDraw.Width * scale - info.Width;
                        float diffY = imgToDraw.Height * scale - info.Height;

                        bool canPanX = diffX > 0.5f;
                        bool canPanY = diffY > 0.5f;

                        if (canPanX || canPanY)
                        {
                            if (!_panInitialized)
                            {
                                _panStartX = (float)_panRand.NextDouble();
                                _panStartY = (float)_panRand.NextDouble();
                                _panEndX = (float)_panRand.NextDouble();
                                _panEndY = (float)_panRand.NextDouble();
                                _panStartTime = DateTime.Now;
                                _panDurationMs = (8000 + _panRand.NextDouble() * 7000) / PanAnimationSpeed;
                                _panInitialized = true;
                            }

                            double elapsed = (DateTime.Now - _panStartTime).TotalMilliseconds;
                            double t = elapsed / _panDurationMs;

                            if (t >= 1.0)
                            {
                                _panStartX = _panEndX;
                                _panStartY = _panEndY;
                                _panEndX = (float)_panRand.NextDouble();
                                _panEndY = (float)_panRand.NextDouble();
                                _panStartTime = DateTime.Now;
                                _panDurationMs = (8000 + _panRand.NextDouble() * 7000) / PanAnimationSpeed;
                                t = 0.0;
                            }

                            double easedT = t;

                            float curX = _panStartX + (float)(easedT * (_panEndX - _panStartX));
                            float curY = _panStartY + (float)(easedT * (_panEndY - _panStartY));

                            x = canPanX ? -diffX * curX : -diffX * 0.5f;
                            y = canPanY ? -diffY * curY : -diffY * 0.5f;
                        }
                        else
                        {
                            x = (info.Width - imgToDraw.Width * scale) / 2;
                            y = (info.Height - imgToDraw.Height * scale) / 2;
                        }
                    }
                    else
                    {
                        x = (info.Width - imgToDraw.Width * scale) / 2;
                        if (StretchMode != 3) // Not Cover
                        {
                            if (horizontalAlignment == 0) x = 0;
                            else if (horizontalAlignment == 2) x = info.Width - imgToDraw.Width * scale;
                        }

                        y = (info.Height - imgToDraw.Height * scale) / 2;
                        if (StretchMode != 3) // Not Cover
                        {
                            if (verticalAlignment == 0) y = 0;
                            else if (verticalAlignment == 2) y = info.Height - imgToDraw.Height * scale;
                        }
                    }

                    var destRect = new SKRect(x, y, x + imgToDraw.Width * scale, y + imgToDraw.Height * scale);
                    _lastDrawRect = destRect;
                    _lastCanvasWidth = info.Width;
                    _lastCanvasHeight = info.Height;
                    _lastImageWidth = imgToDraw.Width;
                    _lastImageHeight = imgToDraw.Height;

                    var sampling = (scale != 1.0f && UseHighQualityScaling)
                        ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)
                        : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);

                    using var paint = new SKPaint();
                    SKShader? effectShader = null;
                    if (EnableAnime4K)
                    {
                        effectShader = Anime4KEffect.CreateShader(imgToDraw, (float)Anime4KStrength);
                        if (effectShader != null)
                        {
                            paint.Shader = effectShader;
                        }
                    }

                    if (effectShader != null)
                    {
                        canvas.Save();
                        canvas.Translate(destRect.Left, destRect.Top);
                        canvas.Scale(scale);
                        canvas.DrawRect(new SKRect(0, 0, imgToDraw.Width, imgToDraw.Height), paint);
                        canvas.Restore();
                    }
                    else
                    {
                        canvas.DrawImage(imgToDraw, destRect, sampling, paint);
                    }
                    effectShader?.Dispose();
                }
            }
        }

        private SKBitmap? _editedBitmap;
        public SKBitmap? EditedBitmap
        {
            get => _editedBitmap;
            set
            {
                lock (_stateLock)
                {
                    _editedBitmap = value;
                    _displayImage?.Dispose();
                    _displayImage = value != null ? SKImage.FromBitmap(value) : (Bitmap != null ? SKImage.FromBitmap(Bitmap) : null);
                    _lastImageBitmap = value ?? Bitmap;
                }
            }
        }

        public void Reset()
        {
            lock (_stateLock)
            {
                Codec?.Dispose(); Codec = null;
                Data?.Dispose(); Data = null;
                Bitmap?.Dispose(); Bitmap = null;
                _displayImage?.Dispose(); _displayImage = null;
                _lastImageBitmap = null;
                _editedBitmap = null;
                CurrentFilePath = null;
                FrameCount = 0;
                CurrentFrame = -1;
                PriorFrame = -1;
                _panInitialized = false;
                _lastDrawRect = SKRect.Empty;
                _lastCanvasWidth = 0;
                _lastCanvasHeight = 0;
                _lastImageWidth = 0;
                _lastImageHeight = 0;
                _generation++;
            }
        }

        public void Dispose()
        {
            Reset();
        }
    }
}
