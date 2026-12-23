using System.Diagnostics; using System.IO; using System.Windows; using KaraokeRoom.PlayerWin.Core; using KaraokeRoom.PlayerWin.Mic; using KaraokeRoom.PlayerWin.Services; using Microsoft.Win32;
namespace KaraokeRoom.PlayerWin;
public partial class SettingsWindow : Window {
  private readonly AppSettings _s; private readonly (string id, string name)[] _micDevices;
  public SettingsWindow(AppSettings settings) { InitializeComponent(); WindowAppearance.UseDarkCaption(this); _s = settings; TxtServer.Text = _s.ServerUrl; TxtExternal.Text = _s.ExternalUrl; TxtAuthUser.Text = _s.AuthUsername;
    TxtAuthPass.Password = _s.AuthPassword; TxtLocalRoot.Text = _s.LocalRoot ?? ""; ChkPreferNas.IsChecked = _s.PreferNas; ChkStartOriginal.IsChecked = _s.StartWithOriginal; TxtVersion.Text = $"当前版本 v{UpdateCheck.CurrentVersion}";
    _micDevices = MicEngine.ListDevices(); CmbMic.Items.Add("系统默认"); foreach (var d in _micDevices) CmbMic.Items.Add(d.name); var sel = Array.FindIndex(_micDevices, d => d.id == _s.MicDeviceId); CmbMic.SelectedIndex = sel >= 0 ? sel + 1 : 0; }
  private async void BtnTest_Click(object sender, RoutedEventArgs e) => await RunTestAsync(externalOnly: false);
  private async void BtnTestExternal_Click(object sender, RoutedEventArgs e) => await RunTestAsync(externalOnly: true);
  private async Task RunTestAsync(bool externalOnly) {
    var url = AppSettings.NormalizeUrl(TxtServer.Text); var ext = AppSettings.NormalizeExternalUrl(TxtExternal.Text); TxtServer.Text = url; TxtExternal.Text = ext;
    if (externalOnly && ext.Length == 0) { TxtTestResult.Text = "请先填写外网地址"; return; }
    if (!externalOnly && url.Length == 0 && ext.Length == 0) { TxtTestResult.Text = "请先填写 NAS 地址或外网地址"; return; }
    BtnTest.IsEnabled = BtnTestExternal.IsEnabled = false;
    TxtTestResult.Text = externalOnly ? "正在测试外网连接…" : url.Length > 0 && ext.Length > 0 ? "连接中（先内网，不通自动走外网）…" : "正在连接服务器…";
    try {
      using var nas = new NasClient(externalOnly ? "" : url, ext, TxtAuthUser.Text, TxtAuthPass.Password);
      var info = await nas.ConnectAsync(bindMediaAuth: false);
      var mismatch = _s.LibraryId.Length > 0 && _s.LibraryId != info.LibraryId ? $"；注意：曲库与已绑定的 {_s.LibraryId} 不同" : "";
      TxtTestResult.Text = $"✓ {(nas.RouteIsExternal ? "外网" : "内网")}连接成功（{nas.Base}），曲库 {info.SongCount} 首{mismatch}";
    } catch (Exception ex) { TxtTestResult.Text = "✗ " + ex.Message; }
    finally { BtnTest.IsEnabled = BtnTestExternal.IsEnabled = true; } }
  private void BtnBrowse_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFolderDialog { Title = "选择曲库根目录（里面每首歌一个文件夹，含 meta.json）" };
    if (TxtLocalRoot.Text.Length > 0 && Directory.Exists(TxtLocalRoot.Text)) dlg.InitialDirectory = TxtLocalRoot.Text; if (dlg.ShowDialog(this) == true) TxtLocalRoot.Text = dlg.FolderName; }
  private void BtnOpenLogs_Click(object sender, RoutedEventArgs e) { try { Directory.CreateDirectory(Logger.LogDir); Process.Start(new ProcessStartInfo { FileName = Logger.LogDir, UseShellExecute = true }); }
    catch (Exception ex) { MessageBox.Show("打不开日志目录：" + ex.Message); } }
  private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e) { BtnCheckUpdate.IsEnabled = false; TxtUpdateResult.Text = "正在检查…"; try { var info = await UpdateCheck.FetchAsync();
      if (info == null) TxtUpdateResult.Text = "暂时连不上更新服务（NAS 与 GitHub 均未响应），稍后再试。"; else if (UpdateCheck.IsNewer(UpdateCheck.CurrentVersion, info.Version)) { TxtUpdateResult.Text = $"发现新版本 v{info.Version}。";
        UpdateCheck.MarkPrompted(); if (MessageBox.Show(this, $"发现新版本 v{info.Version}。\n{info.Notes}\n\n现在去下载吗？（下载后覆盖运行即可，设置与数据不变）", "JRoom 更新", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
          ShellLink.OpenDownloadPage(); } else TxtUpdateResult.Text = $"已是最新版本 v{UpdateCheck.CurrentVersion}。"; } finally { BtnCheckUpdate.IsEnabled = true; } }
  private void BtnDone_Click(object sender, RoutedEventArgs e) { _s.ServerUrl = AppSettings.NormalizeUrl(TxtServer.Text); _s.ExternalUrl = AppSettings.NormalizeExternalUrl(TxtExternal.Text); _s.AuthUsername = TxtAuthUser.Text.Trim();
    _s.AuthPassword = TxtAuthPass.Password; _s.LocalRoot = TxtLocalRoot.Text.Trim() is { Length: > 0 } r ? r : null; _s.PreferNas = ChkPreferNas.IsChecked == true; _s.StartWithOriginal = ChkStartOriginal.IsChecked == true;
    _s.MicDeviceId = CmbMic.SelectedIndex > 0 ? _micDevices[CmbMic.SelectedIndex - 1].id : null; _s.Save(); DialogResult = true; Close(); }
}
