// ShareX Linux: replaces Controls/Media/WindowsMediaPlayer.cs with an ffmpeg based player. GPL-3.0-or-later.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

public sealed record VideoPlaybackInfo(double Duration, int Width, int Height);

/// <summary>
/// Keeps upstream's type name and members, which the windows and their XAML refer to.
/// ffmpeg decodes, frames are drawn by Avalonia, and audio paces the picture when there is any.
/// All public operations and events run on the Avalonia UI thread.
/// </summary>
public sealed class WindowsMediaPlayer : Control, IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _silentClock = new();
    private LinuxVideoInfo? _info;
    private LinuxVideoReader? _reader;
    private LinuxAudioPlayer? _audio;
    private CancellationTokenSource? _load, _still;
    private WriteableBitmap? _bitmap;
    private string _path = "";
    private string? _notice;
    private double _position;
    private long _firstFrame, _shownFrame;
    private bool _playWhenReady, _firstShown, _ended, _pressed, _disposed;
    private double _volume = 1;
    private bool _isMuted;

    public event Action<double>? PositionChanged;
    public event Action<bool>? IsPlayingChanged;
    public event Action<Exception>? PlaybackFailed;
    public event Action? VideoClicked;

    public bool IsPlaybackRequested => _playWhenReady;

    public double Volume
    {
        get => _volume;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!double.IsFinite(value)) return;
            _volume = Math.Clamp(value, 0, 1);
            UpdateGain();
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set { Dispatcher.UIThread.VerifyAccess(); _isMuted = value; UpdateGain(); }
    }

    public WindowsMediaPlayer()
    {
        Focusable = false;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        _timer.Tick += (_, _) => Advance();
    }

    private void UpdateGain()
    {
        // Loudness is perceived roughly as the cube of amplitude, as in the desktop's own volume sliders.
        if (_audio != null) _audio.Gain = _isMuted ? 0 : (float)Math.Pow(_volume, 3);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_info == null) return default;
        double ratio = (double)_info.Width / _info.Height;
        double width = Math.Min(availableSize.Width, availableSize.Height * ratio);
        return double.IsFinite(width) ? new Size(width, width / ratio) : new Size(_info.Width, _info.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap == null) return;
        context.DrawImage(_bitmap, new Rect(Bounds.Size));
        if (_notice == null) return;
        FormattedText text = new(_notice, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 13, Brushes.White)
        {
            MaxTextWidth = Math.Max(1, Bounds.Width - 32)
        };
        context.FillRectangle(new SolidColorBrush(Colors.Black, 0.6), new Rect(8, 8, text.Width + 16, text.Height + 12), 4);
        context.DrawText(text, new Point(16, 14));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _pressed = VideoClicked != null && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        bool clicked = _pressed && _info != null && new Rect(Bounds.Size).Contains(e.GetPosition(this));
        _pressed = false;
        if (clicked) VideoClicked?.Invoke();
    }

    public async Task<VideoPlaybackInfo> LoadAsync(string path, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        CloseMedia();
        using CancellationTokenSource load = CancellationTokenSource.CreateLinkedTokenSource(token);
        _load = load;
        try
        {
            string fullPath = Path.GetFullPath(path);
            LinuxVideoInfo info = await LinuxFFmpeg.ProbeAsync(fullPath, null, load.Token);
            var still = await LinuxVideoReader.ReadStillAsync(fullPath, info, 0, load.Token)
                ?? throw new InvalidOperationException(Localization.Strings.VideoTrimmer_InvalidVideo);
            load.Token.ThrowIfCancellationRequested();
            _path = fullPath;
            _info = info;
            Present(still.Pixels, still.Width, still.Height);
            InvalidateMeasure();
            PositionChanged?.Invoke(0);
            return new(info.Duration, info.Width, info.Height);
        }
        finally { if (_load == load) _load = null; }
    }

    public void Unload()
    {
        Dispatcher.UIThread.VerifyAccess();
        CloseMedia();
    }

    public void Seek(double seconds)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_info == null || !double.IsFinite(seconds)) return;
        Pause();
        _ended = false;
        _position = Math.Clamp(seconds, 0, _info.Duration);
        ShowStill();
    }

    public void Play()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_info == null || _playWhenReady) return;
        if (_ended) _position = 0;
        _ended = false;
        _playWhenReady = true;
        _still?.Cancel();
        try
        {
            _firstFrame = _shownFrame = LinuxVideoReader.FrameAt(_info, _position);
            _firstShown = false;
            _reader = new LinuxVideoReader(_path, _info, _firstFrame);
            if (_info.HasAudio)
            {
                _audio = new LinuxAudioPlayer(_path, _firstFrame / _info.FrameRate);
                UpdateGain();
            }
            _timer.Start();
        }
        catch (Exception ex) { Fail(ex); }
    }

    public void Pause()
    {
        Dispatcher.UIThread.VerifyAccess();
        StopPlayback();
        IsPlayingChanged?.Invoke(false);
    }

    public void StepFrame(bool forward)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_info == null) return;
        Pause();
        _ended = false;
        long last = LinuxVideoReader.FrameAt(_info, _info.Duration);
        _position = Math.Clamp(LinuxVideoReader.FrameAt(_info, _position) + (forward ? 1 : -1), 0, last) / _info.FrameRate;
        ShowStill();
    }

    /// <summary>Shows the frame at the current position. While one is decoding, only the newest request is kept.</summary>
    private async void ShowStill()
    {
        PositionChanged?.Invoke(_position);
        if (_still != null) return;
        using CancellationTokenSource still = new();
        _still = still;
        try
        {
            for (double shown = double.NaN; _info != null && !still.IsCancellationRequested && shown != _position;)
            {
                shown = _position;
                var image = await LinuxVideoReader.ReadStillAsync(_path, _info, shown, still.Token);
                if (image is { } frame && !still.IsCancellationRequested) Present(frame.Pixels, frame.Width, frame.Height);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!still.IsCancellationRequested) Fail(ex); }
        finally
        {
            bool retry = _still == still && still.IsCancellationRequested && !_playWhenReady && _info != null;
            if (_still == still) _still = null;
            // A seek that arrived between Play and the end of this canceled decode still needs its picture.
            if (retry) ShowStill();
        }
    }

    private void Advance()
    {
        if (_reader == null || _info == null) return;
        try
        {
            double elapsed = !_firstShown ? 0 : _audio?.Elapsed ?? _silentClock.Elapsed.TotalSeconds;
            long due = _firstFrame + (long)(elapsed * _info.FrameRate + 0.001);
            byte[]? pixels = null;
            // Drop frames the decoder delivered too late.
            while (_reader.TryPeek(out LinuxVideoFrame next) && next.Index <= due && _reader.TryRead(out next))
            {
                if (pixels != null) _reader.Recycle(pixels);
                pixels = next.Pixels;
                _shownFrame = next.Index;
            }
            if (pixels != null)
            {
                Present(pixels, _reader.Width, _reader.Height);
                _reader.Recycle(pixels);
                if (!_firstShown)
                {
                    _firstShown = true;
                    _silentClock.Restart();
                    _audio?.Start();
                    IsPlayingChanged?.Invoke(true);
                }
                PublishPosition(_shownFrame / _info.FrameRate);
            }
            if (_audio?.Error is string error && _notice == null)
            {
                _notice = $"Playing without sound: {error}";
                InvalidateVisual();
            }
            if (_reader == null || !_reader.Completed || _reader.TryPeek(out _)) return;

            if (!_firstShown && _reader.Error.Length > 0) throw new InvalidOperationException(_reader.Error);
            if (_firstShown && (due <= _shownFrame || _audio is { Finished: false }))
            {
                // The sound can outlast the picture.
                if (due > _shownFrame) PublishPosition(Math.Min(_info.Duration, _firstFrame / _info.FrameRate + elapsed));
                return;
            }
            StopPlayback();
            _ended = true;
            PublishPosition(_info.Duration);
            IsPlayingChanged?.Invoke(false);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void PublishPosition(double position)
    {
        _position = position;
        PositionChanged?.Invoke(position);
    }

    private void Present(byte[] pixels, int width, int height)
    {
        PixelSize size = new(width, height);
        if (_bitmap?.PixelSize != size)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        CopyPixels(pixels, _bitmap);
        InvalidateVisual();
    }

    internal static void CopyPixels(byte[] pixels, WriteableBitmap bitmap)
    {
        using ILockedFramebuffer target = bitmap.Lock();
        int row = target.Size.Width * 4;
        for (int y = 0; y < target.Size.Height; y++) Marshal.Copy(pixels, y * row, target.Address + y * target.RowBytes, row);
    }

    private void StopPlayback()
    {
        _playWhenReady = false;
        _timer.Stop();
        _silentClock.Reset();
        _reader?.Dispose();
        _reader = null;
        _audio?.Dispose();
        _audio = null;
    }

    private void Fail(Exception exception)
    {
        CloseMedia();
        PlaybackFailed?.Invoke(exception);
    }

    private void CloseMedia()
    {
        _load?.Cancel();
        _load = null;
        _still?.Cancel();
        _still = null;
        StopPlayback();
        _info = null;
        _notice = null;
        _position = 0;
        _ended = _pressed = false;
        _bitmap?.Dispose();
        _bitmap = null;
        InvalidateMeasure();
        InvalidateVisual();
        IsPlayingChanged?.Invoke(false);
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return;
        CloseMedia();
        _disposed = true;
    }
}
