using System.IO; using System.Text; using System.Text.Json;
namespace KaraokeRoom.PlayerWin.Core;
public sealed class PersonalLibrary { private readonly string _path; private readonly List<string> _favorites = []; private readonly HashSet<string> _favSet = new(StringComparer.Ordinal);
  private readonly List<PersonalPlaylist> _playlists = []; public IReadOnlyList<string> FavoriteKeys { get; } public IReadOnlyList<PersonalPlaylist> Playlists { get; } public PersonalSyncJournal? SyncJournal { get; set; }
  private PersonalLibrary(string path) { _path = path; FavoriteKeys = _favorites.AsReadOnly(); Playlists = _playlists.AsReadOnly(); }
  public static PersonalLibrary Load(string? path = null) { var lib = new PersonalLibrary(Path.GetFullPath(path ?? Path.Combine(Logger.AppDataDir, "personal-library.json"))); if (ReadDoc(lib._path) is not { } doc) return lib;
    foreach (var k in doc.Favorites!) { var nk = NormKey(k); if (lib._favSet.Add(nk)) lib._favorites.Add(nk); } var ids = new HashSet<Guid>(); foreach (var p in doc.Playlists!) {
      if (p == null || p.Id == Guid.Empty || !ids.Add(p.Id) || p.SongKeys == null) throw new InvalidDataException("歌单记录无效。"); var pl = new PersonalPlaylist(p.Id, NormName(p.Name)); foreach (var k in p.SongKeys) pl.Add(NormKey(k));
      lib._playlists.Add(pl); } doc.SyncJournal?.Normalize(); lib.SyncJournal = doc.SyncJournal?.Copy(); return lib; } public bool IsFavorite(string id) => _favSet.Contains(id.Trim());
  public bool ToggleFavorite(string key) { key = NormKey(key); if (_favSet.Remove(key)) { _favorites.Remove(key); return false; } _favSet.Add(key); _favorites.Add(key); return true; }
  public void SetFavorite(string key, bool on) { key = NormKey(key); if (on) { if (_favSet.Add(key)) _favorites.Add(key); } else if (_favSet.Remove(key)) _favorites.Remove(key); }
  public PersonalPlaylist ImportPlaylist(Guid id, string name, IEnumerable<string> keys) { var pl = new PersonalPlaylist(id, NormName(name)); foreach (var k in keys) pl.Add(NormKey(k)); _playlists.RemoveAll(p => p.Id == id);
    _playlists.Add(pl); return pl; }
  public PersonalPlaylist CreatePlaylist(string name) { var pl = new PersonalPlaylist(Guid.NewGuid(), NormName(name)); _playlists.Add(pl); return pl; }
  public bool RenamePlaylist(Guid id, string name) { if (_playlists.Find(p => p.Id == id) is not { } pl) return false; pl.Rename(NormName(name)); return true; }
  public bool DeletePlaylist(Guid id) => _playlists.RemoveAll(p => p.Id == id) > 0; public bool AddToPlaylist(Guid id, string key) => _playlists.Find(p => p.Id == id)?.Add(NormKey(key)) == true;
  public bool RemoveFromPlaylist(Guid id, string key) => _playlists.Find(p => p.Id == id)?.Remove(NormKey(key)) == true;
  public void Save() { var journal = SyncJournal?.Copy() ?? (File.Exists(_path) ? ReadDoc(_path)?.SyncJournal?.Copy() : null); AtomicFile.WriteJson(_path, new LibraryDoc(1, [.. _favorites],
    _playlists.Select(p => (PlaylistDoc?)new PlaylistDoc(p.Id, p.Name, [.. p.SongKeys])).ToList(), journal)); }
  internal static string NormKey(string? key) => string.IsNullOrWhiteSpace(key) ? throw new ArgumentException("歌曲标识不能为空。") : key.Trim();
  internal static string NormName(string? name) { if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入歌单名称。"); var s = name.Trim();
    if (s.EnumerateRunes().Count() > 40 || s.Any(char.IsControl)) throw new ArgumentException("歌单名称须为 1–40 字且不含控制字符。"); return s; }
  private static LibraryDoc? ReadDoc(string path) { if (!File.Exists(path)) return null; try { var doc = JsonSerializer.Deserialize<LibraryDoc>(File.ReadAllText(path, AtomicFile.StrictUtf8));
      return doc is { Version: 1, Favorites: not null, Playlists: not null } ? doc : throw new InvalidDataException("个人曲库格式无效。"); } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    catch (Exception ex) { throw new InvalidDataException($"收藏与歌单文件无法读取：{path}", ex); } }
  private sealed record LibraryDoc(int Version, List<string?>? Favorites, List<PlaylistDoc?>? Playlists, PersonalSyncJournal? SyncJournal);
  private sealed record PlaylistDoc(Guid Id, string? Name, List<string?>? SongKeys); }
public sealed class PersonalPlaylist { private readonly List<string> _keys = []; private readonly HashSet<string> _set = new(StringComparer.Ordinal); public Guid Id { get; } public string Name { get; private set; }
  public IReadOnlyList<string> SongKeys { get; } public IReadOnlySet<string> SongKeySet => _set; internal PersonalPlaylist(Guid id, string name) { Id = id; Name = name; SongKeys = _keys.AsReadOnly(); }
  public bool Contains(string key) => _set.Contains(key); internal void Rename(string name) => Name = name;
  internal bool Add(string key) { if (!_set.Add(key)) return false; _keys.Add(key); return true; } internal bool Remove(string key) => _set.Remove(key) && _keys.Remove(key); }
public sealed record SyncFavorites(IReadOnlyList<string> SongIds, long UpdatedAt);
public sealed record SyncPlaylist(Guid Id, string Name, IReadOnlyList<string> SongIds, long UpdatedAt, bool Deleted = false);
public sealed class PersonalSyncJournal { public bool Initialized { get; set; } public long FavoritesStamp { get; set; } public long FavoritesPendingStamp { get; set; } public Dictionary<string, long> PlaylistStamps { get; set; } = [];
  public Dictionary<string, long> PlaylistTombstones { get; set; } = []; public Dictionary<string, long> PlaylistPendingStamps { get; set; } = []; public bool BaselineCaptured { get; set; } public List<string> BaselineFavoriteIds { get;
    set; } = []; public List<SyncPlaylist> BaselinePlaylists { get; set; } = []; public PersonalSyncJournal Copy() => new() { Initialized = Initialized, FavoritesStamp = FavoritesStamp, FavoritesPendingStamp = FavoritesPendingStamp,
    PlaylistStamps = new(PlaylistStamps, StringComparer.Ordinal), PlaylistTombstones = new(PlaylistTombstones, StringComparer.Ordinal),
    PlaylistPendingStamps = new(PlaylistPendingStamps, StringComparer.Ordinal), BaselineCaptured = BaselineCaptured,
    BaselineFavoriteIds = [.. BaselineFavoriteIds], BaselinePlaylists = BaselinePlaylists.Select(p => p with { SongIds = [.. p.SongIds] }).ToList(), };
  public void Normalize() { FavoritesStamp = Math.Max(0, FavoritesStamp); FavoritesPendingStamp = Math.Max(0, FavoritesPendingStamp); PlaylistStamps = Clean(PlaylistStamps); PlaylistTombstones = Clean(PlaylistTombstones);
    PlaylistPendingStamps = Clean(PlaylistPendingStamps); BaselineFavoriteIds = (BaselineFavoriteIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
    BaselinePlaylists = (BaselinePlaylists ?? []).Where(p => p != null && p.Id != Guid.Empty).GroupBy(p => p.Id) .Select(g => g.Last() with { SongIds = [.. (g.Last().SongIds ?? [])] }).ToList();
    static Dictionary<string, long> Clean(Dictionary<string, long>? map) => (map ?? []) .Where(kv => Guid.TryParse(kv.Key, out var id) && id != Guid.Empty && kv.Value > 0)
    .GroupBy(kv => Guid.Parse(kv.Key).ToString(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Max(x => x.Value), StringComparer.Ordinal); }
  public static PersonalSyncJournal FromLegacy(PersonalLibrary lib, long favStamp, Dictionary<string, long> stamps, Dictionary<string, long> tombs) {
    var j = new PersonalSyncJournal { Initialized = true, FavoritesStamp = Math.Max(0, favStamp), PlaylistStamps = new(stamps), PlaylistTombstones = new(tombs), PlaylistPendingStamps = new(tombs) };
    if (j.FavoritesStamp == 0 && lib.FavoriteKeys.Any(IsNas)) j.FavoritesStamp = j.FavoritesPendingStamp = 1;
    foreach (var pl in lib.Playlists) if (!j.PlaylistStamps.ContainsKey(pl.Id.ToString())) j.PlaylistStamps[pl.Id.ToString()] = j.PlaylistPendingStamps[pl.Id.ToString()] = 1; j.Normalize(); return j; }
  internal static bool IsNas(string key) => key.StartsWith("Nas:", StringComparison.Ordinal); }
public sealed class PersonalSyncState { public PersonalSyncJournal Journal { get; } private string[] _favorites; private Dictionary<Guid, SyncPlaylist> _playlists;
  public PersonalSyncState(PersonalSyncJournal journal, PersonalLibrary lib, long? recoveryTimeMs = null) { Journal = journal; Journal.Normalize();
    _favorites = journal.BaselineCaptured ? [.. journal.BaselineFavoriteIds] : journal.FavoritesStamp == 0 ? [] : FavIds(lib);
    _playlists = journal.BaselineCaptured ? journal.BaselinePlaylists.ToDictionary(p => p.Id) : journal.PlaylistStamps.Count == 0 ? [] : CapPls(lib); Observe(lib, recoveryTimeMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); }
  public void Observe(PersonalLibrary lib, long nowMs) { var favs = FavIds(lib); if (!_favorites.SequenceEqual(favs)) Journal.FavoritesStamp = Journal.FavoritesPendingStamp = Next(nowMs, Journal.FavoritesStamp); var pls = CapPls(lib);
    foreach (var (id, pl) in pls) { if (_playlists.TryGetValue(id, out var prev) && prev.Name == pl.Name && prev.SongIds.SequenceEqual(pl.SongIds)) continue; var k = id.ToString();
      Journal.PlaylistStamps[k] = Journal.PlaylistPendingStamps[k] = Next(nowMs, Math.Max(Journal.PlaylistStamps.GetValueOrDefault(k), Journal.PlaylistTombstones.GetValueOrDefault(k))); Journal.PlaylistTombstones.Remove(k); }
    foreach (var id in _playlists.Keys.Except(pls.Keys)) { var k = id.ToString(); Journal.PlaylistStamps[k] = Journal.PlaylistTombstones[k] = Journal.PlaylistPendingStamps[k] = Next(nowMs, Journal.PlaylistStamps.GetValueOrDefault(k)); }
    _favorites = favs; _playlists = pls; SaveBaseline(); } public SyncFavorites? PendingFavorites(PersonalLibrary lib) => Journal.FavoritesPendingStamp > 0 ? new(FavIds(lib), Journal.FavoritesPendingStamp) : null;
  public IReadOnlyList<SyncPlaylist> PendingPlaylists(PersonalLibrary lib) { var pls = CapPls(lib); var res = new List<SyncPlaylist>(); foreach (var (k, s) in Journal.PlaylistPendingStamps) { if (!Guid.TryParse(k, out var id)) continue;
      if (Journal.PlaylistTombstones.GetValueOrDefault(k) == s) res.Add(new(id, "", [], s, true)); else if (pls.TryGetValue(id, out var pl)) res.Add(pl with { UpdatedAt = s }); } return res; }
  public bool MergeRemote(PersonalLibrary lib, SyncFavorites? favorites, IEnumerable<SyncPlaylist> playlists) { var changed = false; if (favorites is { UpdatedAt: > 0 } && favorites.UpdatedAt == Journal.FavoritesPendingStamp &&
    FavIds(lib).SequenceEqual(favorites.SongIds.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))) { AcknowledgeFavorites(favorites.UpdatedAt); changed = true; }
    if (favorites is { UpdatedAt: > 0 } && favorites.UpdatedAt > Journal.FavoritesStamp) { var remote = favorites.SongIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
      foreach (var k in lib.FavoriteKeys.Where(PersonalSyncJournal.IsNas).ToList()) if (!remote.Contains(k[4..])) lib.SetFavorite(k, false); foreach (var id in remote) lib.SetFavorite("Nas:" + id, true);
      Journal.FavoritesStamp = favorites.UpdatedAt; Journal.FavoritesPendingStamp = 0; changed = true; } foreach (var remote in playlists) { if (remote.Id == Guid.Empty || remote.UpdatedAt <= 0) continue; var k = remote.Id.ToString();
      var localStamp = Math.Max(Journal.PlaylistStamps.GetValueOrDefault(k), Journal.PlaylistTombstones.GetValueOrDefault(k));
      if (remote.UpdatedAt == Journal.PlaylistPendingStamps.GetValueOrDefault(k)) { var loc = CapPls(lib).GetValueOrDefault(remote.Id);
        if (remote.Deleted ? Journal.PlaylistTombstones.GetValueOrDefault(k) == remote.UpdatedAt : loc != null && loc.Name == remote.Name && loc.SongIds.SequenceEqual(remote.SongIds)) { AcknowledgePlaylist(remote.Id, remote.UpdatedAt);
          changed = true; } } if (remote.UpdatedAt <= localStamp) continue; if (remote.Deleted) { lib.DeletePlaylist(remote.Id); Journal.PlaylistTombstones[k] = remote.UpdatedAt; } else {
        var localKeys = lib.Playlists.FirstOrDefault(p => p.Id == remote.Id)?.SongKeys.Where(x => !PersonalSyncJournal.IsNas(x)).ToArray() ?? [];
        try { lib.ImportPlaylist(remote.Id, remote.Name, remote.SongIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => "Nas:" + id).Concat(localKeys)); } catch (ArgumentException) { continue; }
        Journal.PlaylistTombstones.Remove(k); } Journal.PlaylistStamps[k] = remote.UpdatedAt; Journal.PlaylistPendingStamps.Remove(k); changed = true; } _favorites = FavIds(lib); _playlists = CapPls(lib); SaveBaseline(); return changed; }
  public void AcknowledgeFavorites(long stamp) { if (Journal.FavoritesPendingStamp == stamp) Journal.FavoritesPendingStamp = 0; }
  public void AcknowledgePlaylist(Guid id, long stamp) { if (Journal.PlaylistPendingStamps.GetValueOrDefault(id.ToString()) == stamp) Journal.PlaylistPendingStamps.Remove(id.ToString()); }
  private static long Next(long now, long prev) => Math.Max(Math.Max(1, now), checked(prev + 1));
  private void SaveBaseline() { Journal.BaselineCaptured = true; Journal.BaselineFavoriteIds = [.. _favorites]; Journal.BaselinePlaylists = _playlists.Values.Select(p => p with { SongIds = [.. p.SongIds] }).ToList(); }
  private static string[] FavIds(PersonalLibrary lib) => lib.FavoriteKeys.Where(PersonalSyncJournal.IsNas).Select(k => k[4..]).OrderBy(k => k, StringComparer.Ordinal).ToArray();
  private static Dictionary<Guid, SyncPlaylist> CapPls(PersonalLibrary lib) => lib.Playlists.ToDictionary(p => p.Id, p => new SyncPlaylist(p.Id, p.Name, p.SongKeys.Where(PersonalSyncJournal.IsNas).Select(k => k[4..]).ToArray(), 0)); }
public static class PersonalSyncProfileMigration { private static readonly object Gate = new(); private static readonly string[] Files = ["settings.json", "personal-library.json", "play-history.json"];
  public static bool TryMigrate(string oldDir, string newDir) { lock (Gate) { var marker = Path.Combine(newDir, "profile-migration-v1.json"); if (File.Exists(marker)) return false; try { Directory.CreateDirectory(newDir);
        if (!Directory.Exists(oldDir)) { Mark(marker, "no-legacy-profile"); return false; } if (HasUserData(newDir)) { Mark(marker, "kept-current-profile"); return false; }
        var staged = Files.Where(n => File.Exists(Path.Combine(oldDir, n))).ToDictionary(n => n, n => Validate(Path.Combine(oldDir, n), n)); if (staged.Count == 0) { Mark(marker, "no-legacy-files"); return false; }
        foreach (var (n, bytes) in staged) AtomicFile.WriteBytes(Path.Combine(newDir, n), bytes); Mark(marker, "migrated"); Logger.Info("已迁移旧品牌设置与个人曲库"); return true; } catch (Exception ex) { Logger.Warn("旧品牌资料未迁移: " + ex.Message);
        return false; } } }
  private static bool HasUserData(string dir) { var plPath = Path.Combine(dir, "personal-library.json");
    if (File.Exists(plPath) && PersonalLibrary.Load(plPath) is var pl && (pl.FavoriteKeys.Count > 0 || pl.Playlists.Count > 0 || pl.SyncJournal?.FavoritesStamp > 0 || pl.SyncJournal?.PlaylistStamps.Count > 0)) return true;
    var histPath = Path.Combine(dir, "play-history.json"); if (File.Exists(histPath)) { using var d = JsonDocument.Parse(Validate(histPath, "play-history.json")); if (d.RootElement.GetArrayLength() > 0) return true; }
    var setPath = Path.Combine(dir, "settings.json"); if (File.Exists(setPath)) { var s = AppSettings.ParseDocument(setPath);
      if (!string.IsNullOrWhiteSpace(s.ServerUrl) || !string.IsNullOrWhiteSpace(s.ExternalUrl) || !string.IsNullOrWhiteSpace(s.LocalRoot) || !string.IsNullOrWhiteSpace(s.LibraryId) || s.LastQueue.Count > 0) return true; } return false; }
  private static byte[] Validate(string path, string name) { var text = File.ReadAllText(path, AtomicFile.StrictUtf8); using var doc = JsonDocument.Parse(text); if (name == "personal-library.json") PersonalLibrary.Load(path);
    else if (name == "settings.json") AppSettings.ParseDocument(path);
    else if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("Identity", out var id) || string.IsNullOrWhiteSpace(id.GetString())))
    throw new InvalidDataException("历史记录格式无效"); return Encoding.UTF8.GetBytes(text); }
  private static void Mark(string path, string status) => AtomicFile.WriteJson(path, new { Version = 1, Status = status, AtUtc = DateTimeOffset.UtcNow }, false); }
public sealed class PlaybackOrder(Random? random = null) { private readonly Random _rng = random ?? Random.Shared; private List<string> _keys = []; private Dictionary<string, int> _keyIdx = new(StringComparer.Ordinal);
  private readonly HashSet<string> _seen = new(StringComparer.Ordinal); private readonly List<string> _hist = [], _prio = []; private int _histIdx = -1; private int? _histTarget; private bool _shuffle; private string _repeat = "off";
  public void Configure(IEnumerable<string> keys, bool shuffle, string repeat) { _keys = keys.Distinct(StringComparer.Ordinal).ToList(); _keyIdx = _keys.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);
    _seen.IntersectWith(_keyIdx.Keys); _prio.RemoveAll(k => !_keyIdx.ContainsKey(k)); var kept = new List<string>(_hist.Count); int kIdx = -1; int? kTgt = null;
    for (var i = 0; i < _hist.Count; i++) { if (!_keyIdx.ContainsKey(_hist[i])) continue; if (i <= _histIdx) kIdx = kept.Count; if (i == _histTarget) kTgt = kept.Count; kept.Add(_hist[i]); } _hist.Clear(); _hist.AddRange(kept);
    _histIdx = kIdx; _histTarget = kTgt; if (_shuffle != shuffle) _seen.Clear(); _shuffle = shuffle; _repeat = repeat is "all" or "one" ? repeat : "off"; }
  public void Clear() { _keys.Clear(); _keyIdx.Clear(); _seen.Clear(); _hist.Clear(); _prio.Clear(); _histIdx = -1; _histTarget = null; } public void Select(string id) => _seen.Add(id);
  public void PlayNext(string id) { if (_keyIdx.ContainsKey(id)) { _prio.Remove(id); _prio.Insert(0, id); } }
  public void MarkPlayed(string id) { if (_histTarget is { } t && (uint)t < (uint)_hist.Count && _hist[t] == id) { _histIdx = t; _histTarget = null; return; } _histTarget = null;
    if ((uint)_histIdx < (uint)_hist.Count && _hist[_histIdx] == id) return; if (_histIdx + 1 < _hist.Count) _hist.RemoveRange(_histIdx + 1, _hist.Count - _histIdx - 1); _hist.Add(id); _histIdx = _hist.Count - 1;
    if (_hist.Count > 500) { _hist.RemoveAt(0); _histIdx--; } }
  public string? Next(string? cur, bool naturalEnd) { _histTarget = null; if (_keys.Count == 0) return null; if (_prio.Count > 0) { var p = _prio[0]; _prio.RemoveAt(0); return p; }
    if (naturalEnd && _repeat == "one" && cur != null && _keyIdx.ContainsKey(cur)) return cur; if (_histIdx >= 0 && _histIdx + 1 < _hist.Count && _hist[_histIdx] == cur) return _hist[(_histTarget = _histIdx + 1).Value]; if (_shuffle) {
      if (cur != null && _seen.Count == 0) _seen.Add(cur); var rem = _keys.Where(k => !_seen.Contains(k)).ToList(); if (rem.Count == 0) { if (_repeat != "all") return null; _seen.Clear();
        rem = _keys.Where(k => _keys.Count == 1 || k != cur).ToList(); } return rem[_rng.Next(rem.Count)]; } var idx = cur != null && _keyIdx.TryGetValue(cur, out var pos) ? pos : -1;
    return idx + 1 < _keys.Count ? _keys[idx + 1] : _repeat == "all" ? _keys[0] : null; }
  public string? Previous(string? cur) { _histTarget = null; if (_histIdx > 0 && _hist[_histIdx] == cur) return _hist[(_histTarget = _histIdx - 1).Value];
    if (_histIdx >= 0 && _hist[_histIdx] != cur) return _hist[(_histTarget = _histIdx).Value]; return !_shuffle && cur != null && _keyIdx.TryGetValue(cur, out var idx) && idx > 0 ? _keys[idx - 1] : null; } }
public sealed record SessionRestorePlan(IReadOnlyList<string> Queue, string? ResumeIdentity, long PositionMs) {
  public static SessionRestorePlan Create(IEnumerable<string> savedQueue, int savedIndex, long savedPositionMs, IEnumerable<string> availableKeys) { var saved = savedQueue.ToList();
    var avail = availableKeys.ToHashSet(StringComparer.Ordinal); var queue = saved.Where(avail.Contains).Distinct(StringComparer.Ordinal).ToList();
    var resume = (uint)savedIndex < (uint)saved.Count && avail.Contains(saved[savedIndex]) ? saved[savedIndex] : null; return new(queue, resume, resume == null ? 0 : Math.Max(0, savedPositionMs - 3000)); } }
