using System.IO; using System.Net.Http; using System.Text.Json; using KaraokeRoom.PlayerWin.Core;
namespace KaraokeRoom.PlayerWin.Services;
public sealed record UpdateInfo(string Version, string Notes, string Url, string? UrlFallback);
public static class UpdateCheck { private static readonly string[] ManifestUrls = {
    "https://music.xgquan.com:8180/dl/latest.json", "https://raw.githubusercontent.com/oldjiang12/jroom-release/main/latest.json", "https://raw.githubusercontent.com/auqdnvia/jroom-release/main/latest.json", };
  private static HttpClient Http => HttpHub.Fast; public static string CurrentVersion => (typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(1, 2, 0)).ToString(3);
  public static async Task<UpdateInfo?> FetchAsync() { foreach (var url in ManifestUrls) { try { using var resp = await Http.GetAsync(url); if (!resp.IsSuccessStatusCode) continue;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (!doc.RootElement.TryGetProperty("windows", out var node)) continue;
        if (!node.TryGetProperty("version", out var v) || !node.TryGetProperty("url", out var u)) continue; var notes = node.TryGetProperty("notes", out var n) ? n.GetString() ?? "" : "";
        var fallback = node.TryGetProperty("urlFallback", out var f) ? f.GetString() : null; return new UpdateInfo(v.GetString() ?? "", notes, u.GetString() ?? "", fallback); } catch { } } return null; }
  public static bool IsNewer(string current, string remote) { if (Version.TryParse(current, out var a) && Version.TryParse(remote, out var b)) return b > a; return !string.Equals(current, remote, StringComparison.OrdinalIgnoreCase); }
  private static string FlagPath => Path.Combine( Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JRoom", "PlayerWin", "update.flag");
  public static bool ShouldAutoPrompt() { try { if (!File.Exists(FlagPath)) return true; return (DateTime.UtcNow - File.GetLastWriteTimeUtc(FlagPath)).TotalHours >= 20; } catch { return true; } }
  public static void MarkPrompted() { try { Directory.CreateDirectory(Path.GetDirectoryName(FlagPath)!); File.WriteAllText(FlagPath, DateTime.UtcNow.ToString("o")); } catch { } } }
