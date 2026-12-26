using quick_image_viewer.Common;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace quick_image_viewer.Managers
{
    public static class PdfManager
    {
        private const int MaxCachedDocuments = 8;
        private static readonly ConcurrentDictionary<string, PdfDocument> _documentCache = new(StringComparer.OrdinalIgnoreCase);

        public static async Task<int> GetPageCountAsync(string filePath)
        {
            try
            {
                var doc = await GetDocumentAsync(filePath);
                return (int)(doc?.PageCount ?? 0);
            }
            catch (Exception ex)
            {
                AppLog.Error("PdfManager", $"GetPageCountAsync failed for '{filePath}'", ex);
                return 0;
            }
        }

        public static async Task<PdfDocument?> GetDocumentAsync(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return null;
            if (_documentCache.TryGetValue(filePath, out var cached)) return cached;

            try
            {
                var file = await StorageFile.GetFileFromPathAsync(filePath);
                var doc = await PdfDocument.LoadFromFileAsync(file);
                if (_documentCache.Count >= MaxCachedDocuments)
                {
                    var firstKey = _documentCache.Keys.FirstOrDefault();
                    if (firstKey != null) _documentCache.TryRemove(firstKey, out _);
                }
                _documentCache.TryAdd(filePath, doc);
                return doc;
            }
            catch (Exception ex)
            {
                AppLog.Error("PdfManager", $"GetDocumentAsync failed for '{filePath}'", ex);
                return null;
            }
        }

        public static string CreateVirtualPath(string filePath, int pageIndex)
        {
            return $"{filePath}[page={pageIndex}]";
        }

        public static (string filePath, int pageIndex) SplitVirtualPath(string virtualPath)
        {
            if (string.IsNullOrEmpty(virtualPath)) return (string.Empty, 0);
            int start = virtualPath.LastIndexOf("[page=", StringComparison.Ordinal);
            if (start == -1) return (virtualPath, 0);

            string filePath = virtualPath.Substring(0, start);
            string pagePart = virtualPath.Substring(start + 6).TrimEnd(']');
            int.TryParse(pagePart, out int pageIndex);

            return (filePath, pageIndex);
        }

        public static bool IsPdfPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return true;
            if (IsVirtualPath(path))
            {
                var (actualPath, _) = SplitVirtualPath(path);
                return actualPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        public static bool IsVirtualPath(string? path)
        {
            return !string.IsNullOrEmpty(path) && path.Contains("[page=", StringComparison.Ordinal);
        }

        public static async Task<IRandomAccessStream?> RenderPageToStreamAsync(string filePath, int pageIndex)
        {
            if (pageIndex < 0) return null;

            InMemoryRandomAccessStream? stream = null;
            try
            {
                var doc = await GetDocumentAsync(filePath);
                if (doc == null || (uint)pageIndex >= doc.PageCount) return null;

                using var page = doc.GetPage((uint)pageIndex);
                stream = new InMemoryRandomAccessStream();

                var options = new PdfPageRenderOptions();
                await page.RenderToStreamAsync(stream, options);
                stream.Seek(0);
                return stream;
            }
            catch (Exception ex)
            {
                stream?.Dispose();
                AppLog.Error("PdfManager", $"RenderPageToStreamAsync failed for '{filePath}' page {pageIndex}", ex);
                return null;
            }
        }

        public static void ClearCache()
        {
            _documentCache.Clear();
        }
    }
}
