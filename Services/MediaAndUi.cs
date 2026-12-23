using System.Collections.Concurrent; using System.IO; using System.Runtime.InteropServices; using System.Security.Cryptography; using System.Text; using System.Windows; using System.Windows.Controls; using System.Windows.Documents;
using System.Windows.Input; using System.Windows.Interop; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using KaraokeRoom.PlayerWin.Core; using KaraokeRoom.PlayerWin.Models;
using Windows.Media; using Windows.Storage.Streams;
namespace KaraokeRoom.PlayerWin.Services;
public static class MediaCache { private static readonly ConcurrentDictionary<string, BitmapImage?> ImgCache = new(StringComparer.Ordinal);
  private static readonly ConcurrentDictionary<string, Task<byte[]?>> InFlight = new(StringComparer.Ordinal); private static readonly SemaphoreSlim Gate = new(8, 8);
  private static readonly string DiskDir = Path.Combine(Logger.LocalCacheDir, "img"); private static volatile NasClient? _nas; private static Dispatcher? _ui;
  public static void BindContext(NasClient? nas, Dispatcher ui) { _nas = nas; _ui = ui; } public static BitmapImage? GetCached(SongEntry s, bool stage = false) => (s.CoverUrl ?? s.CoverPath) is { }
  k && ImgCache.TryGetValue($"{(stage ? 512 : 160)}:{k}", out var v) ? v : null;
  public static Task<BitmapImage?> LoadSongAsync(SongEntry s, NasClient? nas, bool stage = true) => LoadBitmapAsync(s.CoverUrl ?? s.CoverPath, s.CoverPath, s.CoverUrl, null, null, nas ?? _nas, stage ? 512 : 160);
  public static void RequestSong(SongEntry s, bool stage, Action<BitmapImage> onReady) { if (GetCached(s, stage) is { } hit) { onReady(hit); return; }
    Schedule(s.CoverUrl ?? s.CoverPath, s.CoverPath, s.CoverUrl, null, null, stage ? 512 : 160, onReady); }
  public static void RequestUrl(string url, int width, Action<BitmapImage> onReady) { if (ImgCache.TryGetValue($"{width}:{url}", out var hit) && hit != null) { onReady(hit); return; } Schedule(url, null, url, null, null, width, onReady);
  }
  public static void RequestCloud(string artist, string title, string? directUrl, Action<BitmapImage> onReady) { var key = !string.IsNullOrWhiteSpace(directUrl) ? directUrl : $"kw:{artist.Trim()}\n{title.Trim()}";
    if (ImgCache.TryGetValue($"200:{key}", out var hit) && hit != null) { onReady(hit); return; } Schedule(key, null, directUrl, artist, title, 200, onReady); }
  private static void Schedule(string? key, string? localPath, string? url, string? artist, string? title, int width, Action<BitmapImage> onReady) { if (key == null || _ui is not { } ui) return; var nas = _nas;
    _ = Task.Run(async () => { var img = await LoadBitmapAsync(key, localPath, url, artist, title, nas, width).ConfigureAwait(false); if (img != null) _ = ui.BeginInvoke(() => onReady(img), DispatcherPriority.Background); }); }
  private static async Task<BitmapImage?> LoadBitmapAsync(string? rawKey, string? localPath, string? url, string? artist, string? title, NasClient? nas, int width) { if (string.IsNullOrWhiteSpace(rawKey)) return null;
    var memKey = $"{width}:{rawKey}"; if (ImgCache.TryGetValue(memKey, out var hit)) return hit; var bytes = await InFlight.GetOrAdd(rawKey, _ => FetchBytesAsync(rawKey, localPath, url, artist, title, nas)).ConfigureAwait(false);
    BitmapImage? img = null; if (bytes is { Length: > 0 }) { try { using var ms = new MemoryStream(bytes); img = new BitmapImage(); img.BeginInit(); img.StreamSource = ms; img.DecodePixelWidth = width;
        img.CacheOption = BitmapCacheOption.OnLoad; img.EndInit(); img.Freeze(); } catch { img = null; } } if (ImgCache.Count > 900) foreach (var k in ImgCache.Keys.Take(400)) ImgCache.TryRemove(k, out _); ImgCache[memKey] = img;
    return img; }
  private static async Task<byte[]?> FetchBytesAsync(string rawKey, string? localPath, string? url, string? artist, string? title, NasClient? nas) {
    try { if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath)) return await File.ReadAllBytesAsync(localPath).ConfigureAwait(false);
      var diskFile = Path.Combine(DiskDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawKey)))[..24] + ".img"); if (File.Exists(diskFile)) return await File.ReadAllBytesAsync(diskFile).ConfigureAwait(false);
      await Gate.WaitAsync().ConfigureAwait(false); try { if (File.Exists(diskFile)) return await File.ReadAllBytesAsync(diskFile).ConfigureAwait(false); var target = !string.IsNullOrWhiteSpace(url) ? url
        : (!string.IsNullOrWhiteSpace(artist) || !string.IsNullOrWhiteSpace(title)) ? await CloudMusic.FindKuwoCoverUrlAsync(artist ?? "", title ?? "").ConfigureAwait(false) : null; if (string.IsNullOrWhiteSpace(target)) return null;
        byte[]? data = null; if (nas != null && target.StartsWith(nas.Base, StringComparison.OrdinalIgnoreCase)) data = await nas.FetchCoverAsync(target).ConfigureAwait(false);
        else { using var resp = await HttpHub.Fast.GetAsync(target).ConfigureAwait(false); if (resp.IsSuccessStatusCode) data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false); }
        if (data is { Length: > 0 and < 8_000_000 }) try { AtomicFile.WriteBytes(diskFile, data); } catch { } return data; } finally { Gate.Release(); } } catch { return null; } finally { InFlight.TryRemove(rawKey, out _); } } }
public sealed class SystemMedia(Dispatcher ui) : IDisposable { private SystemMediaTransportControls? _ctrl; private InMemoryRandomAccessStream? _thumb; private Action? _playPause, _next, _prev, _stop;
  public void Attach(IntPtr hwnd, Action playPause, Action next, Action prev, Action stop) { _playPause = playPause; _next = next; _prev = prev; _stop = stop; try { _ctrl = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
      _ctrl.IsEnabled = _ctrl.IsPlayEnabled = _ctrl.IsPauseEnabled = _ctrl.IsNextEnabled = _ctrl.IsPreviousEnabled = _ctrl.IsStopEnabled = true;
      _ctrl.ButtonPressed += (_, a) => { var act = a.Button switch { SystemMediaTransportControlsButton.Play or SystemMediaTransportControlsButton.Pause => _playPause,
          SystemMediaTransportControlsButton.Next => _next, SystemMediaTransportControlsButton.Previous => _prev, SystemMediaTransportControlsButton.Stop => _stop, _ => null, }; if (act != null) ui.BeginInvoke(act); }; }
    catch (Exception ex) { _ctrl = null; Logger.Warn("SMTC 挂接失败: " + ex.Message); } }
  public void SetStatus(bool playing, bool hasMedia) { if (_ctrl != null) _ctrl.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : hasMedia ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Stopped; }
  public async Task SetMetadataAsync(string title, string artist, byte[]? thumb) { if (_ctrl == null) return; try { var up = _ctrl.DisplayUpdater; up.Type = MediaPlaybackType.Music; up.MusicProperties.Title = title;
      up.MusicProperties.Artist = artist; if (thumb is { Length: > 0 }) { _thumb?.Dispose(); _thumb = new InMemoryRandomAccessStream(); using (var w = new DataWriter(_thumb)) { w.WriteBytes(thumb); await w.StoreAsync(); w.DetachStream();
        } _thumb.Seek(0); up.Thumbnail = RandomAccessStreamReference.CreateFromStream(_thumb); } up.Update(); } catch (Exception ex) { Logger.Warn("SMTC 元数据更新失败: " + ex.Message); } }
  public void SetTimeline(TimeSpan pos, TimeSpan dur) { if (_ctrl != null && dur > TimeSpan.Zero)
    try { _ctrl.UpdateTimelineProperties(new() { Position = pos, StartTime = TimeSpan.Zero, EndTime = dur, MinSeekTime = TimeSpan.Zero, MaxSeekTime = dur }); } catch { } }
  public void Dispose() { _thumb?.Dispose(); _thumb = null; _ctrl = null; } }
public sealed class DesktopLyricsWindow : Window { private const int GWL_EXSTYLE = -20; private const nint WS_EX_CLICKTHROUGH = 0x08000020;
  [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr64(IntPtr hWnd, int idx);
  [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr64(IntPtr hWnd, int idx, nint val);
  [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong32(IntPtr hWnd, int idx);
  [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong32(IntPtr hWnd, int idx, int val); private static readonly Color AccentGreen = Color.FromRgb(0x3E, 0xD5, 0x76);
  private readonly TextBlock _lineBase, _lineSang, _lineNext; private readonly LinearGradientBrush _sweep; private readonly List<LinearGradientBrush> _wordBrushes = []; private readonly List<int> _wordPermille = [];
  private readonly StackPanel _tools; private LrcLine? _rendered; private IntPtr _hwnd; private double _fontSize = 34; public bool Locked { get; private set; } = true; public double LyricsFontSize => _fontSize;
  public event Action? PreferencesChanged; public DesktopLyricsWindow() { WindowStyle = WindowStyle.None; AllowsTransparency = Topmost = true; Background = Brushes.Transparent; ShowInTaskbar = ShowActivated = Focusable = false;
    ResizeMode = ResizeMode.NoResize; var work = SystemParameters.WorkArea; Width = Math.Min(work.Width * 0.9, 1180); Left = work.Left + (work.Width - Width) / 2; var font = new FontFamily("Georgia, SimSun");
    _lineBase = new TextBlock { FontFamily = font, FontSize = _fontSize, TextAlignment = TextAlignment.Center, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), TextTrimming = TextTrimming.CharacterEllipsis };
    _sweep = new LinearGradientBrush(new GradientStopCollection { new(AccentGreen, 0), new(AccentGreen, 0), new(Colors.Transparent, 0), new(Colors.Transparent, 1) }, new Point(0, 0), new Point(1, 0));
    _lineSang = new TextBlock { FontFamily = font, FontSize = _fontSize, TextAlignment = TextAlignment.Center, Foreground = _sweep, TextTrimming = TextTrimming.CharacterEllipsis };
    _lineNext = new TextBlock { FontFamily = font, FontSize = _fontSize * 0.52, TextAlignment = TextAlignment.Center, Foreground = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    var panel = new Border { Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x14, 0x1A, 0x17)), CornerRadius = new CornerRadius(16), Padding = new Thickness(22, 10, 22, 12),
      Child = new StackPanel { Children = { new Grid { Children = { _lineBase, _lineSang } }, _lineNext } }, }; panel.MouseLeftButtonDown += (_, e) => { if (!Locked && e.ButtonState == MouseButtonState.Pressed) try { DragMove();
        PreferencesChanged?.Invoke(); } catch { } }; _tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 2),
      Children = { MakeTool("锁定（点击穿透）", () => SetLocked(true)), MakeTool("字号−", () => SetFontSize(_fontSize - 3)), MakeTool("字号＋", () => SetFontSize(_fontSize + 3)), MakeTool("关闭", Hide) }, }; var root = new Grid();
    root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition()); Grid.SetRow(panel, 1); root.Children.Add(_tools); root.Children.Add(panel); Content = root;
    Height = _fontSize * 2.22 + 46; Top = work.Bottom - Height - 26; SourceInitialized += (_, _) => { _hwnd = new WindowInteropHelper(this).Handle; ApplyClickThrough(Locked); }; }
  private static Button MakeTool(string text, Action onClick) { var b = new Button { Content = text, FontSize = 11, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 4, 0),
      Background = new SolidColorBrush(Color.FromArgb(0x90, 0x14, 0x1A, 0x17)), Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
      BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), }; b.Click += (_, _) => onClick(); return b; }
  public void SetLocked(bool on) { Locked = on; ApplyClickThrough(on); _tools.Visibility = on ? Visibility.Collapsed : Visibility.Visible; PreferencesChanged?.Invoke(); }
  protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) { SetLocked(!Locked); base.OnMouseRightButtonUp(e); }
  private void ApplyClickThrough(bool on) { if (_hwnd == IntPtr.Zero) return; var ex = IntPtr.Size == 8 ? GetWindowLongPtr64(_hwnd, GWL_EXSTYLE) : GetWindowLong32(_hwnd, GWL_EXSTYLE);
    ex = on ? ex | WS_EX_CLICKTHROUGH : ex & ~WS_EX_CLICKTHROUGH; if (IntPtr.Size == 8) SetWindowLongPtr64(_hwnd, GWL_EXSTYLE, ex); else SetWindowLong32(_hwnd, GWL_EXSTYLE, (int)ex); }
  public void SetFontSize(double size) { _fontSize = Math.Clamp(size, 20, 64); _lineBase.FontSize = _lineSang.FontSize = _fontSize; _lineNext.FontSize = _fontSize * 0.52; Height = _fontSize * 2.22 + 46; PreferencesChanged?.Invoke(); }
  public void RestorePlacement(double? left, double? top) { var (minX, minY) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop);
    if (left is { } x && double.IsFinite(x)) Left = Math.Clamp(x, minX, Math.Max(minX, minX + SystemParameters.VirtualScreenWidth - Width));
    if (top is { } y && double.IsFinite(y)) Top = Math.Clamp(y, minY, Math.Max(minY, minY + SystemParameters.VirtualScreenHeight - Height)); }
  public void ShowPlain(string text, string next) { if (_rendered != null) { _rendered = null; _wordBrushes.Clear(); _wordPermille.Clear(); _lineBase.Inlines.Clear(); _lineSang.Inlines.Clear(); }
    if (_lineBase.Text != text) _lineBase.Text = text; if (_lineSang.Text.Length > 0) _lineSang.Text = ""; if (_lineNext.Text != next) _lineNext.Text = next; }
  public void ShowLine(LrcLine? line, long lineEndMs, string next, long posMs) { if (line == null || line.Text.Length == 0) { ShowPlain("♪", next); return; } if (_lineNext.Text != next) _lineNext.Text = next;
    if (line.Words.Count == 0) { if (!ReferenceEquals(_rendered, line)) { _rendered = line; _wordBrushes.Clear(); _wordPermille.Clear(); _lineSang.Inlines.Clear(); _lineBase.Inlines.Clear(); _lineBase.Text = _lineSang.Text = line.Text; }
      var p = Math.Clamp((posMs - line.TimeMs) / (double)Math.Max(lineEndMs - line.TimeMs, 1), 0, 1); _sweep.GradientStops[1].Offset = Math.Max(p - 0.002, 0); _sweep.GradientStops[2].Offset = Math.Min(p + 0.002, 1); return; }
    if (!ReferenceEquals(_rendered, line)) { _rendered = line; _wordBrushes.Clear(); _wordPermille.Clear(); _lineSang.Inlines.Clear(); _lineBase.Inlines.Clear(); _lineSang.Text = _lineBase.Text = "";
      foreach (var word in line.Words) { _lineBase.Inlines.Add(new Run(word.Text));
        var b = new LinearGradientBrush(new GradientStopCollection { new(AccentGreen, 0), new(AccentGreen, 0), new(Colors.Transparent, 0), new(Colors.Transparent, 1) }, new Point(0, .5), new Point(1, .5)); _wordBrushes.Add(b);
        _wordPermille.Add(-1); _lineSang.Inlines.Add(new Run(word.Text) { Foreground = b }); } } for (var i = 0; i < line.Words.Count; i++) { var w = line.Words[i];
      var pm = posMs <= w.TimeMs ? 0 : posMs >= w.EndMs ? 1000 : (int)((posMs - w.TimeMs) * 1000L / Math.Max(1L, w.EndMs - w.TimeMs)); if (_wordPermille[i] == pm) continue; _wordPermille[i] = pm;
      _wordBrushes[i].GradientStops[1].Offset = _wordBrushes[i].GradientStops[2].Offset = pm / 1000.0; } } }
