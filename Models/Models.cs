using System.ComponentModel; using System.Runtime.CompilerServices; using System.Runtime.InteropServices; using System.Windows; using System.Windows.Controls; using System.Windows.Interop; using System.Windows.Media;
using System.Windows.Media.Imaging; using System.Windows.Shell; using KaraokeRoom.PlayerWin.Services;
namespace KaraokeRoom.PlayerWin.Models {
  public abstract class ObservableObject : INotifyPropertyChanged { public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null) {
      if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Raise(name); return true; }
    protected BitmapImage? LazyImg(ref BitmapImage? img, ref bool req, bool canLoad, Action load) { if (img == null && !req && canLoad) { req = true; load(); } return img; } }
  public enum SongSource { Local, Nas }
  public sealed class SongEntry : ObservableObject, ISearchSong { public required string Key { get; init; } public required SongSource Source { get; init; } public required string Artist { get; init; } public required string Title { get;
      init; } public int DurationMs { get; init; } public int LyricsOffsetMs { get; init; } public string? Accompaniment { get; set; } public string? Original { get; set; } public string? Mv { get; set; } public string? Lyrics { get; set;
    } public string? CoverPath { get; set; } public string? CoverUrl { get; set; } public bool AssetsVerified { get; set; } private string? _id, _display, _lTitle, _lArtist, _lDisplay; private ulong[]? _pyTitle, _pyArtist;
    private bool _coverReq, _isFav, _isCur, _isPlay; private BitmapImage? _cover; public string Identity => _id ??= $"{Source}:{Key}";
    public string Display => _display ??= string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}"; public string LowerTitle => _lTitle ??= Title.ToLowerInvariant();
    public string LowerArtist => _lArtist ??= Artist.ToLowerInvariant(); public string LowerDisplay => _lDisplay ??= Display.ToLowerInvariant(); public ulong[] PyTitleMasks => _pyTitle ??= Pinyin.MasksOf(Title);
    public ulong[] PyArtistMasks => _pyArtist ??= Pinyin.MasksOf(Artist); public BitmapImage? CoverImage {
      get => LazyImg(ref _cover, ref _coverReq, CoverPath != null || CoverUrl != null, () => MediaCache.RequestSong(this, false, i => CoverImage = i)); set { _coverReq = true; Set(ref _cover, value); } }
    public bool IsFavorite { get => _isFav; set { if (Set(ref _isFav, value)) { Raise(nameof(FavoriteGlyph)); Raise(nameof(FavoriteColor)); } } } public bool IsCurrent { get => _isCur;
      set { if (Set(ref _isCur, value)) { Raise(nameof(PlayGlyph)); Raise(nameof(PlaybackLabel)); } } } public bool IsPlaying { get => _isPlay; set { if (Set(ref _isPlay, value)) { Raise(nameof(PlayGlyph)); Raise(nameof(PlaybackLabel)); }
      } } public string FavoriteGlyph => IsFavorite ? "\uEB52" : "\uEB51"; public string FavoriteColor => IsFavorite ? "#F28C73" : "#969F91"; public string PlayGlyph => IsCurrent && IsPlaying ? "\uE769" : "\uE768";
    public string PlaybackLabel => IsCurrent ? (IsPlaying ? "正在播放" : "已暂停") : "播放歌曲"; public bool HasAccompaniment => Accompaniment != null; public bool HasOriginal => Original != null; public bool HasMv => Mv != null;
    public bool Singable => HasAccompaniment; public string Badge => Singable ? "可唱" : "原唱"; public string DurationText => DurationMs <= 0 ? "" : $"{DurationMs / 60000}:{(DurationMs / 1000) % 60:00}";
    public bool MatchesQuery(string? query) => Pinyin.Matches(query, Artist, Title); }
  public sealed class QueueItem { public required SongEntry Song { get; init; } public Guid Id { get; } = Guid.NewGuid(); }
  public sealed class EntitySongRow { public required string No { get; init; } public required SongEntry Entry { get; init; } }
  public sealed class CloudHit : ObservableObject { public required string Id { get; init; } public required string Platform { get; init; } public required string Title { get; init; } public required string Artist { get; init; }
    public string Album { get; init; } = ""; public string Quality { get; init; } = ""; public string? CoverUrl { get; init; } private bool _req; private BitmapImage? _img; public BitmapImage? CoverImage {
      get => LazyImg(ref _img, ref _req, true, () => MediaCache.RequestCloud(Artist, Title, CoverUrl, i => CoverImage = i)); set { _req = true; Set(ref _img, value); } } public bool InLibrary => Platform == "library";
    public bool Previewable => Platform != "migu"; public string ActionLabel => InLibrary ? "点歌" : "入库";
    public string PlatformLabel => Platform switch { "nas" => "家里", "library" => "曲库", "kuwo" => "酷我", "migu" => "咪咕", "qq" => "QQ", _ => "线上" };
    public string SubLine => string.Join(" · ", new[] { Artist, Album, PlatformLabel, Quality }.Where(s => !string.IsNullOrWhiteSpace(s))); }
  public sealed class DouyinHotCard : ObservableObject { private static readonly Brush OtherBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xB8, 0x1F, 0x1F, 0x1F)));
    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; } public required int Rank { get; init; } public required CloudHit Hit { get; init; } public required string SongId { get; init; }
    public bool InLibrary => SongId.Length > 0; public string Badge => InLibrary ? "家里有" : Hit.Previewable ? "在线听" : "线上"; public Brush RankBadge => Rank <= 3 ? Brushes.IndianRed : OtherBrush; public Brush RankInk => Brushes.White;
    private bool _req; private BitmapImage? _img; public BitmapImage? CoverImage { get => LazyImg(ref _img, ref _req, true, () => MediaCache.RequestCloud(Hit.Artist, Hit.Title, Hit.CoverUrl, i => CoverImage = i)); set { _req = true;
        Set(ref _img, value); } } }
  public sealed class ArtistItem : ObservableObject { public required string Id { get; init; } public required string Name { get; init; } public int SongCount { get; init; } public int AlbumCount { get; init; }
    public string AvatarUrl { get; init; } = ""; public string MetaText => $"{SongCount} 首歌 · {AlbumCount} 张专辑"; private bool _req; private BitmapImage? _img;
    public BitmapImage? AvatarImage { get => LazyImg(ref _img, ref _req, AvatarUrl.Length > 0, () => MediaCache.RequestUrl(AvatarUrl, 120, i => AvatarImage = i)); set { _req = true; Set(ref _img, value); } } }
  public sealed class AlbumItem : ObservableObject { public required string Id { get; init; } public required string Title { get; init; } public string DisplayArtist { get; init; } = ""; public int? Year { get; init; }
    public int TrackCount { get; init; } public string? Kind { get; init; } public string CoverUrl { get; init; } = "";
    public string SubLine => string.Join(" · ", new[] { DisplayArtist, Year?.ToString() ?? "", $"{TrackCount} 首" }.Where(s => s.Length > 0)); private bool _req; private BitmapImage? _img;
    public BitmapImage? CoverImage { get => LazyImg(ref _img, ref _req, CoverUrl.Length > 0, () => MediaCache.RequestUrl(CoverUrl, 160, i => CoverImage = i)); set { _req = true; Set(ref _img, value); } } } }
namespace KaraokeRoom.PlayerWin {
  public sealed class QueueRow { private static readonly Brush ActiveBg = Freeze(new SolidColorBrush(Color.FromArgb(0x33, 0xF2, 0x8C, 0x73)));
    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; } public required Models.QueueItem Item { get; init; } public required int Index { get; init; } public required bool IsCurrent { get; init; }
    public Models.SongEntry Song => Item.Song; public string IndexLabel => IsCurrent ? "▶" : (Index + 1).ToString(); public Brush RowBg => IsCurrent ? ActiveBg : Brushes.Transparent; } }
namespace KaraokeRoom.PlayerWin.Controls {
  public sealed class AlbumCover : Image {
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) { base.OnRenderSizeChanged(sizeInfo); Clip = new RectangleGeometry(new Rect(default, RenderSize), 8, 8); } } }
namespace KaraokeRoom.PlayerWin.Core {
  internal static class WindowAppearance {
    public sealed record Placement(Rect Bounds, WindowState State, ResizeMode Resize, bool Topmost, WindowChrome? Chrome);
    public static void UseDarkCaption(Window window) => window.SourceInitialized += (_, _) => { if (!OperatingSystem.IsWindows()) return; var enabled = 1;
      _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref enabled, sizeof(int)); };
    public static Placement EnterFullscreen(Window window) { var saved = new Placement(window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds,
      window.WindowState, window.ResizeMode, window.Topmost, WindowChrome.GetWindowChrome(window)); var hwnd = new WindowInteropHelper(window).Handle; var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
      if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) throw new Win32Exception(Marshal.GetLastWin32Error()); window.WindowState = WindowState.Normal; WindowChrome.SetWindowChrome(window, null);
      window.ResizeMode = ResizeMode.NoResize; window.Topmost = true; if (!SetWindowPos(hwnd, new IntPtr(-1), info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top, 0x0060))
      throw new Win32Exception(Marshal.GetLastWin32Error()); return saved; }
    public static void ExitFullscreen(Window window, Placement s) { window.Topmost = s.Topmost; window.ResizeMode = s.Resize; WindowChrome.SetWindowChrome(window, s.Chrome); window.WindowState = WindowState.Normal;
      window.Left = s.Bounds.Left; window.Top = s.Bounds.Top; window.Width = s.Bounds.Width; window.Height = s.Bounds.Height; window.WindowState = s.State; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; } [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work;
      public uint Flags; } [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags); } }
