using System.Diagnostics; using System.IO; using System.Reflection; using System.Text; using System.Windows; using System.Windows.Controls; using KaraokeRoom.PlayerWin.Core; using KaraokeRoom.PlayerWin.Models;
using KaraokeRoom.PlayerWin.Playback; using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;
namespace KaraokeRoom.PlayerWin;
public partial class MainWindow { private async Task RunAutoTestAsync() { await Task.Delay(1500); SongEntry? song = _allSongs.FirstOrDefault(s => s.Singable && s.HasMv);
    if (song == null && _nas != null) { foreach (var s in _allSongs.Where(x => x.Singable).Take(15)) { try { if ((await _nas.GetDetailAsync(s.Key))?.Assets?.Mv != null) { song = s; break; } } catch { } } }
    song ??= _allSongs.FirstOrDefault(s => s.Singable) ?? _allSongs.FirstOrDefault(); if (song == null) { Logger.Error("AUTOTEST: 曲库为空"); return; }
    Logger.Info($"AUTOTEST: 点播 {song.Display} acc={song.HasAccompaniment} orig={song.HasOriginal} mv={song.HasMv}"); EnqueueAndJump(song); await Task.Delay(12000);
    Logger.Info($"AUTOTEST@12s pos={_engine.PositionMs}ms dur={_engine.DurationMs}ms playing={_engine.IsPlaying} lyrics={_lyrics?.Lines.Count.ToString() ?? "无"} mvAttached={_engine.MvAttached}");
    if (song.HasMv) { ShowPlayer(true); UpdateLayout(); await Task.Delay(3500); Logger.Info($"AUTOTEST@stage mvAttached={_engine.MvAttached} hwnd=0x{_engine.MvPlayer.Hwnd:X} videoVis={VideoView.IsVisible}"); ShowLibrary("home"); await Task.Delay(500); }
    if (_engine.HasPair) { _engine.SetTrack(AudioTrack.Original); await Task.Delay(4000); Logger.Info($"AUTOTEST: 切原唱后 pos={_engine.PositionMs}ms playing={_engine.IsPlaying}"); _engine.SetTrack(AudioTrack.Accompaniment);
      await Task.Delay(4000); } _engine.Seek(90_000); await Task.Delay(6000); Logger.Info($"AUTOTEST: seek90s 后 pos={_engine.PositionMs}ms dur={_engine.DurationMs}ms"); try { var maxLv = 0f; _mic.Start(_settings.MicDeviceId, 0, 0);
      for (var i = 0; i < 30; i++) { await Task.Delay(100); maxLv = Math.Max(maxLv, _mic.Level); } Logger.Info($"AUTOTEST: 麦克风 {_mic.DeviceName} running={_mic.Running} 3s峰值电平={maxLv:F3}"); _mic.Stop(); }
    catch (Exception ex) { Logger.Error("AUTOTEST: 麦克风失败 " + ex.Message); } Logger.Info("AUTOTEST_DONE"); }
  private async Task RunFunctionalVerificationAsync() { int passed = 0, failed = 0, origVol = _settings.MusicVolume; var token = _closingCts.Token; var elapsed = Stopwatch.StartNew();
    Logger.Info("VERIFY_START real NAS / silent audio / microphone untouched"); static void Require(bool cond, string msg) { if (!cond) throw new InvalidOperationException(msg); } async Task<bool> Step(string name, Func<Task> check) {
      try { token.ThrowIfCancellationRequested(); await check(); passed++; Logger.Info("VERIFY_PASS:" + name); return true; } catch (OperationCanceledException) when (token.IsCancellationRequested) { failed++;
        Logger.Error("VERIFY_FAIL:" + name + " application closing"); throw; } catch (Exception ex) { failed++; Logger.Error("VERIFY_FAIL:" + name + " " + ex.Message.Replace('\r', ' ').Replace('\n', ' ')); return false; } }
    Task Check(string name, Action check) => Step(name, () => { check(); return Task.CompletedTask; });
    async Task WaitUntil(Func<bool> ready, int timeoutMs, string msg) { for (var w = Stopwatch.StartNew(); !ready(); await Task.Delay(100, token)) { token.ThrowIfCancellationRequested();
        if (w.ElapsedMilliseconds >= timeoutMs) throw new TimeoutException(msg); } }
    MediaPlayer NativePlayer(string field) => typeof(KaraokeEngine).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(_engine) as MediaPlayer ?? throw new InvalidOperationException("无法检查 VLC 原生播放器 " + field);
    QueueRow RowFor(SongEntry s) => _queueRows.First(r => r.Song == s); void Remove(SongEntry s) => BtnQueueRemove_Click(new Button { Tag = RowFor(s) }, new RoutedEventArgs()); try { _preview.Stop(); _engine.SetMusicVolume(0);
      await Check("overlay_default_closed", () => Require(Overlay.Visibility != Visibility.Visible, "启动后不应默认打开抽屉")); await Check("equalizer_all_profiles_main_and_preview", () => {
        try { foreach (var p in EqualizerPresets.All) Require(_engine.SetEqualizer(p.Id) && _preview.SetEqualizer(p.Id), "未接受音效 " + p.Id); } finally { _engine.SetEqualizer(_settings.EqualizerPreset);
          _preview.SetEqualizer(_settings.EqualizerPreset); } }); var songs = _allSongs.Where(s => s.Source == SongSource.Nas && s.Singable).OrderByDescending(s => s.DurationMs > 120_000).Take(2).ToArray();
      if (!await Step("real_nas_prerequisites", () => { Require(_nas != null && _bootingMode == SourceMode.Nas && songs.Length == 2, $"需要 NAS 及两首可唱歌，实际 source={_bootingMode} candidates={songs.Length}"); return Task.CompletedTask;
      })) return; var (first, last) = (songs[0], songs[1]); await Check("queue_enqueue_deduplicates", () => { BtnClearQueue_Click(this, new RoutedEventArgs()); Enqueue(first); Enqueue(first);
        Require(_queue.Count == 1 && _queueRows.Count == 1 && _queue[0].Song == first, "重复入队未去重"); }); await Step("rapid_jump_last_request_wins", async () => { EnqueueAndJump(first); EnqueueAndJump(last);
        await WaitUntil(() => _engine.Current == last && !_preparingSong && _engine.IsPlaying, 8000, "快速点播未切到最后请求"); await Task.Delay(700, token); Require(_engine.Current == last && _queue[_currentIndex].Song == last, "旧请求覆盖了最后点播"); });
      await Check("queue_move_current_preserves_playback", () => { var cur = _engine.Current; Require(cur == last, "缺少当前曲"); BtnQueueTop_Click(new Button { Tag = RowFor(last) }, new RoutedEventArgs());
        Require(_engine.Current == cur && _queue[_currentIndex].Song == cur, "移动当前曲改变了播放"); BtnQueueTop_Click(new Button { Tag = RowFor(first) }, new RoutedEventArgs());
        Require(_engine.Current == cur && _queue[_currentIndex].Song == cur, "移到下一首后索引失配"); });
      await Check("remove_last_current_stops_and_clears", () => { Remove(first); Require(_queue.Count == 1 && _engine.Current == last, "移除非当前曲错误切换"); Remove(last);
        Require(_queue.Count == 0 && _queueRows.Count == 0 && _currentIndex == -1 && _engine.Current == null && !_engine.IsPlaying &&
        _lyrics == null && PageLyrics.Items.Count == 0 && ImgNowCover.Source == null && TxtNowTitle.Text == "未在播放", "未完全清空状态"); }); await Step("dual_track_native_playback", async () => { EnqueueAndJump(last);
        await WaitUntil(() => _engine.Current == last && _engine.HasPair && _engine.DurationMs > 100_000 && NativePlayer("_acc").IsPlaying && NativePlayer("_orig").IsPlaying, 10000, "双轨未起播");
        Require(last.HasAccompaniment && last.HasOriginal, "缺少双轨资产"); }); await Step("native_clocks_advance", async () => { var (pos, accT, origT) = (_engine.PositionMs, NativePlayer("_acc").Time, NativePlayer("_orig").Time);
        await Task.Delay(2300, token); Require(_engine.IsPlaying && _engine.PositionMs - pos >= 1200 && NativePlayer("_acc").Time - accT >= 1000 && NativePlayer("_orig").Time - origT >= 1000, "时钟未推进"); });
      await Step("real_lyrics_loaded", async () => { await WaitUntil(() => _lyrics is { IsEmpty: false } && PageLyrics.Items.Count > 0, 6000, "歌词未加载"); Require(_lyrics!.Lines.Any(l => !string.IsNullOrWhiteSpace(l.Text)), "歌词只有空白行"); });
      await Step("track_switch_continuous", async () => { _engine.SetTrack(AudioTrack.Accompaniment); await Task.Delay(450, token); var pos = _engine.PositionMs; _engine.SetTrack(AudioTrack.Original); await Task.Delay(1500, token);
        Require(_engine.ActiveTrack == AudioTrack.Original && _engine.IsPlaying && NativePlayer("_orig").IsPlaying && _engine.PositionMs >= pos + 500 && _engine.PositionMs < pos + 3500, "切原唱不连续");
        _engine.SetTrack(AudioTrack.Accompaniment); await Task.Delay(500, token);
        Require(_engine.ActiveTrack == AudioTrack.Accompaniment && _engine.IsPlaying && Math.Abs(NativePlayer("_acc").Time - NativePlayer("_orig").Time) < 1500, "切回伴奏失步"); });
      await Step("seek_90_seconds", async () => { _engine.Seek(90_000); await Task.Delay(1900, token);
        Require(_engine.PositionMs is >= 90_000 and <= 100_000 && NativePlayer("_acc").Time is >= 89_000 and <= 100_000 && NativePlayer("_orig").Time is >= 89_000 and <= 100_000, "seek 未跳转"); });
      await Step("pause_freezes_native_and_ui", async () => { _engine.Pause(); await Task.Delay(400, token); var (pos, accT) = (_engine.PositionMs, NativePlayer("_acc").Time); await Task.Delay(1600, token);
        Require(!_engine.IsPlaying && !NativePlayer("_acc").IsPlaying && !NativePlayer("_orig").IsPlaying && Math.Abs(_engine.PositionMs - pos) <= 250 && Math.Abs(NativePlayer("_acc").Time - accT) <= 250, "暂停后仍推进"); });
      await Step("resume_advances_playback", async () => { var pos = _engine.PositionMs; _engine.Resume(); await Task.Delay(1800, token);
        Require(_engine.IsPlaying && NativePlayer("_acc").IsPlaying && NativePlayer("_orig").IsPlaying && _engine.PositionMs >= pos + 700, "恢复后未推进"); });
      await Check("player_and_singing_views", () => { ShowPlayer(false); UpdateLayout(); OnUiClock();
        Require(PlayerPage.IsVisible && !LibraryPage.IsVisible && PlayerCoverPanel.IsVisible && StageLyricsPanel.IsVisible && TxtStageLine.IsVisible && !string.IsNullOrWhiteSpace(TxtStageLine.Text), "听歌页不可见");
        var li = _lyrics!.ActiveIndexAt(_engine.PositionMs - last.LyricsOffsetMs - _lyricsAdjustMs); Require(li >= 0 && TxtSideLine.Text == _lyrics.Lines[li].Text, "右侧歌词摘要失配"); ShowPlayer(true); UpdateLayout();
        Require(PlayerPage.IsVisible && !PlayerCoverPanel.IsVisible && StageHeader.IsVisible && StageActions.IsVisible && (TxtStageLine.IsVisible || VideoView.IsVisible), "演唱页不可见"); });
      await Check("overlay_pages_are_mutually_exclusive", () => { SwitchRightTab(1); UpdateLayout(); Require(Overlay.IsVisible && LyricsDrawer.IsVisible && PageLyrics.IsVisible && !PageQueue.IsVisible && !PageSing.IsVisible, "歌词抽屉异常");
        SwitchRightTab(2); UpdateLayout(); Require(Overlay.IsVisible && PageSing.IsVisible && !PageLyrics.IsVisible && !LyricsDrawer.IsVisible && !PageQueue.IsVisible, "麦克风抽屉异常"); CloseOverlay(); Require(!Overlay.IsVisible, "关闭抽屉后仍可见");
      }); await Check("fullscreen_uses_entire_window", () => { if (_stageMode) ToggleStageMode(); ToggleStageMode(); UpdateLayout();
        Require(_stageMode && RowTitle.Height.Value == 0 && RowPlayer.Height.Value == 0 && RowTitle.ActualHeight == 0 && RowPlayer.ActualHeight == 0 && !PlayerBar.IsVisible && !PanelSidebar.IsVisible && PlayerPage.IsVisible && Topmost && ResizeMode == ResizeMode.NoResize, "全屏未占满");
        ToggleStageMode(); UpdateLayout(); Require(!_stageMode && RowTitle.Height.Value > 0 && RowPlayer.Height.Value > 0 && PlayerBar.IsVisible && PanelSidebar.IsVisible, "退出全屏未恢复"); });
      await Check("library_collections_return_correctly", () => { foreach (var col in new[] { "home", "all", "favorites", "playlist" }) {
          ShowLibrary(col, col == "playlist" ? _personal?.Playlists.FirstOrDefault()?.Id ?? Guid.NewGuid() : null); UpdateLayout();
          Require(_collection == col && LibraryPage.IsVisible && !PlayerPage.IsVisible && LbSongs.Visibility == Visibility.Visible && PanelCloud.Visibility != Visibility.Visible, "集合切换异常:" + col);
          Require(_matchedSongs.All(MatchesCollection), "集合筛选不匹配:" + col); } }); await Step("preview_to_library_keeps_requested_queue_identity", async () => { BtnClearQueue_Click(this, new RoutedEventArgs()); EnqueueAndJump(first);
        Enqueue(last); await WaitUntil(() => _engine.Current == first && _engine.IsPlaying && !_preparingSong, 8000, "起始歌曲未就绪");
        _previewHit = new CloudHit { Id = first.Key, Platform = "library", Artist = first.Artist, Title = first.Title }; _preview.Toggle(first.Original ?? first.Accompaniment!, 0, first.Title);
        await WaitUntil(() => _preview.Playing && _previewInPlayer, 8000, "试听未起播"); EnqueueAndJump(last); await WaitUntil(() => _engine.Current == last && _engine.IsPlaying && !_preparingSong, 8000, "目标歌曲未起播");
        await Task.Delay(350, token); Require(!_preview.Active && !_previewInPlayer && _currentIndex >= 0 && _queue[_currentIndex].Song == last && TxtNowTitle.Text == last.Title, "试听回调覆盖新曲"); });
      await Step("preview_natural_end_releases_state", async () => { var tmp = Path.Combine(Path.GetTempPath(), $"jroom-verify-{Guid.NewGuid():N}.wav"); try { const int bytes = 8000 * 2 * 3;
          using (var bw = new BinaryWriter(File.Create(tmp))) { bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + bytes); bw.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
            bw.Write(8000); bw.Write(16000); bw.Write((short)2); bw.Write((short)16); bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(bytes); bw.Write(new byte[bytes]); }
          _previewHit = new CloudHit { Id = "verify", Platform = "library", Artist = "", Title = "静音验证" }; _preview.Toggle(new Uri(tmp).AbsoluteUri, 0, "静音验证"); await WaitUntil(() => _preview.Playing, 5000, "静音WAV未播放");
          await WaitUntil(() => !_preview.Active && !_previewInPlayer, 7000, "自然结束未释放"); Require(_previewHit == null && TxtNowTitle.Text == last.Title, "未恢复主歌曲显示"); }
        finally { _preview.Stop(); for (var r = 0; r < 6 && File.Exists(tmp); r++) try { File.Delete(tmp); break; } catch (IOException) { await Task.Delay(120); } }
      });
      if (_allSongs.FirstOrDefault(s => s.Source == SongSource.Nas && s.HasMv) is { } mvSong) {
        await Step("mv_embedded_only_in_stage", async () => {
          ShowLibrary("home"); UpdateLayout(); EnqueueAndJump(mvSong);
          await WaitUntil(() => _engine.Current == mvSong && _engine.IsPlaying, 8000, "MV 歌曲未起播");
          Require(!_engine.MvAttached && !VideoView.IsVisible, "普通列表页不应附着或弹出 MV");
          ShowPlayer(true); UpdateLayout();
          await WaitUntil(() => _engine.MvPlayer.Hwnd != IntPtr.Zero && _engine.MvAttached && VideoView.IsVisible, 5000, "K 歌舞台未内嵌绑定 MV");
          ShowLibrary("home"); UpdateLayout();
          Require(!_engine.MvAttached && !VideoView.IsVisible, "离开 K 歌舞台后应停止 MV");
        });
      } } catch (OperationCanceledException) when (token.IsCancellationRequested) { } catch (Exception ex) { failed++; Logger.Error("VERIFY_FAIL:unexpected " + ex.Message.Replace('\r', ' ').Replace('\n', ' ')); }
    finally { if (!token.IsCancellationRequested) { try { ++_playRequest; ++_lyricsRequest; _preparingSong = false; if (_stageMode) ToggleStageMode(); CloseOverlay(); _engine.Pause(); _engine.SetMusicVolume(origVol); ShowLibrary("home");
        } catch (Exception ex) { failed++; Logger.Error("VERIFY_FAIL:cleanup " + ex.Message); } } Logger.Info($"VERIFY_DONE passed={passed} failed={failed} elapsedMs={elapsed.ElapsedMilliseconds}"); } } }
