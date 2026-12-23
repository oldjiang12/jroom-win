using System.Collections.ObjectModel; using System.ComponentModel; using System.IO; using System.Net.Http; using System.Runtime.InteropServices; using System.Windows; using System.Windows.Automation; using System.Windows.Controls;
using System.Windows.Controls.Primitives; using System.Windows.Data; using System.Windows.Documents; using System.Windows.Input; using System.Windows.Interop; using System.Windows.Media; using System.Windows.Media.Imaging;
using System.Windows.Threading; using KaraokeRoom.PlayerWin.Core; using KaraokeRoom.PlayerWin.Mic; using KaraokeRoom.PlayerWin.Models; using KaraokeRoom.PlayerWin.Playback; using KaraokeRoom.PlayerWin.Services;
namespace KaraokeRoom.PlayerWin;
public enum SourceMode { Nas, Local }
public partial class MainWindow : Window { private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".ape" };
  private readonly KaraokeEngine _engine; private readonly PreviewPlayer _preview; private readonly MicEngine _mic = new(); private readonly SystemMedia _smtc; private readonly AppSettings _settings = AppSettings.Current;
  private readonly List<SongEntry> _allSongs = []; private SongSearchIndex<SongEntry> _index = new([]); private SongEntry[] _matchedSongs = []; private readonly ObservableCollection<QueueRow> _queueRows = [];
  private readonly List<QueueItem> _queue = []; private readonly PlaybackOrder _playbackOrder = new(); private readonly HashSet<string> _cloudSeen = new(StringComparer.Ordinal);
  private readonly HashSet<string> _homeSongKeys = new(StringComparer.Ordinal); private readonly ObservableCollection<ArtistItem> _artistItems = []; private readonly ObservableCollection<AlbumItem> _albumItems = [];
  private readonly ObservableCollection<EntitySongRow> _artistSongs = []; private readonly ObservableCollection<EntitySongRow> _albumTracks = []; private readonly List<SongEntry> _browseEntries = [];
  private readonly List<LinearGradientBrush> _wordBrushes = []; private readonly List<int> _wordPermille = []; private readonly SemaphoreSlim _personalSyncGate = new(1, 1); private readonly CancellationTokenSource _closingCts = new();
  private readonly DispatcherTimer _uiClock = new() { Interval = TimeSpan.FromMilliseconds(80) }; private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(280) };
  private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) }; private readonly DispatcherTimer _sleepTick = new() { Interval = TimeSpan.FromSeconds(1) }; private NasClient? _nas;
  private PersonalLibrary? _personal; private PersonalSyncState? _personalSync; private DispatcherTimer? _personalRetryTimer; private CancellationTokenSource? _personalPushCts, _sleepFadeCts; private DesktopLyricsWindow? _deskLyrics;
  private WindowAppearance.Placement? _beforeFullscreen; private IInputElement? _overlayFocus; private ICollectionView? _artistsView; private LrcDocument? _lyrics, _lastUiDoc; private LrcLine? _renderedLyric;
  private SongEntry? _highlightedSong, _highlightedBrowseSong; private CloudHit? _previewHit; private SourceMode _bootingMode; private DateTime _lastSmtcTick; private DateTime? _sleepAt;
  private string _collection = "home", _capabilityFilter = "all", _repeatMode = "off", _browseView = "artistList"; private string? _resumeIdentity; private Guid? _playlistId;
  private long _resumePosMs, _lastUiPosMs = -1, _lastUiDurMs = -1, _lastPosSec = -1, _lastDurSec = -1;
  private int _currentIndex = -1, _lyricsAdjustMs, _playRequest, _lyricsRequest, _libraryRequest, _cloudRequest, _previewRequest, _browseRequest, _smtcMetaRequest;
  private int _cloudOnlinePage = 1, _cloudOwnedPage = 1, _skipChain, _historyRecordedRequest = -1, _lastUiLyricIdx = int.MinValue;
  private bool _uiReady, _lyricsSelecting, _scrubbing, _stageMode, _preparingSong, _cloudTabMode, _previewInPlayer, _nasSearchBroken;
  private bool _shuffle, _singView, _musicMuted, _sleepAfterCurrent, _sessionRestoreAttempted, _browseArtistsLoaded, _browseAlbumsLoaded, _lastUiActive = true; public MainWindow() { InitializeComponent();
    TxtBrandVersion.Text = $"JRoom v{UpdateCheck.CurrentVersion}"; MediaCache.BindContext(null, Dispatcher); _engine = new KaraokeEngine(); _preview = new PreviewPlayer(_engine.LibVlc); _smtc = new SystemMedia(Dispatcher);
    VideoView.MediaPlayer = _engine.MvPlayer; VideoView.Loaded += (_, _) => UpdateStageVisibility(); VideoView.IsVisibleChanged += (_, _) => UpdateStageVisibility(); VideoView.Unloaded += (_, _) => _engine.SetVideoActive(false); _engine.SongEnded += OnSongEnded; _engine.PlayingChanged += UpdatePlayState; _engine.PlaybackStarted += OnPlaybackStarted; _engine.TrackSwitched += _ => UpdateTrackButtons();
    _engine.ErrorOccurred += msg => { ShowToast(msg); Logger.Error("引擎: " + msg); }; _engine.Buffering += pct => { TxtBuffering.Text = pct >= 1 ? "" : $"缓冲 {pct:P0}";
      TxtBuffering.Visibility = pct is >= 1.0 or < 0.0 ? Visibility.Collapsed : Visibility.Visible; }; _preview.Failed += ShowToast; _preview.Started += () => { CancelSleepFade(); ApplyMusicVolume(); EnterPreviewPlayer(); };
    _preview.StateChanged += () => Dispatcher.BeginInvoke(UpdatePlayState); _preview.Stopped += () => Dispatcher.BeginInvoke(() => { if (!_preview.Active) { CancelAfterCurrentSleep(); LeavePreviewPlayer(); } });
    LbQueue.ItemsSource = _queueRows; _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); ApplyFilter(); _ = CloudSearchAsync("", notify: false); }; _toastTimer.Tick += (_, _) => { _toastTimer.Stop();
      ToastBorder.Visibility = Visibility.Collapsed; }; _uiClock.Tick += (_, _) => OnUiClock(); _uiClock.Start(); _sleepTick.Tick += OnSleepTick; SourceInitialized += (_, _) => { try {
        _smtc.Attach(new WindowInteropHelper(this).Handle, () => BtnPlayPause_Click(this, new RoutedEventArgs()), Next, Prev, () => { _preview.Stop(); _engine.Stop(); ClearNowPlaying(); RebuildQueueRows(); }); }
      catch (Exception ex) { Logger.Warn("SMTC 挂接异常: " + ex.Message); } }; AllowDrop = true; DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true;
    }; Drop += Window_Drop; _shuffle = _settings.ShuffleEnabled; _repeatMode = _settings.RepeatMode is "all" or "one" ? _settings.RepeatMode : "off"; SldMusicVolume.Value = _settings.MusicVolume; SldMicVolume.Value = _settings.MicVolume;
    SldEcho.Value = _settings.EchoAmount; try { _personal = PersonalLibrary.Load(); InitializePersonalSync(); } catch (Exception ex) { Logger.Warn("个人曲库读取失败: " + ex.Message); ShowToast("收藏与歌单无法读取，已保留原文件。"); } _uiReady = true;
    RefreshPlaylistNav(); UpdatePlaybackModePresentation(); InitializeAudioExperience(); ApplyMusicVolume(); ApplyResponsiveLayout(); ApplyFilter(); UpdatePlaybackControls(); Loaded += async (_, _) => { await BootAsync();
      if (App.Args.Contains("--verify")) await RunFunctionalVerificationAsync(); else if (App.Args.Contains("--autotest")) _ = RunAutoTestAsync(); }; }
  private bool HasNasConfig => AppSettings.NormalizeUrl(_settings.ServerUrl).Length > 0 || AppSettings.NormalizeExternalUrl(_settings.ExternalUrl).Length > 0;
  private NasClient CreateNasClient() => new(AppSettings.NormalizeUrl(_settings.ServerUrl), AppSettings.NormalizeExternalUrl(_settings.ExternalUrl), _settings.AuthUsername, _settings.AuthPassword);
  private async Task<bool> ConnectAndLoadNasAsync(bool silent) {
    if (_nas == null) return false;
    TxtLibraryMessage.Text = "正在连接你的音乐曲库…"; TxtLibraryMessage.Visibility = Visibility.Visible; TxtSourceStatus.Text = "连接中…";
    var (ok, err) = await TryConnectNasAsync(silent);
    if (!ok) {
      if (!silent) { TxtLibraryMessage.Text = "连接未成功：" + err; TxtLibraryMessage.Visibility = Visibility.Visible; SetSourceStatus("连接失败", "0 首"); }
      return false;
    }
    await LoadLibraryAsync(SourceMode.Nas); return true;
  }
  private async Task BootAsync() { var hasNas = HasNasConfig; if (hasNas) _nas = CreateNasClient();
    if (hasNas && (_settings.PreferNas || !Directory.Exists(_settings.LocalRoot)) && await ConnectAndLoadNasAsync(silent: true)) return;
    if (_settings.LocalRoot is { Length: > 0 } && Directory.Exists(_settings.LocalRoot)) { await LoadLibraryAsync(SourceMode.Local); if (hasNas) ShowToast("NAS 连不上，先用本地曲库"); } else { TxtLibraryMessage.Visibility = Visibility.Collapsed; SetSourceStatus("线上直连模式", "搜索即试听");
      ShowToast("不上 NAS 也能听：搜歌名即可试听线上音乐"); } }
  private async Task<(bool Ok, string Error)> TryConnectNasAsync(bool silent) { if (_nas == null) return (false, "未配置地址"); try { var info = await _nas.ConnectAsync(_closingCts.Token, bindMediaAuth: true); _nasSearchBroken = false;
      if (!ConfirmLibraryBinding(info.LibraryId, silent)) return (false, "已取消改绑曲库"); if (!silent) ShowToast($"已连接（{(_nas.RouteIsExternal ? "外网" : "内网")}）：{info.SongCount} 首"); return (true, ""); } catch (Exception ex) {
      Logger.Warn("NAS 连接失败: " + ex.Message); if (!silent) ShowToast("连接失败：" + ex.Message); return (false, ex.Message); } }
  private bool ConfirmLibraryBinding(string libraryId, bool silent) { var bound = _settings.LibraryId; if (bound == libraryId) return true; if (bound.Length == 0 || silent) { if (bound.Length > 0) ShowToast($"注意：NAS 曲库已更换（{libraryId}）");
      _settings.LibraryId = libraryId; _settings.Save(); return true; } if (MessageBox.Show(this, $"NAS 返回的曲库和这台电脑绑定的不一致。\n\n绑定：{bound}\n当前：{libraryId}\n\n要改绑到当前曲库吗？",
    "曲库校验", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return false; _settings.LibraryId = libraryId; _settings.Save(); return true; }
  private async Task LoadLibraryAsync(SourceMode mode) { var req = ++_libraryRequest; var nas = _nas; _bootingMode = mode; _browseArtistsLoaded = _browseAlbumsLoaded = false;
    TxtLibraryMessage.Text = mode == SourceMode.Nas ? "正在连接你的音乐曲库…" : "正在扫描本地音乐…"; TxtLibraryMessage.Visibility = Visibility.Visible; TxtSourceStatus.Text = mode == SourceMode.Nas ? "读取中…" : "扫描中…"; try {
      if (mode == SourceMode.Nas) { if (nas == null) { ShowToast("请先在设置中连接 NAS"); return; } var songs = await nas.LoadLibraryAsync(_closingCts.Token); if (req != _libraryRequest || _closingCts.IsCancellationRequested) return;
        _allSongs.Clear(); _allSongs.AddRange(songs); RbNas.IsChecked = true; SetSourceStatus(nas.RouteIsExternal ? $"外网 {nas.Base}" : nas.Base, $"{songs.Count} 首 · NAS"); } else { if (_settings.LocalRoot == null) return;
        var (songs, diags) = await Task.Run(() => LocalLibrary.Scan(_settings.LocalRoot), _closingCts.Token); if (req != _libraryRequest || _closingCts.IsCancellationRequested) return; _allSongs.Clear(); _allSongs.AddRange(songs);
        RbLocal.IsChecked = true; SetSourceStatus(_settings.LocalRoot, $"{songs.Count} 首 · 本地" + (diags.Count > 0 ? $"（{diags.Count} 条跳过）" : "")); if (diags.Count > 0) Logger.Info("本地扫描诊断: " + string.Join("; ", diags.Take(8))); }
      SyncAllFavoritesFromPersonal(); _index = new SongSearchIndex<SongEntry>(_allSongs); MediaCache.BindContext(_nas, Dispatcher); TxtLibraryMessage.Visibility = Visibility.Collapsed; RefreshHistorySections(); ApplyFilter();
      TryRestoreSession(); SyncCurrentSongHighlight(); UpdatePlaybackControls(); if (mode == SourceMode.Nas && nas != null) { _ = PullPersonalFromCloudAsync(nas); _ = LoadDouyinHotAsync(nas); } } catch (Exception ex) {
      if (req != _libraryRequest || _closingCts.IsCancellationRequested) return; TxtLibraryMessage.Text = "曲库连接失败。请检查 NAS 地址与网络，或在设置中选择本地文件夹。"; TxtLibraryMessage.Visibility = Visibility.Visible; Logger.Error("曲库加载失败: " + ex);
      ShowToast("曲库加载失败：" + ex.Message); SetSourceStatus("加载失败", "0 首"); } }
  private void SetSourceStatus(string main, string count) { TxtSourceStatus.Text = main; TxtCounts.Text = count; } private string CurrentSort => (CmbSongSort?.SelectedItem as ComboBoxItem)?.Tag as string ?? "default";
  private void ApplyFilter() { if (!_uiReady) return; var q = TxtSearch.Text.Trim(); TxtSearchHint.Visibility = TxtSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    if (_collection == "home" && q.Length == 0 && !_cloudTabMode) { var recentMap = PlayHistory.Recent(12).Select((e, i) => (e.Identity, i)).ToDictionary(x => x.Identity, x => x.i, StringComparer.Ordinal);
      var home = _allSongs.Where(MatchesCapability) .OrderByDescending(s => s.IsFavorite) .ThenBy(s => recentMap.GetValueOrDefault(s.Identity, int.MaxValue)) .ThenByDescending(s => s.CoverUrl != null || s.CoverPath != null)
      .ThenBy(s => s.LowerDisplay, StringComparer.Ordinal) .Take(12).ToArray(); _homeSongKeys.Clear(); foreach (var s in home) _homeSongKeys.Add(s.Identity); FeaturedSongs.ItemsSource = home.Take(4).ToArray(); }
    IReadOnlySet<string>? subset = null; IReadOnlyList<string>? customOrder = null; if (_collection == "home" && q.Length == 0 && !_cloudTabMode) { subset = _homeSongKeys; }
    else if (_collection == "favorites") { subset = _personal?.FavoriteKeys.ToHashSet(StringComparer.Ordinal) ?? []; } else if (_collection == "playlist") { var pl = _personal?.Playlists.FirstOrDefault(p => p.Id == _playlistId);
      subset = pl?.SongKeySet ?? new HashSet<string>(); customOrder = pl?.SongKeys; } _matchedSongs = _index.Query(q, _capabilityFilter, CurrentSort, subset, customOrder); LbSongs.ItemsSource = _matchedSongs; UpdateLibraryPresentation();
  } private bool MatchesCapability(SongEntry s) => _capabilityFilter switch { "singable" => s.Singable, "mv" => s.HasMv, _ => true };
  private bool MatchesCollection(SongEntry s) { if (!s.MatchesQuery(TxtSearch.Text) || !MatchesCapability(s)) return false;
    if (_collection == "home" && TxtSearch.Text.Trim().Length == 0 && !_cloudTabMode) return _homeSongKeys.Contains(s.Identity); if (_collection == "favorites") return s.IsFavorite;
    if (_collection == "playlist") return _personal?.Playlists.FirstOrDefault(p => p.Id == _playlistId)?.Contains(s.Identity) == true; return true; }
  private void Enqueue(SongEntry song) { if (_queue.Any(q => q.Song.Identity == song.Identity)) { ShowToast("这首歌已经在已点队列里了"); return; } _queue.Add(new QueueItem { Song = song }); RebuildQueueRows(); ShowToast($"已点：{song.Display}");
    if (_currentIndex < 0) PlayAt(_queue.Count - 1); } private void EnqueueAndJump(SongEntry song) { var idx = _queue.FindIndex(q => q.Song.Identity == song.Identity); if (idx < 0) { _queue.Add(new QueueItem { Song = song });
      idx = _queue.Count - 1; } PlayAt(idx); }
  private void PlayAt(int index) { if ((uint)index >= (uint)_queue.Count) return; CancelSleepFade(); CancelAfterCurrentSleep(); var req = ++_playRequest; ++_previewRequest; ++_lyricsRequest; _currentIndex = index;
    _lyrics = _lastUiDoc = null; _lastUiLyricIdx = int.MinValue; PageLyrics.Items.Clear(); TxtLyricsStatus.Text = "正在准备歌曲与歌词…"; var song = _queue[index].Song;
    _playbackOrder.Configure(_queue.Select(q => q.Song.Identity), _shuffle, _repeatMode); _playbackOrder.Select(song.Identity); _preview.Stop(); _previewInPlayer = false; _previewHit = null; BtnIngestNow.Visibility = Visibility.Collapsed;
    RebuildQueueRows(); if (song.Source == SongSource.Nas && _nas != null && !song.AssetsVerified) { _preparingSong = true; _ = PlayAfterDetailAsync(song, req, _nas); } else { _preparingSong = false; StartSong(song); } }
  private async Task PlayAfterDetailAsync(SongEntry song, int req, NasClient nas) { await nas.ApplyDetailAsync(song, _closingCts.Token); if (req != _playRequest || _closingCts.IsCancellationRequested) return; _preparingSong = false;
    if (!song.HasAccompaniment && !song.HasOriginal) { ShowToast("这首歌缺音频资产，跳过"); if (++_skipChain >= _queue.Count) { _engine.Stop(); ShowToast("队列中没有可播放的音频，请检查曲库"); return; } Next(); return; } _skipChain = 0;
    if (!song.HasAccompaniment && song.HasOriginal) ShowToast("这首暂时只有原唱，伴奏就绪后即可演唱"); StartSong(song); }
  private void StartSong(SongEntry song) { _engine.Play(song); _lyricsAdjustMs = 0; _ = LoadLyricsAsync(song); UpdateNowPlaying(song); UpdateTrackButtons(); RebuildQueueRows(); UpdateStageVisibility();
    if (_resumePosMs > 0 && _resumeIdentity == song.Identity) { var target = _resumePosMs; _resumeIdentity = null; _resumePosMs = 0; _ = ResumeSeekAsync(target, _playRequest, song); } }
  private async Task ResumeSeekAsync(long ms, int req, SongEntry song) { for (var i = 0; i < 30 && !_closingCts.IsCancellationRequested; i++) { try { await Task.Delay(300, _closingCts.Token); } catch (OperationCanceledException) { return;
      } if (req != _playRequest || !ReferenceEquals(_engine.Current, song) || _preview.Active) return; if (!_engine.IsPlaying || _engine.DurationMs <= 0) continue; _engine.Seek(ms); Logger.Info($"断点续播：seek 到 {ms}ms"); return; } }
  private void OnPlaybackStarted(SongEntry song) { if (_preparingSong || _preview.Active || _historyRecordedRequest == _playRequest ||
    !ReferenceEquals(_engine.Current, song) || (uint)_currentIndex >= (uint)_queue.Count || _queue[_currentIndex].Song.Identity != song.Identity) return; _historyRecordedRequest = _playRequest; _playbackOrder.MarkPlayed(song.Identity);
    PlayHistory.Record(song.Identity, song.Display); RefreshHistorySections(); }
  private void TryRestoreSession() { if (_sessionRestoreAttempted) return; _sessionRestoreAttempted = true;
    if (_queue.Count > 0 || _currentIndex >= 0 || _engine.Current != null || _preview.Active || _settings.LastQueue is not { Count: > 0 }) return;
    var plan = SessionRestorePlan.Create(_settings.LastQueue, _settings.LastIndex, _settings.LastPosMs, _allSongs.Select(s => s.Identity));
    foreach (var id in plan.Queue) if (_index.Find(id) is { } s) _queue.Add(new QueueItem { Song = s }); if (_queue.Count == 0) return; _resumeIdentity = plan.ResumeIdentity; _resumePosMs = plan.PositionMs; _currentIndex = -1;
    RebuildQueueRows(); ShowToast($"已恢复上次队列 {_queue.Count} 首 · 点播放键从上次那首继续"); } private int ResumeStartIndex() => _resumeIdentity != null && _queue.FindIndex(q => q.Song.Identity == _resumeIdentity) is >= 0 and var i ? i : 0;
  private void RefreshHistorySections() { if (!_uiReady || _allSongs.Count == 0) return; var recent = PlayHistory.Recent(3).Select(e => _index.Find(e.Identity)).OfType<SongEntry>().ToList();
    var recentIds = recent.Select(s => s.Identity).ToHashSet(StringComparer.Ordinal); var frequent = PlayHistory.Frequent(12).Select(e => _index.Find(e.Identity)).OfType<SongEntry>()
    .Where(s => !recentIds.Contains(s.Identity)).Take(3).ToList(); RecentSongs.ItemsSource = recent; FrequentSongs.ItemsSource = frequent; UpdateLibraryPresentation(); }
  private async Task<string?> ReadSongLyricsAsync(SongEntry? s) => s?.Lyrics == null ? null : s.Source == SongSource.Local ? await File.ReadAllTextAsync(s.Lyrics, _closingCts.Token) : _nas != null ? await _nas.FetchLyricsLrcAsync(s.Key, _closingCts.Token) : null;
  private async Task LoadLyricsAsync(SongEntry song) { var req = ++_lyricsRequest; _lyrics = _lastUiDoc = null; PageLyrics.Items.Clear(); try { var raw = await ReadSongLyricsAsync(song);
      if (req == _lyricsRequest && !_closingCts.IsCancellationRequested) ApplyLyrics(raw); } catch (Exception ex) { if (req != _lyricsRequest || _closingCts.IsCancellationRequested) return; Logger.Warn("歌词加载失败: " + ex.Message);
      PageLyrics.Items.Add("歌词暂时未能加载"); TxtLyricsStatus.Text = "歌词暂时未能加载，歌曲继续播放"; } }
  private async Task LoadPreviewLyricsAsync(CloudHit hit) { var req = ++_lyricsRequest; _lyrics = _lastUiDoc = null; PageLyrics.Items.Clear(); TxtLyricsStatus.Text = "正在加载试听歌词…"; try { string? raw = null; if (hit.InLibrary) {
        raw = await ReadSongLyricsAsync(_allSongs.FirstOrDefault(x => x.Artist == hit.Artist && x.Title == hit.Title)); } else if (_nas is { } nas && !_nasSearchBroken) {
        raw = await nas.FetchPreviewLyricsAsync(hit.Platform, hit.Id, hit.Artist, hit.Title, _closingCts.Token); } raw ??= await CloudMusic.FetchLyricsAsync(hit.Platform, hit.Id, hit.Artist, hit.Title, _closingCts.Token);
      if (req != _lyricsRequest || _closingCts.IsCancellationRequested || _previewHit != hit) return; ApplyLyrics(raw); } catch (Exception ex) { if (req != _lyricsRequest || _closingCts.IsCancellationRequested) return;
      Logger.Warn("试听歌词加载失败: " + ex.Message); PageLyrics.Items.Add("歌词暂时未能加载"); TxtLyricsStatus.Text = "歌词加载失败，试听继续"; } }
  private void ApplyLyrics(string? raw) { var doc = LrcDocument.Parse(raw); _lastUiDoc = null; _lastUiLyricIdx = int.MinValue; if (!doc.IsEmpty) { _lyrics = doc; foreach (var l in doc.Lines) PageLyrics.Items.Add(l.Text);
      TxtLyricsStatus.Text = doc.Lines.Any(l => l.Words.Count > 0) ? "逐字歌词 · 点击歌词可跳转" : "逐行歌词 · 点击歌词可跳转"; } else { _lyrics = null; PageLyrics.Items.Add("这首歌暂时没有歌词"); TxtLyricsStatus.Text = "暂无歌词，安心听歌也很好"; } UpdatePlaybackControls(); }
  private void OnSongEnded(SongEntry? song) { if (_preparingSong || _preview.Active || song == null || !ReferenceEquals(_engine.Current, song)) return; if (_sleepAfterCurrent) { _sleepAfterCurrent = false;
      BtnSleep.Foreground = (Brush)FindResource("Text.Secondary"); BtnSleep.ToolTip = "睡眠定时"; _currentIndex = -1; RebuildQueueRows(); ShowToast("播完这首就停了，晚安"); UpdatePlaybackControls(); return; } AdvancePlayback(naturalEnd: true); }
  private void Next() => AdvancePlayback(naturalEnd: false);
  private void AdvancePlayback(bool naturalEnd) { if (_queue.Count == 0) return; if (_preview.Active) { _preview.Stop(); return; } _playbackOrder.Configure(_queue.Select(q => q.Song.Identity), _shuffle, _repeatMode);
    var cur = (uint)_currentIndex < (uint)_queue.Count ? _queue[_currentIndex].Song.Identity : null; var next = _playbackOrder.Next(cur, naturalEnd); var idx = next == null ? -1 : _queue.FindIndex(q => q.Song.Identity == next);
    if (idx >= 0) PlayAt(idx); else { ++_playRequest; _engine.Stop(); _currentIndex = -1; RebuildQueueRows(); UpdatePlayState(); ShowToast("队列播完了，再来几首？"); } }
  private void Prev() { if (_queue.Count == 0) return; if (_preview.Active) { _preview.Stop(); return; } if (_engine.PositionMs > 3000) { _engine.Seek(0); return; }
    _playbackOrder.Configure(_queue.Select(q => q.Song.Identity), _shuffle, _repeatMode); var cur = (uint)_currentIndex < (uint)_queue.Count ? _queue[_currentIndex].Song.Identity : null; var prev = _playbackOrder.Previous(cur);
    var idx = prev == null ? -1 : _queue.FindIndex(q => q.Song.Identity == prev); if (idx >= 0) PlayAt(idx); else if (_engine.Current != null) _engine.Seek(0); }
  private void ToggleShuffleMode() { _shuffle = !_shuffle; _playbackOrder.Configure(_queue.Select(q => q.Song.Identity), _shuffle, _repeatMode);
    if ((uint)_currentIndex < (uint)_queue.Count) _playbackOrder.Select(_queue[_currentIndex].Song.Identity); _settings.ShuffleEnabled = _shuffle; _settings.SaveDeferred(); UpdatePlaybackModePresentation();
    ShowToast(_shuffle ? "随机播放已开启 · 一轮不重复" : "按队列顺序播放"); } private void CycleRepeatMode() { _repeatMode = _repeatMode switch { "off" => "all", "all" => "one", _ => "off" }; _settings.RepeatMode = _repeatMode; _settings.SaveDeferred();
    UpdatePlaybackModePresentation(); ShowToast(_repeatMode switch { "all" => "列表循环已开启", "one" => "单曲循环已开启", _ => "顺序播放 · 队列播完停止" }); }
  private void UpdatePlaybackModePresentation() { BtnShuffle.Foreground = (Brush)FindResource(_shuffle ? "Accent" : "Text.Secondary"); BtnShuffle.ToolTip = _shuffle ? "随机播放已开启 · 一轮不重复" : "开启随机播放";
    AutomationProperties.SetName(BtnShuffle, _shuffle ? "随机播放已开启" : "随机播放已关闭"); AutomationProperties.SetItemStatus(BtnShuffle, _shuffle ? "on" : "off");
    BtnRepeat.Foreground = (Brush)FindResource(_repeatMode != "off" ? "Accent" : "Text.Secondary"); BtnRepeat.ToolTip = _repeatMode switch { "all" => "列表循环 · 点击切换单曲循环", "one" => "单曲循环 · 点击关闭循环", _ => "顺序播放 · 点击开启列表循环" };
    AutomationProperties.SetName(BtnRepeat, _repeatMode switch { "all" => "列表循环", "one" => "单曲循环", _ => "顺序播放" }); AutomationProperties.SetItemStatus(BtnRepeat, _repeatMode); IconRepeat.Text = _repeatMode == "one" ? "\uE8ED" : "\uE8EE"; }
  private void RebuildQueueRows() { _playbackOrder.Configure(_queue.Select(q => q.Song.Identity), _shuffle, _repeatMode); _queueRows.Clear();
    for (var i = 0; i < _queue.Count; i++) _queueRows.Add(new QueueRow { Item = _queue[i], Index = i, IsCurrent = i == _currentIndex }); TxtQueueCount.Text = _queue.Count + " 首";
    TxtQueueEmpty.Visibility = _queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed; TxtUpNext.Text = _currentIndex >= 0 && _currentIndex + 1 < _queue.Count ? _queue[_currentIndex + 1].Song.Display : "再点一首，接住好心情";
    if (_uiReady) UpdatePlaybackControls(); }
  private void SetNowPlayingUi(string nowTitle, string nowArtist, string stageTitle, string stageArtist, string sideTitle, string sideArtist, BitmapImage? cover) { TxtNowTitle.Text = nowTitle; TxtNowArtist.Text = nowArtist;
    TxtStageTitle.Text = stageTitle; TxtStageArtist.Text = stageArtist; TxtSideTitle.Text = sideTitle; TxtSideArtist.Text = sideArtist; ImgNowCover.Source = ImgStageCover.Source = ImgSideCover.Source = cover;
    TxtStageInitial.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed; }
  private void UpdateNowPlaying(SongEntry song) { BtnIngestNow.Visibility = Visibility.Collapsed; TxtStageHeading.Text = song.Display; var cover = MediaCache.GetCached(song, stage: true) ?? MediaCache.GetCached(song, stage: false);
    SetNowPlayingUi(song.Title, song.Artist + (song.Singable ? "" : " · 原唱模式"), song.Title, song.Artist, song.Title, song.Artist, cover);
    if (cover == null) { MediaCache.RequestSong(song, stage: true, img => { if (_engine.Current == song && !_preview.Active) { ImgNowCover.Source = ImgStageCover.Source = ImgSideCover.Source = img;
          TxtStageInitial.Visibility = Visibility.Collapsed; } }); } _ = UpdateSmtcMetadataAsync(song); UpdateFavoriteNowGlyph(); SyncCurrentSongHighlight(); }
  private void ClearNowPlaying() { _lyrics = _lastUiDoc = null; _renderedLyric = null; _wordBrushes.Clear(); _wordPermille.Clear(); PageLyrics.Items.Clear(); _smtc.SetStatus(false, false); _deskLyrics?.ShowPlain("", "");
    SetNowPlayingUi("未在播放", "", "听见生活的另一面", "从下方曲库挑一首，或去云搜索找歌", "音乐，随时开始", "选一首你喜欢的歌", null); TxtStageLine.Text = TxtStageLineNext.Text = ""; SyncCurrentSongHighlight(); }
  private async Task UpdateSmtcMetadataAsync(SongEntry song) { var req = ++_smtcMetaRequest; byte[]? thumb = null; try {
      if (song.CoverPath is { Length: > 0 } && File.Exists(song.CoverPath)) thumb = await File.ReadAllBytesAsync(song.CoverPath, _closingCts.Token);
      else if (song.CoverUrl is { Length: > 0 } && _nas != null) thumb = await _nas.FetchCoverAsync(song.CoverUrl, _closingCts.Token); } catch { }
    if (req == _smtcMetaRequest && _engine.Current == song) await _smtc.SetMetadataAsync(song.Title, song.Artist, thumb); }
  private void UpdatePlayState() { var playing = _preview.Active ? _preview.Playing : _engine.IsPlaying; BtnPlayPause.Content = playing ? "\uE769" : "\uE768"; _smtc.SetStatus(playing, _preview.Active || _engine.Current != null);
    if (_uiReady) UpdatePlaybackControls(); UpdateStageVisibility(); SyncCurrentSongHighlight(); }
  private void UpdateTrackButtons() { var hasPair = _engine.HasPair; BtnTrackAcc.IsEnabled = BtnTrackOrig.IsEnabled = hasPair; var acc = _engine.ActiveTrack == AudioTrack.Accompaniment; var accent = (Brush)FindResource("Accent");
    var sec = (Brush)FindResource("Text.Secondary"); BtnTrackAcc.Background = hasPair && acc ? accent : Brushes.Transparent; BtnTrackAcc.Foreground = hasPair && acc ? Brushes.White : sec;
    BtnTrackOrig.Background = hasPair && !acc ? accent : Brushes.Transparent; BtnTrackOrig.Foreground = hasPair && !acc ? Brushes.White : sec; if (_engine.Current is { Singable: false } cur) TxtNowArtist.Text = cur.Artist + " · 原唱模式"; }
  private void UpdateStageVisibility() {
    var hasMv = _engine.Current?.HasMv == true; var wantVideo = hasMv && _settings.ShowMv && _singView && Overlay.Visibility != Visibility.Visible;
    if (!wantVideo) _engine.SetVideoActive(false);
    VideoView.Visibility = wantVideo ? Visibility.Visible : Visibility.Collapsed;
    var hostReady = wantVideo && VideoView.IsLoaded && _engine.MvPlayer.Hwnd != IntPtr.Zero;
    if (hostReady) _engine.SetVideoActive(true);
    else if (wantVideo) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateStageVisibility);
    StageFallback.Visibility = hostReady ? Visibility.Collapsed : Visibility.Visible;
    BtnMv.IsEnabled = hasMv; BtnMv.Content = hasMv ? (_settings.ShowMv ? "MV 开" : "MV 关") : "无 MV"; BtnMv.ToolTip = hasMv ? "MV 画面开关（在 K 歌舞台内嵌显示）" : "此歌曲没有 MV 资产"; }
  private void OnUiClock() { var previewing = _preview.Active; var deskVisible = _deskLyrics is { IsVisible: true }; if (!previewing && _engine.Current == null && !_mic.Running && !deskVisible) { if (!_lastUiActive) return;
      _lastUiActive = false; } else _lastUiActive = true; var pos = previewing ? _preview.PositionMs : _engine.PositionMs; var dur = previewing ? _preview.LengthMs : _engine.DurationMs;
    var playing = previewing ? _preview.Playing : _engine.IsPlaying; if (!playing && !_mic.Running && !_scrubbing && pos == _lastUiPosMs && dur == _lastUiDurMs && !deskVisible) return; _lastUiPosMs = pos; _lastUiDurMs = dur;
    if (!_scrubbing) SldProgress.Value = dur > 0 ? Math.Clamp(pos * 1000.0 / dur, 0, 1000) : 0; var posSec = Math.Max(0, pos) / 1000; var durSec = Math.Max(0, dur) / 1000; if (posSec != _lastPosSec) { _lastPosSec = posSec;
      TxtPos.Text = $"{posSec / 60}:{posSec % 60:00}"; } if (durSec != _lastDurSec) { _lastDurSec = durSec; TxtDur.Text = $"{durSec / 60}:{durSec % 60:00}"; } var song = previewing ? null : _engine.Current;
    var adjPos = previewing ? pos : pos - (song?.LyricsOffsetMs ?? 0) - _lyricsAdjustMs; if (_lyrics is { IsEmpty: false } doc && (previewing || song != null)) { var idx = doc.ActiveIndexAt(adjPos);
      if (!ReferenceEquals(_lastUiDoc, doc) || idx != _lastUiLyricIdx) { _lastUiDoc = doc; _lastUiLyricIdx = idx; if (idx >= 0 && PageLyrics.SelectedIndex != idx) { _lyricsSelecting = true; PageLyrics.SelectedIndex = idx;
          PageLyrics.ScrollIntoView(PageLyrics.Items[idx]); _lyricsSelecting = false; } TxtStageLinePrev.Text = TxtSidePrev.Text = idx > 0 ? doc.Lines[idx - 1].Text : "";
        TxtStageLineNext.Text = TxtSideNext.Text = idx + 1 < doc.Lines.Count ? doc.Lines[idx + 1].Text : ""; TxtStageLineAfter.Text = idx + 2 < doc.Lines.Count ? doc.Lines[idx + 2].Text : "";
        TxtSideLine.Text = idx >= 0 ? doc.Lines[idx].Text : (previewing ? "试听中…" : "前奏，准备好你的声音…"); } RenderCurrentLyric(idx >= 0 ? doc.Lines[idx] : null, adjPos); if (deskVisible) { var line = idx >= 0 ? doc.Lines[idx] : null;
        var next = idx >= 0 && idx + 1 < doc.Lines.Count ? doc.Lines[idx + 1].Text : ""; if (line != null) _deskLyrics!.ShowLine(line, line.EndMs, next, adjPos);
        else _deskLyrics!.ShowPlain(previewing ? "试听 · " + (_previewHit?.Title ?? "在线音乐") : (song?.Title ?? ""), next); } } else { _lastUiDoc = null; _lastUiLyricIdx = int.MinValue; _renderedLyric = null;
      TxtStageLinePrev.Text = TxtStageLineNext.Text = TxtStageLineAfter.Text = TxtSidePrev.Text = TxtSideNext.Text = ""; if (previewing) { var tip = _preview.Paused ? "试听已暂停" : "试听中"; TxtStageLine.Text = tip + " · 喜欢就点「入库」";
        TxtSideLine.Text = tip; if (deskVisible) _deskLyrics!.ShowPlain("试听 · " + (_previewHit?.Title ?? "在线音乐"), ""); } else { TxtStageLine.Text = song == null ? "让旋律，慢慢填满房间。" : "静静听，也是一种享受。";
        TxtSideLine.Text = song == null ? "让熟悉的旋律陪伴此刻" : "让音乐陪你度过此刻"; if (deskVisible) _deskLyrics!.ShowPlain(song?.Title ?? "", ""); } } if (_mic.Running) { var w = Math.Max(MicLevelTrack.ActualWidth, 0);
      BarMicLevel.Width = Math.Clamp(_mic.Level * w, 0, w); } if ((DateTime.UtcNow - _lastSmtcTick).TotalMilliseconds >= 950 && (previewing || song != null)) { _lastSmtcTick = DateTime.UtcNow;
      _smtc.SetTimeline(TimeSpan.FromMilliseconds(pos), TimeSpan.FromMilliseconds(dur)); } }
  private void RenderCurrentLyric(LrcLine? line, long posMs) { if (line == null) { _renderedLyric = null; _wordBrushes.Clear(); _wordPermille.Clear(); if (TxtStageLine.Text != "前奏，准备好你的声音…") TxtStageLine.Text = "前奏，准备好你的声音…"; return; }
    if (line.Words.Count == 0) { _renderedLyric = null; _wordBrushes.Clear(); _wordPermille.Clear(); if (TxtStageLine.Text != line.Text) TxtStageLine.Text = line.Text; return; }
    if (!ReferenceEquals(_renderedLyric, line)) { _renderedLyric = line; _wordBrushes.Clear(); _wordPermille.Clear(); TxtStageLine.Inlines.Clear(); var accent = ((SolidColorBrush)FindResource("Accent")).Color;
      var ink = ((SolidColorBrush)FindResource("Text.Primary")).Color; foreach (var word in line.Words) {
        var b = new LinearGradientBrush(new GradientStopCollection { new(accent, 0), new(accent, 0), new(ink, 0), new(ink, 1) }, new Point(0, .5), new Point(1, .5)); _wordBrushes.Add(b); _wordPermille.Add(-1);
        TxtStageLine.Inlines.Add(new Run(word.Text) { Foreground = b }); } } for (var i = 0; i < line.Words.Count; i++) { var w = line.Words[i];
      var pm = posMs <= w.TimeMs ? 0 : posMs >= w.EndMs ? 1000 : (int)((posMs - w.TimeMs) * 1000L / Math.Max(1L, w.EndMs - w.TimeMs)); if (_wordPermille[i] == pm) continue; _wordPermille[i] = pm;
      _wordBrushes[i].GradientStops[1].Offset = _wordBrushes[i].GradientStops[2].Offset = pm / 1000.0; } }
  private async Task LoadDouyinHotAsync(NasClient nas) { try { var chart = await nas.GetDouyinHotChartAsync(_closingCts.Token); if (_closingCts.IsCancellationRequested || !ReferenceEquals(nas, _nas)) return; DouyinHotSongs.Items.Clear();
      if (chart?.Items is { Count: > 0 }) { foreach (var it in chart.Items) {
          var hit = new CloudHit { Id = it.Hit.Id, Platform = it.Hit.Platform, Title = it.Hit.Title, Artist = it.Hit.Artist, Album = it.Hit.Album ?? "", Quality = it.Hit.Quality ?? "", CoverUrl = it.Hit.Cover };
          DouyinHotSongs.Items.Add(new DouyinHotCard { Rank = it.Rank, Hit = hit, SongId = it.SongId ?? "" }); } } UpdateLibraryPresentation(); } catch (Exception ex) { Logger.Warn("抖音热歌榜拉取失败: " + ex.Message); } }
  private async void BtnPlayDouyinHot_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is not DouyinHotCard card) return; if (card.InLibrary) {
      var song = _index.Find($"Nas:{card.SongId}") ?? _allSongs.FirstOrDefault(s => s.Artist == card.Hit.Artist && s.Title == card.Hit.Title); if (song != null) { PlayExperienceSong(song); return; } }
    await StartCloudPreviewAsync(card.Hit); }
  private async Task CloudSearchAsync(string more, bool notify = true) { var q = TxtSearch.Text.Trim(); if (q.Length == 0) { if (notify) ShowToast("先输入搜索词"); return; }
    if (_nas is { } nas && !_nasSearchBroken && await CloudSearchViaNasAsync(nas, more, q)) return; await CloudSearchDirectAsync(more, q); }
  private void BeginCloudUi(string more) { var txt = more.Length == 0 ? "搜索中…" : "再找找…"; BtnCloudMore.Content = BtnOwnedMore.Content = txt; BtnCloudMore.IsEnabled = BtnOwnedMore.IsEnabled = false;
    PanelCloud.Visibility = TxtCloudOwnedHeading.Visibility = LbCloudOwned.Visibility = Visibility.Visible; if (more.Length == 0) { LbCloudOwned.Items.Clear(); LbCloudOnline.Items.Clear(); _cloudSeen.Clear();
      TxtCloudOwnedHeading.Text = "家里已经有 · 搜索中…"; TxtCloudOnlineHeading.Text = "线上的版本 · 搜索中…"; } }
  private void EndCloudUi(int req) { if (req != _cloudRequest) return; BtnCloudMore.Content = "加载更多线上结果"; BtnOwnedMore.Content = "加载更多家里结果"; BtnCloudMore.IsEnabled = BtnOwnedMore.IsEnabled = true; }
  private async Task<bool> CloudSearchViaNasAsync(NasClient nas, string more, string q) { var onPage = more.Length == 0 ? 1 : _cloudOnlinePage + (more == "online" ? 1 : 0);
    var owPage = more.Length == 0 ? 1 : _cloudOwnedPage + (more == "owned" ? 1 : 0); var req = ++_cloudRequest; BeginCloudUi(more); try { var resp = await nas.SearchAsync(q, onPage, owPage, _closingCts.Token);
      if (req != _cloudRequest || _closingCts.IsCancellationRequested) return true; _nasSearchBroken = false; _cloudOnlinePage = onPage; _cloudOwnedPage = owPage;
      AppendCloudHits(LbCloudOwned, _cloudTabMode ? resp.Owned : resp.Owned.Where(r => r.Platform == "nas").ToList());
      AppendCloudHits(LbCloudOnline, resp.Online.OrderBy(r => r.Platform == "kuwo" ? 0 : r.Platform == "qq" ? 1 : 2).ToList());
      TxtCloudOwnedHeading.Text = LbCloudOwned.Items.Count == 0 ? "家里的音乐目录没有这一首" : $"家里已经有 · {LbCloudOwned.Items.Count} 首"; TxtCloudOnlineHeading.Text = LbCloudOnline.Items.Count == 0 ? "线上没有找到" : $"线上的版本 · {LbCloudOnline.Items.Count} 首";
      BtnOwnedMore.Visibility = resp.OwnedHasMore ? Visibility.Visible : Visibility.Collapsed; BtnCloudMore.Visibility = resp.OnlineHasMore ? Visibility.Visible : Visibility.Collapsed; if (more.Length == 0) {
        TxtLibraryMessage.Text = string.IsNullOrWhiteSpace(resp.MusicError) ? "" : "家里音乐目录提示：" + resp.MusicError; TxtLibraryMessage.Visibility = TxtLibraryMessage.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
      UpdateLibraryPresentation(); } catch (Exception ex) { if (req != _cloudRequest || _closingCts.IsCancellationRequested) return true; if (ex is HttpRequestException or TaskCanceledException) { _nasSearchBroken = true;
        Logger.Warn("NAS 搜索切换内置直连: " + ex.Message); EndCloudUi(req); return false; } TxtLibraryMessage.Text = "搜索未完成：" + ex.Message; TxtLibraryMessage.Visibility = Visibility.Visible; ShowToast("云搜索失败：" + ex.Message); }
    finally { EndCloudUi(req); } return true; }
  private async Task CloudSearchDirectAsync(string more, string q) { var onPage = more.Length == 0 ? 1 : _cloudOnlinePage + (more == "online" ? 1 : 0); var req = ++_cloudRequest; BeginCloudUi(more);
    try { if (onPage == 1) { if (_cloudTabMode) { var hits = _index.Query(q).Take(40).Select(s => new NasClient.CloudRow { Id = s.Display, Platform = "library", Title = s.Title, Artist = s.Artist }).ToList();
          AppendCloudHits(LbCloudOwned, hits); TxtCloudOwnedHeading.Text = LbCloudOwned.Items.Count == 0 ? (_allSongs.Count > 0 ? "本地曲库没有这一首" : "本地曲库为空——连接 NAS 或在设置里选本地文件夹") : $"本地曲库 · {LbCloudOwned.Items.Count} 首"; }
        else { TxtCloudOwnedHeading.Visibility = LbCloudOwned.Visibility = Visibility.Collapsed; } TxtLibraryMessage.Text = _nas == null ? "未连 NAS · 内置直连搜索：酷我/QQ 可试听，连上 NAS 后可一键入库。" : "NAS 连不上 · 已切内置直连搜索（酷我/QQ 可试听）。";
        TxtLibraryMessage.Visibility = Visibility.Visible; } var (rows, hasMore) = await CloudMusic.SearchOnlineAsync(q, onPage, _closingCts.Token); if (req != _cloudRequest || _closingCts.IsCancellationRequested) return;
      _cloudOnlinePage = onPage; AppendCloudHits(LbCloudOnline, rows.OrderBy(r => r.Platform == "kuwo" ? 0 : r.Platform == "qq" ? 1 : 2).ToList());
      TxtCloudOnlineHeading.Text = LbCloudOnline.Items.Count == 0 ? "线上没有找到" : $"线上的版本 · {LbCloudOnline.Items.Count} 首"; BtnOwnedMore.Visibility = Visibility.Collapsed;
      BtnCloudMore.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed; UpdateLibraryPresentation(); } catch (Exception ex) { if (req != _cloudRequest || _closingCts.IsCancellationRequested) return;
      TxtLibraryMessage.Text = "搜索未完成：" + ex.Message; TxtLibraryMessage.Visibility = Visibility.Visible; ShowToast("直连搜索失败：" + ex.Message); } finally { EndCloudUi(req); } }
  private void AppendCloudHits(ListBox target, List<NasClient.CloudRow> rows) { var tag = ReferenceEquals(target, LbCloudOwned) ? "ow" : "on"; foreach (var h in rows) { var k1 = $"{tag}\n{h.Platform}\n{h.Id}";
      var k2 = $"{tag}\n{h.Platform}\n{h.Artist.Trim().ToLowerInvariant()}\n{h.Title.Trim().ToLowerInvariant()}"; if (!_cloudSeen.Add(k1) | !_cloudSeen.Add(k2)) {
        if (_cloudSeen.Contains(k1) && _cloudSeen.Contains(k2) && target.Items.Cast<CloudHit>().Any(x => x.Platform == h.Platform && (x.Id == h.Id || string.Equals(x.Title, h.Title, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Artist, h.Artist, StringComparison.OrdinalIgnoreCase))))
        continue; } target.Items.Add(new CloudHit { Id = h.Id, Platform = h.Platform, Title = h.Title, Artist = h.Artist, Album = h.Album, Quality = h.Quality, CoverUrl = h.Cover }); } }
  private async Task<bool> DownloadCloudAsync(CloudHit hit) { var nas = _nas; if (nas == null || _nasSearchBroken) { ShowToast("入库需要 NAS 在线；没连上时可以试听（酷我/QQ）"); return false; }
    try { if (hit.InLibrary) { var songs = _allSongs.Where(s => s.Source == SongSource.Nas).ToList(); if (songs.Count == 0) songs = await nas.LoadLibraryAsync(_closingCts.Token);
        if (!ReferenceEquals(nas, _nas) || _closingCts.IsCancellationRequested) return false; var song = songs.FirstOrDefault(s => s.Display == hit.Id || s.Artist == hit.Artist && s.Title == hit.Title);
        if (song == null) { ShowToast("曲库条目已改变，请刷新后重试"); return false; } Enqueue(song); return true; } ShowToast($"下载入库中：{hit.Artist} - {hit.Title}");
      var (_, dup) = await nas.DownloadAsync(new NasClient.CloudRow { Id = hit.Id, Platform = hit.Platform, Title = hit.Title, Artist = hit.Artist, Album = hit.Album }, _closingCts.Token); ShowToast(dup ? "曲库已有这首" : "已入库 ✓（伴奏如未分离，稍后可唱）");
      if (ReferenceEquals(nas, _nas) && !_closingCts.IsCancellationRequested && RbNas.IsChecked == true) await LoadLibraryAsync(SourceMode.Nas); return true; } catch (Exception ex) { Logger.Error("云下载失败: " + ex);
      ShowToast("下载失败：" + ex.Message); return false; } }
  private async Task StartCloudPreviewAsync(CloudHit hit) { var req = ++_previewRequest; ++_playRequest; _preparingSong = false; CancelSleepFade(); CancelAfterCurrentSleep(); try { string? url; var direct = false;
      if (hit.InLibrary) { url = _allSongs.FirstOrDefault(s => s.Artist == hit.Artist && s.Title == hit.Title)?.Original; if (url == null) { ShowToast("这首在曲库列表里没找到，先刷新曲库"); return; } }
      else if (_nas is { } nas && !_nasSearchBroken) { url = nas.PreviewUrl(hit.Platform, hit.Id); } else { ShowToast("正在解析直连音源…"); url = await CloudMusic.StreamUrlAsync(hit.Platform, hit.Id, _closingCts.Token); direct = true; }
      if (req != _previewRequest || _closingCts.IsCancellationRequested) return; if (url == null) { ShowToast("直连试听地址拿不到，换一行（酷我/QQ）试试"); return; } _previewHit = hit; _preview.Toggle(url, EffectiveMusicVolume(), hit.Title, direct);
      if (_preview.Active) _ = LoadPreviewLyricsAsync(hit); } catch (OperationCanceledException) when (_closingCts.IsCancellationRequested) { } catch (Exception ex) {
      if (req == _previewRequest && !_closingCts.IsCancellationRequested) { Logger.Warn("试听解析失败: " + ex.Message); ShowToast("试听未能开始，换一个版本试试"); } } }
  private void EnterPreviewPlayer() { if (_previewHit is not { } hit) return; _previewInPlayer = true; if (_engine.IsPlaying) _engine.TogglePause(); ShowPlayer(false); var a = string.IsNullOrWhiteSpace(hit.Artist) ? "" : hit.Artist;
    SetNowPlayingUi(hit.Title, a + " · 试听中", hit.Title, a + " · 试听中", hit.Title, a + " · 试听", hit.CoverImage); BtnIngestNow.Visibility = hit.InLibrary ? Visibility.Collapsed : Visibility.Visible; BtnIngestNow.Content = "入库到家里曲库";
    BtnIngestNow.IsEnabled = true; TxtStageLinePrev.Text = TxtStageLineNext.Text = TxtStageLineAfter.Text = TxtSidePrev.Text = TxtSideNext.Text = ""; UpdatePlayState(); }
  private void LeavePreviewPlayer() { if (!_previewInPlayer) return; _previewInPlayer = false; _previewHit = null; ++_lyricsRequest; _lyrics = _lastUiDoc = null; PageLyrics.Items.Clear(); BtnIngestNow.Visibility = Visibility.Collapsed;
    if (PlayerPage.Visibility == Visibility.Visible) { _singView = false; UpdateStageVisibility(); LibraryPage.Visibility = Visibility.Visible; PlayerPage.Visibility = Visibility.Collapsed; ApplyResponsiveLayout();
      SetActiveNav(_cloudTabMode ? NavCloud : _collection == "home" ? NavHome : _collection == "favorites" ? NavFavorites : NavLibrary); }
    if (_engine.Current is { } cur) { _currentIndex = _queue.FindIndex(q => q.Song.Identity == cur.Identity); UpdateNowPlaying(cur); _ = LoadLyricsAsync(cur); } else ClearNowPlaying(); RebuildQueueRows(); UpdatePlayState(); }
  private void SyncAllFavoritesFromPersonal() { foreach (var s in _allSongs) s.IsFavorite = _personal?.IsFavorite(s.Identity) == true; foreach (var s in _browseEntries) s.IsFavorite = _personal?.IsFavorite(s.Identity) == true;
    UpdateFavoriteNowGlyph(); }
  private void UpdateFavoriteNowGlyph() { var fav = _engine.Current != null && _personal?.IsFavorite(_engine.Current.Identity) == true; IconFavoriteNow.Text = fav ? "\uEB52" : "\uEB51";
    IconFavoriteNow.Foreground = (Brush)FindResource(fav ? "Accent" : "Text.Secondary"); BtnFavoriteNow.IsEnabled = _engine.Current != null && _personal != null; }
  private void SyncCurrentSongHighlight() { if (!_uiReady) return; var cur = _preview.Active ? null : _engine.Current;
    if (_highlightedSong != null && !ReferenceEquals(_highlightedSong, cur)) { _highlightedSong.IsPlaying = _highlightedSong.IsCurrent = false; } if (_highlightedBrowseSong != null && (_highlightedBrowseSong.Identity != cur?.Identity)) {
      _highlightedBrowseSong.IsPlaying = _highlightedBrowseSong.IsCurrent = false; _highlightedBrowseSong = null; } if (cur != null) { var libMatch = _index.Find(cur.Identity) ?? cur; libMatch.IsCurrent = cur.IsCurrent = true;
      libMatch.IsPlaying = cur.IsPlaying = _engine.IsPlaying; _highlightedSong = libMatch; if (_browseEntries.FirstOrDefault(b => b.Identity == cur.Identity) is { } bm) { bm.IsCurrent = true; bm.IsPlaying = _engine.IsPlaying;
        _highlightedBrowseSong = bm; } } else { _highlightedSong = null; } AutomationProperties.SetName(BtnPlayPause, _preview.Active ? (_preview.Paused ? "继续试听" : "暂停试听") : (_engine.IsPlaying ? "暂停播放" : "播放歌曲")); }
  private void ShowLibrary(string collection, Guid? playlistId = null) { if (_stageMode) ToggleStageMode(); _cloudTabMode = false; ResetCloudResults(); TxtLibraryMessage.Visibility = Visibility.Collapsed; _collection = collection;
    _playlistId = playlistId; _singView = false; UpdateStageVisibility(); LibraryPage.Visibility = LbSongs.Visibility = Visibility.Visible; PlayerPage.Visibility = BrowsePage.Visibility = PanelCloud.Visibility = Visibility.Collapsed; TxtSearch.Text = "";
    TxtSearchHint.Text = "搜索歌曲、歌手、线上音乐"; SetActiveNav(collection == "home" ? NavHome : collection == "favorites" ? NavFavorites : NavLibrary); ApplyResponsiveLayout(); ApplyFilter(); LibraryScroll.ScrollToTop(); }
  private void ShowPlayer(bool sing) { ++_cloudRequest; _singView = sing; LibraryPage.Visibility = BrowsePage.Visibility = PanelRight.Visibility = Visibility.Collapsed; PlayerPage.Visibility = Visibility.Visible;
    ColRight.Width = new GridLength(0); SetActiveNav(sing ? NavStage : NavPlayer); PlayerCoverPanel.Visibility = sing ? Visibility.Collapsed : Visibility.Visible;
    ColPlayerCover.Width = sing ? new GridLength(0) : new GridLength(.9, GridUnitType.Star); StageLyricsPanel.HorizontalAlignment = TxtStageEyebrow.HorizontalAlignment = sing ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    if (!sing) StageLyricsPanel.HorizontalAlignment = HorizontalAlignment.Stretch; StageLyricsPanel.MaxWidth = sing ? 900 : double.PositiveInfinity; TxtStageLine.FontSize = sing ? 46 : 34;
    var align = sing ? TextAlignment.Center : TextAlignment.Left; TxtStageLine.TextAlignment = TxtStageLinePrev.TextAlignment = TxtStageLineNext.TextAlignment = TxtStageLineAfter.TextAlignment = align;
    TxtStageEyebrow.Text = sing ? "YOUR VOICE / YOUR STAGE" : "NOW PLAYING / LYRICS"; StageHeader.Visibility = StageActions.Visibility = sing ? Visibility.Visible : Visibility.Collapsed; UpdateStageVisibility(); }
  private void SetActiveNav(Button selected) { foreach (var nav in new[] { NavHome, NavLibrary, NavArtists, NavAlbums, NavFavorites, NavPlayer, NavStage, NavCloud }) nav.Tag = nav == selected ? "active" : null;
    var subtle = (Brush)FindResource("Accent.Subtle"); foreach (var nav in PlaylistNav.Children.OfType<Button>()) nav.Background = (Guid?)nav.DataContext == _playlistId && _collection == "playlist" ? subtle : Brushes.Transparent; }
  private void UpdateLibraryPresentation() { var cloud = _cloudTabMode; var searching = TxtSearch.Text.Trim().Length > 0; var home = _collection == "home" && !cloud && !searching;
    DouyinHeading.Visibility = DouyinHotSongs.Visibility = home && DouyinHotSongs.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    FeaturedHeading.Visibility = FeaturedSongs.Visibility = home && _allSongs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    RecentHistoryRow.Visibility = TxtRecentHeading.Visibility = RecentSongs.Visibility = home && RecentSongs.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    FrequentHistoryRow.Visibility = TxtFrequentHeading.Visibility = FrequentSongs.Visibility = home && FrequentSongs.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    var plName = _personal?.Playlists.FirstOrDefault(p => p.Id == _playlistId)?.Name ?? "歌单";
    TxtPageTitle.Text = cloud ? "发现更多音乐" : _collection switch { "home" => "把日子调成喜欢的频率。", "favorites" => "喜欢的音乐", "playlist" => plName, _ => "我的曲库" };
    TxtEyebrow.Text = cloud ? "DISCOVER SOMETHING NEW" : _collection switch { "favorites" => "KEPT CLOSE TO YOUR HEART", "playlist" => "YOUR PERSONAL COLLECTION", _ => "YOUR EVERYDAY SOUNDTRACK" };
    TxtListTitle.Text = cloud || searching ? "搜索结果" : _collection switch { "home" => "为你准备的好音乐", "favorites" => "每一次喜欢，都值得再听", "playlist" => "歌单中的音乐", _ => "全部歌曲" }; var count = _matchedSongs.Length;
    var cloudRows = LbCloudOwned.Items.Count + LbCloudOnline.Items.Count; TxtResultCount.Text = cloud ? (searching ? $"{cloudRows} 首" : "") : home && _allSongs.Count > 12 ? $"精选 {count} 首 · 曲库共 {_allSongs.Count} 首" : $"{count} 首";
    BtnPlayCollection.Content = home ? "播放这些" : "播放全部"; BtnPlayCollection.Visibility = cloud ? Visibility.Collapsed : Visibility.Visible; BtnPlayCollection.IsEnabled = count > 0;
    BtnClearSearch.Visibility = TxtSearch.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; LibraryTools.Visibility = cloud ? Visibility.Collapsed : Visibility.Visible;
    foreach (var btn in new[] { FilterAll, FilterSingable, FilterMv }) { var sel = (string)btn.Tag == _capabilityFilter; btn.Background = (Brush)FindResource(sel ? "Accent.Subtle" : "Bg.Panel");
      btn.Foreground = (Brush)FindResource(sel ? "Accent" : "Text.Secondary"); btn.BorderBrush = (Brush)FindResource(sel ? "Accent" : "Divider"); AutomationProperties.SetItemStatus(btn, sel ? "已选中" : "未选中"); }
    LibraryEmpty.Visibility = !cloud && count == 0 && (!searching || cloudRows == 0) ? Visibility.Visible : Visibility.Collapsed;
    if (LibraryEmpty.Visibility == Visibility.Visible && _capabilityFilter != "all" && TxtSearch.Text.Length == 0 && _allSongs.Count > 0) { TxtEmptyTitle.Text = _capabilityFilter == "singable" ? "这里还没有可唱的歌曲" : "这里还没有带 MV 的歌曲";
      TxtEmptyDetail.Text = "点击「全部」查看此列表中的其他音乐。"; } else { TxtEmptyTitle.Text = TxtSearch.Text.Length > 0 ? "没有找到这首歌" : _collection == "favorites" ? "把喜欢的音乐留在这里" : _collection == "playlist" ? "歌单，等你添上第一首" : "让音乐住进来";
      TxtEmptyDetail.Text = TxtSearch.Text.Length > 0 ? "换个关键词，也可以输入拼音首字母。" : _collection == "favorites" ? "点击歌曲旁的爱心，收藏会保存在这台电脑。" : _collection == "playlist" ? "在曲库中点击歌曲旁的歌单图标，即可加入。" : "连接 NAS 或选本地曲库可以点歌；不上 NAS 也能直接搜索线上音乐试听。"; }
    UpdateListViewport(); }
  private void UpdateListViewport() { if (!_uiReady || LibraryScroll.ActualHeight < 1) return; var home = _collection == "home" && !_cloudTabMode && TxtSearch.Text.Trim().Length == 0; var searching = TxtSearch.Text.Trim().Length > 0;
    if (home || _cloudTabMode) { LbSongs.Height = double.NaN; ScrollViewer.SetVerticalScrollBarVisibility(LbSongs, ScrollBarVisibility.Disabled); LibraryScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; } else {
      LbSongs.Height = _matchedSongs.Length == 0 ? 0 : searching ? Math.Min(8 * 62, _matchedSongs.Length * 62) : Math.Max(180, LibraryScroll.ActualHeight - 112);
      ScrollViewer.SetVerticalScrollBarVisibility(LbSongs, ScrollBarVisibility.Auto); LibraryScroll.VerticalScrollBarVisibility = searching ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled; } }
  private void ToggleFavorite(SongEntry s) => SavePersonal(p => p.ToggleFavorite(s.Identity), s.IsFavorite ? "已取消喜欢" : "已加入喜欢的音乐", s);
  private void SavePersonal(Action<PersonalLibrary> mutation, string success, SongEntry? toggledFav = null) { if (_personal == null) { ShowToast("收藏与歌单不可用，请先检查个人曲库文件。"); return; } try { mutation(_personal);
      if (_personalSync != null) { _personalSync.Observe(_personal, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); _personal.SyncJournal = _personalSync.Journal.Copy(); } _personal.Save(); var syncOk = SchedulePersonalPush();
      if (toggledFav != null) { var on = _personal.IsFavorite(toggledFav.Identity); toggledFav.IsFavorite = on; if (_index.Find(toggledFav.Identity) is { } m) m.IsFavorite = on; UpdateFavoriteNowGlyph(); } else {
        SyncAllFavoritesFromPersonal(); } RefreshPlaylistNav(); ApplyFilter(); ShowToast(syncOk ? success : "已保存在本机，同步待办尚未落盘"); } catch (Exception ex) { Logger.Warn("个人曲库保存失败: " + ex.Message); try { _personal = PersonalLibrary.Load();
        InitializePersonalSync(); } catch { _personal = null; } SyncAllFavoritesFromPersonal(); RefreshPlaylistNav(); ApplyFilter(); ShowToast("更改未保存：" + ex.Message); } }
  private void RefreshPlaylistNav() { PlaylistNav.Children.Clear(); if (_personal == null) return; foreach (var pl in _personal.Playlists) { var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
      g.ColumnDefinitions.Add(new ColumnDefinition()); g.Children.Add(new TextBlock { Text = "\uE8B7", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
      var lbl = new TextBlock { Text = pl.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 112 }; Grid.SetColumn(lbl, 1); g.Children.Add(lbl);
      var btn = new Button { Style = (Style)FindResource("Btn.Nav"), DataContext = pl.Id, ToolTip = pl.Name + " · 右键管理歌单", Content = g }; btn.Click += (_, _) => ShowLibrary("playlist", pl.Id); var menu = new ContextMenu();
      var ren = new MenuItem { Header = "重命名歌单" }; ren.Click += (_, _) => { if (PromptName("重命名歌单", pl.Name) is { } t) SavePersonal(p => p.RenamePlaylist(pl.Id, t), "歌单名称已更新"); }; var del = new MenuItem { Header = "删除歌单" };
      del.Click += (_, _) => { if (MessageBox.Show(this, $"删除「{pl.Name}」？曲库歌曲会保留。", "删除歌单", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) { SavePersonal(p => p.DeletePlaylist(pl.Id), "歌单已删除");
          ShowLibrary("home"); } }; menu.Items.Add(ren); menu.Items.Add(del); btn.ContextMenu = menu; PlaylistNav.Children.Add(btn); } }
  private Window CreateModalDialog(string title, double width, double height, out StackPanel body) { body = new StackPanel { Margin = new Thickness(26) }; var dlg = new Window {
      Title = title, Owner = this, Width = width, Height = height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
      WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)FindResource("Bg.Panel"), Foreground = (Brush)FindResource("Text.Primary"), Content = body, }; WindowAppearance.UseDarkCaption(dlg); return dlg; }
  private string? PromptName(string title, string initial = "") { var dlg = CreateModalDialog(title, 440, 250, out var panel); panel.Children.Add(new TextBlock { Text = title, FontSize = 22, Margin = new Thickness(0, 0, 0, 18) });
    var input = new TextBox { Text = initial, MaxLength = 80, Height = 42 }; var err = new TextBlock { Foreground = (Brush)FindResource("Accent"), FontSize = 11, Margin = new Thickness(0, 7, 0, 7) };
    var save = new Button { Content = "保存歌单", Style = (Style)FindResource("Btn.Primary"), HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true }; save.Click += (_, _) => {
      if (string.IsNullOrWhiteSpace(input.Text) || input.Text.Trim().EnumerateRunes().Count() > 40) { err.Text = "请输入 1–40 个字的歌单名称"; return; } dlg.DialogResult = true; }; panel.Children.Add(input); panel.Children.Add(err);
    panel.Children.Add(save); dlg.Loaded += (_, _) => { input.Focus(); input.SelectAll(); }; return dlg.ShowDialog() == true ? input.Text.Trim() : null; }
  private void InitializePersonalSync() { if (_personal == null) { _personalSync = null; return; } var j = _personal.SyncJournal?.Copy() ?? _settings.PersonalSync; if (!j.Initialized && _personal.SyncJournal == null)
    j = PersonalSyncJournal.FromLegacy(_personal, _settings.FavoritesStamp, _settings.PlaylistStamps, _settings.PlaylistTombstones); j.Initialized = true; _settings.PersonalSync = j;
    var libPath = Path.Combine(Logger.AppDataDir, "personal-library.json"); var recTime = File.Exists(libPath) ? new DateTimeOffset(File.GetLastWriteTimeUtc(libPath)).ToUnixTimeMilliseconds() : DateTimeOffset.Now.ToUnixTimeMilliseconds();
    _personalSync = new PersonalSyncState(j, _personal, recTime); _settings.SaveDeferred(); if (_personalRetryTimer == null) { _personalRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
      _personalRetryTimer.Tick += (_, _) => { if (_closingCts.IsCancellationRequested) _personalRetryTimer.Stop(); else if (_nas is { } nas && _personalSyncGate.CurrentCount > 0) _ = PullPersonalFromCloudAsync(nas); }; }
    _personalRetryTimer.Start(); } private bool HasPersonalPending() => _personalSync?.Journal is { } j && (j.FavoritesPendingStamp > 0 || j.PlaylistPendingStamps.Count > 0);
  private bool SchedulePersonalPush() { if (_personal?.SyncJournal == null || _personalSync == null) return false; _settings.PersonalSync = _personalSync.Journal; _settings.SaveDeferred();
    if (_nas == null || !HasPersonalPending()) return true; _personalPushCts?.Cancel(); _personalPushCts?.Dispose(); _personalPushCts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token); var ct = _personalPushCts.Token;
    _ = Task.Run(async () => { try { await Task.Delay(1500, ct); await PushPersonalToCloudAsync(ct); } catch (OperationCanceledException) { } }, ct); return true; }
  private async Task PullPersonalFromCloudAsync(NasClient nas) { var entered = false; try { await _personalSyncGate.WaitAsync(_closingCts.Token); entered = true; if (!ReferenceEquals(nas, _nas)) return;
      await PullPersonalCoreAsync(nas, _closingCts.Token); await PushPersonalCoreAsync(nas, _closingCts.Token); } catch (OperationCanceledException) { } catch (Exception ex) { Logger.Warn("云同步未完成: " + ex.Message); }
    finally { if (entered) _personalSyncGate.Release(); } }
  private async Task PullPersonalCoreAsync(NasClient nas, CancellationToken ct) { var plTask = nas.GetPlaylistsAsync(ct); var favTask = nas.GetFavoritesAsync(ct); await Task.WhenAll(plTask, favTask); var pls = await plTask;
    var favs = await favTask; ct.ThrowIfCancellationRequested(); if (pls == null) return; var remote = pls.Playlists.Where(p => Guid.TryParse(p.Id, out _))
    .Select(p => new SyncPlaylist(Guid.Parse(p.Id), p.Name, p.SongIds ?? [], p.UpdatedAt, p.Deleted == true)).ToArray(); await Dispatcher.InvokeAsync(() => {
      if (_closingCts.IsCancellationRequested || !ReferenceEquals(nas, _nas) || _personal == null || _personalSync == null) return; var working = PersonalLibrary.Load();
      var state = new PersonalSyncState(_personalSync.Journal.Copy(), working); if (!state.MergeRemote(working, favs?.SongIds == null ? null : new SyncFavorites(favs.SongIds, favs.UpdatedAt), remote)) return;
      working.SyncJournal = state.Journal.Copy(); working.Save(); _personal = working; _personalSync = state; _settings.PersonalSync = state.Journal; _settings.SaveDeferred(); SyncAllFavoritesFromPersonal(); RefreshPlaylistNav();
      ApplyFilter(); }); }
  private async Task PushPersonalToCloudAsync(CancellationToken ct) { if (App.Args.Contains("--verify") || _nas is not { } nas) return; var entered = false; try { await _personalSyncGate.WaitAsync(ct); entered = true;
      if (ReferenceEquals(nas, _nas)) await PushPersonalCoreAsync(nas, ct); } catch (OperationCanceledException) { } catch (Exception ex) { Logger.Warn("云同步推送未完成: " + ex.Message); } finally { if (entered) _personalSyncGate.Release(); } }
  private async Task PushPersonalCoreAsync(NasClient nas, CancellationToken ct) { if (App.Args.Contains("--verify")) return;
    var snap = await Dispatcher.InvokeAsync(() => { if (_personal == null || _personalSync == null || !ReferenceEquals(nas, _nas)) return (Fav: (SyncFavorites?)null, Pls: (IReadOnlyList<SyncPlaylist>)[]);
      if (HasPersonalPending()) { _personal.SyncJournal = _personalSync.Journal.Copy(); _personal.Save(); } return (Fav: _personalSync.PendingFavorites(_personal), Pls: _personalSync.PendingPlaylists(_personal)); });
    Task Ack(Action<PersonalSyncState> fn) => Dispatcher.InvokeAsync(() => { if (!ReferenceEquals(nas, _nas) || _personalSync == null) return; fn(_personalSync);
      if (_personal != null) { _personal.SyncJournal = _personalSync.Journal.Copy(); _personal.Save(); } _settings.PersonalSync = _personalSync.Journal; _settings.SaveDeferred(); }).Task; if (snap.Fav is { } fav) {
      var acc = await nas.PutFavoritesAsync(fav.SongIds.ToList(), fav.UpdatedAt, ct); if (acc == null) return; if (acc == false) { await PullPersonalCoreAsync(nas, ct); return; } await Ack(s => s.AcknowledgeFavorites(fav.UpdatedAt)); }
    foreach (var pl in snap.Pls) { ct.ThrowIfCancellationRequested();
      if (!await Dispatcher.InvokeAsync(() => ReferenceEquals(nas, _nas) && _personalSync?.Journal.PlaylistPendingStamps.GetValueOrDefault(pl.Id.ToString()) == pl.UpdatedAt)) continue;
      var acc = await nas.PutPlaylistAsync(new NasClient.RemotePlaylist { Id = pl.Id.ToString(), Name = pl.Name, SongIds = pl.SongIds.ToList(), UpdatedAt = pl.UpdatedAt, UpdatedBy = "Windows-Player", Deleted = pl.Deleted }, ct);
      if (acc == null) return; if (acc == false) { await PullPersonalCoreAsync(nas, ct); return; } await Ack(s => s.AcknowledgePlaylist(pl.Id, pl.UpdatedAt)); } }
  private NasClient? BrowseableNas() { if (_nas != null && _bootingMode == SourceMode.Nas) return _nas; ShowToast("连接 NAS 曲库后，即可按歌手、专辑浏览"); return null; }
  private void ShowBrowse(string view) { if (_stageMode) ToggleStageMode(); ++_browseRequest; _cloudTabMode = false; ResetCloudResults(); _playlistId = null; _browseView = view; _singView = false; UpdateStageVisibility();
    LibraryPage.Visibility = PlayerPage.Visibility = Visibility.Collapsed; BrowsePage.Visibility = Visibility.Visible; SetActiveNav(view.StartsWith("artist", StringComparison.Ordinal) ? NavArtists : NavAlbums);
    ArtistListPanel.Visibility = view == "artistList" ? Visibility.Visible : Visibility.Collapsed; ArtistDetailPanel.Visibility = view == "artistDetail" ? Visibility.Visible : Visibility.Collapsed;
    AlbumGridPanel.Visibility = view == "albumGrid" ? Visibility.Visible : Visibility.Collapsed; AlbumDetailPanel.Visibility = view == "albumDetail" ? Visibility.Visible : Visibility.Collapsed; ApplyResponsiveLayout(); }
  private void ShowBrowseArtists() { if (BrowseableNas() is not { } nas) return; ShowBrowse("artistList"); LbArtists.SelectedItem = null; if (!_browseArtistsLoaded) _ = LoadBrowseArtistsAsync(nas); else UpdateArtistCount(); }
  private void ShowBrowseAlbums() { if (BrowseableNas() is not { } nas) return; ShowBrowse("albumGrid"); if (!_browseAlbumsLoaded) _ = LoadBrowseAlbumsAsync(nas);
    else TxtAlbumCount.Text = _albumItems.Count == 0 ? "" : $"共 {_albumItems.Count} 张专辑"; }
  private bool BackBrowseDetail() { if (_browseView == "artistDetail") { ShowBrowseArtists(); return true; } if (_browseView == "albumDetail") { ShowBrowseAlbums(); return true; } return false; }
  private async Task LoadBrowseArtistsAsync(NasClient nas) { var req = ++_browseRequest; TxtArtistMessage.Text = "正在加载歌手…"; TxtArtistMessage.Visibility = Visibility.Visible; try { var list = await nas.GetArtistsAsync(_closingCts.Token);
      if (req != _browseRequest || _closingCts.IsCancellationRequested) return; _artistItems.Clear(); foreach (var a in list)
      _artistItems.Add(new ArtistItem { Id = a.Id, Name = a.Name, SongCount = a.SongCount, AlbumCount = a.AlbumCount, AvatarUrl = nas.ArtistAvatarUrl(a.Id, 300) }); _browseArtistsLoaded = true;
      TxtArtistMessage.Visibility = Visibility.Collapsed; if (_artistsView == null) { _artistsView = CollectionViewSource.GetDefaultView(_artistItems);
        _artistsView.Filter = o => Pinyin.Matches(TxtArtistSearch.Text, ((ArtistItem)o).Name, ((ArtistItem)o).Name); LbArtists.ItemsSource = _artistsView; } ApplyArtistFilter(); } catch (Exception ex) {
      if (req == _browseRequest) { TxtArtistMessage.Text = "歌手列表加载失败：" + ex.Message; TxtArtistMessage.Visibility = Visibility.Visible; } } }
  private void ApplyArtistFilter() { TxtArtistSearchHint.Visibility = TxtArtistSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    BtnClearArtistSearch.Visibility = TxtArtistSearch.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; _artistsView?.Refresh(); UpdateArtistCount(); }
  private void UpdateArtistCount() => TxtArtistCount.Text = _artistItems.Count == 0 ? "" : $"共 {_artistsView?.Cast<ArtistItem>().Count() ?? _artistItems.Count} 位歌手";
  private async void OpenArtist(ArtistItem item) { if (_nas is not { } nas) return; ShowBrowse("artistDetail"); TxtArtistDetailName.Text = item.Name; TxtArtistDetailMeta.Text = item.MetaText; BtnArtistPlayAll.IsEnabled = false;
    TxtArtistSongCount.Text = ""; LbArtistSongs.ItemsSource = null; _artistSongs.Clear(); TxtArtistDetailMessage.Text = "正在加载单曲…"; TxtArtistDetailMessage.Visibility = Visibility.Visible; ImgArtistDetail.Source = item.AvatarImage;
    if (item.AvatarImage == null && item.AvatarUrl.Length > 0) MediaCache.RequestUrl(item.AvatarUrl, 120, img => { if (_browseView == "artistDetail" && TxtArtistDetailName.Text == item.Name) ImgArtistDetail.Source = img; });
    var req = ++_browseRequest; try { var d = await nas.GetArtistDetailAsync(item.Id, _closingCts.Token); if (d == null || req != _browseRequest || _closingCts.IsCancellationRequested) return; TxtArtistDetailName.Text = d.Artist.Name;
      TxtArtistDetailMeta.Text = $"{d.Artist.SongCount} 首歌 · {d.Artist.AlbumCount} 张专辑"; _artistSongs.Clear(); _browseEntries.Clear(); var idx = 0;
      foreach (var s in d.Songs) _artistSongs.Add(new EntitySongRow { No = (++idx).ToString("00"), Entry = HydrateBrowseEntry(nas, s) }); LbArtistSongs.ItemsSource = _artistSongs; TxtArtistSongCount.Text = $"{_artistSongs.Count} 首";
      BtnArtistPlayAll.IsEnabled = _artistSongs.Count > 0; TxtArtistDetailMessage.Text = "这位歌手还没有入库歌曲。"; TxtArtistDetailMessage.Visibility = _artistSongs.Count == 0 ? Visibility.Visible : Visibility.Collapsed; } catch (Exception ex) {
      if (req == _browseRequest) { TxtArtistDetailMessage.Text = "歌手详情加载失败：" + ex.Message; TxtArtistDetailMessage.Visibility = Visibility.Visible; } } }
  private async Task LoadBrowseAlbumsAsync(NasClient nas) { var req = ++_browseRequest; TxtAlbumMessage.Text = "正在加载专辑…"; TxtAlbumMessage.Visibility = Visibility.Visible;
    try { var albums = await nas.GetAlbumsAsync("title", "all", _closingCts.Token); if (req != _browseRequest || _closingCts.IsCancellationRequested) return; _albumItems.Clear(); foreach (var a in albums)
      _albumItems.Add(new AlbumItem { Id = a.Id, Title = a.Title, DisplayArtist = a.DisplayArtist, Year = a.Year, TrackCount = a.TrackCount, Kind = a.Kind, CoverUrl = nas.AlbumCoverUrl(a.Id, 300) }); _browseAlbumsLoaded = true;
      TxtAlbumMessage.Visibility = Visibility.Collapsed; AlbumCards.ItemsSource = _albumItems; TxtAlbumCount.Text = _albumItems.Count == 0 ? "" : $"共 {_albumItems.Count} 张专辑"; } catch (Exception ex) {
      if (req == _browseRequest) { TxtAlbumMessage.Text = "专辑列表加载失败：" + ex.Message; TxtAlbumMessage.Visibility = Visibility.Visible; } } }
  private static string AlbumKindLabel(string? k) => k switch { "single" => "Single", "compilation" => "合辑", "disc_image" => "碟片", _ => "Album" };
  private async void OpenAlbum(AlbumItem item) { if (_nas is not { } nas) return; ShowBrowse("albumDetail"); TxtAlbumDetailKind.Text = AlbumKindLabel(item.Kind).ToUpperInvariant(); TxtAlbumDetailTitle.Text = item.Title;
    TxtAlbumDetailMeta.Text = item.SubLine; BtnAlbumPlayAll.IsEnabled = false; TxtAlbumTrackCount.Text = ""; LbAlbumTracks.ItemsSource = null; _albumTracks.Clear(); TxtAlbumDetailMessage.Text = "正在加载曲目…";
    TxtAlbumDetailMessage.Visibility = Visibility.Visible; ImgAlbumDetail.Source = item.CoverImage; if (item.CoverImage == null && item.CoverUrl.Length > 0)
    MediaCache.RequestUrl(item.CoverUrl, 160, img => { if (_browseView == "albumDetail" && TxtAlbumDetailTitle.Text == item.Title) ImgAlbumDetail.Source = img; }); var req = ++_browseRequest;
    try { var d = await nas.GetAlbumDetailAsync(item.Id, _closingCts.Token); if (d == null || req != _browseRequest || _closingCts.IsCancellationRequested) return; var alb = d.Album;
      TxtAlbumDetailKind.Text = AlbumKindLabel(alb.Kind).ToUpperInvariant(); TxtAlbumDetailTitle.Text = alb.Title;
      TxtAlbumDetailMeta.Text = string.Join(" · ", new[] { alb.DisplayArtist, alb.Year?.ToString() ?? "", $"{alb.TrackCount} 首", AlbumKindLabel(alb.Kind) }.Where(s => s.Length > 0));
      var tracks = d.Tracks.Select((t, i) => (t, i)).OrderBy(p => p.t.DiscNo).ThenBy(p => p.t.TrackNo ?? int.MaxValue).ThenBy(p => p.i).ToList(); var multi = tracks.Any(p => p.t.DiscNo > 1); _albumTracks.Clear(); _browseEntries.Clear();
      var idx = 0; foreach (var (tr, _) in tracks) { var n = tr.TrackNo is > 0 and var tn ? tn : ++idx;
        _albumTracks.Add(new EntitySongRow { No = multi ? $"{tr.DiscNo}-{n:00}" : n.ToString("00"), Entry = HydrateBrowseEntry(nas, tr.Song) }); } LbAlbumTracks.ItemsSource = _albumTracks;
      TxtAlbumTrackCount.Text = $"{_albumTracks.Count} 首"; BtnAlbumPlayAll.IsEnabled = _albumTracks.Count > 0; TxtAlbumDetailMessage.Text = "这张专辑还没有曲目。";
      TxtAlbumDetailMessage.Visibility = _albumTracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed; } catch (Exception ex) { if (req == _browseRequest) { TxtAlbumDetailMessage.Text = "专辑详情加载失败：" + ex.Message;
        TxtAlbumDetailMessage.Visibility = Visibility.Visible; } } }
  private SongEntry HydrateBrowseEntry(NasClient nas, NasClient.LibrarySong s) { var e = nas.ToEntry(s); e.IsFavorite = _personal?.IsFavorite(e.Identity) == true; e.IsCurrent = _engine.Current?.Identity == e.Identity;
    e.IsPlaying = e.IsCurrent && _engine.IsPlaying; if (e.IsCurrent) _highlightedBrowseSong = e; _browseEntries.Add(e); return e; }
  private void PlayCollectionSongs(IEnumerable<SongEntry> source) { var list = source.ToList(); if (list.Count == 0) return; if (_shuffle) Random.Shared.Shuffle(CollectionsMarshal.AsSpan(list)); var first = list[0];
    var existing = _queue.Select(q => q.Song.Identity).ToHashSet(StringComparer.Ordinal); foreach (var s in list) if (existing.Add(s.Identity)) _queue.Add(new QueueItem { Song = s });
    PlayAt(_queue.FindIndex(q => q.Song.Identity == first.Identity)); RebuildQueueRows(); }
  private void InitializeAudioExperience() { ApplyAudioPreset(_settings.EqualizerPreset, notify: false); BtnDeskLyrics.ToolTip = "桌面歌词 · 点击显示/隐藏，右键解锁、调字号"; AutomationProperties.SetName(BtnDeskLyrics, "桌面歌词，右键可解锁和调整字号");
    var menu = new ContextMenu(); menu.Opened += (_, _) => { menu.Items.Clear(); void Add(string text, Action act) { var it = new MenuItem { Header = text }; it.Click += (_, _) => act(); menu.Items.Add(it); }
      Add(_deskLyrics?.IsVisible == true ? "隐藏桌面歌词" : "显示桌面歌词", ToggleDesktopLyrics);
      Add(_deskLyrics?.Locked != false ? "解锁歌词 · 可以拖动" : "锁定歌词 · 鼠标穿透", () => { var l = EnsureDesktopLyrics(); l.Show(); l.SetLocked(!l.Locked); UpdateDesktopLyricsButton(); }); menu.Items.Add(new Separator());
      Add("字号加大", () => { var l = EnsureDesktopLyrics(); l.SetFontSize(l.LyricsFontSize + 3); l.Show(); UpdateDesktopLyricsButton(); });
      Add("字号减小", () => { var l = EnsureDesktopLyrics(); l.SetFontSize(l.LyricsFontSize - 3); l.Show(); UpdateDesktopLyricsButton(); });
      Add("恢复默认位置和字号", () => { var l = EnsureDesktopLyrics(); l.SetFontSize(34); var w = SystemParameters.WorkArea; l.Left = w.Left + Math.Max(0, (w.Width - l.Width) / 2); l.Top = w.Bottom - l.Height - 26; SaveDesktopLyricsPrefs();
        l.Show(); UpdateDesktopLyricsButton(); }); }; BtnDeskLyrics.ContextMenu = menu; }
  private DesktopLyricsWindow EnsureDesktopLyrics() { if (_deskLyrics != null) return _deskLyrics; _deskLyrics = new DesktopLyricsWindow(); _deskLyrics.SetFontSize(_settings.DesktopLyricsFontSize);
    _deskLyrics.SetLocked(_settings.DesktopLyricsLocked); _deskLyrics.RestorePlacement(_settings.DesktopLyricsLeft, _settings.DesktopLyricsTop); _deskLyrics.PreferencesChanged += SaveDesktopLyricsPrefs;
    _deskLyrics.IsVisibleChanged += (_, _) => UpdateDesktopLyricsButton(); return _deskLyrics; }
  private void ToggleDesktopLyrics() { var l = EnsureDesktopLyrics(); if (l.IsVisible) l.Hide(); else l.Show(); UpdateDesktopLyricsButton(); }
  private void UpdateDesktopLyricsButton() => BtnDeskLyrics.Foreground = (Brush)FindResource(_deskLyrics?.IsVisible == true ? "Accent" : "Text.Secondary");
  private void SaveDesktopLyricsPrefs() { if (_deskLyrics == null) return; _settings.DesktopLyricsFontSize = _deskLyrics.LyricsFontSize; _settings.DesktopLyricsLocked = _deskLyrics.Locked; _settings.DesktopLyricsLeft = _deskLyrics.Left;
    _settings.DesktopLyricsTop = _deskLyrics.Top; _settings.SaveDeferred(); }
  private bool ApplyAudioPreset(string id, bool notify) { var p = EqualizerPresets.Find(id); try { if (!_engine.SetEqualizer(p.Id) || !_preview.SetEqualizer(p.Id)) throw new InvalidOperationException("音效未就绪");
      _settings.EqualizerPreset = p.Id; if (notify) { _settings.SaveDeferred(); ShowToast("音效已切换：" + p.Name); } return true; } catch (Exception ex) { Logger.Warn("音效切换失败: " + ex.Message); if (notify) ShowToast("音效未切换，请重试"); return false;
    } } private int EffectiveMusicVolume() => _musicMuted || App.Args.Contains("--verify") ? 0 : _settings.MusicVolume;
  private void ApplyMusicVolume() { var vol = EffectiveMusicVolume(); _engine.SetMusicVolume(vol); _preview.SetVolume(vol); if (IconMusicVolume == null) return; IconMusicVolume.Text = vol == 0 ? "\uE74F" : "\uE767";
    var lbl = _musicMuted ? $"取消静音 · 音量 {_settings.MusicVolume}% · M" : $"静音 · 当前音量 {vol}% · M"; BtnMuteMusic.ToolTip = lbl; AutomationProperties.SetName(BtnMuteMusic, lbl); }
  private void PlayExperienceSong(SongEntry song, bool toggleCurrent = true) { if (!_preview.Active && _engine.Current is { } cur && song.Identity == cur.Identity) {
      if (toggleCurrent || !_engine.IsPlaying) BtnPlayPause_Click(this, new RoutedEventArgs()); } else EnqueueAndJump(song); SyncCurrentSongHighlight(); }
  private void OpenSongMenu(SongEntry song, FrameworkElement target, bool fromKey = false) { var menu = new ContextMenu { PlacementTarget = target }; if (fromKey) menu.Placement = PlacementMode.Bottom;
    void Add(string label, Action act) { var it = new MenuItem { Header = label }; it.Click += (_, _) => act(); menu.Items.Add(it); } Add("立即播放", () => PlayExperienceSong(song, toggleCurrent: false)); Add("下一首播放", () => QueueNext(song));
    Add("加入队列末尾", () => Enqueue(song)); menu.Items.Add(new Separator()); var fav = new MenuItem { Header = song.IsFavorite ? "取消喜欢" : "加入喜欢的音乐", IsEnabled = _personal != null }; fav.Click += (_, _) => ToggleFavorite(song);
    menu.Items.Add(fav); var pls = new MenuItem { Header = "加入 / 移出歌单", IsEnabled = _personal != null }; AddPlaylistMenuItems(pls, song); menu.Items.Add(pls); menu.IsOpen = true; }
  private void AddPlaylistMenuItems(ItemsControl menu, SongEntry song) { if (_personal == null) return; foreach (var pl in _personal.Playlists) { var exists = pl.Contains(song.Identity);
      var it = new MenuItem { Header = (exists ? "移出 · " : "加入 · ") + pl.Name };
      it.Click += (_, _) => SavePersonal(p => { if (exists) p.RemoveFromPlaylist(pl.Id, song.Identity); else p.AddToPlaylist(pl.Id, song.Identity); }, exists ? "已从歌单移除" : "已加入歌单"); menu.Items.Add(it); }
    if (_personal.Playlists.Count > 0) menu.Items.Add(new Separator()); var create = new MenuItem { Header = "新建歌单并加入…" };
    create.Click += (_, _) => { if (PromptName("新建歌单") is { } n) SavePersonal(p => p.AddToPlaylist(p.CreatePlaylist(n).Id, song.Identity), "歌单已创建，歌曲已加入"); }; menu.Items.Add(create); }
  private bool MoveQueueNext(QueueItem item, int existingIdx) { if (existingIdx >= 0 && existingIdx == _currentIndex) return false; var curId = (uint)_currentIndex < (uint)_queue.Count ? _queue[_currentIndex].Id : (Guid?)null;
    if (existingIdx >= 0) _queue.RemoveAt(existingIdx); _currentIndex = curId.HasValue ? _queue.FindIndex(q => q.Id == curId.Value) : -1; _queue.Insert(Math.Max(_currentIndex + 1, 0), item); RebuildQueueRows();
    _playbackOrder.PlayNext(item.Song.Identity); return true; } private void QueueNext(SongEntry song) { var idx = _queue.FindIndex(q => q.Song.Identity == song.Identity);
    if (!MoveQueueNext(idx >= 0 ? _queue[idx] : new QueueItem { Song = song }, idx)) ShowToast("这首歌正在播放"); else ShowToast("下一首播放：" + song.Title); }
  private void ResetCloudResults() { ++_cloudRequest; LbCloudOwned.Items.Clear(); LbCloudOnline.Items.Clear(); _cloudSeen.Clear(); _cloudOnlinePage = _cloudOwnedPage = 1;
    PanelCloud.Visibility = _cloudTabMode ? Visibility.Visible : Visibility.Collapsed; BtnCloudMore.Visibility = BtnOwnedMore.Visibility = Visibility.Collapsed; BtnCloudMore.IsEnabled = BtnOwnedMore.IsEnabled = true; }
  private void SwitchRightTab(int tab) { if (Overlay.Visibility != Visibility.Visible) _overlayFocus = Keyboard.FocusedElement; Overlay.Visibility = Visibility.Visible; UpdateStageVisibility(); TabQueue.IsChecked = tab == 0;
    TabLyrics.IsChecked = tab == 1; TabSing.IsChecked = tab == 2; PageQueue.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
    LyricsDrawer.Visibility = PageLyrics.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed; PageSing.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
    if (tab == 2 && !_mic.Running) { var hasMic = MicEngine.ListDevices().Length > 0; BtnMicToggle.IsEnabled = hasMic; TxtMicStatus.Text = hasMic ? "麦克风未开启" : "未检测到可用麦克风。插入有线或 USB 麦克风后，重新打开此面板。"; }
    (tab == 0 ? TabQueue : tab == 1 ? TabLyrics : TabSing).Focus(); }
  private void CloseOverlay() { Overlay.Visibility = Visibility.Collapsed; UpdateStageVisibility(); _overlayFocus?.Focus(); }
  private void ToggleStageMode() { _stageMode = !_stageMode; if (_stageMode) { ShowPlayer(true); CloseOverlay(); ColSidebar.Width = new GridLength(0); PanelSidebar.Visibility = PlayerBar.Visibility = Visibility.Collapsed;
      RowTitle.Height = RowPlayer.Height = new GridLength(0); _beforeFullscreen = WindowAppearance.EnterFullscreen(this); } else { PanelSidebar.Visibility = PlayerBar.Visibility = Visibility.Visible; RowTitle.Height = new GridLength(40);
      RowPlayer.Height = new GridLength(96); if (_beforeFullscreen != null) WindowAppearance.ExitFullscreen(this, _beforeFullscreen); ApplyResponsiveLayout(); } }
  private void ApplyResponsiveLayout() { if (_stageMode) return; var compact = ActualWidth < 1250; var shortWin = ActualHeight < 800; SidebarQuote.Visibility = ActualHeight < 850 ? Visibility.Collapsed : Visibility.Visible;
    TxtSourceStatus.Visibility = shortWin ? Visibility.Collapsed : Visibility.Visible; SidebarBrand.Margin = new Thickness(2, 0, 0, shortWin ? 14 : 30); PlaylistCaption.Margin = new Thickness(8, shortWin ? 14 : 26, 0, 9);
    foreach (var nav in new[] { NavHome, NavLibrary, NavArtists, NavAlbums, NavFavorites, NavPlayer, NavStage, NavCloud, BtnSettings }) { nav.MinHeight = shortWin ? 36 : 44;
      nav.Padding = new Thickness(12, shortWin ? 7 : 11, 12, shortWin ? 7 : 11); } ColSidebar.Width = new GridLength(compact ? 174 : 200);
    var right = (LibraryPage.Visibility == Visibility.Visible || BrowsePage.Visibility == Visibility.Visible) && ActualWidth >= 1200; ColRight.Width = new GridLength(right ? (compact ? 250 : 290) : 0);
    PanelRight.Visibility = right ? Visibility.Visible : Visibility.Collapsed; SldMusicVolume.Visibility = ActualWidth < 1230 ? Visibility.Collapsed : Visibility.Visible;
    BtnVolumePopup.Visibility = ActualWidth < 1230 ? Visibility.Visible : Visibility.Collapsed; ColNowPlaying.Width = new GridLength(compact ? 180 : 220);
    LibraryPage.Margin = BrowsePage.Margin = new Thickness(compact ? 24 : 30, 25, compact ? 24 : 30, 0); Drawer.MaxHeight = Math.Max(300, ActualHeight - 80); UpdateListViewport(); }
  private void UpdatePlaybackControls() { var cur = _engine.Current != null; BtnPrev.IsEnabled = BtnNext.IsEnabled = _queue.Count > 0 || _preview.Active;
    BtnPlayPause.IsEnabled = cur || _queue.Count > 0 || _allSongs.Count > 0 || _preview.Active; SldProgress.IsEnabled = cur || _preview.Active; BtnMv.IsEnabled = _engine.Current?.HasMv == true;
    BtnLyricsOffsetMinus.IsEnabled = BtnLyricsOffsetPlus.IsEnabled = _lyrics is { IsEmpty: false }; UpdateFavoriteNowGlyph(); }
  private void StartSleepTimer(int mins) { CancelSleepFade(); _sleepAt = DateTime.Now.AddMinutes(mins); _sleepAfterCurrent = false; _sleepTick.Start(); BtnSleep.Foreground = (Brush)FindResource("Accent");
    ShowToast($"睡眠定时：{mins} 分钟后轻声停止"); }
  private void OnSleepTick(object? sender, EventArgs e) { if (_sleepAt == null) { _sleepTick.Stop(); return; } var left = _sleepAt.Value - DateTime.Now;
    if (left > TimeSpan.Zero) { BtnSleep.ToolTip = $"睡眠定时 · 剩约 {Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} 分钟（到点轻声停止）"; return; } _sleepAt = null; _sleepTick.Stop(); _ = FadeOutAndStopAsync(); }
  private async Task FadeOutAndStopAsync() { CancelSleepFade(); using var fade = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token); _sleepFadeCts = fade;
    var (req, pReq, pUrl, song, vol) = (_playRequest, _previewRequest, _preview.CurrentUrl, _engine.Current, EffectiveMusicVolume()); ShowToast("睡眠时间到，轻声停止…");
    try { for (var i = 14; i >= 0; i--) { fade.Token.ThrowIfCancellationRequested(); if (req != _playRequest || pReq != _previewRequest || _preview.CurrentUrl != pUrl || !ReferenceEquals(_engine.Current, song)) return;
        if (pUrl != null) _preview.SetVolume(vol * i / 14); else _engine.SetMusicVolume(vol * i / 14); await Task.Delay(280, fade.Token); }
      if (req == _playRequest && pReq == _previewRequest && !fade.IsCancellationRequested) { if (pUrl != null) _preview.Stop(); else _engine.Pause(); } } catch (OperationCanceledException) { }
    finally { if (ReferenceEquals(_sleepFadeCts, fade)) { _sleepFadeCts = null; if (!_closingCts.IsCancellationRequested) ApplyMusicVolume(); }
      if (!_closingCts.IsCancellationRequested && _sleepAt == null && !_sleepAfterCurrent) { BtnSleep.Foreground = (Brush)FindResource("Text.Secondary"); BtnSleep.ToolTip = "睡眠定时"; } } }
  private void CancelSleepFade() { if (_sleepFadeCts is not { } f) return; _sleepFadeCts = null; f.Cancel(); if (!_closingCts.IsCancellationRequested) ApplyMusicVolume(); }
  private void CancelAfterCurrentSleep() { if (!_sleepAfterCurrent) return; _sleepAfterCurrent = false; if (_sleepAt == null) { BtnSleep.Foreground = (Brush)FindResource("Text.Secondary"); BtnSleep.ToolTip = "睡眠定时"; } }
  private void ShowToast(string msg) => Dispatcher.BeginInvoke(() => { TxtToast.Text = msg; ToastBorder.Visibility = Visibility.Visible; _toastTimer.Stop(); _toastTimer.Start(); });
  private void NavHome_Click(object s, RoutedEventArgs e) => ShowLibrary("home"); private void NavLibrary_Click(object s, RoutedEventArgs e) => ShowLibrary("all");
  private void NavFavorites_Click(object s, RoutedEventArgs e) => ShowLibrary("favorites"); private void NavArtists_Click(object s, RoutedEventArgs e) => ShowBrowseArtists();
  private void NavAlbums_Click(object s, RoutedEventArgs e) => ShowBrowseAlbums(); private void NavPlayer_Click(object s, RoutedEventArgs e) => ShowPlayer(false);
  private void NavStage_Click(object s, RoutedEventArgs e) => ShowPlayer(true); private void BtnShuffle_Click(object s, RoutedEventArgs e) => ToggleShuffleMode();
  private void BtnRepeat_Click(object s, RoutedEventArgs e) => CycleRepeatMode(); private void BtnMinimize_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
  private void BtnMaximize_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; private void BtnClose_Click(object s, RoutedEventArgs e) => Close();
  private void BtnExitStage_Click(object s, RoutedEventArgs e) { if (_stageMode) ToggleStageMode(); else ShowLibrary("home"); } private void BtnCloseOverlay_Click(object s, RoutedEventArgs e) => CloseOverlay();
  private void Overlay_MouseDown(object s, MouseButtonEventArgs e) { if (e.OriginalSource == Overlay) CloseOverlay(); }
  private void Window_SizeChanged(object s, SizeChangedEventArgs e) { if (_uiReady) ApplyResponsiveLayout(); } private void LibraryScroll_SizeChanged(object s, SizeChangedEventArgs e) => UpdateListViewport();
  private void TabQueue_Click(object s, RoutedEventArgs e) => SwitchRightTab(0); private void TabLyrics_Click(object s, RoutedEventArgs e) => SwitchRightTab(1); private void TabSing_Click(object s, RoutedEventArgs e) => SwitchRightTab(2);
  private void BtnStageMode_Click(object s, RoutedEventArgs e) => ToggleStageMode(); private void BtnDeskLyrics_Click(object s, RoutedEventArgs e) => ToggleDesktopLyrics();
  private void BtnTrackAcc_Click(object s, RoutedEventArgs e) => _engine.SetTrack(AudioTrack.Accompaniment); private void BtnTrackOrig_Click(object s, RoutedEventArgs e) => _engine.SetTrack(AudioTrack.Original);
  private void BtnLyricsOffsetPlus_Click(object s, RoutedEventArgs e) => _lyricsAdjustMs += 200; private void BtnLyricsOffsetMinus_Click(object s, RoutedEventArgs e) => _lyricsAdjustMs -= 200;
  private void BtnNext_Click(object s, RoutedEventArgs e) { if (_preview.Active) _preview.Stop(); else Next(); }
  private void BtnPrev_Click(object s, RoutedEventArgs e) { if (_preview.Active) _preview.Stop(); else Prev(); }
  private void BtnClearSearch_Click(object s, RoutedEventArgs e) { TxtSearch.Clear(); TxtSearch.Focus(); } private void TxtArtistSearch_TextChanged(object s, TextChangedEventArgs e) => ApplyArtistFilter();
  private void BtnClearArtistSearch_Click(object s, RoutedEventArgs e) { TxtArtistSearch.Text = ""; TxtArtistSearch.Focus(); } private void BtnBackArtists_Click(object s, RoutedEventArgs e) => ShowBrowseArtists();
  private void BtnBackAlbums_Click(object s, RoutedEventArgs e) => ShowBrowseAlbums(); private void BtnArtistPlayAll_Click(object s, RoutedEventArgs e) => PlayCollectionSongs(_artistSongs.Select(r => r.Entry));
  private void BtnAlbumPlayAll_Click(object s, RoutedEventArgs e) => PlayCollectionSongs(_albumTracks.Select(r => r.Entry)); private void BtnPlayCollection_Click(object s, RoutedEventArgs e) => PlayCollectionSongs(_matchedSongs);
  private void BtnPlaySong_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is SongEntry song) PlayExperienceSong(song); }
  private void BtnHistoryChip_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is SongEntry song) EnqueueAndJump(song); }
  private void BtnEnqueue_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is SongEntry song) Enqueue(song); }
  private void BtnBrowseEnqueue_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is EntitySongRow r) Enqueue(r.Entry); }
  private void BtnAlbumCard_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is AlbumItem it) OpenAlbum(it); } private async void BtnCloudMore_Click(object s, RoutedEventArgs e) => await CloudSearchAsync("online");
  private async void BtnOwnedMore_Click(object s, RoutedEventArgs e) => await CloudSearchAsync("owned");
  private async void BtnPreviewCloud_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is CloudHit h) await StartCloudPreviewAsync(h); }
  private void RbNas_Checked(object s, RoutedEventArgs e) { if (_bootingMode != SourceMode.Nas && IsLoaded) _ = ConnectAndLoadNasAsync(silent: false); }
  private void RbLocal_Checked(object s, RoutedEventArgs e) { if (_bootingMode != SourceMode.Local && IsLoaded) _ = LoadLibraryAsync(SourceMode.Local); }
  private void CmbSongSort_SelectionChanged(object s, SelectionChangedEventArgs e) { if (_uiReady) { ApplyFilter(); LbSongs.SelectedItem = null; } }
  private void BtnCapabilityFilter_Click(object s, RoutedEventArgs e) { if (s is Button { Tag: string f }) { _capabilityFilter = f; ApplyFilter(); LibraryScroll.ScrollToTop(); } }
  private void LbArtists_SelectionChanged(object s, SelectionChangedEventArgs e) { if (_browseView == "artistList" && e.AddedItems is [ArtistItem it, ..]) OpenArtist(it); }
  private void BtnNewPlaylist_Click(object s, RoutedEventArgs e) { if (PromptName("新建歌单") is { } n) SavePersonal(p => p.CreatePlaylist(n), "歌单已创建，去曲库添加音乐吧"); }
  private void BtnFavoriteSong_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is SongEntry song) ToggleFavorite(song); }
  private void BtnFavoriteNow_Click(object s, RoutedEventArgs e) { if (_engine.Current is { } song) ToggleFavorite(song); }
  private void BtnBrowseFavorite_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is EntitySongRow r) ToggleFavorite(r.Entry); }
  private void Song_MouseRightButtonUp(object s, MouseButtonEventArgs e) { if (s is FrameworkElement { DataContext: SongEntry song } el) { LbSongs.SelectedItem = song; OpenSongMenu(song, el); e.Handled = true; } }
  private void BtnPlaylistSong_Click(object s, RoutedEventArgs e) { if (s is not Button { Tag: SongEntry song } btn || _personal == null) return; var menu = new ContextMenu { PlacementTarget = btn, Placement = PlacementMode.Bottom };
    AddPlaylistMenuItems(menu, song); menu.IsOpen = true; }
  private void BtnTabCloud_Click(object s, RoutedEventArgs e) { ShowLibrary("all"); _cloudTabMode = true; LbSongs.Visibility = FeaturedSongs.Visibility = FeaturedHeading.Visibility = LibraryEmpty.Visibility = Visibility.Collapsed;
    PanelCloud.Visibility = TxtLibraryMessage.Visibility = Visibility.Visible; TxtSearchHint.Text = "搜索家里的音乐目录与线上音源";
    TxtLibraryMessage.Text = _nas == null ? "未连 NAS：内置直连酷我/咪咕/QQ 搜索，酷我和 QQ 可以试听；连上 NAS 后可一键入库。" : "同时搜索家里的音乐目录和线上音源，试听后可入库。"; SetActiveNav(NavCloud); UpdateLibraryPresentation(); TxtSearch.Focus(); }
  private async void BtnIngestNow_Click(object s, RoutedEventArgs e) { if (_previewHit is not { InLibrary: false } hit) return; BtnIngestNow.IsEnabled = false; BtnIngestNow.Content = "入库中…"; var ok = await DownloadCloudAsync(hit);
    BtnIngestNow.Content = ok ? "已入库 ✓" : "入库到家里曲库"; BtnIngestNow.IsEnabled = !ok; }
  private async void BtnDownloadCloud_Click(object s, RoutedEventArgs e) { if (s is not Button { Tag: CloudHit hit } btn) return; btn.IsEnabled = false; try { await DownloadCloudAsync(hit); } finally { btn.IsEnabled = true; } }
  private async void BtnRefresh_Click(object s, RoutedEventArgs e) { if ((RbNas.IsChecked == true || HasNasConfig) && _nas != null) { if (!await ConnectAndLoadNasAsync(silent: false)) return; }
    else await LoadLibraryAsync(SourceMode.Local); ShowToast("曲库已刷新"); }
  private void TxtSearch_TextChanged(object s, TextChangedEventArgs e) { if (!_uiReady) return; TxtSearchHint.Visibility = TxtSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; _searchDebounce.Stop();
    if (TxtSearch.Text.Trim().Length == 0) { ResetCloudResults(); ApplyFilter(); } else _searchDebounce.Start(); }
  private void TxtSearch_KeyDown(object s, KeyEventArgs e) { if (e.Key != Key.Enter) return; _searchDebounce.Stop(); ApplyFilter();
    if (LbSongs.Visibility == Visibility.Visible && LbSongs.Items.Count > 0) LbSongs.ScrollIntoView(LbSongs.Items[0]); if (TxtSearch.Text.Trim().Length > 0) _ = CloudSearchAsync(""); e.Handled = true; }
  private static bool FromButton(object src) { for (var cur = src as DependencyObject; cur != null; cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur)) if (cur is ButtonBase) return true;
    return false; }
  private void LbSongs_MouseDoubleClick(object s, MouseButtonEventArgs e) { if (!FromButton(e.OriginalSource) && ((ListBox)s).SelectedItem is SongEntry song) EnqueueAndJump(song); }
  private void LbBrowseSongs_MouseDoubleClick(object s, MouseButtonEventArgs e) { if (!FromButton(e.OriginalSource) && ((ListBox)s).SelectedItem is EntitySongRow r) PlayExperienceSong(r.Entry); }
  private void LbSongs_PreviewKeyDown(object s, KeyEventArgs e) { if (Keyboard.FocusedElement is ButtonBase || LbSongs.SelectedItem is not SongEntry song) return;
    if (e.Key == Key.Enter) { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Enqueue(song); else PlayExperienceSong(song); e.Handled = true; }
    else if (e.Key == Key.Apps || (e.Key == Key.F10 || e.SystemKey == Key.F10) && Keyboard.Modifiers == ModifierKeys.Shift) {
      OpenSongMenu(song, (LbSongs.ItemContainerGenerator.ContainerFromItem(song) as FrameworkElement) ?? LbSongs, fromKey: true); e.Handled = true; } }
  private void LbBrowseSongs_PreviewKeyDown(object s, KeyEventArgs e) { if (Keyboard.FocusedElement is not ButtonBase && ((ListBox)s).SelectedItem is EntitySongRow r && e.Key == Key.Enter) {
      if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Enqueue(r.Entry); else PlayExperienceSong(r.Entry); e.Handled = true; } }
  private void BtnQueueTop_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is QueueRow row && _queue.IndexOf(row.Item) is >= 0 and var idx) MoveQueueNext(row.Item, idx); }
  private void BtnQueueRemove_Click(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.Tag is not QueueRow row) return; var idx = _queue.IndexOf(row.Item); if (idx < 0) return; var wasCur = idx == _currentIndex;
    _queue.RemoveAt(idx); if (idx < _currentIndex) _currentIndex--; if (wasCur) { ++_playRequest; ++_lyricsRequest; _preparingSong = false; if (_queue.Count > 0) PlayAt(Math.Min(idx, _queue.Count - 1)); else { _currentIndex = -1;
        _engine.Stop(); ClearNowPlaying(); } } RebuildQueueRows(); }
  private void QueueItem_MouseDown(object s, MouseButtonEventArgs e) { if (e.ClickCount == 2 && (s as FrameworkElement)?.DataContext is QueueRow row && _queue.IndexOf(row.Item) is >= 0 and var i) { PlayAt(i); e.Handled = true; } }
  private void BtnClearQueue_Click(object s, RoutedEventArgs e) { ++_playRequest; ++_lyricsRequest; CancelSleepFade(); _resumeIdentity = null; _resumePosMs = 0; _playbackOrder.Clear(); _preparingSong = false; _queue.Clear();
    _currentIndex = -1; _engine.Stop(); ClearNowPlaying(); RebuildQueueRows(); UpdateStageVisibility(); }
  private void BtnPlayPause_Click(object s, RoutedEventArgs e) { if (_preview.Active) { _preview.TogglePause(); return; } if (_engine.Current == null || _currentIndex < 0) { if (_queue.Count > 0) PlayAt(ResumeStartIndex());
      else BtnPlayCollection_Click(s, e); } else _engine.TogglePause(); } private void SldProgress_DragStarted(object s, DragStartedEventArgs e) => _scrubbing = true;
  private void SldProgress_DragCompleted(object s, DragCompletedEventArgs e) { _scrubbing = false; SeekFromSlider(); }
  private void SldProgress_PreviewMouseLeftButtonUp(object s, MouseButtonEventArgs e) { if (!_scrubbing) SeekFromSlider(); }
  private void SeekFromSlider() { if (_preview.Active) { if (_preview.LengthMs > 0) _preview.Seek((long)(SldProgress.Value / 1000.0 * _preview.LengthMs)); }
    else if (_engine.DurationMs > 0) _engine.Seek((long)(SldProgress.Value / 1000.0 * _engine.DurationMs)); }
  private void SldMusicVolume_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e) { if (_engine == null) return; CancelSleepFade(); _musicMuted = false; _settings.MusicVolume = (int)e.NewValue; ApplyMusicVolume();
    if (_uiReady) _settings.SaveDeferred(); } private void BtnMuteMusic_Click(object s, RoutedEventArgs e) => ToggleMusicMute();
  private void ToggleMusicMute() { CancelSleepFade(); _musicMuted = !_musicMuted; ApplyMusicVolume(); ShowToast(_musicMuted ? "音乐已静音" : $"已恢复音量 {_settings.MusicVolume}%"); }
  private void BtnVolumePopup_Click(object s, RoutedEventArgs e) { var slider = new Slider { Minimum = 0, Maximum = 100, Width = 164, Value = SldMusicVolume.Value, Margin = new Thickness(2, 8, 2, 2) };
    AutomationProperties.SetName(slider, "音乐音量"); var lbl = new TextBlock { Text = $"音乐音量 · {(int)slider.Value}%", FontSize = 12 }; slider.ValueChanged += (_, _) => { SldMusicVolume.Value = slider.Value;
      lbl.Text = $"音乐音量 · {(int)slider.Value}%"; }; var menu = new ContextMenu { PlacementTarget = BtnVolumePopup, Placement = PlacementMode.Top };
    menu.Items.Add(new MenuItem { Header = new StackPanel { Children = { lbl, slider } }, StaysOpenOnClick = true }); menu.IsOpen = true; slider.Focus(); }
  private void BtnMv_Click(object s, RoutedEventArgs e) { _settings.ShowMv = !_settings.ShowMv; _settings.SaveDeferred(); UpdateStageVisibility(); ShowToast(_settings.ShowMv ? "已开启 MV（在 K 歌舞台内嵌显示）" : "已关闭 MV 画面"); }
  private void PageLyrics_SelectionChanged(object s, SelectionChangedEventArgs e) { if (_lyricsSelecting || _lyrics is not { IsEmpty: false } || PageLyrics.SelectedIndex is not (>= 0 and var idx) || idx >= _lyrics.Lines.Count) return;
    if (_preview.Active) _preview.Seek(Math.Max(_lyrics.Lines[idx].TimeMs, 0)); else if (_engine.Current is { } cur) _engine.Seek(Math.Max(_lyrics.Lines[idx].TimeMs + cur.LyricsOffsetMs + _lyricsAdjustMs, 0)); }
  private void BtnMicToggle_Click(object s, RoutedEventArgs e) { if (_mic.Running) { _mic.Stop(); BtnMicToggle.Content = "打开麦克风"; TxtMicStatus.Text = "麦克风未开启"; BarMicLevel.Width = 0; return; } try {
      _mic.Start(_settings.MicDeviceId, _settings.MicVolume, _settings.EchoAmount); BtnMicToggle.Content = "关闭麦克风"; TxtMicStatus.Text = $"已开启：{_mic.DeviceName}\n对着麦唱吧，人声会混响后从音箱出"; ShowToast("麦克风已开启"); }
    catch (Exception ex) { ShowToast("麦克风启动失败：" + ex.Message); } }
  private void SldMicVolume_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e) { _mic.SetVolume((int)e.NewValue); _settings.MicVolume = (int)e.NewValue; if (_uiReady) _settings.SaveDeferred(); }
  private void SldEcho_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e) { _mic.SetEcho((int)e.NewValue); _settings.EchoAmount = (int)e.NewValue; if (_uiReady) _settings.SaveDeferred(); }
  private void BtnSettings_Click(object s, RoutedEventArgs e) { var before = (_settings.ServerUrl, _settings.ExternalUrl, _settings.AuthUsername, _settings.AuthPassword, _settings.LocalRoot, _settings.MicDeviceId, _settings.PreferNas);
    new SettingsWindow(_settings) { Owner = this }.ShowDialog(); _settings.Save(); if (_mic.Running && _settings.MicDeviceId != before.MicDeviceId) try { _mic.Start(_settings.MicDeviceId, _settings.MicVolume, _settings.EchoAmount); }
    catch (Exception ex) { ShowToast("麦克风切换失败：" + ex.Message); }
    if (AppSettings.NormalizeUrl(_settings.ServerUrl) != AppSettings.NormalizeUrl(before.ServerUrl) || _settings.LocalRoot != before.LocalRoot || _settings.PreferNas != before.PreferNas ||
        AppSettings.NormalizeExternalUrl(_settings.ExternalUrl) != AppSettings.NormalizeExternalUrl(before.ExternalUrl) || _settings.AuthUsername != before.AuthUsername || _settings.AuthPassword != before.AuthPassword) {
      ++_libraryRequest; ++_playRequest; ++_previewRequest; _preparingSong = false; ResetCloudResults(); _nas?.Dispose(); _nas = HasNasConfig ? CreateNasClient() : null; _nasSearchBroken = false;
      if (HasNasConfig && (_settings.PreferNas || !Directory.Exists(_settings.LocalRoot))) _ = ConnectAndLoadNasAsync(silent: false);
      else if (_settings.LocalRoot is { Length: > 0 } && Directory.Exists(_settings.LocalRoot)) _ = LoadLibraryAsync(SourceMode.Local);
      else { _allSongs.Clear(); _index = new([]); FeaturedSongs.ItemsSource = null; ApplyFilter(); SetSourceStatus("曲库未连接 · 线上直连可用", "搜索即试听"); } } }
  private void BtnSleep_Click(object s, RoutedEventArgs e) { var menu = new ContextMenu { PlacementTarget = BtnSleep, Placement = PlacementMode.Bottom }; foreach (var mins in new[] { 15, 30, 60, 90 }) { var m = mins;
      var it = new MenuItem { Header = $"{m} 分钟后轻声停止" }; it.Click += (_, _) => StartSleepTimer(m); menu.Items.Add(it); } var after = new MenuItem { Header = "播完当前这首就停" }; after.Click += (_, _) => { CancelSleepFade();
      _sleepAfterCurrent = true; _sleepAt = null; _sleepTick.Stop(); BtnSleep.Foreground = (Brush)FindResource("Accent"); BtnSleep.ToolTip = "睡眠定时 · 播完当前这首就停"; ShowToast("睡眠定时：播完当前这首就停"); }; menu.Items.Add(after);
    if (_sleepAt != null || _sleepAfterCurrent || _sleepFadeCts != null) { var off = new MenuItem { Header = "取消睡眠定时" }; off.Click += (_, _) => { CancelSleepFade(); _sleepAt = null; _sleepAfterCurrent = false; _sleepTick.Stop();
        BtnSleep.Foreground = (Brush)FindResource("Text.Secondary"); BtnSleep.ToolTip = "睡眠定时"; ShowToast("睡眠定时已取消"); }; menu.Items.Add(new Separator()); menu.Items.Add(off); } menu.IsOpen = true; }
  private void BtnAudioEffects_Click(object s, RoutedEventArgs e) { var dlg = CreateModalDialog("声音与音效", 460, 470, out var panel); panel.Children.Add(new TextBlock { Text = "让音乐更合耳意", FontSize = 24, Margin = new Thickness(0, 0, 0, 10) });
    panel.Children.Add(new TextBlock { Text = "听歌、原唱与伴奏统一生效。预留增益余量，切换后响度可能稍有变化。", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Text.Secondary"), Margin = new Thickness(0, 0, 0, 16) });
    var opts = new List<RadioButton>(); var updating = false; foreach (var p in EqualizerPresets.All) {
      var rb = new RadioButton { Content = p.Name, GroupName = "AudioPreset", IsChecked = _settings.EqualizerPreset == p.Id, Tag = p.Id, Foreground = (Brush)FindResource("Text.Primary"), FontSize = 15, Padding = new Thickness(8), Margin = new Thickness(0, 3, 0, 3), MinHeight = 35 };
      AutomationProperties.SetAutomationId(rb, "Eq_" + p.Id); rb.Checked += (_, _) => { if (updating) return; var prev = _settings.EqualizerPreset; if (!ApplyAudioPreset(p.Id, notify: true)) { ApplyAudioPreset(prev, notify: false);
          updating = true; try { foreach (var o in opts) o.IsChecked = Equals(o.Tag, prev); } finally { updating = false; } } }; opts.Add(rb); panel.Children.Add(rb); }
    var done = new Button { Content = "完成", Style = (Style)FindResource("Btn.Primary"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), IsCancel = true }; done.Click += (_, _) => dlg.Close();
    panel.Children.Add(done); dlg.ShowDialog(); } private void BtnKeyboardHelp_Click(object s, RoutedEventArgs e) => ShowKeyboardHelp();
  private void ShowKeyboardHelp() { var dlg = CreateModalDialog("JRoom · 键盘快捷键", 490, 590, out var panel); panel.Margin = new Thickness(28);
    panel.Children.Add(new TextBlock { Text = "让操作跟上旋律", FontSize = 25, Margin = new Thickness(0, 0, 0, 8) });
    panel.Children.Add(new TextBlock { Text = "输入文字时，字母与方向键留给输入框。", Foreground = (Brush)FindResource("Text.Secondary"), Margin = new Thickness(0, 0, 0, 20) });
    foreach (var (k, act) in new[] { ("空格", "播放 / 暂停"), ("← / →", "后退 / 前进 5 秒"), ("Ctrl + ↑ / ↓", "调节音乐音量"), ("N / P", "下一首 / 上一首"),
      ("M", "静音 / 恢复音量"), ("Ctrl + K", "搜索歌曲"), ("Ctrl + L", "定位正在播放的歌曲"), ("Enter / Ctrl + Enter", "播放所选歌曲 / 加入队列"), ("F11 / Esc", "全屏演唱 / 返回"), ("Ctrl + /", "打开快捷键帮助") }) { var row = new Grid { Margin = new Thickness(0, 0, 0, 13) };
      row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.Children.Add(new TextBlock { Text = k, Foreground = (Brush)FindResource("Accent") });
      var desc = new TextBlock { Text = act }; Grid.SetColumn(desc, 1); row.Children.Add(desc); panel.Children.Add(row); }
    var close = new Button { Content = "知道了", IsCancel = true, Style = (Style)FindResource("Btn.Primary"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) }; close.Click += (_, _) => dlg.Close();
    panel.Children.Add(close); dlg.ShowDialog(); }
  private void LocateCurrentSong() { if (_engine.Current is not { } cur) { ShowToast("还没有正在播放的歌曲"); return; } ShowLibrary("all"); _capabilityFilter = "all"; ApplyFilter();
    if (_index.Find(cur.Identity) is { } s) { LbSongs.SelectedItem = s; LbSongs.ScrollIntoView(s); LbSongs.Focus(); } else { SwitchRightTab(0); if (_queueRows.FirstOrDefault(r => r.IsCurrent) is { } r) LbQueue.ScrollIntoView(r); } }
  private void Window_PreviewKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { if (Overlay.Visibility == Visibility.Visible) { CloseOverlay(); e.Handled = true; return; } if (_previewInPlayer) { _preview.Stop();
        e.Handled = true; return; } if (BrowsePage.Visibility == Visibility.Visible && BackBrowseDetail()) { e.Handled = true; return; } if (_stageMode) { ToggleStageMode(); e.Handled = true; return; } }
    if (e.Key == Key.F11) { ToggleStageMode(); e.Handled = true; return; } if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.K) { if (LibraryPage.Visibility != Visibility.Visible) ShowLibrary("all"); TxtSearch.Focus();
      TxtSearch.SelectAll(); e.Handled = true; return; } if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemQuestion) { ShowKeyboardHelp(); e.Handled = true; return; }
    if (BlocksShortcut(e.OriginalSource as DependencyObject) || BlocksShortcut(Keyboard.FocusedElement as DependencyObject)) return; var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
    if (Keyboard.Modifiers == ModifierKeys.Control) { switch (key) { case Key.Left: BtnPrev_Click(sender, e); break; case Key.Right: BtnNext_Click(sender, e); break;
        case Key.Up: SldMusicVolume.Value = Math.Clamp(SldMusicVolume.Value + 5, 0, 100); break; case Key.Down: SldMusicVolume.Value = Math.Clamp(SldMusicVolume.Value - 5, 0, 100); break; case Key.L: LocateCurrentSong(); break;
        default: return; } e.Handled = true; return; } if (Keyboard.Modifiers != ModifierKeys.None) return; switch (key) { case Key.Space: BtnPlayPause_Click(sender, e); break; case Key.Left: SeekBy(-5000); break;
      case Key.Right: SeekBy(5000); break; case Key.N: BtnNext_Click(sender, e); break; case Key.P: BtnPrev_Click(sender, e); break; case Key.M: ToggleMusicMute(); break; default: return; } e.Handled = true; }
  private static bool BlocksShortcut(DependencyObject? n) { while (n != null) { if (n is TextBoxBase or PasswordBox or Slider or ComboBox or ComboBoxItem or ButtonBase) return true;
      n = n is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(n) : LogicalTreeHelper.GetParent(n); } return false; }
  private void SeekBy(long deltaMs) { if (_preview.Active) _preview.Seek(Math.Max(0, _preview.PositionMs + deltaMs)); else _engine.Seek(Math.Max(0, _engine.PositionMs + deltaMs)); }
  private void Window_Drop(object sender, DragEventArgs e) { if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return; var files = new List<string>();
    foreach (var p in paths) { try { if (Directory.Exists(p)) files.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories).Where(f => AudioExts.Contains(Path.GetExtension(f))).Take(300));
        else if (File.Exists(p) && AudioExts.Contains(Path.GetExtension(p))) files.Add(p); } catch { } } if (files.Count == 0) { ShowToast("拖进来的没有音频文件（支持 mp3/flac/wav/m4a 等）"); return; }
    var existing = _queue.Select(q => q.Song.Identity).ToHashSet(StringComparer.Ordinal); var added = 0; foreach (var file in files) { var full = Path.GetFullPath(file); var dir = Path.GetDirectoryName(full) ?? "";
      var stem = Path.GetFileNameWithoutExtension(full); var dash = stem.IndexOf(" - ", StringComparison.Ordinal); var (artist, title) = dash > 0 ? (stem[..dash].Trim(), stem[(dash + 3)..].Trim()) : ("", stem);
      var lrc = Path.Combine(dir, stem + ".lrc"); var cover = new[] { Path.Combine(dir, stem + ".jpg"), Path.Combine(dir, stem + ".png"), Path.Combine(dir, "cover.jpg") }.FirstOrDefault(File.Exists);
      var song = new SongEntry { Key = full, Source = SongSource.Local, Artist = artist, Title = title, Original = full, Lyrics = File.Exists(lrc) ? lrc : null, CoverPath = cover, AssetsVerified = true, };
      if (!existing.Add(song.Identity)) continue; _queue.Add(new QueueItem { Song = song }); added++; } RebuildQueueRows(); ShowToast($"拖入 {added} 首本地音乐，已加入队列"); if (added > 0 && _currentIndex < 0) PlayAt(_queue.Count - added); }
  private void Window_Closing(object? sender, CancelEventArgs e) { ++_playRequest; ++_lyricsRequest; ++_libraryRequest; ++_cloudRequest; ++_previewRequest; _closingCts.Cancel(); _sleepFadeCts?.Cancel(); _personalRetryTimer?.Stop();
    _personalPushCts?.Cancel(); _uiClock.Stop(); _sleepTick.Stop(); try { _deskLyrics?.Close(); } catch { } try { _settings.LastQueue = _queue.Select(q => q.Song.Identity).ToList();
      _settings.LastIndex = _currentIndex >= 0 ? _currentIndex : _resumeIdentity == null ? -1 : _queue.FindIndex(q => q.Song.Identity == _resumeIdentity);
      _settings.LastPosMs = _engine.Current != null && _currentIndex >= 0 ? _engine.PositionMs : _resumeIdentity != null ? _resumePosMs + 3000 : 0; } catch { } try { _settings.Save(); _preview.Dispose(); _mic.Dispose(); _engine.Dispose();
      _nas?.Dispose(); _smtc.Dispose(); } catch { } } }
