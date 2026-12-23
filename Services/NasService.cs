using System.Collections.Concurrent; using System.IO; using System.Net; using System.Net.Http; using System.Net.Http.Json; using System.Security.Cryptography; using System.Text; using System.Text.Json;
using System.Text.Json.Serialization; using KaraokeRoom.PlayerWin.Core; using KaraokeRoom.PlayerWin.Models; using LibVLCSharp.Shared;
namespace KaraokeRoom.PlayerWin.Services;
internal static class HttpHub { private static SocketsHttpHandler CreateHandler() => new() { AutomaticDecompression = DecompressionMethods.All,
    PooledConnectionLifetime = TimeSpan.FromMinutes(10), MaxConnectionsPerServer = 16, ConnectTimeout = TimeSpan.FromSeconds(5), }; public static HttpClient Api { get; } = new(CreateHandler()) { Timeout = TimeSpan.FromSeconds(20) };
  public static HttpClient Fast { get; } = CreateFast();
  private static HttpClient CreateFast() { var c = new HttpClient(CreateHandler()) { Timeout = TimeSpan.FromSeconds(8) };
    c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/134.0.0.0 Safari/537.36"); return c; } }
public static class NasMediaAuth {
  public sealed record AuthSnap(string Base, string User, string Pass);
  private static volatile AuthSnap? _snap;
  public static AuthSnap? Current => _snap;
  public static void Configure(string? externalBase, string? username, string? password) {
    _snap = string.IsNullOrWhiteSpace(externalBase) || string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password) ||
            username.IndexOfAny(['\r', '\n']) >= 0 || password.IndexOfAny(['\r', '\n']) >= 0
      ? null : new AuthSnap(externalBase.Trim().TrimEnd('/'), username.Trim(), password);
  }
  public static bool AppliesTo(string? url) {
    var s = _snap;
    return s != null && url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && Uri.TryCreate(s.Base, UriKind.Absolute, out var b) &&
           u.Scheme.Equals(b.Scheme, StringComparison.OrdinalIgnoreCase) && u.Authority.Equals(b.Authority, StringComparison.OrdinalIgnoreCase);
  }
  public static Uri ToMediaUri(string url) {
    var s = _snap;
    if (s != null && AppliesTo(url) && Uri.TryCreate(url, UriKind.Absolute, out var u) && string.IsNullOrEmpty(u.UserInfo))
      return new Uri($"{u.Scheme}://{Uri.EscapeDataString(s.User)}:{Uri.EscapeDataString(s.Pass)}@{u.Authority}{u.PathAndQuery}");
    return new Uri(url);
  }
}
public sealed class NasClient : IDisposable { private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
  private static readonly ConcurrentDictionary<string, (string ETag, byte[] Body)> MemEtags = new(StringComparer.Ordinal); private static readonly string ApiCacheDir = Path.Combine(Logger.LocalCacheDir, "api");
  private readonly string _internalBase; private readonly string? _externalBase, _authUser, _authPass; private InfoResponse? _lastProbeInfo; public string Base { get; private set; } public bool RouteIsExternal { get; private set; }
  public string LibraryId { get; private set; } = ""; public NasClient(string? internalUrl, string? externalUrl = null, string? authUsername = null, string? authPassword = null) { _internalBase = (internalUrl ?? "").Trim().TrimEnd('/');
    _externalBase = string.IsNullOrWhiteSpace(externalUrl) ? null : externalUrl.Trim().TrimEnd('/'); _authUser = string.IsNullOrWhiteSpace(authUsername) ? null : authUsername.Trim();
    _authPass = string.IsNullOrEmpty(authPassword) ? null : authPassword; Base = _internalBase.Length > 0 ? _internalBase : (_externalBase ?? ""); }
  public void Dispose() { }
  public async Task<InfoResponse> ConnectAsync(CancellationToken ct = default, bool bindMediaAuth = true) { _lastProbeInfo = null;
    var res = await NasRouting.ResolveAsync(_internalBase, _externalBase, _authUser, _authPass, ProbeAsync, ct); if (!res.Ok || res.Base == null || res.LibraryId == null) throw new HttpRequestException(res.Error ?? "NAS 连接失败");
    Base = res.Base; RouteIsExternal = !res.IsInternal; LibraryId = res.LibraryId; if (bindMediaAuth) NasMediaAuth.Configure(RouteIsExternal ? Base : null, _authUser, _authPass);
    Logger.Info($"NAS 路由 → {(RouteIsExternal ? "外网" : "内网")} {Base} libraryId={LibraryId}"); return _lastProbeInfo ?? await GetInfoAsync(ct); }
  private async Task<(string? LibraryId, bool AuthRejected)> ProbeAsync(string baseUrl, TimeSpan timeout, string? auth, CancellationToken ct) { try { using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      cts.CancelAfter(timeout); using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/info"); if (auth != null) req.Headers.TryAddWithoutValidation("Authorization", auth);
      using var resp = await HttpHub.Api.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token); if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return (null, true);
      if (!resp.IsSuccessStatusCode) return (null, false); var info = await resp.Content.ReadFromJsonAsync<InfoResponse>(JsonOpts, cts.Token); if (info?.LibraryId is { Length: > 0 }) _lastProbeInfo = info;
      return (info?.LibraryId is { Length: > 0 } ? info.LibraryId : null, false); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { if (ct.IsCancellationRequested) throw new OperationCanceledException(ct); return (null, false); } }
  private void ApplyAuth(HttpRequestMessage req) { var h = NasRouting.AuthHeaderFor(RouteIsExternal, _authUser, _authPass);
    if (h != null && req.RequestUri != null && SameOrigin(req.RequestUri.ToString(), Base)) req.Headers.TryAddWithoutValidation("Authorization", h); }
  private static bool SameOrigin(string a, string b) => Uri.TryCreate(a, UriKind.Absolute, out var ua) && Uri.TryCreate(b, UriKind.Absolute, out var ub) &&
  ua.Scheme.Equals(ub.Scheme, StringComparison.OrdinalIgnoreCase) && ua.Authority.Equals(ub.Authority, StringComparison.OrdinalIgnoreCase);
  public string RemapToRoute(string url) => RouteIsExternal && _externalBase != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && SameOrigin(url, _internalBase) ? _externalBase + u.PathAndQuery : url;
  public string AssetUrl(string ulid, string kind) => $"{Base}/api/v1/songs/{ulid}/assets/{kind}"; public string ArtistAvatarUrl(string id, int size = 300) => $"{Base}/api/v1/artists/{Uri.EscapeDataString(id)}/avatar?size={size}";
  public string AlbumCoverUrl(string id, int size = 300) => $"{Base}/api/v1/albums/{Uri.EscapeDataString(id)}/cover?size={size}";
  public string PreviewUrl(string platform, string id) => platform == "nas" ? $"{Base}/api/music/audio?id={Uri.EscapeDataString(id)}" : $"{Base}/api/preview?platform={Uri.EscapeDataString(platform)}&id={Uri.EscapeDataString(id)}";
  public Task<InfoResponse> GetInfoAsync(CancellationToken ct = default) => GetJsonAsync<InfoResponse>("/api/v1/info", ct).ContinueWith(t => t.Result ?? throw new HttpRequestException("/api/v1/info 无响应"), ct);
  public async Task<List<SongRow>> GetSongsAsync(CancellationToken ct = default) => await GetCachedJsonAsync<List<SongRow>>("/api/v1/songs", ct) ?? [];
  public async Task<List<SongEntry>> LoadLibraryAsync(CancellationToken ct = default) { var rows = await GetSongsAsync(ct); var list = new List<SongEntry>(rows.Count); foreach (var r in rows) { if (r.Id.Length == 0) continue;
      list.Add(MapSong(r.Id, r.Artist, r.Title, r.DurationMs, r.AccompanimentState, r.HasMv, r.HasCover, r.CoverURL)); } return list; }
  public SongEntry ToEntry(LibrarySong r) => MapSong(r.Id, r.Artist, r.Title, r.DurationMs, r.AccompanimentState, r.HasMv, r.HasCover, r.CoverURL);
  private SongEntry MapSong(string id, string artist, string title, int? durMs, string? accState, bool? hasMv, bool? hasCover, string? coverUrl) { var accReady = accState == "ready";
    return new SongEntry { Key = id, Source = SongSource.Nas, Artist = artist, Title = title, DurationMs = durMs ?? 0, Original = AssetUrl(id, "original"), Accompaniment = accReady ? AssetUrl(id, "accompaniment") : null,
      Mv = hasMv == true ? AssetUrl(id, "mv") : null, Lyrics = AssetUrl(id, "lyrics"), AssetsVerified = accReady && hasMv.HasValue,
      CoverUrl = Uri.TryCreate(coverUrl, UriKind.Absolute, out var cu) && cu.Scheme is "http" or "https" ? cu.AbsoluteUri : hasCover == true ? $"{Base}/api/v1/songs/{id}/cover" : null, }; }
  public Task<SongDetail?> GetDetailAsync(string ulid, CancellationToken ct = default) => GetJsonAsync<SongDetail>($"/api/v1/songs/{ulid}", ct);
  public async Task ApplyDetailAsync(SongEntry song, CancellationToken ct = default) { try { var d = await GetDetailAsync(song.Key, ct); if (d == null) return;
      song.Accompaniment = d.AccompanimentState == "ready" && d.Assets?.Accompaniment != null ? AssetUrl(song.Key, "accompaniment") : null; song.Original = d.Assets?.Original != null ? AssetUrl(song.Key, "original") : null;
      song.Mv = d.Assets?.Mv != null ? AssetUrl(song.Key, "mv") : null; if (d.Assets?.Lyrics == null && d.Assets?.LyricsSrc == null) song.Lyrics = null; song.AssetsVerified = true; }
    catch (Exception ex) { Logger.Warn($"详情拉取失败 {song.Key}: {ex.Message}"); } }
  public async Task<string?> FetchLyricsLrcAsync(string ulid, CancellationToken ct = default) { try { var bytes = await GetCachedBytesAsync($"/api/v1/songs/{ulid}/lyrics?format=lrc", ct); return bytes is { Length: > 0 }
      ? Encoding.UTF8.GetString(bytes) : null; } catch (Exception ex) { Logger.Warn($"歌词拉取失败 {ulid}: {ex.Message}"); return null; } }
  public async Task<SearchResponse> SearchAsync(string query, int page = 1, int ownedPage = 1, CancellationToken ct = default)
  => await GetJsonAsync<SearchResponse>($"/api/search?q={Uri.EscapeDataString(query)}&page={page}&ownedPage={ownedPage}", ct) ?? new();
  public async Task<(string songId, bool duplicate)> DownloadAsync(CloudRow item, CancellationToken ct = default) { using var req = new HttpRequestMessage(HttpMethod.Post, $"{Base}/api/download") {
      Content = JsonContent.Create(new { id = item.Id, platform = item.Platform, title = item.Title, artist = item.Artist, album = item.Album }) }; ApplyAuth(req); using var resp = await HttpHub.Api.SendAsync(req, ct);
    resp.EnsureSuccessStatusCode(); var p = await resp.Content.ReadFromJsonAsync<JsonElement>(ct); if (!p.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean()) throw new HttpRequestException("服务端返回 ok=false");
    var dup = p.TryGetProperty("duplicate", out var dEl) && dEl.GetBoolean(); var sid = p.TryGetProperty("result", out var r) && r.TryGetProperty("songId", out var s) ? s.GetString() ?? "" : ""; return (sid, dup); }
  public Task<DouyinHotChart?> GetDouyinHotChartAsync(CancellationToken ct = default) => GetCachedJsonAsync<DouyinHotChart>("/api/v1/charts/douyin-hot", ct);
  public async Task<string?> FetchPreviewLyricsAsync(string platform, string id, string artist = "", string title = "", CancellationToken ct = default) { try {
      var url = $"{Base}/api/lyrics?platform={Uri.EscapeDataString(platform)}&id={Uri.EscapeDataString(id)}&artist={Uri.EscapeDataString(artist)}&title={Uri.EscapeDataString(title)}";
      using var req = new HttpRequestMessage(HttpMethod.Get, url); ApplyAuth(req); using var resp = await HttpHub.Api.SendAsync(req, ct); return resp.IsSuccessStatusCode ? await resp.Content.ReadAsStringAsync(ct) : null; }
    catch { return null; } } public Task<PlaylistsResponse?> GetPlaylistsAsync(CancellationToken ct = default) => GetJsonAsync<PlaylistsResponse>("/api/v1/playlists", ct);
  public Task<RemoteFavorites?> GetFavoritesAsync(CancellationToken ct = default) => GetJsonAsync<RemoteFavorites>("/api/v1/favorites", ct);
  public Task<bool?> PutPlaylistAsync(RemotePlaylist playlist, CancellationToken ct = default) => PutAcceptedAsync("/api/v1/playlists", playlist, ct);
  public Task<bool?> PutFavoritesAsync(List<string> songIds, long stamp, CancellationToken ct = default)
  => PutAcceptedAsync("/api/v1/favorites", new RemoteFavorites { SongIds = songIds, UpdatedAt = stamp, UpdatedBy = "Windows-Player" }, ct); private async Task<bool?> PutAcceptedAsync<T>(string path, T body, CancellationToken ct) { try {
      using var req = new HttpRequestMessage(HttpMethod.Put, Base + path) { Content = JsonContent.Create(body) }; ApplyAuth(req); using var resp = await HttpHub.Api.SendAsync(req, ct); if (!resp.IsSuccessStatusCode) return null;
      var p = await resp.Content.ReadFromJsonAsync<JsonElement>(ct); return p.TryGetProperty("accepted", out var a) && a.GetBoolean(); } catch { return null; } }
  public async Task<List<LibraryArtist>> GetArtistsAsync(CancellationToken ct = default) => await GetCachedJsonAsync<List<LibraryArtist>>("/api/v1/library/artists", ct) ?? [];
  public Task<ArtistDetailResponse?> GetArtistDetailAsync(string artistId, CancellationToken ct = default) => GetJsonAsync<ArtistDetailResponse>($"/api/v1/library/artists/{Uri.EscapeDataString(artistId)}", ct);
  public async Task<List<LibraryAlbum>> GetAlbumsAsync(string sort = "title", string kind = "all", CancellationToken ct = default)
  => (await GetCachedJsonAsync<AlbumsResponse>($"/api/v1/library/albums?sort={Uri.EscapeDataString(sort)}&kind={Uri.EscapeDataString(kind)}", ct))?.Albums ?? [];
  public Task<AlbumDetailResponse?> GetAlbumDetailAsync(string albumId, CancellationToken ct = default) => GetJsonAsync<AlbumDetailResponse>($"/api/v1/library/albums/{Uri.EscapeDataString(albumId)}", ct);
  public async Task<byte[]?> FetchCoverAsync(string url, CancellationToken ct = default) { try { using var req = new HttpRequestMessage(HttpMethod.Get, RemapToRoute(url)); ApplyAuth(req);
      using var resp = await HttpHub.Api.SendAsync(req, ct); return resp.IsSuccessStatusCode ? await resp.Content.ReadAsByteArrayAsync(ct) : null; } catch { return null; } }
  private async Task<T?> GetJsonAsync<T>(string path, CancellationToken ct) where T : class { using var req = new HttpRequestMessage(HttpMethod.Get, Base + path); ApplyAuth(req);
    using var resp = await HttpHub.Api.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); resp.EnsureSuccessStatusCode(); return await resp.Content.ReadFromJsonAsync<T>(JsonOpts, ct); }
  private async Task<T?> GetCachedJsonAsync<T>(string path, CancellationToken ct) where T : class { var bytes = await GetCachedBytesAsync(path, ct); return bytes is { Length: > 0 } ? JsonSerializer.Deserialize<T>(bytes, JsonOpts) : null;
  }
  private async Task<byte[]?> GetCachedBytesAsync(string path, CancellationToken ct) { var url = Base + path; var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..20];
    var dataFile = Path.Combine(ApiCacheDir, key + ".bin"); var etagFile = Path.Combine(ApiCacheDir, key + ".etag"); if (!MemEtags.TryGetValue(key, out var cached) && File.Exists(dataFile) && File.Exists(etagFile)) {
      try { cached = (await File.ReadAllTextAsync(etagFile, ct), await File.ReadAllBytesAsync(dataFile, ct)); MemEtags[key] = cached; } catch { } } using var req = new HttpRequestMessage(HttpMethod.Get, url); ApplyAuth(req);
    if (cached.ETag is { Length: > 0 }) req.Headers.TryAddWithoutValidation("If-None-Match", cached.ETag); using var resp = await HttpHub.Api.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    if (resp.StatusCode == HttpStatusCode.NotModified && cached.Body is { Length: > 0 }) return cached.Body; resp.EnsureSuccessStatusCode(); var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
    var etag = resp.Headers.TryGetValues("ETag", out var vals) ? vals.FirstOrDefault() ?? "" : ""; if (etag.Length > 0 && bytes.Length > 0) { MemEtags[key] = (etag, bytes);
      _ = Task.Run(() => { try { Directory.CreateDirectory(ApiCacheDir); AtomicFile.WriteBytes(dataFile, bytes); File.WriteAllText(etagFile, etag); } catch { } }, CancellationToken.None); } return bytes; }
  public sealed class InfoResponse { public string LibraryId { get; set; } = ""; public string Epoch { get; set; } = ""; public long Revision { get; set; } public int SongCount { get; set; } }
  public sealed class SongRow { public string Id { get; set; } = ""; public string Artist { get; set; } = ""; public string Title { get; set; } = ""; public int? DurationMs { get; set; } public bool? HasCover { get; set; }
    public bool? HasMv { get; set; } public string? CoverURL { get; set; } public string? AccompanimentState { get; set; } }
  public sealed class AssetRef { public string File { get; set; } = ""; }
  public sealed class SongDetailAssets { public AssetRef? Accompaniment { get; set; } public AssetRef? Original { get; set; } public AssetRef? Mv { get; set; } public string? Lyrics { get; set; } public string? LyricsSrc { get; set; } }
  public sealed class SongDetail { public string SongId { get; set; } = ""; public string Artist { get; set; } = ""; public string Title { get; set; } = ""; public SongDetailAssets? Assets { get; set; }
    public string? AccompanimentState { get; set; } }
  public sealed class SearchResponse { public List<CloudRow> Owned { get; set; } = []; public List<CloudRow> Online { get; set; } = []; public int Page { get; set; } public int OwnedPage { get; set; } public bool OnlineHasMore { get; set;
    } public bool OwnedHasMore { get; set; } public string? MusicError { get; set; } }
  public sealed class CloudRow { public string Id { get; set; } = ""; public string Platform { get; set; } = ""; public string Title { get; set; } = ""; public string Artist { get; set; } = ""; public string Album { get; set; } = "";
    public string Quality { get; set; } = ""; public string? Cover { get; set; } }
  public sealed class DouyinHotHit { public string Id { get; set; } = ""; public string Platform { get; set; } = ""; public string Title { get; set; } = ""; public string Artist { get; set; } = ""; public string? Album { get; set; }
    public string? Quality { get; set; } public string? Cover { get; set; } public long? DurationMs { get; set; } }
  public sealed class DouyinHotItem { public int Rank { get; set; } public DouyinHotHit Hit { get; set; } = new(); public string Status { get; set; } = "online"; public string? SongId { get; set; } public bool HasAccompaniment { get; set;
    } public string? StreamUrl { get; set; } }
  public sealed class DouyinHotChart { public long UpdatedAt { get; set; } public string Date { get; set; } = ""; public string Title { get; set; } = ""; public string Description { get; set; } = "";
    public List<DouyinHotItem> Items { get; set; } = []; }
  public sealed class RemotePlaylist { [JsonPropertyName("id")] public string Id { get; set; } = ""; [JsonPropertyName("name")] public string Name { get; set; } = ""; [JsonPropertyName("songIds")] public List<string> SongIds { get; set; }
    = []; [JsonPropertyName("updatedAt")] public long UpdatedAt { get; set; } [JsonPropertyName("updatedBy")] public string? UpdatedBy { get; set; } [JsonPropertyName("deleted")] public bool? Deleted { get; set; } }
  public sealed class PlaylistsResponse { [JsonPropertyName("playlists")] public List<RemotePlaylist> Playlists { get; set; } = []; [JsonPropertyName("serverTimeMs")] public long ServerTimeMs { get; set; } }
  public sealed class RemoteFavorites { [JsonPropertyName("songIds")] public List<string>? SongIds { get; set; } [JsonPropertyName("updatedAt")] public long UpdatedAt { get; set; }
    [JsonPropertyName("updatedBy")] public string? UpdatedBy { get; set; } }
  public sealed class LibraryArtist { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string? Initial { get; set; } public string? SortKey { get; set; } public int SongCount { get; set; }
    public int AlbumCount { get; set; } public string? CoverSongId { get; set; } }
  public sealed class LibraryAlbum { public string Id { get; set; } = ""; public string Title { get; set; } = ""; public string ArtistId { get; set; } = ""; public string DisplayArtist { get; set; } = ""; public int? Year { get; set; }
    public int TrackCount { get; set; } public string? Kind { get; set; } public string? CoverSongId { get; set; } public string? SortKey { get; set; } public string? Initial { get; set; } }
  public sealed class LibrarySong { public string Id { get; set; } = ""; public string Artist { get; set; } = ""; public string Title { get; set; } = ""; public int? DurationMs { get; set; } public bool? HasCover { get; set; }
    public bool? HasMv { get; set; } public string? CoverURL { get; set; } public string? AccompanimentState { get; set; } public string? Album { get; set; } }
  public sealed class ArtistDetailResponse { public LibraryArtist Artist { get; set; } = new(); public List<LibraryAlbum> Albums { get; set; } = []; public List<LibrarySong> Songs { get; set; } = []; }
  public sealed class AlbumTrackRow { public int DiscNo { get; set; } public int? TrackNo { get; set; } public LibrarySong Song { get; set; } = new(); }
  public sealed class AlbumDetailResponse { public LibraryAlbum Album { get; set; } = new(); public List<AlbumTrackRow> Tracks { get; set; } = []; }
  public sealed class AlbumsResponse { public List<LibraryAlbum> Albums { get; set; } = []; } }
public static class LocalLibrary {
  public static (List<SongEntry> songs, List<string> diagnostics) Scan(string root) { if (!Directory.Exists(root)) return ([], ["目录不存在: " + root]); var dirs = Directory.GetDirectories(root);
    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase); var results = new (SongEntry? Song, string? Diag)[dirs.Length]; Parallel.For(0, dirs.Length, i => results[i] = ScanOne(dirs[i])); var songs = new List<SongEntry>(dirs.Length);
    var diags = new List<string>(); foreach (var (s, d) in results) { if (d != null) diags.Add(d); if (s != null) songs.Add(s); } return (songs, diags); }
  private static (SongEntry? Song, string? Diag) ScanOne(string dir) { var name = Path.GetFileName(dir); try { var metaPath = Path.Combine(dir, "meta.json"); if (!File.Exists(metaPath)) return (null, $"{name}: 缺 meta.json，跳过");
      using var doc = JsonDocument.Parse(File.ReadAllBytes(metaPath)); var m = doc.RootElement; var artist = m.TryGetProperty("artist", out var a) ? a.GetString() ?? "" : "";
      var title = m.TryGetProperty("title", out var t) ? t.GetString() ?? "" : ""; if (artist.Length == 0 && title.Length == 0) return (null, $"{name}: 缺歌手/歌名，跳过");
      var dur = m.TryGetProperty("durationMs", out var d) && d.TryGetInt64(out var dv) ? (int)dv : 0; var off = m.TryGetProperty("lyricsOffsetMs", out var o) && o.TryGetInt32(out var ov) ? ov : 0;
      var canonicalDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)); var prefix = canonicalDir + Path.DirectorySeparatorChar; string? acc = null, ori = null, mv = null, lrc = null, warn = null;
      if (m.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Object) { acc = ResolveAsset(assets, "accompaniment", canonicalDir, prefix); ori = ResolveAsset(assets, "original", canonicalDir, prefix);
        mv = ResolveAsset(assets, "mv", canonicalDir, prefix); lrc = ResolveAsset(assets, "lyricsSrc", canonicalDir, prefix) ?? ResolveAsset(assets, "lyrics", canonicalDir, prefix); }
      if (acc != null && ori != null && string.Equals(acc, ori, StringComparison.OrdinalIgnoreCase)) { acc = null; warn = $"{name}: 伴奏与原唱是同一文件，伴奏不可用"; } if (acc == null && ori == null) return (null, $"{name}: 缺少可用的原唱/伴奏，跳过");
      var cover = Path.Combine(canonicalDir, "cover.jpg"); return (new SongEntry { Key = canonicalDir, Source = SongSource.Local, Artist = artist, Title = title, DurationMs = dur, LyricsOffsetMs = off,
        Accompaniment = acc, Original = ori, Mv = mv, Lyrics = lrc, CoverPath = File.Exists(cover) ? cover : null, AssetsVerified = true, }, warn); } catch (Exception ex) { return (null, $"{name}: meta.json 解析失败（{ex.Message}），跳过"); } }
  private static string? ResolveAsset(JsonElement assets, string kind, string dir, string safePrefix) { if (!assets.TryGetProperty(kind, out var node)) return null;
    var file = node.ValueKind == JsonValueKind.Object && node.TryGetProperty("file", out var f) ? f.GetString() : node.ValueKind == JsonValueKind.String ? node.GetString() : null; if (string.IsNullOrWhiteSpace(file)) return null; try {
      var full = Path.GetFullPath(Path.Combine(dir, file)); if (!full.StartsWith(safePrefix, StringComparison.OrdinalIgnoreCase)) return null; return new FileInfo(full) is { Exists: true, Length: > 0 } ? full : null; }
    catch { return null; } } }
