using System.Diagnostics; using System.IO; using System.Text; using System.Text.Json; using System.Text.Json.Serialization;
namespace KaraokeRoom.PlayerWin.Core;
internal static class AtomicFile { public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true }; public static readonly UTF8Encoding StrictUtf8 = new(false, true);
  public static void WriteBytes(string path, ReadOnlySpan<byte> bytes) { var dir = Path.GetDirectoryName(path)!; Directory.CreateDirectory(dir); var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}-{Guid.NewGuid():N}.tmp"); try {
      using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { fs.Write(bytes); fs.Flush(flushToDisk: true); } File.Move(tmp, path, overwrite: true); } finally { if (File.Exists(tmp)) File.Delete(tmp);
    } } public static void WriteJson<T>(string path, T value, bool indented = true) => WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, indented ? Indented : null)); }
public static class Logger { private static readonly object Gate = new(); private static string? _path; public static string AppDataDir { get; }
  = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JRoom", "PlayerWin"); public static string LocalCacheDir { get; }
  = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JRoom", "PlayerWin", "cache"); public static string LogDir { get; } = Path.Combine(AppDataDir, "logs");
  private static string EnsurePath() { if (_path != null) return _path; Directory.CreateDirectory(LogDir); _path = Path.Combine(LogDir, $"playerwin-{DateTime.Now:yyyyMMdd}.log"); try {
      if (new FileInfo(_path) is { Exists: true, Length: > 2_000_000 }) File.Move(_path, $"{_path}.{DateTime.Now.Ticks}"); var cutoff = DateTime.Now.AddDays(-7);
      foreach (var f in new DirectoryInfo(LogDir).GetFiles("playerwin-*.log*")) if (f.LastWriteTime < cutoff) f.Delete(); } catch { } return _path; } public static void Info(string msg) => Write("INFO ", msg);
  public static void Warn(string msg) => Write("WARN ", msg); public static void Error(string msg) => Write("ERROR", msg);
  private static void Write(string level, string msg) { try { var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {msg}{Environment.NewLine}"; lock (Gate) File.AppendAllText(EnsurePath(), line, Encoding.UTF8); } catch { } } }
public sealed class AppSettings { private static readonly object SaveGate = new(); private static readonly Lazy<AppSettings> Store = new(() => Load()); private string? _storagePath; private CancellationTokenSource? _deferCts;
  public string ServerUrl { get; set; } = ""; public string ExternalUrl { get; set; } = ""; public string AuthUsername { get; set; } = ""; public string AuthPassword { get; set; } = ""; public string LibraryId { get; set; } = "";
  public string? LocalRoot { get; set; } public bool PreferNas { get; set; } = true; public int MusicVolume { get; set; } = 85; public int MicVolume { get; set; } = 80; public int EchoAmount { get; set; } = 35;
  public string? MicDeviceId { get; set; } public bool StartWithOriginal { get; set; } public bool ShowMv { get; set; } = true; public string EqualizerPreset { get; set; } = "flat"; public bool ShuffleEnabled { get; set; }
  public string RepeatMode { get; set; } = "off"; public double DesktopLyricsFontSize { get; set; } = 34; public double? DesktopLyricsLeft { get; set; } public double? DesktopLyricsTop { get; set; } public bool DesktopLyricsLocked { get;
    set; } = true; public PersonalSyncJournal PersonalSync { get; set; } = new(); public List<string> LastQueue { get; set; } = []; public int LastIndex { get; set; } = -1; public long LastPosMs { get; set; }
  public long FavoritesStamp { get; set; } public Dictionary<string, long> PlaylistStamps { get; set; } = []; public Dictionary<string, long> PlaylistTombstones { get; set; } = [];
  [JsonIgnore] public static AppSettings Current => Store.Value; private static string DefaultPath => Path.Combine(Logger.AppDataDir, "settings.json");
  public static AppSettings Load(string? path = null) { if (path == null)
    PersonalSyncProfileMigration.TryMigrate(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KaraokeRoom", "PlayerWin"), Logger.AppDataDir); var full = Path.GetFullPath(path ?? DefaultPath);
    try { lock (SaveGate) { var s = File.Exists(full) ? ParseDocument(full) : new AppSettings(); s._storagePath = full; s.Normalize(); return s; } } catch (Exception ex) { Logger.Warn("设置读取失败: " + ex.Message);
      return new AppSettings { _storagePath = full }; } }
  public void SaveDeferred(int delayMs = 350) { CancellationToken token; lock (SaveGate) { _deferCts?.Cancel(); _deferCts?.Dispose(); _deferCts = new CancellationTokenSource(); token = _deferCts.Token; } _ = Task.Run(async () => {
      try { await Task.Delay(delayMs, token).ConfigureAwait(false); Save(); } catch (OperationCanceledException) { } }, token); }
  public bool Save() { try { lock (SaveGate) { _deferCts?.Cancel(); _deferCts?.Dispose(); _deferCts = null; Normalize(); AtomicFile.WriteJson(_storagePath ?? DefaultPath, this); } return true; }
    catch (Exception ex) { Logger.Warn("设置保存失败: " + ex.Message); return false; } }
  internal static AppSettings ParseDocument(string path) { var content = File.ReadAllText(path, AtomicFile.StrictUtf8); using var doc = JsonDocument.Parse(content);
    if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("设置格式无效"); return JsonSerializer.Deserialize<AppSettings>(content) ?? throw new InvalidDataException("设置为空"); }
  public void Normalize() { ServerUrl ??= ""; ExternalUrl ??= ""; AuthUsername = (AuthUsername ?? "").Trim(); AuthPassword ??= ""; LibraryId ??= ""; LocalRoot = string.IsNullOrWhiteSpace(LocalRoot) ? null : LocalRoot.Trim();
    MusicVolume = Math.Clamp(MusicVolume, 0, 100); MicVolume = Math.Clamp(MicVolume, 0, 150); EchoAmount = Math.Clamp(EchoAmount, 0, 100);
    EqualizerPreset = EqualizerPreset is "flat" or "vocal" or "pop" or "rock" or "classical" ? EqualizerPreset : "flat"; RepeatMode = RepeatMode is "off" or "all" or "one" ? RepeatMode : "off";
    DesktopLyricsFontSize = double.IsFinite(DesktopLyricsFontSize) ? Math.Clamp(DesktopLyricsFontSize, 20, 64) : 34; if (DesktopLyricsLeft is { } l && !double.IsFinite(l)) DesktopLyricsLeft = null;
    if (DesktopLyricsTop is { } t && !double.IsFinite(t)) DesktopLyricsTop = null; LastQueue = (LastQueue ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Take(10000).ToList();
    LastIndex = LastIndex >= 0 && LastIndex < LastQueue.Count ? LastIndex : -1; LastPosMs = Math.Max(0, LastPosMs); FavoritesStamp = Math.Max(0, FavoritesStamp); PlaylistStamps ??= []; PlaylistTombstones ??= []; PersonalSync ??= new();
    PersonalSync.Normalize(); } public static string NormalizeUrl(string raw) => NormalizeEndpoint(raw, "http://"); public static string NormalizeExternalUrl(string raw) => NormalizeEndpoint(raw, "https://");
  private static string NormalizeEndpoint(string raw, string scheme) { var s = (raw ?? "").Trim(); if (s.Length == 0) return "";
    if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = scheme + s; return s.TrimEnd('/'); } }
public sealed record EqualizerProfile(string Id, string Name, IReadOnlyList<float> Bands) { public float Preamp => -Math.Max(0f, Bands.Max()); }
public static class EqualizerPresets { public static IReadOnlyList<EqualizerProfile> All { get; } = [ new("flat", "原声 · 关闭音效", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
  new("vocal", "人声清晰", [-3, -2, -1, 0, 2, 3, 2, 0, -1, -2]), new("pop", "流行", [2, 2, 0, -1, 0, 1, 2, 2, 1, 0]), new("rock", "摇滚", [3, 2, 0, -2, -1, 1, 2, 3, 2, 1]), new("classical", "古典", [1, 1, 0, 0, -1, -1, 0, 1, 2, 2]), ];
  public static EqualizerProfile Find(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All[0]; }
public sealed class PlayHistoryEntry { public string Identity { get; set; } = ""; public string Display { get; set; } = ""; public long AtMs { get; set; } }
public static class PlayHistory { private static readonly object Gate = new(); private static List<PlayHistoryEntry>? _entries; private static string FilePath => Path.Combine(Logger.AppDataDir, "play-history.json");
  private static List<PlayHistoryEntry> LoadCore() { if (_entries != null) return _entries; try { if (File.Exists(FilePath)) _entries = JsonSerializer.Deserialize<List<PlayHistoryEntry>>(File.ReadAllText(FilePath)); } catch { }
    return _entries ??= []; }
  public static void Record(string identity, string display) { List<PlayHistoryEntry> snap; lock (Gate) { var list = LoadCore();
      list.Insert(0, new PlayHistoryEntry { Identity = identity, Display = display, AtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }); if (list.Count > 500) list.RemoveRange(500, list.Count - 500); snap = [.. list]; }
    _ = Task.Run(() => { try { lock (Gate) AtomicFile.WriteJson(FilePath, snap, false); } catch (Exception ex) { Logger.Warn("播放历史保存失败: " + ex.Message); } }); }
  public static List<PlayHistoryEntry> Recent(int take) { lock (Gate) { var seen = new HashSet<string>(StringComparer.Ordinal); return LoadCore().Where(e => seen.Add(e.Identity)).Take(take).ToList(); } }
  public static List<PlayHistoryEntry> Frequent(int take) { lock (Gate) return LoadCore().GroupBy(e => e.Identity, StringComparer.Ordinal).Select(g => (Entry: g.First(), Count: g.Count()))
    .OrderByDescending(x => x.Count).ThenByDescending(x => x.Entry.AtMs).Take(take).Select(x => x.Entry).ToList(); } }
public static class ShellLink { public static void OpenDownloadPage() => Process.Start(new ProcessStartInfo("https://music.xgquan.com:8180/dl/") { UseShellExecute = true }); }
