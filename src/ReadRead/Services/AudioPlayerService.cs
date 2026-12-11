using System.IO;
using ReadRead.Models;
using NAudio.Wave;

namespace ReadRead.Services;

public enum PlaybackStatus
{
    Stopped,
    Synthesizing,
    Playing,
    Paused
}

public sealed class AudioPlayerService : IDisposable
{
    private readonly NaturalVoiceEngine _engine;
    private readonly object _audioLock = new();

    private IReadOnlyList<ReaderSentence> _sentences = Array.Empty<ReaderSentence>();
    private VoiceOption? _voice;
    private double _speed = 1.0;
    private float _volume = 0.9f;

    private CancellationTokenSource? _sessionCts;
    private WaveOutEvent? _waveOut;
    private RawSourceWaveStream? _waveStream;
    private MemoryStream? _audioStream;

    private int _currentIndex;
    private PlaybackStatus _status = PlaybackStatus.Stopped;
    private bool _pauseRequestedDuringSynth;

    public int CurrentIndex => _currentIndex;
    public PlaybackStatus Status => _status;

    public event Action<int>? SentenceChanged;
    public event Action<PlaybackStatus>? StatusChanged;
    public event Action<string>? ErrorOccurred;

    public AudioPlayerService(NaturalVoiceEngine engine)
    {
        _engine = engine;
    }

    public void LoadSentences(IReadOnlyList<ReaderSentence> sentences, int startIndex = 0)
    {
        Stop();
        _sentences = sentences;
        _currentIndex = sentences.Count > 0 ? Math.Clamp(startIndex, 0, sentences.Count - 1) : 0;
        SentenceChanged?.Invoke(_currentIndex);
    }

    public void SetVoice(VoiceOption voice)
    {
        bool wasPlaying = _status is PlaybackStatus.Playing or PlaybackStatus.Synthesizing;
        bool wasPaused = _status == PlaybackStatus.Paused;
        int idx = _currentIndex;
        _voice = voice;

        if (wasPlaying)
            PlayFrom(idx);
        else if (wasPaused)
            Stop();
    }

    public void SetSpeed(double speed)
    {
        _speed = Math.Clamp(speed, 0.5, 2.5);
        // 正在朗读时保持当前句自然播完，下一句生效；若想立即生效，用户重新点击即可
    }

    public void SetVolume(int volumePercent)
    {
        _volume = Math.Clamp(volumePercent, 0, 100) / 100f;
        lock (_audioLock)
        {
            if (_waveOut != null)
            {
                try { _waveOut.Volume = _volume; } catch { }
            }
        }
    }

    public void PlayFrom(int index)
    {
        if (_sentences.Count == 0 || _voice == null) return;

        StopInternal(resetStatus: false);
        _currentIndex = Math.Clamp(index, 0, _sentences.Count - 1);
        _pauseRequestedDuringSynth = false;

        var cts = new CancellationTokenSource();
        _sessionCts = cts;
        _ = RunPlaybackLoopAsync(_currentIndex, cts.Token);
    }

    public void Pause()
    {
        if (_status == PlaybackStatus.Playing)
        {
            lock (_audioLock)
            {
                _waveOut?.Pause();
            }
            SetStatus(PlaybackStatus.Paused);
        }
        else if (_status == PlaybackStatus.Synthesizing)
        {
            _pauseRequestedDuringSynth = true;
            SetStatus(PlaybackStatus.Paused);
        }
    }

    public void Resume()
    {
        if (_status == PlaybackStatus.Paused)
        {
            _pauseRequestedDuringSynth = false;
            bool resumedExisting = false;
            lock (_audioLock)
            {
                if (_waveOut != null && _waveOut.PlaybackState == PlaybackState.Paused)
                {
                    _waveOut.Play();
                    resumedExisting = true;
                }
            }

            if (resumedExisting)
                SetStatus(PlaybackStatus.Playing);
            else if (_sessionCts == null || _sessionCts.IsCancellationRequested)
                PlayFrom(_currentIndex);
        }
        else if (_status == PlaybackStatus.Stopped)
        {
            PlayFrom(_currentIndex);
        }
    }

    public void TogglePlayPause()
    {
        switch (_status)
        {
            case PlaybackStatus.Playing:
            case PlaybackStatus.Synthesizing:
                Pause();
                break;
            case PlaybackStatus.Paused:
                Resume();
                break;
            default:
                PlayFrom(_currentIndex);
                break;
        }
    }

    public void NextSentence()
    {
        if (_sentences.Count == 0) return;
        int next = Math.Min(_currentIndex + 1, _sentences.Count - 1);
        if (_status is PlaybackStatus.Playing or PlaybackStatus.Synthesizing)
            PlayFrom(next);
        else
        {
            Stop();
            _currentIndex = next;
            SentenceChanged?.Invoke(_currentIndex);
        }
    }

    public void PreviousSentence()
    {
        if (_sentences.Count == 0) return;
        int prev = Math.Max(_currentIndex - 1, 0);
        if (_status is PlaybackStatus.Playing or PlaybackStatus.Synthesizing)
            PlayFrom(prev);
        else
        {
            Stop();
            _currentIndex = prev;
            SentenceChanged?.Invoke(_currentIndex);
        }
    }

    public void Stop()
    {
        StopInternal(resetStatus: true);
    }

    private void StopInternal(bool resetStatus)
    {
        _pauseRequestedDuringSynth = false;
        var cts = _sessionCts;
        _sessionCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        DisposeAudioOutput();

        if (resetStatus)
            SetStatus(PlaybackStatus.Stopped);
    }

    private async Task RunPlaybackLoopAsync(int startIndex, CancellationToken ct)
    {
        int idx = startIndex;
        Task<SynthesizedAudio>? prefetchedTask = null;
        int prefetchedIndex = -1;
        double prefetchedSpeed = -1;
        string? prefetchedVoiceId = null;

        try
        {
            while (idx < _sentences.Count && !ct.IsCancellationRequested)
            {
                _currentIndex = idx;
                SentenceChanged?.Invoke(idx);

                var voice = _voice;
                if (voice == null) break;
                double speed = _speed;
                string text = _sentences[idx].Text;

                SynthesizedAudio audio;
                if (prefetchedTask != null &&
                    prefetchedIndex == idx &&
                    Math.Abs(prefetchedSpeed - speed) < 0.001 &&
                    prefetchedVoiceId == voice.Id)
                {
                    if (!prefetchedTask.IsCompleted)
                        SetStatus(PlaybackStatus.Synthesizing);
                    audio = await prefetchedTask;
                    prefetchedTask = null;
                }
                else
                {
                    prefetchedTask = null;
                    SetStatus(PlaybackStatus.Synthesizing);
                    audio = await _engine.SynthesizeAsync(voice, text, speed, ct);
                }

                ct.ThrowIfCancellationRequested();

                // 后台单槽预合成下一句（仅缓冲 1 句，保证无缝衔接且几乎不占内存）
                int nextIdx = idx + 1;
                if (nextIdx < _sentences.Count)
                {
                    var nextVoice = _voice;
                    double nextSpeed = _speed;
                    if (nextVoice != null)
                    {
                        prefetchedIndex = nextIdx;
                        prefetchedSpeed = nextSpeed;
                        prefetchedVoiceId = nextVoice.Id;
                        prefetchedTask = _engine.SynthesizeAsync(nextVoice, _sentences[nextIdx].Text, nextSpeed, ct);
                    }
                }

                if (audio.PcmBytes.Length > 0)
                {
                    await PlayAudioBufferAsync(audio, ct);
                }

                ct.ThrowIfCancellationRequested();
                idx++;
            }

            if (!ct.IsCancellationRequested)
            {
                SetStatus(PlaybackStatus.Stopped);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消/停止/切句
        }
        catch (Exception ex)
        {
            SetStatus(PlaybackStatus.Stopped);
            ErrorOccurred?.Invoke(ex.Message);
        }
    }

    private async Task PlayAudioBufferAsync(SynthesizedAudio audio, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_audioLock)
        {
            DisposeAudioOutputUnsafe();

            _audioStream = new MemoryStream(audio.PcmBytes, writable: false);
            var format = new WaveFormat(audio.SampleRate, audio.BitsPerSample, audio.Channels);
            _waveStream = new RawSourceWaveStream(_audioStream, format);
            _waveOut = new WaveOutEvent { DesiredLatency = 120, Volume = _volume };

            _waveOut.PlaybackStopped += (_, _) => tcs.TrySetResult(true);
            _waveOut.Init(_waveStream);

            if (_pauseRequestedDuringSynth)
            {
                _waveOut.Play();
                _waveOut.Pause();
                SetStatus(PlaybackStatus.Paused);
            }
            else
            {
                _waveOut.Play();
                SetStatus(PlaybackStatus.Playing);
            }
        }

        using var reg = ct.Register(() =>
        {
            lock (_audioLock)
            {
                try { _waveOut?.Stop(); } catch { }
            }
            tcs.TrySetCanceled(ct);
        });

        await tcs.Task;
        DisposeAudioOutput();
    }

    private void DisposeAudioOutput()
    {
        lock (_audioLock)
        {
            DisposeAudioOutputUnsafe();
        }
    }

    private void DisposeAudioOutputUnsafe()
    {
        if (_waveOut != null)
        {
            try { _waveOut.Stop(); } catch { }
            try { _waveOut.Dispose(); } catch { }
            _waveOut = null;
        }
        if (_waveStream != null)
        {
            try { _waveStream.Dispose(); } catch { }
            _waveStream = null;
        }
        if (_audioStream != null)
        {
            try { _audioStream.Dispose(); } catch { }
            _audioStream = null;
        }
    }

    private void SetStatus(PlaybackStatus newStatus)
    {
        if (_status == newStatus) return;
        _status = newStatus;
        StatusChanged?.Invoke(newStatus);
    }

    public void Dispose()
    {
        Stop();
    }
}
