using System.Globalization; using System.Numerics; using System.Runtime.CompilerServices; using System.Text;
namespace KaraokeRoom.PlayerWin.Models {
  public sealed record LrcWord(long TimeMs, long EndMs, string Text);
  public sealed class LrcLine { public required long TimeMs { get; init; } public long EndMs { get; init; } public required string Text { get; init; } public IReadOnlyList<LrcWord> Words { get; init; } = []; }
  public sealed class LrcDocument { public List<LrcLine> Lines { get; } = []; public bool IsEmpty => Lines.Count == 0; private int _hintIdx;
    private readonly record struct RawWord(long TimeMs, long? EndMs, string Text);
    private readonly record struct RawLine(long TimeMs, string Text, RawWord[] Words);
    public static LrcDocument Parse(string? raw) { var doc = new LrcDocument(); if (string.IsNullOrWhiteSpace(raw)) return doc; long offsetMs = 0; var pending = new List<RawLine>(64); var span = raw.AsSpan();
      Span<long> starts = stackalloc long[16]; for (var pos = 0; pos < span.Length;) { var nl = span[pos..].IndexOf('\n'); var line = (nl < 0 ? span[pos..] : span.Slice(pos, nl)).Trim();
        if (!line.IsEmpty && line[0] == '\uFEFF') line = line[1..].TrimStart(); pos += nl < 0 ? span.Length - pos : nl + 1; if (line.IsEmpty) continue;
        if (TryParseMetaOffset(line, out var isMeta, out var off) && isMeta) { if (off.HasValue) offsetMs = off.Value; continue; } int startCount = 0, cur = 0; var bad = false;
        while (cur < line.Length && line[cur] == '[') { var close = line[cur..].IndexOf(']'); if (close < 0) break; if (!TryParseTime(line.Slice(cur + 1, close - 1), out var t)) { if (startCount == 0) bad = true; break; }
          if (startCount < starts.Length) starts[startCount++] = t; cur += close + 1; while (cur < line.Length && char.IsWhiteSpace(line[cur])) cur++; } if (bad || startCount == 0) continue;
        var (plain, words) = ParseWords(line[cur..], starts[0]); if (plain.Length == 0) continue; for (var i = 0; i < startCount; i++) { var d = starts[i] - starts[0]; RawWord[] sw = words;
          if (d != 0 && words.Length > 0) { sw = new RawWord[words.Length]; for (var k = 0; k < words.Length; k++) sw[k] = new RawWord(words[k].TimeMs + d, words[k].EndMs + d, words[k].Text); }
          pending.Add(new RawLine(starts[i], plain, sw)); } } if (pending.Count == 0) return doc; pending.Sort(static (a, b) => { var c = a.TimeMs.CompareTo(b.TimeMs); if (c != 0) return c; c = string.CompareOrdinal(a.Text, b.Text);
        return c != 0 ? c : b.Words.Length.CompareTo(a.Words.Length); }); var write = 0; for (var i = 0; i < pending.Count; i++) {
        if (write > 0 && pending[write - 1].TimeMs == pending[i].TimeMs && pending[write - 1].Text == pending[i].Text) continue; pending[write++] = pending[i]; } doc.Lines.Capacity = write;
      for (var i = 0; i < write; i++) { var cur = pending[i]; var sMs = Math.Max(0L, cur.TimeMs - offsetMs); var nextMs = i + 1 < write ? Math.Max(0L, pending[i + 1].TimeMs - offsetMs) : sMs + 5000;
        var eMs = nextMs > sMs ? nextMs : sMs + 5000; LrcWord[] fw = []; if (cur.Words.Length > 0) { fw = new LrcWord[cur.Words.Length]; for (var w = 0; w < fw.Length; w++) { var rw = cur.Words[w];
            var ws = Math.Max(0L, rw.TimeMs - offsetMs); var we = rw.EndMs.HasValue ? Math.Max(ws, rw.EndMs.Value - offsetMs) : Math.Max(ws, Math.Min(eMs, ws + 5000)); fw[w] = new LrcWord(ws, we, rw.Text); } }
        doc.Lines.Add(new LrcLine { TimeMs = sMs, EndMs = eMs, Text = cur.Text, Words = fw }); } return doc; }
    private static bool TryParseMetaOffset(ReadOnlySpan<char> line, out bool isMeta, out long? offset) { isMeta = false; offset = null; if (line.Length < 4 || line[0] != '[' || line[^1] != ']') return false; var inner = line[1..^1];
      var colon = inner.IndexOf(':'); if (colon <= 0 || inner.IndexOf(']') >= 0) return false; var key = inner[..colon].Trim(); if (key.IsEmpty || !char.IsAsciiLetter(key[0])) return false;
      foreach (var c in key) if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')) return false; isMeta = true;
      if (key.Equals("offset", StringComparison.OrdinalIgnoreCase) && long.TryParse(inner[(colon + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) offset = v; return true; }
    private static bool TryParseTime(ReadOnlySpan<char> tag, out long ms) { ms = 0; var colon = tag.IndexOf(':'); if (colon is <= 0 or > 3 || !TryDigits(tag[..colon], out var min)) return false; var rest = tag[(colon + 1)..];
      var sep = rest.IndexOfAny('.', ':', ','); var secSpan = sep < 0 ? rest : rest[..sep]; if (secSpan.Length is < 1 or > 2 || !TryDigits(secSpan, out var sec) || sec > 59) return false; long fracMs = 0; if (sep >= 0) {
        var frac = rest[(sep + 1)..]; if (frac.Length is < 1 or > 3 || !TryDigits(frac, out var f)) return false; fracMs = frac.Length switch { 1 => f * 100, 2 => f * 10, _ => f }; } ms = min * 60_000 + sec * 1000 + fracMs; return true; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDigits(ReadOnlySpan<char> s, out long val) { val = 0; if (s.IsEmpty) return false; foreach (var c in s) { if ((uint)(c - '0') > 9) return false; val = val * 10 + (c - '0'); } return true; }
    private static (string Plain, RawWord[] Words) ParseWords(ReadOnlySpan<char> content, long lineStart) { if (content.IndexOfAny('<', '[') < 0) return (content.Trim().ToString(), []);
      Span<char> plainBuf = content.Length <= 256 ? stackalloc char[content.Length] : new char[content.Length]; var plainLen = 0; var words = new List<RawWord>(12); bool hasTag = false, bad = false; long time = lineStart;
      int seg = 0, i = 0; while (i < content.Length) { if (content[i] is '<' or '[') { var endCh = content[i] == '<' ? '>' : ']'; var rel = content[(i + 1)..].IndexOf(endCh);
          if (rel is > 0 and <= 10 && TryParseTime(content.Slice(i + 1, rel), out var next)) { var slice = content[seg..i]; if (!slice.IsEmpty) { slice.CopyTo(plainBuf[plainLen..]); plainLen += slice.Length;
              if (!bad) AddSeg(words, time, next, slice); } if (next < time) bad = true; hasTag = true; time = next; seg = i += rel + 2; continue; } } i++; } var tail = content[seg..]; if (!tail.IsEmpty) {
        tail.CopyTo(plainBuf[plainLen..]); plainLen += tail.Length; if (!bad && hasTag) AddSeg(words, time, null, tail); } var plainSpan = plainBuf[..plainLen].Trim(); if (plainSpan.IsEmpty) return ("", []);
      var plain = new string(plainSpan); if (!hasTag || bad || words.Count == 0) return (plain, []); words[0] = words[0] with { Text = words[0].Text.TrimStart() }; words[^1] = words[^1] with { Text = words[^1].Text.TrimEnd() };
      words.RemoveAll(static w => w.Text.Length == 0); return (plain, [.. words]); static void AddSeg(List<RawWord> list, long t, long? end, ReadOnlySpan<char> s) { var txt = new string(s);
        if (list.Count > 0 && list[^1].TimeMs == t) list[^1] = new RawWord(t, end, list[^1].Text + txt); else list.Add(new RawWord(t, end, txt)); } }
    public int ActiveIndexAt(long timeMs) { var n = Lines.Count; if (n == 0 || timeMs < Lines[0].TimeMs) return -1; var h = _hintIdx;
      if ((uint)h < (uint)n && Lines[h].TimeMs <= timeMs) { if (h + 1 == n || timeMs < Lines[h + 1].TimeMs) return h; if (Lines[h + 1].TimeMs <= timeMs && (h + 2 == n || timeMs < Lines[h + 2].TimeMs)) return _hintIdx = h + 1; }
      int lo = 0, hi = n - 1, ans = -1; while (lo <= hi) { var mid = (lo + hi) >>> 1; if (Lines[mid].TimeMs <= timeMs) { ans = mid; lo = mid + 1; } else hi = mid - 1; } return ans >= 0 ? _hintIdx = ans : -1; } } }
namespace KaraokeRoom.PlayerWin.Services {
  public static class Pinyin { private static readonly CompareInfo Zh = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;
    private static readonly (char Anchor, char Letter)[] Anchors = [ ('啊', 'a'), ('芭', 'b'), ('擦', 'c'), ('搭', 'd'), ('蛾', 'e'), ('发', 'f'), ('噶', 'g'), ('哈', 'h'),
    ('击', 'j'), ('喀', 'k'), ('垃', 'l'), ('妈', 'm'), ('拿', 'n'), ('哦', 'o'), ('啪', 'p'), ('期', 'q'), ('然', 'r'), ('撒', 's'), ('塌', 't'), ('挖', 'w'), ('夕', 'x'), ('压', 'y'), ('匝', 'z'), ];
    private const int CjkStart = 0x4E00, CjkEnd = 0xA000; private static readonly char[] Table = BuildTable(); private static readonly Dictionary<char, ulong> PolyMask = BuildPolyMask();
    private static char[] BuildTable() { var t = new char[CjkEnd - CjkStart]; Span<char> c = stackalloc char[1], a0 = [Anchors[0].Anchor], m = stackalloc char[1]; for (var code = CjkStart; code < CjkEnd; code++) { c[0] = (char)code;
        if (Zh.Compare(c, a0, CompareOptions.None) < 0) continue; int lo = 0, hi = Anchors.Length - 1; while (lo < hi) { var mid = (lo + hi + 1) >> 1; m[0] = Anchors[mid].Anchor; if (Zh.Compare(c, m, CompareOptions.None) >= 0) lo = mid;
          else hi = mid - 1; } t[code - CjkStart] = Anchors[lo].Letter; } return t; }
    private static Dictionary<char, ulong> BuildPolyMask() { var d = new Dictionary<char, ulong>(); foreach (var (ch, letters) in new (char, string)[] {
        ('乐', "ly"), ('长', "cz"), ('重', "zc"), ('行', "hx"), ('传', "cz"), ('调', "dt"), ('藏', "cz"), ('朝', "zc"), ('曾', "cz"), ('厦', "sx"), ('单', "dsc"), ('朴', "p"),
        ('茜', "xq"), ('莞', "wg"), ('弹', "dt"), ('便', "bp"), ('降', "jx"), ('宿', "sx"), }) { ulong m = 0; foreach (var l in letters) m |= BitFor(l); d[ch] = m; } return d; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] internal static ulong BitFor(char lowerAlnum) => lowerAlnum is >= 'a' and <= 'z' ? 1UL << (lowerAlnum - 'a') : lowerAlnum is >= '0' and <= '9' ? 1UL << (26 + lowerAlnum - '0') : 0UL;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static char InitialOf(char ch) { if (ch < 0x80) return char.IsAsciiLetter(ch) ? (char)(ch | 0x20) : char.IsAsciiDigit(ch) ? ch : '\0'; if (ch is >= (char)CjkStart and < (char)CjkEnd) return Table[ch - CjkStart];
      if (ch < 0x2E80) return '\0'; Span<char> c = [ch], a0 = [Anchors[0].Anchor], m = stackalloc char[1]; if (Zh.Compare(c, a0, CompareOptions.None) < 0) return '\0'; int lo = 0, hi = Anchors.Length - 1;
      while (lo < hi) { var mid = (lo + hi + 1) >> 1; m[0] = Anchors[mid].Anchor; if (Zh.Compare(c, m, CompareOptions.None) >= 0) lo = mid; else hi = mid - 1; } return Anchors[lo].Letter; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong MaskOf(char ch) { if (PolyMask.TryGetValue(ch, out var pm)) return pm; var p = InitialOf(ch); return p == '\0' ? 0UL : BitFor(p); }
    public static ulong[] MasksOf(string? text) { if (string.IsNullOrEmpty(text)) return []; Span<ulong> buf = text.Length <= 128 ? stackalloc ulong[text.Length] : new ulong[text.Length]; var n = 0;
      foreach (var ch in text) { var m = MaskOf(ch); if (m != 0) buf[n++] = m; } return n == 0 ? [] : buf[..n].ToArray(); }
    public static string Initials(string? text) { if (string.IsNullOrEmpty(text)) return ""; Span<char> buf = text.Length <= 128 ? stackalloc char[text.Length] : new char[text.Length]; var n = 0;
      foreach (var ch in text) { var l = InitialOf(ch); if (l != '\0') buf[n++] = l; } return n == 0 ? "" : new string(buf[..n]); }
    public static bool ContainsMasks(ReadOnlySpan<ulong> masks, ReadOnlySpan<char> lowerAsciiTok) { if (lowerAsciiTok.Length > masks.Length) return false; var end = masks.Length - lowerAsciiTok.Length; for (var i = 0; i <= end; i++) {
        var ok = true; for (var j = 0; j < lowerAsciiTok.Length; j++) { var b = BitFor(lowerAsciiTok[j]); if (b == 0 || (masks[i + j] & b) == 0) { ok = false; break; } } if (ok) return true; } return false; }
    public static bool Matches(string? query, string artist, string title) { var q = (query ?? "").AsSpan().Trim(); while (!q.IsEmpty) { var sp = q.IndexOf(' '); var tok = sp < 0 ? q : q[..sp]; q = sp < 0 ? [] : q[(sp + 1)..].TrimStart();
        if (!tok.IsEmpty && !MatchToken(tok, artist, title)) return false; } return true; }
    private static bool MatchToken(ReadOnlySpan<char> tok, string artist, string title) {
      if (title.AsSpan().Contains(tok, StringComparison.OrdinalIgnoreCase) || artist.AsSpan().Contains(tok, StringComparison.OrdinalIgnoreCase)) return true;
      Span<char> low = tok.Length <= 64 ? stackalloc char[tok.Length] : new char[tok.Length]; for (var i = 0; i < tok.Length; i++) { if (!char.IsAsciiLetterOrDigit(tok[i])) return false; low[i] = (char)(tok[i] | 0x20); }
      return ContainsMasks(MasksOf(title), low) || ContainsMasks(MasksOf(artist), low); } }
  public interface ISearchSong { string Identity { get; } string Title { get; } string Artist { get; } int DurationMs { get; } bool Singable { get; } bool HasMv { get; } string LowerTitle { get; } string LowerArtist { get; }
    string LowerDisplay { get; } ulong[] PyTitleMasks { get; } ulong[] PyArtistMasks { get; } }
  public sealed class SongSearchIndex<T> where T : class, ISearchSong { private static readonly char[] Alnum = "abcdefghijklmnopqrstuvwxyz0123456789".ToCharArray(); private readonly T[] _songs; private readonly int _words;
    private readonly ulong[] _allMask, _singMask, _mvMask; private readonly Dictionary<char, ulong[]> _uni = []; private readonly Dictionary<uint, ulong[]> _bi = []; private readonly Dictionary<string, int> _byId;
    private readonly int[] _ordDef, _ordTitle, _ordArtist, _ordDur; public int Count => _songs.Length; public SongSearchIndex(IReadOnlyList<T> source) { _songs = [.. source]; var n = _songs.Length; _words = (n + 63) >> 6;
      _allMask = new ulong[_words]; _singMask = new ulong[_words]; _mvMask = new ulong[_words]; _byId = new Dictionary<string, int>(n, StringComparer.Ordinal); for (var i = 0; i < n; i++) { var s = _songs[i]; int w = i >> 6;
        var bit = 1UL << (i & 63); _allMask[w] |= bit; if (s.Singable) _singMask[w] |= bit; if (s.HasMv) _mvMask[w] |= bit; _byId.TryAdd(s.Identity, i); AddTextGrams(s.LowerTitle, w, bit); AddTextGrams(s.LowerArtist, w, bit);
        AddMaskGrams(s.PyTitleMasks, w, bit); AddMaskGrams(s.PyArtistMasks, w, bit); } _ordDef = OrderBy((a, b) => Cmp(_songs[a].LowerDisplay, _songs[b].LowerDisplay, a, b));
      _ordTitle = OrderBy((a, b) => Cmp(_songs[a].LowerTitle, _songs[b].LowerTitle, a, b)); _ordArtist = OrderBy((a, b) => Cmp(_songs[a].LowerArtist, _songs[b].LowerArtist, a, b)); _ordDur = OrderBy((a, b) => {
        var c = (_songs[a].DurationMs <= 0 ? int.MaxValue : _songs[a].DurationMs).CompareTo(_songs[b].DurationMs <= 0 ? int.MaxValue : _songs[b].DurationMs); return c != 0 ? c : Cmp(_songs[a].LowerTitle, _songs[b].LowerTitle, a, b); }); }
    public T? Find(string identity) => _byId.TryGetValue(identity, out var i) ? _songs[i] : null;
    private int[] OrderBy(Comparison<int> cmp) { var a = new int[_songs.Length]; for (var i = 0; i < a.Length; i++) a[i] = i; Array.Sort(a, cmp); return a; }
    private int Cmp(string ka, string kb, int ia, int ib) { var c = string.CompareOrdinal(ka, kb); if (c != 0) return c; c = string.CompareOrdinal(_songs[ia].LowerTitle, _songs[ib].LowerTitle);
      return c != 0 ? c : string.CompareOrdinal(_songs[ia].Identity, _songs[ib].Identity); }
    private void AddTextGrams(string s, int w, ulong bit) { for (var i = 0; i < s.Length; i++) { var c0 = s[i]; if (!_uni.TryGetValue(c0, out var u)) _uni[c0] = u = new ulong[_words]; u[w] |= bit; if (i + 1 < s.Length) {
          var k = ((uint)c0 << 16) | s[i + 1]; if (!_bi.TryGetValue(k, out var b)) _bi[k] = b = new ulong[_words]; b[w] |= bit; } } }
    private void AddMaskGrams(ulong[] masks, int w, ulong bit) { for (var i = 0; i < masks.Length; i++) { for (var m0 = masks[i]; m0 != 0; m0 &= m0 - 1) { var c0 = Alnum[BitOperations.TrailingZeroCount(m0)];
          if (!_uni.TryGetValue(c0, out var u)) _uni[c0] = u = new ulong[_words]; u[w] |= bit; if (i + 1 < masks.Length) {
            for (var m1 = masks[i + 1]; m1 != 0; m1 &= m1 - 1) { var k = ((uint)c0 << 16) | Alnum[BitOperations.TrailingZeroCount(m1)]; if (!_bi.TryGetValue(k, out var b)) _bi[k] = b = new ulong[_words]; b[w] |= bit; } } } } }
    public T[] Query(string? rawQuery, string capability = "all", string sort = "default", IReadOnlySet<string>? subset = null, IReadOnlyList<string>? customOrder = null) { if (_songs.Length == 0) return [];
      Span<ulong> mask = _words <= 64 ? stackalloc ulong[_words] : new ulong[_words]; (capability switch { "singable" => _singMask, "mv" => _mvMask, _ => _allMask }).AsSpan().CopyTo(mask); if (subset != null) {
        if (subset.Count == 0) return []; Span<ulong> sub = _words <= 64 ? stackalloc ulong[_words] : new ulong[_words]; foreach (var k in subset) if (_byId.TryGetValue(k, out var idx)) sub[idx >> 6] |= 1UL << (idx & 63);
        if (!And(mask, sub)) return []; } var q = (rawQuery ?? "").AsSpan().Trim(); Span<char> lq = q.Length <= 128 ? stackalloc char[q.Length] : new char[q.Length];
      for (var i = 0; i < q.Length; i++) lq[i] = q[i] is >= 'A' and <= 'Z' ? (char)(q[i] | 0x20) : q[i] < 0x80 ? q[i] : char.ToLowerInvariant(q[i]); Span<Range> ranges = stackalloc Range[16]; var tokCount = 0;
      for (var cur = 0; cur < lq.Length;) { while (cur < lq.Length && char.IsWhiteSpace(lq[cur])) cur++; if (cur >= lq.Length) break; var st = cur; while (cur < lq.Length && !char.IsWhiteSpace(lq[cur])) cur++; var tok = lq[st..cur];
        if (tokCount < ranges.Length) ranges[tokCount++] = st..cur; if (tok.Length == 1) { if (!_uni.TryGetValue(tok[0], out var p) || !And(mask, p)) return []; }
        else for (var j = 0; j + 1 < tok.Length; j++) if (!_bi.TryGetValue(((uint)tok[j] << 16) | tok[j + 1], out var p) || !And(mask, p)) return []; } var hits = 0; for (var w = 0; w < _words; w++) { var bits = mask[w];
        if (bits == 0) continue; if (tokCount > 0) { for (var tmp = bits; tmp != 0; tmp &= tmp - 1) { var b = BitOperations.TrailingZeroCount(tmp); if (!Verify(_songs[(w << 6) + b], lq, ranges[..tokCount])) bits &= ~(1UL << b); }
          mask[w] = bits; } hits += BitOperations.PopCount(bits); } if (hits == 0) return []; var res = new T[hits]; var pos = 0; if (sort == "default" && customOrder is { Count: > 0 }) {
        foreach (var k in customOrder) { if (_byId.TryGetValue(k, out var idx) && (mask[idx >> 6] & (1UL << (idx & 63))) != 0) { mask[idx >> 6] &= ~(1UL << (idx & 63)); res[pos++] = _songs[idx]; } } if (pos == hits) return res; }
      var ord = sort switch { "title" => _ordTitle, "artist" => _ordArtist, "duration" => _ordDur, _ => _ordDef }; foreach (var idx in ord) { if ((mask[idx >> 6] & (1UL << (idx & 63))) != 0) { res[pos++] = _songs[idx];
          if (pos == hits) break; } } return res; } [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool And(Span<ulong> dst, ReadOnlySpan<ulong> src) { ulong any = 0; for (var i = 0; i < dst.Length; i++) any |= dst[i] &= src[i]; return any != 0; }
    private static bool Verify(T s, ReadOnlySpan<char> lq, ReadOnlySpan<Range> ranges) { foreach (var r in ranges) { var tok = lq[r];
        if (s.LowerTitle.AsSpan().Contains(tok, StringComparison.Ordinal) || s.LowerArtist.AsSpan().Contains(tok, StringComparison.Ordinal)) continue;
        if (Pinyin.ContainsMasks(s.PyTitleMasks, tok) || Pinyin.ContainsMasks(s.PyArtistMasks, tok)) continue; return false; } return true; } }
  public sealed record NasRouteResult(bool Ok, string? Base, string? LibraryId, bool IsInternal, string? Error) {
    public static NasRouteResult Internal(string baseUrl, string libraryId) => new(true, baseUrl, libraryId, true, null);
    public static NasRouteResult External(string baseUrl, string libraryId) => new(true, baseUrl, libraryId, false, null);
    public static NasRouteResult Fail(string error) => new(false, null, null, false, error);
  }
  public static class NasRouting {
    public static readonly TimeSpan InternalTimeout = TimeSpan.FromSeconds(1.5), ExternalTimeout = TimeSpan.FromSeconds(6);
    public delegate Task<(string? LibraryId, bool AuthRejected)> Probe(string baseUrl, TimeSpan timeout, string? authorization, CancellationToken ct);
    public static string? BasicHeader(string? username, string? password) => string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password) ? null : "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(username.Trim() + ":" + password));
    public static string? AuthHeaderFor(bool routeIsExternal, string? username, string? password) => routeIsExternal ? BasicHeader(username, password) : null;
    public static async Task<NasRouteResult> ResolveAsync(string? internalBase, string? externalBase, string? username, string? password, Probe probe, CancellationToken ct = default) {
      var lan = (internalBase ?? "").Trim().TrimEnd('/'); var wan = (externalBase ?? "").Trim().TrimEnd('/'); var auth = BasicHeader(username, password);
      if (lan.Length == 0 && wan.Length == 0) return NasRouteResult.Fail("请先填写 NAS 地址或外网地址。");
      if (lan.Length > 0) {
        var t0 = lan.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || wan.Length == 0 ? ExternalTimeout : InternalTimeout;
        var local = await probe(lan, t0, null, ct).ConfigureAwait(false);
        if (local.LibraryId is { Length: > 0 }) return NasRouteResult.Internal(lan, local.LibraryId);
        if (local.AuthRejected) {
          if (auth == null) return wan.Length == 0 || string.Equals(lan, wan, StringComparison.OrdinalIgnoreCase) ? NasRouteResult.Fail("服务器需要登录认证，请填写用户名和密码。") : NasRouteResult.Fail("内网不通：外网连接需要填写用户名和密码。");
          var authed = await probe(lan, ExternalTimeout, auth, ct).ConfigureAwait(false);
          if (authed.LibraryId is { Length: > 0 }) return NasRouteResult.External(lan, authed.LibraryId);
          if (authed.AuthRejected && (wan.Length == 0 || string.Equals(lan, wan, StringComparison.OrdinalIgnoreCase))) return NasRouteResult.Fail("服务器认证失败，请检查用户名与密码。");
        }
      }
      if (wan.Length == 0 || string.Equals(lan, wan, StringComparison.OrdinalIgnoreCase)) return NasRouteResult.Fail("连不上 NAS 地址，请检查地址与网络。");
      if (auth == null) {
        var open = await probe(wan, ExternalTimeout, null, ct).ConfigureAwait(false);
        if (open.LibraryId is { Length: > 0 }) return NasRouteResult.Internal(wan, open.LibraryId);
        return NasRouteResult.Fail(open.AuthRejected || lan.Length > 0 ? "外网连接需要填写用户名和密码。" : "连不上外网地址，请检查地址或填写用户名与密码。");
      }
      var remote = await probe(wan, ExternalTimeout, auth, ct).ConfigureAwait(false);
      if (remote.AuthRejected) return NasRouteResult.Fail("外网访问认证失败，请检查用户名与密码。");
      return remote.LibraryId is { Length: > 0 } ? NasRouteResult.External(wan, remote.LibraryId) : NasRouteResult.Fail(lan.Length > 0 ? "内外网暂时都无法连接。" : "连不上外网地址，请检查域名、端口与网络。");
    }
    public static async Task<(int Passed, int Failed, List<string> Failures)> RunSelfTestsAsync() {
      var fails = new List<string>(); var pass = 0; void Check(bool ok, string name) { if (ok) pass++; else fails.Add(name); }
      const string lan = "http://192.0.2.10:8180", wan = "https://music.example.com:8180", lib = "01M5CW7QAW77HQJZTGADB2DZM9"; Probe dead = (_, _, _, _) => Task.FromResult<(string?, bool)>((null, false)); string? lanAuth = "unset";
      var r1 = await ResolveAsync(lan, wan, "u", "p", (b, _, a, _) => b == lan ? (lanAuth = a) == null ? Task.FromResult<(string?, bool)>((lib, false)) : dead(b, default, a, default) : dead(b, default, a, default));
      Check(r1 is { Ok: true, IsInternal: true, Base: lan, LibraryId: lib } && lanAuth == null && AuthHeaderFor(false, "u", "p") == null, "内网路由"); string? wanAuth = null;
      var r2 = await ResolveAsync(lan, wan, "user", "pass", (b, t, a, _) => b == wan && t == ExternalTimeout ? Task.FromResult<(string?, bool)>(((wanAuth = a) != null ? "01LIB" : null, false)) : dead(b, t, a, default));
      Check(r2 is { Ok: true, IsInternal: false, Base: wan, LibraryId: "01LIB" } && wanAuth == BasicHeader("user", "pass") && AuthHeaderFor(true, "u", "p") == "Basic dTpw", "外网路由");
      Check(!(await ResolveAsync(lan, wan, "", "", dead)).Ok && !(await ResolveAsync(lan, wan, null, "p", dead)).Ok, "缺凭据");
      Check(!(await ResolveAsync(lan, wan, "u", "p", dead)).Ok && !(await ResolveAsync(lan, null, "u", "p", dead)).Ok, "不可达");
      var r5 = await ResolveAsync(lan, wan, "u", "bad", (b, _, _, _) => Task.FromResult<(string?, bool)>((null, b == wan))); Check(!r5.Ok && (r5.Error ?? "").Contains("认证失败") && BasicHeader("  ", "p") == null, "401与空用户名");
      var r6 = await ResolveAsync("", wan, "u", "p", (b, _, a, _) => Task.FromResult<(string?, bool)>((b == wan && a == BasicHeader("u", "p") ? lib : null, a == null)));
      var r7 = await ResolveAsync(wan, "", "u", "p", (b, _, a, _) => Task.FromResult<(string?, bool)>((b == wan && a == BasicHeader("u", "p") ? lib : null, a == null)));
      Check(r6 is { Ok: true, IsInternal: false, Base: wan, LibraryId: lib } && r7 is { Ok: true, IsInternal: false, Base: wan, LibraryId: lib }, "仅填外网或主框填外网");
      return (pass, fails.Count, fails);
    }
  }
}
