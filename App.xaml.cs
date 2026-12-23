using System.Text; using System.Windows; using KaraokeRoom.PlayerWin.Core; using KaraokeRoom.PlayerWin.Services;
namespace KaraokeRoom.PlayerWin;
public partial class App : Application { private static Mutex? _singleMutex; private static bool _ownsMutex; public static string[] Args { get; private set; } = [];
  protected override void OnStartup(StartupEventArgs e) { Args = e.Args; _singleMutex = new Mutex(true, "KaraokeRoom.PlayerWin.SingleInstance", out _ownsMutex); if (!_ownsMutex) {
      MessageBox.Show("JRoom 已经在运行了。", "JRoom", MessageBoxButton.OK, MessageBoxImage.Information); Shutdown(); return; } Logger.Info("==== JRoom PlayerWin v" + UpdateCheck.CurrentVersion + " 启动 ====");
#if DEBUG
    var (passed, failed, failures) = NasRouting.RunSelfTestsAsync().GetAwaiter().GetResult(); if (failed == 0) Logger.Info($"NasRouting 自检 {passed} 项全过"); else Logger.Error($"NasRouting 自检 {failed} 项失败: {string.Join("; ", failures)}");
#endif
    AppDomain.CurrentDomain.UnhandledException += (_, ex) => Logger.Error("AppDomain 未处理异常: " + ex.ExceptionObject); DispatcherUnhandledException += (_, ex) => { Logger.Error("UI 未处理异常: " + ex.Exception);
      var sb = new StringBuilder(ex.Exception.Message); for (var inner = ex.Exception.InnerException; inner != null; inner = inner.InnerException) sb.Append("\n→ ").Append(inner.Message);
      MessageBox.Show("出了点问题，但程序还在：\n" + sb, "JRoom", MessageBoxButton.OK, MessageBoxImage.Warning); ex.Handled = true; }; TaskScheduler.UnobservedTaskException += (_, ex) => { Logger.Error("后台任务异常: " + ex.Exception); ex.SetObserved(); };
    base.OnStartup(e); _ = CheckUpdateOnStartupAsync(); }
  private async Task CheckUpdateOnStartupAsync() { try { await Task.Delay(3000); if (!UpdateCheck.ShouldAutoPrompt()) return; var info = await UpdateCheck.FetchAsync();
      if (info == null || !UpdateCheck.IsNewer(UpdateCheck.CurrentVersion, info.Version)) return;
      await Dispatcher.InvokeAsync(() => { UpdateCheck.MarkPrompted(); if (MessageBox.Show($"发现新版本 v{info.Version}。\n{info.Notes}\n\n现在去下载吗？（下载后覆盖运行即可，设置与数据不变）",
        "JRoom 更新", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes) ShellLink.OpenDownloadPage(); }); } catch (Exception ex) { Logger.Error("更新检查失败: " + ex.Message); } }
  protected override void OnExit(ExitEventArgs e) { Logger.Info("==== 退出 ===="); if (_ownsMutex) try { _singleMutex?.ReleaseMutex(); } catch { } _singleMutex?.Dispose(); base.OnExit(e); } }
