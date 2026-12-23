using System.Collections.Concurrent; using System.IO; using System.IO.Compression; using System.Net.Http; using System.Net.Http.Json; using System.Text; using System.Text.Json; using System.Text.Json.Serialization;
using System.Text.RegularExpressions; using KaraokeRoom.PlayerWin.Core;
namespace KaraokeRoom.PlayerWin.Services;
public static class CloudMusic { private const int PageSize = 30; private const string ChromeUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";
  private const string IphoneUa = "Mozilla/5.0 (iPhone; CPU iPhone OS 9_1 like Mac OS X) AppleWebKit/601.1.46 (KHTML, like Gecko) Version/9.0 Mobile/13B143 Safari/601.1";
  private static readonly ConcurrentDictionary<string, (string Url, DateTime Exp)> StreamCache = new(); private static HttpClient Http => HttpHub.Fast; private static Random Rng => Random.Shared; static CloudMusic() {
    try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch (Exception ex) { Logger.Warn("注册 GB18030 编码失败: " + ex.Message); } }
  public static async Task<string?> FindKuwoCoverUrlAsync(string artist, string title) { var rows = await SearchKuwoAsync($"{artist} {title}".Trim(), 1, CancellationToken.None);
    return rows.FirstOrDefault(r => !string.IsNullOrEmpty(r.Cover) && (string.IsNullOrWhiteSpace(artist) || r.Artist.Contains(artist.Trim(), StringComparison.OrdinalIgnoreCase) || artist.Contains(r.Artist, StringComparison.OrdinalIgnoreCase)))?.Cover
    ?? rows.FirstOrDefault(r => !string.IsNullOrEmpty(r.Cover))?.Cover; } public static async Task<(List<NasClient.CloudRow> Rows, bool HasMore)> SearchOnlineAsync( string keyword, int page, CancellationToken ct = default) {
    keyword = keyword.Trim(); if (keyword.Length == 0) return (new(), false); if (page < 1) page = 1;
    var sources = await Task.WhenAll( SearchKuwoAsync(keyword, page, ct), SearchMiguAsync(keyword, page, ct), SearchQqAsync(keyword, page, ct)); var rows = new List<NasClient.CloudRow>(); var full = false;
    foreach (var list in sources) { if (list.Count >= PageSize) full = true; rows.AddRange(list); } return (rows, full); }
  private static async Task<string?> GetBodyAsync(string url, string ua, string? referer = null, CancellationToken ct = default) { try { using var req = new HttpRequestMessage(HttpMethod.Get, url);
      req.Headers.TryAddWithoutValidation("User-Agent", ua); if (referer != null) req.Headers.TryAddWithoutValidation("Referer", referer); using var resp = await Http.SendAsync(req, ct); if (!resp.IsSuccessStatusCode) return null;
      return await resp.Content.ReadAsStringAsync(ct); } catch (Exception ex) { Logger.Warn("直连搜索请求失败 " + url + ": " + ex.Message); return null; } }
  private static async Task<List<NasClient.CloudRow>> SearchKuwoAsync(string keyword, int page, CancellationToken ct) { var url = "https://www.kuwo.cn/search/searchMusicBykeyWord?vipver=1&client=kt&ft=music&cluster=0" +
    "&strategy=2012&encoding=utf8&rformat=json&mobi=1&issubtitle=1&show_copyright_off=1" + $"&pn={page - 1}&rn={PageSize}&all={Uri.EscapeDataString(keyword)}"; var body = await GetBodyAsync(url, "Mozilla/5.0", ct: ct);
    if (body == null) return new(); try { var resp = JsonSerializer.Deserialize<KuwoResp>(body); var outRows = new List<NasClient.CloudRow>(); if (resp?.AbsList == null) return outRows; foreach (var item in resp.AbsList) {
        var id = item.MusicRid.StartsWith("MUSIC_", StringComparison.Ordinal) ? item.MusicRid["MUSIC_".Length..] : item.MusicRid; if (id.Length == 0 || item.SongName.Trim().Length == 0) continue; var cover = Enlarge(item.Cover);
        if (item.AlbumPic.Trim().Length > 0) { var large = item.AlbumPic.StartsWith("120/", StringComparison.Ordinal) ? "800" + item.AlbumPic[3..] : item.AlbumPic; cover = "https://img1.kuwo.cn/star/albumcover/" + large; }
        outRows.Add(new NasClient.CloudRow { Id = id, Platform = "kuwo", Title = item.SongName, Artist = item.Artist, Album = item.Album, Quality = KuwoQuality(item.MInfo), Cover = cover, }); } return outRows; }
    catch (Exception ex) { Logger.Warn("酷我搜索解析失败: " + ex.Message); return new(); } }
  private static string KuwoQuality(string minfo) { var low = minfo.ToLowerInvariant(); if (low.Contains("flac") || low.Contains("ape")) return "FLAC"; var best = 0;
    foreach (var part in low.Split(';')) foreach (var attr in part.Split(',')) { var pair = attr.Split(':', 2);
      if (pair.Length == 2 && (pair[0] == "bitrate" || pair[0] == "level") && int.TryParse(pair[1], out var n) && n > best) best = n; } return best >= 800 ? "FLAC" : best >= 256 ? "320K" : best > 0 ? $"{best}K" : "320K"; }
  private static async Task<List<NasClient.CloudRow>> SearchMiguAsync(string keyword, int page, CancellationToken ct) {
    var url = "http://pd.musicapp.migu.cn/MIGUM2.0/v1.0/content/search_all.do?ua=Android_migu&version=5.0.1" + $"&text={Uri.EscapeDataString(keyword)}&pageNo={page}&pageSize={PageSize}" +
    "&searchSwitch=" + Uri.EscapeDataString("""{"song":1,"album":0,"singer":0,"tagSong":0,"mvSong":0,"songlist":0,"bestShow":1}"""); var body = await GetBodyAsync(url, "Mozilla/5.0", ct: ct); if (body == null) return new(); try {
      var resp = JsonSerializer.Deserialize<MiguResp>(body); var outRows = new List<NasClient.CloudRow>(); var result = resp?.SongResultData?.Result; if (result == null) return outRows; foreach (var item in result) {
        var title = item.SongName.Length > 0 ? item.SongName : item.Name; var id = item.CopyrightId.Length > 0 ? item.CopyrightId : item.ContentId; if (id.Length == 0 || title.Trim().Length == 0) continue; var quality = "320K";
        if (item.RateFormats is { Count: 0 }) quality = "FLAC"; else if (item.RateFormats != null) foreach (var rate in item.RateFormats) { var blob = (rate.FormatType + rate.FileType).ToLowerInvariant();
          if (blob.Contains("flac") || blob.Contains("sq") || blob.Contains("zq")) { quality = "FLAC"; break; } } var cover = Enlarge(item.Img3.Length > 0 ? item.Img3 : item.Img1); outRows.Add(new NasClient.CloudRow {
          Id = id, Platform = "migu", Title = title, Artist = item.Singer, Album = item.Album, Quality = quality, Cover = cover, }); } return outRows; } catch (Exception ex) { Logger.Warn("咪咕搜索解析失败: " + ex.Message); return new(); } }
  private static async Task<List<NasClient.CloudRow>> SearchQqAsync(string keyword, int page, CancellationToken ct) {
    var url = "http://c.y.qq.com/soso/fcgi-bin/search_for_qq_cp?format=json" + $"&w={Uri.EscapeDataString(keyword)}&p={page}&n={PageSize}"; var body = await GetBodyAsync(url, "Mozilla/5.0", "https://y.qq.com/", ct);
    if (body == null) return new(); try { var resp = JsonSerializer.Deserialize<QqResp>(body); var outRows = new List<NasClient.CloudRow>(); var list = resp?.Data?.Song?.List; if (list == null) return outRows;
      foreach (var item in list) { if (item.SongMid.Length == 0 || item.SongName.Trim().Length == 0) continue; var quality = item.SizeFlac > 0 ? "FLAC" : item.Size320 > 0 ? "320K" : "HQ";
        var cover = item.AlbumMid.Length > 0 ? "https://y.gtimg.cn/music/photo_new/T002R800x800M000" + item.AlbumMid + ".jpg" : null; outRows.Add(new NasClient.CloudRow {
          Id = item.SongMid, Platform = "qq", Title = item.SongName, Artist = string.Join("、", item.Singer.Where(s => s.Name.Length > 0).Select(s => s.Name)), Album = item.AlbumName, Quality = quality, Cover = cover, }); } return outRows;
    } catch (Exception ex) { Logger.Warn("QQ 搜索解析失败: " + ex.Message); return new(); } }
  private static string? Enlarge(string? raw) { raw = (raw ?? "").Trim(); if (!raw.StartsWith("http", StringComparison.Ordinal)) return null;
    foreach (var size in new[] { "/58/", "/120/", "/240/", "/300/", "/500/" }) if (raw.Contains(size)) return raw.Replace(size, "/800/"); return raw.Replace("300x300", "800x800"); }
  public static async Task<string?> StreamUrlAsync(string platform, string id, CancellationToken ct = default) { platform = platform.Trim(); id = id.Trim(); if (platform.Length == 0 || id.Length == 0) return null;
    var key = platform + "\n" + id; if (StreamCache.TryGetValue(key, out var hit) && DateTime.UtcNow < hit.Exp && hit.Url.Length > 0) return hit.Url; var url = platform switch {
      "kuwo" => await KuwoStreamUrlAsync(id, ct), "qq" => await QqStreamUrlAsync(id, ct), _ => null, }; if (url != null) StreamCache[key] = (url, DateTime.UtcNow.AddMinutes(10)); return url; }
  private static async Task<string?> KuwoStreamUrlAsync(string rid, CancellationToken ct) { var user = $"C_APK_guanwang_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{Rng.Next(1000000)}";
    foreach (var br in new[] { "128kmp3", "320kmp3", "flac", "2000kflac" }) { var url = "https://mobi.kuwo.cn/mobi.s?f=web&source=kwplayercar_ar_6.0.0.9_B_jiakong_vh.apk" +
      $"&from=PC&type=convert_url_with_sign&br={br}&rid={Uri.EscapeDataString(rid)}&user={user}"; var body = await GetBodyAsync(url, ChromeUa, ct: ct); if (body == null) continue; try { using var doc = JsonDocument.Parse(body);
        var direct = doc.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("url", out var u) ? u.GetString() : null; if (!string.IsNullOrWhiteSpace(direct)) return direct; } catch { } }
    return await KuwoPlayUrlAsync(rid, ct); }
  private static async Task<string?> KuwoPlayUrlAsync(string rid, CancellationToken ct) { try {
      using var req = new HttpRequestMessage(HttpMethod.Get, $"http://www.kuwo.cn/api/v1/www/music/playUrl?mid={Uri.EscapeDataString(rid)}&type=music&httpsStatus=1"); req.Headers.TryAddWithoutValidation("User-Agent", ChromeUa);
      req.Headers.TryAddWithoutValidation("Cookie", "kw_token=secret_token"); req.Headers.TryAddWithoutValidation("Secret", "kuwo_web_secret"); req.Headers.TryAddWithoutValidation("Referer", "http://www.kuwo.cn/");
      using var resp = await Http.SendAsync(req, ct); if (!resp.IsSuccessStatusCode) return null; using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
      return doc.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("url", out var u) ? u.GetString() : null; } catch (Exception ex) { Logger.Warn($"酷我 playUrl 直链失败 {rid}: " + ex.Message); return null; } }
  private static async Task<string?> QqStreamUrlAsync(string songMid, CancellationToken ct) { var guid = (Rng.NextInt64(1000000000, 9000000000)).ToString();
    var filenames = new[] { $"M800{songMid}{songMid}.mp3", $"M500{songMid}{songMid}.mp3" }; var payload = new { comm = new {
        cv = 4747474, ct = 24, format = "json", inCharset = "utf-8", outCharset = "utf-8", notice = 0, platform = "yqq.json", needNewCode = 1, uin = 0, }, req_1 = new { module = "music.vkey.GetVkey", method = "UrlGetVkey", param = new {
          guid, songmid = new[] { songMid, songMid }, songtype = new[] { 0, 0 }, uin = "0", loginflag = 1, platform = "20", filename = filenames, }, }, };
    try { using var req = new HttpRequestMessage(HttpMethod.Post, "https://u.y.qq.com/cgi-bin/musicu.fcg") { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };
      req.Headers.TryAddWithoutValidation("User-Agent", IphoneUa); req.Headers.TryAddWithoutValidation("Referer", "http://y.qq.com/"); using var resp = await Http.SendAsync(req, ct); if (!resp.IsSuccessStatusCode) return null;
      using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct)); if (!doc.RootElement.TryGetProperty("req_1", out var req1) || !req1.TryGetProperty("data", out var data) ||
      !data.TryGetProperty("midurlinfo", out var infos) || infos.ValueKind != JsonValueKind.Array) return null; var byName = new Dictionary<string, string>(); foreach (var info in infos.EnumerateArray()) {
        var fn = info.TryGetProperty("filename", out var f) ? f.GetString() : null; var purl = info.TryGetProperty("purl", out var p) ? p.GetString() : null; if (fn != null && !string.IsNullOrWhiteSpace(purl)) byName[fn] = purl; }
      foreach (var fn in filenames) if (byName.TryGetValue(fn, out var purl)) return "https://ws.stream.qqmusic.qq.com/" + purl; return null; } catch (Exception ex) { Logger.Warn($"QQ vkey 直链失败 {songMid}: " + ex.Message); return null; } }
  public static async Task<string?> FetchLyricsAsync(string platform, string id, string artist, string title, CancellationToken ct = default) { if (platform == "kuwo" && id.Trim().Length > 0) { var primary = await KuwoLyricsAsync(id, ct);
      if (Usable(primary)) return primary; } if (title.Trim().Length > 0) { var rows = await SearchKuwoAsync($"{artist} {title}".Trim(), 1, ct); foreach (var row in rows.Take(3)) { var via = await KuwoLyricsAsync(row.Id, ct);
        if (Usable(via)) return via; } } return null; }
  private static bool Usable(string? text) { if (string.IsNullOrWhiteSpace(text)) return false; foreach (var raw in text.Split('\n')) { var line = raw.Trim().TrimStart('\uFEFF'); if (line.Length == 0) continue;
      if (LineRe.IsMatch(line)) return true; if (TagRe.IsMatch(line)) continue; if (line.Contains("纯音乐") || line.Contains("暂无歌词") || line.Contains("没有歌词")) return false; return true; } return false; }
  private static readonly byte[] LyricKey = "yeelion"u8.ToArray();
  private static async Task<string?> KuwoLyricsAsync(string rid, CancellationToken ct) { try { var payload = "user=12345,web,web,web&requester=localhost&req=1&rid=MUSIC_" + rid + "&lrcx=1";
      var query = Convert.ToBase64String(Xor(Encoding.ASCII.GetBytes(payload))); var ip = $"{Rng.Next(1, 254)}.{Rng.Next(0, 255)}.{Rng.Next(0, 255)}.{Rng.Next(1, 254)}";
      using var req = new HttpRequestMessage(HttpMethod.Get, "http://newlyric.kuwo.cn/newlyric.lrc?" + query); req.Headers.TryAddWithoutValidation("User-Agent", ChromeUa); req.Headers.TryAddWithoutValidation("X-Forwarded-For", ip);
      using var resp = await Http.SendAsync(req, ct); if (!resp.IsSuccessStatusCode) return null; var body = await resp.Content.ReadAsByteArrayAsync(ct); var head = Encoding.ASCII.GetBytes("tp=content");
      if (body.Length < head.Length || !body.AsSpan(0, head.Length).SequenceEqual(head)) return null; var sep = body.AsSpan().IndexOf("\r\n\r\n"u8); if (sep < 0) return null; byte[] plain;
      using (var zs = new ZLibStream(new MemoryStream(body[(sep + 4)..]), CompressionMode.Decompress)) { using var inflated = new MemoryStream(); await zs.CopyToAsync(inflated, ct); plain = inflated.ToArray(); }
      var b64 = Regex.Replace(Encoding.ASCII.GetString(plain), @"\s", ""); var decoded = Convert.FromBase64String(b64); var encoding = Encoding.GetEncoding("GB18030"); return ConvertKuwoLyric(encoding.GetString(Xor(decoded))); }
    catch (Exception ex) { Logger.Warn($"酷我直连歌词失败 {rid}: " + ex.Message); return null; } }
  private static byte[] Xor(byte[] data) { var outBytes = new byte[data.Length]; for (var i = 0; i < data.Length; i++) outBytes[i] = (byte)(data[i] ^ LyricKey[i % LyricKey.Length]); return outBytes; }
  private static readonly Regex LineRe = new(@"^\[(\d{2}):(\d{2})\.(\d{3})\](.*)$", RegexOptions.Compiled); private static readonly Regex TagRe = new(@"^\[[A-Za-z]+:[^\]]*\]$", RegexOptions.Compiled);
  private static readonly Regex WordRe = new(@"<(-?\d+),(-?\d+)>([^<]*)", RegexOptions.Compiled);
  private static string ConvertKuwoLyric(string raw) { var lines = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries); var outLines = new List<string>(lines.Length);
    for (var i = 0; i < lines.Length; i++) { var line = lines[i].Trim(); if (line.Length == 0) continue; var m = LineRe.Match(line); if (!m.Success) { if (TagRe.IsMatch(line)) outLines.Add(line); continue; }
      var payload = m.Groups[4].Value; if (IsTranslation(payload)) continue; var text = PayloadText(payload); if (text.Length == 0) continue; var ts = $"[{m.Groups[1].Value}:{m.Groups[2].Value}.{m.Groups[3].Value}]";
      outLines.Add(ts + text); string? roma = null, trans = null; while (i + 1 < lines.Length && LineRe.Match(lines[i + 1].Trim()) is { Success: true } nm && nm.Groups[4].Value.StartsWith("<0,0>", StringComparison.Ordinal)) { i++;
        var nt = PayloadText(nm.Groups[4].Value); if (nt.Length == 0) continue; if (IsTranslation(nm.Groups[4].Value) && trans == null) trans = nt; else if (IsRomaji(nt) && roma == null) roma = nt; }
      if (roma != null) outLines.Add(ts + roma); if (trans != null) outLines.Add(ts + trans); } return string.Join("\n", outLines); }
  private static string PayloadText(string payload) { var matches = WordRe.Matches(payload); if (matches.Count == 0) return payload.Trim(); var b = new StringBuilder(payload.Length);
    foreach (Match match in matches) b.Append(match.Groups[3].Value); return b.ToString().Trim(); } private static bool IsHan(char r) => r is >= '\u4e00' and <= '\u9fff';
  private static bool IsKana(char r) => r is >= '\u3040' and <= '\u30ff' or >= '\uff66' and <= '\uff9f';
  private static bool IsTranslation(string p) => p.StartsWith("<0,0>", StringComparison.Ordinal) && PayloadText(p) is var t && t.Any(IsHan) && !t.Any(IsKana);
  private static bool IsRomaji(string text) => text.Any(char.IsAsciiLetter) && !text.Any(r => IsHan(r) || IsKana(r));
  private sealed class KuwoResp { [JsonPropertyName("abslist")] public List<KuwoAbs>? AbsList { get; set; } }
  private sealed class KuwoAbs { [JsonPropertyName("MUSICRID")] public string MusicRid { get; set; } = ""; [JsonPropertyName("SONGNAME")] public string SongName { get; set; } = ""; [JsonPropertyName("ARTIST")] public string Artist { get;
      set; } = ""; [JsonPropertyName("ALBUM")] public string Album { get; set; } = ""; [JsonPropertyName("hts_MVPIC")] public string Cover { get; set; } = ""; [JsonPropertyName("web_albumpic_short")] public string AlbumPic { get; set; }
    = ""; [JsonPropertyName("MINFO")] public string MInfo { get; set; } = ""; }
  private sealed class MiguResp { [JsonPropertyName("songResultData")] public MiguSongs? SongResultData { get; set; } }
  private sealed class MiguSongs { [JsonPropertyName("result")] public List<MiguSong>? Result { get; set; } }
  private sealed class MiguSong { [JsonPropertyName("name")] public string Name { get; set; } = ""; [JsonPropertyName("songName")] public string SongName { get; set; } = ""; [JsonPropertyName("singer")] public string Singer { get; set; }
    = ""; [JsonPropertyName("copyrightId")] public string CopyrightId { get; set; } = ""; [JsonPropertyName("contentId")] public string ContentId { get; set; } = ""; [JsonPropertyName("album")] public string Album { get; set; } = "";
    [JsonPropertyName("img1")] public string Img1 { get; set; } = ""; [JsonPropertyName("img3")] public string Img3 { get; set; } = ""; [JsonPropertyName("rateFormats")] public List<MiguRate>? RateFormats { get; set; } }
  private sealed class MiguRate { [JsonPropertyName("formatType")] public string FormatType { get; set; } = ""; [JsonPropertyName("fileType")] public string FileType { get; set; } = ""; }
  private sealed class QqResp { [JsonPropertyName("data")] public QqData? Data { get; set; } }
  private sealed class QqData { [JsonPropertyName("song")] public QqSong? Song { get; set; } }
  private sealed class QqSong { [JsonPropertyName("list")] public List<QqItem>? List { get; set; } }
  private sealed class QqItem { [JsonPropertyName("songname")] public string SongName { get; set; } = ""; [JsonPropertyName("songmid")] public string SongMid { get; set; } = "";
    [JsonPropertyName("albumname")] public string AlbumName { get; set; } = ""; [JsonPropertyName("albummid")] public string AlbumMid { get; set; } = ""; [JsonPropertyName("size320")] public long Size320 { get; set; }
    [JsonPropertyName("sizeflac")] public long SizeFlac { get; set; } [JsonPropertyName("singer")] public List<QqSinger> Singer { get; set; } = []; }
  private sealed class QqSinger { [JsonPropertyName("name")] public string Name { get; set; } = ""; } }
