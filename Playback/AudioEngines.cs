using System.Diagnostics; using System.Numerics; using System.Windows.Threading; using KaraokeRoom.PlayerWin.Core; using KaraokeRoom.PlayerWin.Models; using KaraokeRoom.PlayerWin.Services; using LibVLCSharp.Shared;
using NAudio.CoreAudioApi; using NAudio.Wave;
namespace KaraokeRoom.PlayerWin.Playback {
  public enum AudioTrack { Accompaniment, Original }
  internal static class AudioEqualizer {
    public static bool Apply(MediaPlayer player, string preset) { var p = EqualizerPresets.Find(preset); if (p.Id == "flat") return player.UnsetEqualizer(); using var eq = new Equalizer();
      if (eq.BandCount != p.Bands.Count || !eq.SetPreamp(p.Preamp)) return false; for (uint i = 0; i < p.Bands.Count; i++) if (!eq.SetAmp(p.Bands[(int)i], i)) return false; return player.SetEqualizer(eq); } }
  public sealed class KaraokeEngine : IDisposable { private readonly LibVLC _vlc; private readonly MediaPlayer _acc; private readonly MediaPlayer _orig; private readonly MediaPlayer _mv; private readonly DispatcherTimer _syncLoop;
    private readonly DispatcherTimer _fadeTimer; private readonly Dispatcher _dispatcher; private readonly object _clockLock = new(), _bgLock = new(); private Task _bgQueue = Task.CompletedTask; private SongEntry? _song;
    private Media? _accMedia, _origMedia, _mvMedia; private volatile AudioTrack _active; private bool _hasPair, _playing, _endFired, _partnerCorrected, _mvCorrected, _videoActive;
    private int _masterVolume = 85, _ticket, _fadeGen, _fadeStep, _fadeStartOld, _fadeStartNew; private MediaPlayer? _fadeOldP, _fadeNewP; private long _lastTimeMs, _lastTickMs; public event Action<SongEntry?>? SongEnded;
    public event Action<string>? ErrorOccurred; public event Action? PlayingChanged; public event Action<SongEntry>? PlaybackStarted; public event Action<AudioTrack>? TrackSwitched; public event Action<double>? Buffering;
    public event Action<long>? PositionJumped; public MediaPlayer MvPlayer => _mv; public LibVLC LibVlc => _vlc; public SongEntry? Current => _song; public AudioTrack ActiveTrack => _active; public bool IsPlaying => _playing;
    public bool HasPair => _hasPair; public bool MvAttached => _mvMedia != null; public KaraokeEngine() { _dispatcher = Dispatcher.CurrentDispatcher; _vlc = new LibVLC("--no-osd", "--avcodec-hw=any");
      _vlc.Log += (_, e) => { if (e.Level == LogLevel.Error) Logger.Error($"VLC[{e.Module}] {e.Message}"); };
      _vlc.SetDialogHandlers((_, _) => Task.CompletedTask, (dlg, _, _, _, _, _) => { if (NasMediaAuth.Current is { } c) dlg.PostLogin(c.User, c.Pass, false); else dlg.Dismiss(); return Task.CompletedTask; },
        (dlg, _, _, _, _, _, _, _) => { dlg.Dismiss(); return Task.CompletedTask; }, (_, _, _, _, _, _, _) => Task.CompletedTask, (_, _, _) => Task.CompletedTask);
      _acc = new MediaPlayer(_vlc); _orig = new MediaPlayer(_vlc); _mv = new MediaPlayer(_vlc) { Mute = true };
      _acc.Playing += OnPlaying(_acc); _orig.Playing += OnPlaying(_orig); _acc.TimeChanged += OnTimeChanged(_acc); _orig.TimeChanged += OnTimeChanged(_orig); _acc.EndReached += OnEndReached(_acc); _orig.EndReached += OnEndReached(_orig);
      _acc.EncounteredError += OnError(_acc, "伴奏"); _orig.EncounteredError += OnError(_orig, "原唱"); _mv.EncounteredError += OnError(_mv, "MV"); _acc.Buffering += OnBuffering; _orig.Buffering += OnBuffering;
      _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) }; _fadeTimer.Tick += OnFadeTick; _syncLoop = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(900) };
      _syncLoop.Tick += (_, _) => SyncLoop(); _syncLoop.Start(); }
    public void Play(SongEntry song, AudioTrack? prefer = null) { var ticket = Interlocked.Increment(ref _ticket); StopCore(stopAudioSync: false); _song = song; _endFired = _partnerCorrected = _mvCorrected = false;
      _hasPair = song.HasAccompaniment && song.HasOriginal; _active = prefer ?? (AppSettings.Current.StartWithOriginal && song.HasOriginal ? AudioTrack.Original : song.HasAccompaniment ? AudioTrack.Accompaniment : AudioTrack.Original);
      lock (_clockLock) { _lastTimeMs = 0; _lastTickMs = Environment.TickCount64; } _accMedia = BuildMedia(song.Accompaniment, false); _origMedia = BuildMedia(song.Original, false);
      var lead = _active == AudioTrack.Accompaniment ? _accMedia : _origMedia; if (lead == null) { _active = Other(_active);
        lead = _active == AudioTrack.Accompaniment ? _accMedia : _origMedia; if (lead == null) { ErrorOccurred?.Invoke("这首歌缺可播放的音频资产"); return; } } ApplyVolumes(); SetPlaying(true, "play"); PlayerFor(_active).Play(lead);
      if (_hasPair) PlayerFor(Other(_active)).Play((_active == AudioTrack.Accompaniment ? _origMedia : _accMedia)!); else if (PlayerFor(Other(_active)).IsPlaying) PlayerFor(Other(_active)).Stop();
      SyncVideo(ticket);
      Logger.Info($"播放 {song.Display} [{(_active == AudioTrack.Accompaniment ? "伴奏" : "原唱")}] acc={song.HasAccompaniment} hasMv={song.HasMv} mvActive={_mvMedia != null} ticket={ticket}"); }
    public void SetVideoActive(bool active) {
      var ready = active && _mv.Hwnd != IntPtr.Zero && AppSettings.Current.ShowMv && !string.IsNullOrEmpty(_song?.Mv);
      if (_videoActive == ready && (ready ? _mvMedia != null : _mvMedia == null)) return;
      _videoActive = ready; SyncVideo(Volatile.Read(ref _ticket)); }
    private void SyncVideo(int ticket) {
      if (_videoActive && _song?.Mv is { Length: > 0 } mvLoc && _mv.Hwnd != IntPtr.Zero && AppSettings.Current.ShowMv) {
        if (_mvMedia != null) return;
        var m = BuildMedia(mvLoc, true); if (m == null) return;
        _mvMedia = m; _mvCorrected = false; var (pos, shouldPlay) = (PositionMs, _playing);
        EnqueueBg(() => {
          if (Volatile.Read(ref _ticket) != ticket || !ReferenceEquals(_mvMedia, m) || _mv.Hwnd == IntPtr.Zero) return;
          if (_mv.Play(m)) { if (pos > 200) _mv.Time = pos; if (!shouldPlay) _mv.SetPause(true); }
        });
      } else {
        var oldMv = _mvMedia; _mvMedia = null;
        if (oldMv != null) EnqueueBg(() => { try { _mv.Stop(); } catch { } oldMv.Dispose(); });
      } }
    public void Pause() { if (_song == null) return; foreach (var mp in new[] { _acc, _orig, _mv }) if (mp.IsPlaying) mp.Pause(); SetPlaying(false, "pause"); }
    public void Resume() { if (_song == null) return; foreach (var mp in new[] { _acc, _orig, _mv }) if (!mp.IsPlaying && HasMedia(mp)) mp.Play(); SetPlaying(true, "resume"); }
    public void TogglePause() { if (_playing) Pause(); else Resume(); } public bool SetEqualizer(string preset) => AudioEqualizer.Apply(_acc, preset) & AudioEqualizer.Apply(_orig, preset);
    public void SetTrack(AudioTrack target) { if (_song == null || !_hasPair || target == _active) return; var newP = PlayerFor(target); var oldP = PlayerFor(_active);
      var newMedia = target == AudioTrack.Accompaniment ? _accMedia : _origMedia; if (newMedia == null) return; if (!newP.IsPlaying && !HasMedia(newP)) newP.Play(newMedia); var anchor = PositionMs;
      if (newP.IsPlaying && Math.Abs(newP.Time - anchor) > 120) newP.Time = anchor; _active = target; _fadeGen++; _fadeStep = 0; _fadeOldP = oldP; _fadeNewP = newP; _fadeStartOld = Math.Clamp(oldP.Volume, 0, 100);
      _fadeStartNew = Math.Clamp(newP.Volume, 0, 100); _fadeTimer.Start(); TrackSwitched?.Invoke(_active); Logger.Info($"切轨 → {(target == AudioTrack.Accompaniment ? "伴奏" : "原唱")}"); }
    private void OnFadeTick(object? sender, EventArgs e) { if (_song == null || _fadeOldP == null || _fadeNewP == null) { _fadeTimer.Stop(); return; } const int steps = 10; var t = ++_fadeStep / (double)steps;
      _fadeOldP.Volume = (int)Math.Round(_fadeStartOld * (1 - t)); _fadeNewP.Volume = (int)Math.Round(_fadeStartNew + (_masterVolume - _fadeStartNew) * t); if (_fadeStep >= steps) { _fadeTimer.Stop(); _fadeOldP = _fadeNewP = null;
        ApplyVolumes(); } }
    public void Seek(long ms) { if (_song == null) return; var len = DurationMs; if (len > 0) ms = Math.Clamp(ms, 0, len); foreach (var mp in new[] { _acc, _orig, _mv }) if (HasMedia(mp)) mp.Time = ms;
      lock (_clockLock) { _lastTimeMs = ms; _lastTickMs = Environment.TickCount64; } _mvCorrected = _partnerCorrected = false; PositionJumped?.Invoke(ms); }
    public void SetMusicVolume(int vol0to100) { _masterVolume = Math.Clamp(vol0to100, 0, 100); if (!_fadeTimer.IsEnabled) ApplyVolumes(); }
    public void Stop() { Interlocked.Increment(ref _ticket); StopCore(stopAudioSync: true); _song = null; SetPlaying(false, "stop"); } public long PositionMs { get { if (_song == null) return 0; long baseMs, tickMs;
        lock (_clockLock) { baseMs = _lastTimeMs; tickMs = _lastTickMs; } if (!_playing) return baseMs; var pos = baseMs + (Environment.TickCount64 - tickMs); var len = DurationMs; return len > 0 ? Math.Min(pos, len) : pos; } }
    public long DurationMs => PlayerFor(_active).Length is > 0 and var l ? l : _song?.DurationMs ?? 0; private MediaPlayer PlayerFor(AudioTrack t) => t == AudioTrack.Accompaniment ? _acc : _orig;
    private static AudioTrack Other(AudioTrack t) => t == AudioTrack.Accompaniment ? AudioTrack.Original : AudioTrack.Accompaniment;
    private static bool HasMedia(MediaPlayer mp) { using var m = mp.Media; return m != null; }
    private void ApplyVolumes() { PlayerFor(_active).Volume = _masterVolume; if (_hasPair) PlayerFor(Other(_active)).Volume = 0; _mv.Mute = true; }
    private void SetPlaying(bool value, string why) { if (_playing == value) return; if (value) { _playing = true; lock (_clockLock) _lastTickMs = Environment.TickCount64; } else { var frozen = PositionMs; _playing = false;
        lock (_clockLock) _lastTimeMs = frozen; } PlayingChanged?.Invoke(); Logger.Info($"状态 {why} → playing={value}"); }
    private Media? BuildMedia(string? loc, bool video) { if (string.IsNullOrEmpty(loc)) return null; Media m; if (Uri.TryCreate(loc, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") {
        m = new Media(_vlc, NasMediaAuth.ToMediaUri(loc)); m.AddOption(":network-caching=450"); } else { m = new Media(_vlc, loc, FromType.FromPath); }
      if (video) m.AddOption(":no-audio"); else { m.AddOption(":no-video"); m.AddOption(":vout=none"); } return m; }
    private EventHandler<EventArgs> OnPlaying(MediaPlayer which) => (_, _) => { var ticket = Volatile.Read(ref _ticket); _dispatcher.BeginInvoke(() => {
        if (ticket != _ticket || _song == null || which != PlayerFor(_active) || !which.IsPlaying) return; if (!_playing) SetPlaying(true, "playing-event"); PlaybackStarted?.Invoke(_song); _partnerCorrected = false; }); };
    private EventHandler<MediaPlayerTimeChangedEventArgs> OnTimeChanged(MediaPlayer which) => (_, args) => { if (which != PlayerFor(_active)) return; lock (_clockLock) { _lastTimeMs = args.Time; _lastTickMs = Environment.TickCount64; } };
    private EventHandler<EventArgs> OnEndReached(MediaPlayer which) => (_, _) => { var ticket = Volatile.Read(ref _ticket);
      _dispatcher.BeginInvoke(() => { if (ticket != _ticket || _endFired || _song == null || which != PlayerFor(_active)) return; _endFired = true; SetPlaying(false, "ended"); SongEnded?.Invoke(_song); }); };
    private EventHandler<EventArgs> OnError(MediaPlayer which, string what) => (_, _) => { var ticket = Volatile.Read(ref _ticket);
      _dispatcher.BeginInvoke(() => { if (ticket != _ticket || _song == null) return; if (which == _mv) { var broken = _mvMedia; _mvMedia = null; EnqueueBg(() => { try { _mv.Stop(); } catch { } broken?.Dispose(); });
          ErrorOccurred?.Invoke("MV 暂时无法播放，音乐继续"); PlayingChanged?.Invoke(); return; } if (which != PlayerFor(_active)) { _hasPair = false; which.Stop(); TrackSwitched?.Invoke(_active); ErrorOccurred?.Invoke($"{what}暂时不可用，当前音轨继续播放");
          return; } Pause(); ErrorOccurred?.Invoke($"{what}播放失败（{_song.Display}），请重播或切换下一首"); }); };
    private EventHandler<MediaPlayerBufferingEventArgs> OnBuffering => (_, args) => _dispatcher.BeginInvoke(() => Buffering?.Invoke(args.Cache / 100.0));
    private void SyncLoop() { if (_song == null || !_playing) return; try { var anchor = PositionMs;
        if (_hasPair && PlayerFor(Other(_active)) is { IsPlaying: true } partner && Math.Abs(partner.Time - anchor) > 140) { partner.Time = anchor; if (!_partnerCorrected) { _partnerCorrected = true; Logger.Info("伴飞轨同步校正"); } }
        if (_mvMedia != null && _mv.IsPlaying) { var d = _mv.Time - anchor; if (Math.Abs(d) > 250) { _mv.Time = anchor; _mv.SetRate(1.0f); if (!_mvCorrected) { _mvCorrected = true; Logger.Info($"MV 硬同步 drift={d}ms"); } } else {
            _mv.SetRate(Math.Abs(d) > 70 ? 1.0f + Math.Clamp(-d / 1500.0f, -0.02f, 0.02f) : 1.0f); } } } catch (Exception ex) { Logger.Warn("同步环异常: " + ex.Message); } }
    private Task EnqueueBg(Action op) { lock (_bgLock) return _bgQueue = _bgQueue.ContinueWith(_ => { try { op(); } catch (Exception ex) { Logger.Warn("BG media op: " + ex.Message); } }, TaskScheduler.Default); }
    private void StopCore(bool stopAudioSync) { _fadeGen++; _fadeTimer.Stop(); _fadeOldP = _fadeNewP = null; if (stopAudioSync) { try { _acc.Stop(); _orig.Stop(); } catch { } }
      var (oldAcc, oldOrig, oldMv) = (_accMedia, _origMedia, _mvMedia); _accMedia = _origMedia = _mvMedia = null; EnqueueBg(() => { try { if (oldMv != null || _mv.IsPlaying) _mv.Stop(); } catch { } oldAcc?.Dispose(); oldOrig?.Dispose();
        oldMv?.Dispose(); }); lock (_clockLock) _lastTimeMs = 0; }
    public void Dispose() { Interlocked.Increment(ref _ticket); _syncLoop.Stop(); StopCore(stopAudioSync: true); _song = null; Task tail; lock (_bgLock) tail = _bgQueue; try { tail.Wait(1000); } catch { } try {
        _vlc.UnsetDialogHandlers(); } catch { } try { _acc.Dispose(); _orig.Dispose(); _mv.Dispose(); _vlc.Dispose(); } catch { } } }
  public sealed class PreviewPlayer(LibVLC vlc) : IDisposable { private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher; private readonly Stopwatch _sinceStart = new(); private MediaPlayer? _player;
    private string? _url, _title; private string _eqPreset = "flat"; private bool _disposed; public bool Playing => _player?.IsPlaying == true; public bool Paused { get; private set; } public string? CurrentUrl => _url;
    public string? CurrentTitle => _title; public bool Active => _url != null; public long PositionMs => _player?.Time ?? 0; public long LengthMs => _player?.Length ?? 0; public event Action? Started;
    public event Action<string>? StartedPlaying; public event Action? Stopped; public event Action<string>? Failed; public event Action? StateChanged;
    private void Dispatch(MediaPlayer p, Action cb) { if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(() => { if (!_disposed && ReferenceEquals(_player, p)) cb(); }); }
    public void Toggle(string url, int volume, string title = "", bool direct = false) { if (_disposed) return; if (Active && _url == url) { Stop(); return; } Stop(); var p = new MediaPlayer(vlc); _player = p; _url = url; _title = title;
      Paused = false; _sinceStart.Restart(); p.Playing += (_, _) => Dispatch(p, () => { if (!p.IsPlaying) return; Paused = false; Logger.Info($"试听出声 {_title} ({_sinceStart.ElapsedMilliseconds}ms)"); StartedPlaying?.Invoke(_title ?? "");
        StateChanged?.Invoke(); }); p.Paused += (_, _) => Dispatch(p, () => { Paused = true; StateChanged?.Invoke(); }); p.EncounteredError += (_, _) => Dispatch(p, () => Complete("试听失败（平台接口可能失效），换一行试试"));
      p.EndReached += (_, _) => Dispatch(p, () => Complete(_sinceStart.ElapsedMilliseconds < 2500 ? "这首的音源解不出来，换一个版本（其他行）试试" : null)); try { using var m = new Media(vlc, NasMediaAuth.ToMediaUri(url)); m.AddOption(":no-video");
        m.AddOption(":vout=none"); m.AddOption(":network-caching=500"); m.AddOption(":demux=avformat");
        if (direct) m.AddOption(":http-user-agent=Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/134.0.0.0 Safari/537.36"); p.Volume = Math.Clamp(volume, 0, 100); AudioEqualizer.Apply(p, _eqPreset); Started?.Invoke();
        if (!p.Play(m)) { Complete("试听未能开始，换一个版本试试"); return; } StateChanged?.Invoke(); } catch (Exception ex) { Logger.Warn("试听启动失败: " + ex.Message); Complete("试听未能开始，换一个版本试试"); } }
    private void Complete(string? failure) { if (failure != null) Logger.Warn($"试听异常 {_title}: {failure}"); Stop(); if (failure != null) Failed?.Invoke(failure); }
    public void TogglePause() { if (_player != null && Active) { if (Paused) _player.Play(); else _player.Pause(); } }
    public void Seek(long ms) { if (_player is { Length: > 0 } p && Active && ms >= 0) try { p.Time = Math.Clamp(ms, 0, p.Length - 1); } catch { } }
    public void SetVolume(int vol) { if (_player != null) _player.Volume = Math.Clamp(vol, 0, 100); }
    public bool SetEqualizer(string preset) { _eqPreset = preset; return _player == null || AudioEqualizer.Apply(_player, preset); }
    public void Stop() { var p = _player; var wasActive = Active; _player = null; _url = _title = null; Paused = false; if (p != null) { _ = Task.Run(() => { try { p.Stop(); } catch { } finally { p.Dispose(); } }); }
      if (wasActive) { Stopped?.Invoke(); StateChanged?.Invoke(); } }
    public void Dispose() { _disposed = true; Stop(); } } }
namespace KaraokeRoom.PlayerWin.Mic {
  public sealed class MicEngine : IDisposable { private WasapiCapture? _capture; private WasapiOut? _output; private MicDsp? _dsp; private BufferedWaveProvider? _buffered; public bool Running { get; private set; }
    public float Level { get; private set; } public string? DeviceName { get; private set; }
    public static (string id, string name)[] ListDevices() { try { using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => { var item = (d.ID, d.FriendlyName); d.Dispose(); return item; }).ToArray(); } catch (Exception ex) { Logger.Warn("枚举麦克风失败: " + ex.Message);
        return []; } }
    public void Start(string? deviceId, int volumePercent, int echoAmount) { Stop(); try { MMDevice? device = null; if (deviceId != null) { using var en = new MMDeviceEnumerator();
          foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) { if (device == null && d.ID == deviceId) device = d; else d.Dispose(); } }
        var cap = device != null ? new WasapiCapture(device) : new WasapiCapture(); _capture = cap; DeviceName = device?.FriendlyName ?? "系统默认麦克风";
        var buf = new BufferedWaveProvider(cap.WaveFormat) { BufferDuration = TimeSpan.FromMilliseconds(220), ReadFully = true, DiscardOnBufferOverflow = true, }; _buffered = buf;
        cap.DataAvailable += (_, a) => { if (a.BytesRecorded > 0) _buffered?.AddSamples(a.Buffer, 0, a.BytesRecorded); }; var outDev = new WasapiOut(AudioClientShareMode.Shared, 40); _output = outDev;
        _dsp = new MicDsp(buf, volumePercent, echoAmount) { OnLevel = lv => Level = lv }; outDev.Init(new MonoToStereoProvider(_dsp).ToWaveProvider()); cap.StartRecording(); outDev.Play(); Running = true;
        Logger.Info($"麦克风启动: {DeviceName} {cap.WaveFormat}"); } catch (Exception ex) { Logger.Error("麦克风启动失败: " + ex); Stop(); throw; } }
    public void SetVolume(int v) { if (_dsp != null) _dsp.VolumePercent = v; }
    public void SetEcho(int e) { if (_dsp != null) _dsp.EchoAmount = e; }
    public void Stop() { Running = false; Level = 0; var (cap, outDev) = (_capture, _output); _buffered = null; _capture = null; _output = null; _dsp = null; try { cap?.StopRecording(); } catch { } try { outDev?.Stop(); } catch { }
      try { cap?.Dispose(); } catch { } try { outDev?.Dispose(); } catch { } } public void Dispose() => Stop(); }
  internal sealed class MonoToStereoProvider(ISampleProvider mono) : ISampleProvider { public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(mono.WaveFormat.SampleRate, 2);
    public int Read(float[] buffer, int offset, int count) { var got = mono.Read(buffer, offset, count / 2); for (var i = got - 1; i >= 0; i--) { var v = buffer[offset + i]; buffer[offset + i * 2] = buffer[offset + i * 2 + 1] = v; }
      return got * 2; } }
  internal sealed class MicDsp : ISampleProvider { private readonly BufferedWaveProvider _rawBuf; private readonly ISampleProvider _src; private readonly float[] _scratch, _d1, _d2;
    private readonly int _mask1, _mask2, _tap1, _tap2, _maxQueuedBytes; private int _ptr1, _ptr2; private float _peakDecay; public Action<float>? OnLevel; public volatile int VolumePercent; public volatile int EchoAmount;
    public WaveFormat WaveFormat { get; } public MicDsp(BufferedWaveProvider rawBuf, int vol, int echo) { _rawBuf = rawBuf; _src = rawBuf.ToSampleProvider(); var rate = _src.WaveFormat.SampleRate;
      WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1); VolumePercent = vol; EchoAmount = echo; _scratch = new float[_src.WaveFormat.Channels * 2048]; _tap1 = (int)(rate * 0.131); _tap2 = (int)(rate * 0.217);
      var len1 = (int)BitOperations.RoundUpToPowerOf2((uint)(_tap1 + 1)); var len2 = (int)BitOperations.RoundUpToPowerOf2((uint)(_tap2 + 1)); _d1 = new float[len1]; _d2 = new float[len2]; _mask1 = len1 - 1; _mask2 = len2 - 1;
      _maxQueuedBytes = rawBuf.WaveFormat.AverageBytesPerSecond / 11; // ~90ms drift ceiling
    }
    public int Read(float[] buffer, int offset, int count) { if (_rawBuf.BufferedBytes > _maxQueuedBytes) { var dropFrames = (_rawBuf.BufferedBytes - _maxQueuedBytes / 2) / _rawBuf.WaveFormat.BlockAlign;
        if (dropFrames > 0) _ = _src.Read(_scratch, 0, Math.Min(_scratch.Length, dropFrames * _src.WaveFormat.Channels)); } var ch = _src.WaveFormat.Channels; for (var done = 0; done < count; done += _scratch.Length / ch) {
        var want = Math.Min(_scratch.Length, (count - done) * ch); var got = _src.Read(_scratch, 0, want); var frames = got / ch; var invCh = 1f / ch; for (var f = 0; f < frames; f++) { float sum = 0;
          for (var c = 0; c < ch; c++) sum += _scratch[f * ch + c]; buffer[offset + done + f] = sum * invCh; } if (got < want) { Array.Clear(buffer, offset + done + frames, count - done - frames); break; } }
      var gain = VolumePercent * 0.01f; var wet = EchoAmount * 0.0085f; float peak = 0; for (var i = 0; i < count; i++) { var input = buffer[offset + i]; var dry = input * gain; var r1 = _d1[(_ptr1 - _tap1) & _mask1];
        var r2 = _d2[(_ptr2 - _tap2) & _mask2]; _d1[_ptr1] = dry + 0.34f * r1; _d2[_ptr2] = dry + 0.27f * r2; _ptr1 = (_ptr1 + 1) & _mask1; _ptr2 = (_ptr2 + 1) & _mask2;
        buffer[offset + i] = Math.Clamp(dry + wet * (0.62f * r1 + 0.38f * r2), -1f, 1f); var a = MathF.Abs(input); if (a > peak) peak = a; } _peakDecay = MathF.Max(peak, _peakDecay * 0.86f); OnLevel?.Invoke(_peakDecay); return count; } }
}
