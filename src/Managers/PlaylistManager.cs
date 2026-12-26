using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Dispatching;
using quick_image_viewer.Common;
using quick_image_viewer.Helpers;
using quick_image_viewer.Interfaces;
using quick_image_viewer.Services;
using quick_image_viewer.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace quick_image_viewer.Managers
{
    internal class PlaylistManager : IPlaylistManager,
        IRecipient<NavigationMessage>,
        IRecipient<FolderNavigationMessage>,
        IRecipient<LoadDirectoryMessage>
    {
        private readonly IViewerStateService _state;
        private readonly ISettingsManager _settings;
        private readonly INotificationService _notification;
        private readonly IViewerCacheManager _cacheManager;
        private readonly DispatcherQueue _dispatcherQueue;
        private CancellationTokenSource? _loadCts;
        private CancellationTokenSource? _navigateCts;
        private FileSystemWatcher? _watcher;
        private readonly object _pendingFilesLock = new object();
        private readonly HashSet<string> _pendingAddedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource? _debounceCts;
        private string _watchedDirectory = string.Empty;
        private bool _watchedIncludeSubfolders;
        private HashSet<string>? _watchedExtensions;
        private bool _disposed;

        public PlaylistManager(IViewerStateService state, ISettingsManager settings, INotificationService notification, IViewerCacheManager cacheManager)
        {
            _state = state;
            _settings = settings;
            _notification = notification;
            _cacheManager = cacheManager;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            WeakReferenceMessenger.Default.Register<NavigationMessage>(this);
            WeakReferenceMessenger.Default.Register<FolderNavigationMessage>(this);
            WeakReferenceMessenger.Default.Register<LoadDirectoryMessage>(this);
        }

        public void Receive(NavigationMessage message) => Navigate(message.Offset, message.ForceSingleStep);
        public void Receive(FolderNavigationMessage message) => NavigateFolder(message.Offset);
        public void Receive(LoadDirectoryMessage message) => LoadDirectory(message.Path, message.InitialFile, message.IncludeSiblings, message.IncludeSubfolders, message.PreloadedPlaylist);

        public int GetEffectiveSplitCount()
        {
            int splitCount = _settings.MangaSplitCount;
            if (splitCount <= 1 || _state.Playlist.Count == 0) return 1;

            int currentIndex = _state.CurrentIndex;
            if (currentIndex < 0 || currentIndex >= _state.Playlist.Count) return 1;

            int remaining = _state.Playlist.Count - currentIndex;
            int effective = Math.Min(splitCount, remaining);

            if (ArchiveManager.IsArchive(_state.Playlist[currentIndex]) && !ArchiveManager.IsArchivePath(_state.Playlist[currentIndex]))
            {
                return 1;
            }

            for (int i = 1; i < effective; i++)
            {
                if (ArchiveManager.IsArchive(_state.Playlist[currentIndex + i]) && !ArchiveManager.IsArchivePath(_state.Playlist[currentIndex + i]))
                {
                    return i;
                }
            }
            return effective;
        }

        public void Navigate(int offset, bool forceSingleStep)
        {
            if (_state.Playlist.Count == 0 || _state.IsDisplayUpdating) return;

            int step = _settings.MangaSplitCount;
            int newIndex = _state.CurrentIndex;

            if (forceSingleStep || step <= 1)
            {
                newIndex = _state.CurrentIndex + offset;
            }
            else if (offset > 0)
            {
                for (int i = 0; i < offset; i++)
                {
                    newIndex += GetEffectiveSplitCountForIndex(newIndex);
                    if (newIndex >= _state.Playlist.Count) break;
                }
            }
            else
            {
                for (int i = 0; i < Math.Abs(offset); i++)
                {
                    if (newIndex <= 0) break;

                    int target = newIndex - 1;
                    if (ArchiveManager.IsArchive(_state.Playlist[target]) && !ArchiveManager.IsArchivePath(_state.Playlist[target]))
                    {
                        newIndex = target;
                    }
                    else
                    {
                        int moved = 0;
                        while (target > 0 && moved < step - 1)
                        {
                            if (ArchiveManager.IsArchive(_state.Playlist[target - 1]) && !ArchiveManager.IsArchivePath(_state.Playlist[target - 1]))
                                break;
                            target--;
                            moved++;
                        }
                        newIndex = target;
                    }
                }
            }

            if (newIndex < 0 || (offset < 0 && newIndex == _state.CurrentIndex && _state.CurrentIndex == 0))
            {
                int action = _settings.BoundaryAction;
                if (action == 1) { NavigateFolder(-1); return; }
                else if (action == 2)
                {
                    int lastStart = _state.Playlist.Count - 1;
                    int moved = 0;
                    while (lastStart > 0 && moved < step - 1)
                    {
                        if (ArchiveManager.IsArchive(_state.Playlist[lastStart]) && !ArchiveManager.IsArchivePath(_state.Playlist[lastStart])) break;
                        if (ArchiveManager.IsArchive(_state.Playlist[lastStart - 1]) && !ArchiveManager.IsArchivePath(_state.Playlist[lastStart - 1])) break;
                        lastStart--;
                        moved++;
                    }
                    newIndex = lastStart;
                    _notification.Show(_settings.GetString("Notification_LoopedEnd"));
                }
                else { newIndex = 0; }
            }
            else if (newIndex >= _state.Playlist.Count)
            {
                int action = _settings.BoundaryAction;
                if (action == 1) { NavigateFolder(1); return; }
                else if (action == 2)
                {
                    newIndex = 0;
                    _notification.Show(_settings.GetString("Notification_LoopedStart"));
                }
                else { newIndex = _state.CurrentIndex; }
            }

            if (newIndex < 0) newIndex = 0;
            if (newIndex >= _state.Playlist.Count) newIndex = Math.Max(0, _state.Playlist.Count - 1);

            if (newIndex != _state.CurrentIndex)
            {
                _state.CurrentIndex = newIndex;
                WeakReferenceMessenger.Default.Send(new RefreshDisplayMessage());
            }
        }

        private int GetEffectiveSplitCountForIndex(int index)
        {
            int splitCount = _settings.MangaSplitCount;
            if (splitCount <= 1 || index < 0 || index >= _state.Playlist.Count) return 1;

            int remaining = _state.Playlist.Count - index;
            int effective = Math.Min(splitCount, remaining);

            if (ArchiveManager.IsArchive(_state.Playlist[index]) && !ArchiveManager.IsArchivePath(_state.Playlist[index])) return 1;

            for (int i = 1; i < effective; i++)
            {
                if (ArchiveManager.IsArchive(_state.Playlist[index + i]) && !ArchiveManager.IsArchivePath(_state.Playlist[index + i])) return i;
            }
            return effective;
        }

        public void NavigateFolder(int offset)
        {
            if (_state.IsDisplayUpdating) return;
            string currentDir = _state.CurrentDirectory;
            if (string.IsNullOrEmpty(currentDir)) return;

            currentDir = currentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (currentDir.Length == 2 && currentDir[1] == ':') currentDir += Path.DirectorySeparatorChar;

            // Cancel previous navigation request to prevent race conditions
            _navigateCts?.Cancel();
            _navigateCts?.Dispose();
            _navigateCts = new CancellationTokenSource();
            var token = _navigateCts.Token;

            var (preloadedPath, preloadedPlaylist) = _cacheManager.GetPreloadedFolderData(currentDir, offset);

            // Only use preloaded data if it points to a DIFFERENT folder than the current one
            if (!string.IsNullOrEmpty(preloadedPath) &&
                !string.Equals(preloadedPath, currentDir, StringComparison.OrdinalIgnoreCase) &&
                preloadedPlaylist != null && preloadedPlaylist.Count > 0)
            {
                LoadDirectory(preloadedPath, string.Empty, false, false, preloadedPlaylist);
                return;
            }

            var allowedExtensions = _settings.EnabledExtensions;
            _state.IsSearchingFolder = true;

            _ = Task.Run(() =>
            {
                try
                {
                    string? targetDir = FileNavigator.FindNextImageFolder(currentDir, offset, allowedExtensions, token);

                    if (token.IsCancellationRequested) return;

                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested) return;

                        if (!string.IsNullOrEmpty(targetDir))
                        {
                            LoadDirectory(targetDir, string.Empty);
                        }
                        else
                        {
                            _state.IsSearchingFolder = false;
                            _notification.Show(_settings.GetString(offset > 0 ? "Notification_NoMoreFoldersEnd" : "Notification_NoMoreFoldersStart"));
                            WeakReferenceMessenger.Default.Send(new FocusRequestMessage());
                        }
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Error("PlaylistManager", "NavigateFolder failed", ex);
                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        _state.IsSearchingFolder = false;
                        WeakReferenceMessenger.Default.Send(new FocusRequestMessage());
                    });
                }
            });
        }

        public void LoadDirectory(string path, string initialFile = "", bool includeSiblings = false, bool includeSubfolders = false, List<string>? preloadedPlaylist = null)
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            var token = _loadCts.Token;

            StopDirectoryWatcher();
            _state.CurrentDirectory = path;
            _state.IsSearchingFolder = true;
            _state.Playlist.Clear();

            _ = Task.Run(() =>
            {
                try
                {
                    List<string> initialFiles = preloadedPlaylist ?? FolderDiscoveryService.GetInitialPlaylist(path, _settings.EnabledExtensions);

                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        UpdatePlaylist(initialFiles, initialFile, true);
                        OnInitialFilesLoaded(path, initialFile, includeSiblings, includeSubfolders, token);
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Error("PlaylistManager", "LoadDirectory failed", ex);
                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        _state.IsSearchingFolder = false;
                        WeakReferenceMessenger.Default.Send(new FocusRequestMessage());
                    });
                }
            });
        }

        private void OnInitialFilesLoaded(string path, string initialFile, bool includeSiblings, bool includeSubfolders, CancellationToken token)
        {
            if (token.IsCancellationRequested) return;

            if (_state.Playlist.Count > 0)
            {
                WeakReferenceMessenger.Default.Send(new PlaylistUpdatedMessage(false));

                if (!ArchiveManager.IsArchive(path, _settings.EnabledExtensions) && (includeSiblings || includeSubfolders))
                {
                    var initialSnapshot = new List<string>(_state.Playlist);
                    _ = Task.Run(() => DiscoverAdditionalFilesAsync(path, initialFile, includeSiblings, includeSubfolders, initialSnapshot, token));
                }
                else
                {
                    StartDirectoryWatcher(path, includeSubfolders);

                    // For fast preloaded loads, give a tiny buffer for UI signals to propagate before hiding overlay
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(200);
                        _dispatcherQueue.TryEnqueue(() =>
                        {
                            if (token.IsCancellationRequested) return;
                            _state.IsSearchingFolder = false;
                            WeakReferenceMessenger.Default.Send(new FocusRequestMessage());
                        });
                    });
                }
            }
            else if (includeSiblings || includeSubfolders)
            {
                var initialSnapshot = new List<string>(_state.Playlist);
                _ = Task.Run(() => DiscoverAdditionalFilesAsync(path, initialFile, includeSiblings, includeSubfolders, initialSnapshot, token));
            }
            else
            {
                StartDirectoryWatcher(path, includeSubfolders);
                _state.IsSearchingFolder = false;
                WeakReferenceMessenger.Default.Send(new FocusRequestMessage());
            }
        }

        private void UpdatePlaylist(List<string> files, string targetPath, bool alreadySorted)
        {
            string currentPath = !string.IsNullOrEmpty(targetPath) ? targetPath : _state.CurrentImagePath;
            List<string> sortedFiles = alreadySorted ? files : files.Distinct().OrderBy(f => f, new NaturalStringComparer()).ToList();

            _state.Playlist = new ObservableCollection<string>(sortedFiles);

            if (_state.Playlist.Count > 0)
            {
                int idx = _state.Playlist.IndexOf(currentPath);
                _state.CurrentIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                _state.CurrentIndex = -1;
            }
        }

        private async Task DiscoverAdditionalFilesAsync(string path, string initialFile, bool includeSiblings, bool includeSubfolders, List<string> initialSnapshot, CancellationToken token)
        {
            List<string> accumulatedFiles = initialSnapshot;
            var comparer = new NaturalStringComparer();
            var lastUpdate = DateTime.Now;

            try
            {
                await FolderDiscoveryService.DiscoverFilesAsync(path, includeSiblings, includeSubfolders, (newFiles) =>
                {
                    accumulatedFiles.AddRange(newFiles);
                    var sorted = accumulatedFiles.Distinct().OrderBy(f => f, comparer).ToList();
                    accumulatedFiles = sorted;

                    if ((DateTime.Now - lastUpdate).TotalMilliseconds > 1000)
                    {
                        lastUpdate = DateTime.Now;
                        _dispatcherQueue.TryEnqueue(() =>
                        {
                            if (token.IsCancellationRequested) return;

                            string currentPath = _state.CurrentImagePath;
                            UpdatePlaylist(sorted, currentPath, true);
                            WeakReferenceMessenger.Default.Send(new PlaylistUpdatedMessage(false));
                        });
                    }
                }, token, _settings.EnabledExtensions);
            }
            catch (Exception ex)
            {
                AppLog.Error("PlaylistManager", "DiscoverAdditionalFilesAsync failed", ex);
            }
            finally
            {
                _dispatcherQueue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested) return;

                    UpdatePlaylist(accumulatedFiles, _state.CurrentImagePath, true);
                    WeakReferenceMessenger.Default.Send(new PlaylistUpdatedMessage(false));

                    StartDirectoryWatcher(path, includeSubfolders);
                    _state.IsSearchingFolder = false;
                    WeakReferenceMessenger.Default.Send(new FocusRequestMessage());
                });
            }
        }

        public void RemoveFromPlaylist(string path)
        {
            int index = _state.Playlist.IndexOf(path);
            if (index != -1)
            {
                bool wasCurrent = index == _state.CurrentIndex || string.Equals(path, _state.CurrentImagePath, StringComparison.OrdinalIgnoreCase);

                _state.Playlist.RemoveAt(index);

                if (_state.Playlist.Count == 0)
                {
                    _state.CurrentIndex = -1;
                    WeakReferenceMessenger.Default.Send(new PlaylistUpdatedMessage(false));
                    if (wasCurrent && _settings.BoundaryAction == 1)
                    {
                        NavigateFolder(1);
                    }
                    return;
                }

                if (_state.CurrentIndex > index)
                {
                    _state.CurrentIndex--;
                }
                if (_state.CurrentIndex >= _state.Playlist.Count)
                {
                    _state.CurrentIndex = _state.Playlist.Count - 1;
                }

                WeakReferenceMessenger.Default.Send(new PlaylistUpdatedMessage(false));
            }
        }

        public void ReplaceInPlaylist(string oldPath, string newPath)
        {
            int index = _state.Playlist.IndexOf(oldPath);
            if (index != -1)
            {
                _state.Playlist[index] = newPath;
                WeakReferenceMessenger.Default.Send(new PlaylistUpdatedMessage(false));
            }
        }

        private void StartDirectoryWatcher(string path, bool includeSubfolders)
        {
            if (_disposed) return;

            StopDirectoryWatcher();

            var extensionsSnapshot = _settings.EnabledExtensions != null
                ? new HashSet<string>(_settings.EnabledExtensions, StringComparer.OrdinalIgnoreCase)
                : null;

            if (string.IsNullOrEmpty(path) ||
                ArchiveManager.IsArchive(path, extensionsSnapshot) ||
                PdfManager.IsPdfPath(path) ||
                !Directory.Exists(path))
            {
                return;
            }

            try
            {
                _watchedDirectory = path;
                _watchedIncludeSubfolders = includeSubfolders;
                _watchedExtensions = extensionsSnapshot;

                var watcher = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = includeSubfolders,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };
                watcher.Created += OnWatcherCreated;
                watcher.Renamed += OnWatcherRenamed;
                watcher.Error += OnWatcherError;

                _watcher = watcher;
            }
            catch (Exception ex)
            {
                AppLog.Warn("PlaylistManager", $"Failed to start directory watcher for '{path}'", ex);
                StopDirectoryWatcher();
            }
        }

        private void StopDirectoryWatcher()
        {
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnWatcherCreated;
                _watcher.Renamed -= OnWatcherRenamed;
                _watcher.Error -= OnWatcherError;
                _watcher.Dispose();
                _watcher = null;
            }

            lock (_pendingFilesLock)
            {
                _debounceCts?.Cancel();
                _debounceCts?.Dispose();
                _debounceCts = null;
                _pendingAddedFiles.Clear();
            }

            _watchedDirectory = string.Empty;
            _watchedIncludeSubfolders = false;
            _watchedExtensions = null;
        }

        private void OnWatcherCreated(object sender, FileSystemEventArgs e)
        {
            EnqueueAddedFile(e.FullPath);
        }

        private void OnWatcherRenamed(object sender, RenamedEventArgs e)
        {
            EnqueueAddedFile(e.FullPath);
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            AppLog.Warn("PlaylistManager", "Directory watcher error occurred", e.GetException());

            string watchedDir = _watchedDirectory;
            bool includeSubfolders = _watchedIncludeSubfolders;

            _dispatcherQueue.TryEnqueue(() =>
            {
                if (_disposed) return;
                if (!string.IsNullOrEmpty(watchedDir) &&
                    string.Equals(_state.CurrentDirectory, watchedDir, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(watchedDir))
                {
                    StartDirectoryWatcher(watchedDir, includeSubfolders);
                }
                else
                {
                    StopDirectoryWatcher();
                }
            });
        }

        private void EnqueueAddedFile(string fullPath)
        {
            if (_disposed || string.IsNullOrEmpty(fullPath)) return;

            string ext = Path.GetExtension(fullPath);
            if (!FolderDiscoveryService.IsSupportedExtension(ext, _watchedExtensions)) return;

            CancellationToken debounceToken;
            lock (_pendingFilesLock)
            {
                if (_disposed) return;

                _pendingAddedFiles.Add(fullPath);
                _debounceCts?.Cancel();
                _debounceCts?.Dispose();
                _debounceCts = new CancellationTokenSource();
                debounceToken = _debounceCts.Token;
            }

            _ = DebounceAndProcessPendingFilesAsync(debounceToken);
        }

        private async Task DebounceAndProcessPendingFilesAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(350, token);
                await ProcessPendingFilesAsync(token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Error("PlaylistManager", "DebounceAndProcessPendingFilesAsync failed", ex);
            }
        }

        private async Task ProcessPendingFilesAsync(CancellationToken token)
        {
            List<string> candidates;
            string watchedDir;
            HashSet<string>? allowedExtensions;

            lock (_pendingFilesLock)
            {
                if (token.IsCancellationRequested || _pendingAddedFiles.Count == 0) return;
                candidates = _pendingAddedFiles.ToList();
                _pendingAddedFiles.Clear();
                watchedDir = _watchedDirectory;
                allowedExtensions = _watchedExtensions;
            }

            var resolvedPaths = new List<string>();
            foreach (var filePath in candidates)
            {
                if (token.IsCancellationRequested) return;

                try
                {
                    if (!File.Exists(filePath)) continue;
                    if (!FolderDiscoveryService.IsSupportedExtension(Path.GetExtension(filePath), allowedExtensions)) continue;

                    if (filePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        int count = await PdfManager.GetPageCountAsync(filePath);
                        for (int i = 0; i < count; i++)
                        {
                            resolvedPaths.Add(PdfManager.CreateVirtualPath(filePath, i));
                        }
                    }
                    else
                    {
                        resolvedPaths.Add(filePath);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("PlaylistManager", $"Failed to process added file '{filePath}'", ex);
                }
            }

            if (resolvedPaths.Count == 0 || token.IsCancellationRequested) return;

            _dispatcherQueue.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested || _disposed) return;
                if (string.IsNullOrEmpty(watchedDir) ||
                    !string.Equals(_state.CurrentDirectory, watchedDir, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var existing = new HashSet<string>(_state.Playlist, StringComparer.OrdinalIgnoreCase);
                var newItems = resolvedPaths.Where(p => existing.Add(p)).ToList();
                if (newItems.Count == 0) return;

                bool wasEmpty = _state.Playlist.Count == 0;
                var merged = _state.Playlist.Concat(newItems)
                    .OrderBy(f => f, new NaturalStringComparer())
                    .ToList();

                UpdatePlaylist(merged, _state.CurrentImagePath, true);
                WeakReferenceMessenger.Default.Send(new PlaylistUpdatedMessage(false));

                if (!_state.IsGridMode && !wasEmpty && _state.CurrentIndex >= 0)
                {
                    _ = _cacheManager.PreloadAroundAsync(_state.CurrentIndex, _state.Playlist.ToList(), _settings.MangaSplitCount);
                }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            StopDirectoryWatcher();
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;
            _navigateCts?.Cancel();
            _navigateCts?.Dispose();
            _navigateCts = null;

            WeakReferenceMessenger.Default.UnregisterAll(this);
        }
    }
}
