using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBar.Infrastructure;
using MusicBar.Models;
using MusicBar.Services;
using SkiaSharp;

namespace MusicBar.Views;

/// <summary>
/// The files of a lyric style (its Lottie, SVG and picture layers), read once and shared by every view of it; read again
/// a moment after one is saved, so a creator sees each change at once. UI thread only.
/// </summary>
public sealed class LyricSkinAssets
{
    static readonly ConditionalWeakTable<SkinInfo, LyricSkinAssets> Sets = new();

    readonly SkinInfo _skin;
    readonly Dictionary<string, ILayerAsset?> _assets = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _written = new(StringComparer.OrdinalIgnoreCase);
    long _checked = Environment.TickCount64;

    LyricSkinAssets(SkinInfo skin)
    {
        _skin = skin;
        Load();
    }

    public static LyricSkinAssets For(SkinInfo skin) => Sets.GetValue(skin, s => new LyricSkinAssets(s));

    public string Folder => SkinLibrary.AssetFolder(_skin.File);

    /// <summary>Bumped when a file changed: pictures of texts in its fonts are made again.</summary>
    public int Version { get; private set; }

    /// <summary>Files the style names that aren't there, or aren't what they should be.</summary>
    public IReadOnlyList<string> Missing => _assets.Where(a => a.Value == null).Select(a => a.Key)
        .Concat(_skin.Lyrics!.Files.Where(f => LyricSkinSpec.IsFontFile(f) && !File.Exists(Path.Combine(Folder, f)))).ToList();

    public ILayerAsset? this[string file] => _assets.GetValueOrDefault(file);

    public void Check()
    {
        if (Environment.TickCount64 - _checked < 1500) return;
        _checked = Environment.TickCount64;
        if (!_written.Any(w => WrittenAt(w.Key) != w.Value)) return;
        foreach (var asset in _assets.Values) asset?.Dispose();
        _assets.Clear();
        _written.Clear();
        Load();
        Version++;
    }

    static DateTime WrittenAt(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        }
        catch (IOException)
        {
            return default;
        }
    }

    void Load()
    {
        foreach (var file in _skin.Lyrics!.Files)
        {
            var path = Path.Combine(Folder, file);
            _written[path] = WrittenAt(path);
            if (LyricSkinSpec.IsFontFile(file)) continue;
            try
            {
                _assets[file] = LayerAssets.Open(path);
            }
            catch (Exception ex)
            {
                _assets[file] = null;
                Log.Error($"Lyric style '{_skin.File}': '{file}' could not be read", ex);
            }
        }
    }
}

/// <summary>
/// A lyric style from a file ("//! kind: lyrics", docs/lyrics.md): the texts and pictures its header places on a stage
/// above the taskbar, and its shader's picture when it has one. Where everything is, and how much of it is lit, is worked
/// out from the playback position each frame, so a seek shows exactly what playing through would; only the style's own
/// clock (waves, bobs, the shader's time) and what follows the pause carry on from frame to frame.
/// <para>
/// Letters are drawn once, off the UI thread, a line ahead (<see cref="LyricPicture"/>). Without a shader a frame places
/// their pieces with Skia into one bitmap, touching only what changed (<see cref="LyricSurface"/>). With one, the texts and
/// layers go to Direct3D 11 as pictures (<see cref="LyricCanvas"/>) and the frame comes back as a bitmap, as skins do; on a
/// PC with no Direct3D 11 the texts and layers show without the shader's part.
/// </para>
/// </summary>
public sealed class LyricsSkinView : FrameworkElement, IAboveLyrics
{
    readonly LyricSkinSpec _spec;
    readonly LyricSkinAssets _assets;
    readonly SeekRenderer _engine = new() { Skinned = true };
    readonly byte[] _audio = new byte[256 * 2 * 4];

    bool _above = true;
    string _font = "Segoe UI";
    string _title = "", _artist = "";
    LyricTimeline? _time;
    LyricPalette _palette = Palette(ColorUtil.Brand, ColorUtil.Brand, null);

    // The frame being worked out: the stage (DIPs), how much of its height is on the taskbar, pixels to a DIP, the position,
    // the line on (or last on), what is paused.
    double _w, _h, _sunk, _s = 1, _p;
    int _line = -1;
    double _paused, _wall, _music;
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    double _lastWall = double.NaN, _lastMusic = double.NaN;

    WriteableBitmap? _bitmap;
    LyricSurface? _surface;
    SkinTarget? _target;
    LyricCanvas? _canvas;
    int _pixelWidth, _pixelHeight;
    readonly List<LyricOp>[] _ops = [[], [], []];
    readonly List<LyricOp> _under = [], _fill = [];

    /// <summary>The words of one text at one moment of the song: which line, which group of its words (-1: all of it).</summary>
    readonly record struct Key(int Element, int Line, int Group);

    sealed class Slot
    {
        public required Task<LyricPicture> Picture;
        public long Used;
    }

    readonly Dictionary<Key, Slot> _pictures = [];
    int _assetsVersion;
    (int Line, Key Key, int Width, int Height) _glyphsFor = (-2, default, 0, 0);

    public LyricsSkinView(SkinInfo skin)
    {
        Skin = skin;
        _spec = skin.Lyrics ?? throw new ArgumentException("Not a lyric style", nameof(skin));
        _assets = LyricSkinAssets.For(skin);
        _assetsVersion = _assets.Version;
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        // Off the screen (the settings closed, another style chosen), what it holds on the card goes at once.
        Unloaded += (_, _) => Release();
        SizeChanged += (_, _) => Release();
    }

    public SkinInfo Skin { get; }

    /// <summary>The live sound (null: it makes up music of its own, for a preview).</summary>
    public AudioMeter? Audio
    {
        get => _engine.Audio;
        set => _engine.Audio = value;
    }

    /// <summary>How far the song has played, 0 to 1.</summary>
    public double Progress { get; set; }

    /// <summary>Pixels drawn for each one shown: less than 1 for a preview shown smaller than life.</summary>
    public double Detail { get; set; } = 1;

    /// <summary>
    /// Wait for a line's letters to be drawn rather than show the frame without them (the share clip, which has to have
    /// every frame whole). On screen it never waits: a line not ready yet, after a seek, comes a few frames later.
    /// </summary>
    public bool Waits { get; set; }

    /// <summary>Overrides the wall clock, so frames can be drawn at exact times (the share clip).</summary>
    public Func<double>? Clock
    {
        get => _engine.Clock;
        set => _engine.Clock = value;
    }

    /// <summary>The song's colours (A, B, C in the style, colorA to colorC in its shader).</summary>
    public void SetColors(Color a, Color b, bool animate, Color? c = null)
    {
        _engine.SetColors(a, b, animate, c);
        var palette = Palette(a, b, c);
        if (palette == _palette) return;
        _palette = palette;
        Forget(key => _spec.Elements[key.Element] is LyricTextSpec t && UsesCover(t));
    }

    static LyricPalette Palette(Color a, Color b, Color? c)
    {
        static uint Argb(Color c) => 0xFF000000 | (uint)(c.R << 16) | (uint)(c.G << 8) | c.B;
        return new LyricPalette(Argb(a), Argb(b), Argb(c ?? ColorUtil.ShiftHue(ColorUtil.Lerp(a, b, 0.5), 48, 0.04)));
    }

    static bool UsesCover(LyricTextSpec t) => t.Color.Stops.Concat(t.Sung.Stops).Concat(t.Now.Stops)
        .Append(t.Outline?.Color ?? default).Append(t.Glow?.Color ?? default).Append(t.Shadow?.Color ?? default)
        .Append(t.SungOutline?.Color ?? default).Append(t.SungGlow?.Color ?? default).Any(c => c.Cover != '\0');

    // ------------------------------------------------------------------ the song

    public bool HasLyrics => _time is { Lines.Count: > 0 };

    public Size Strip => new(_spec.FullScreenWide ? _spec.Width : _spec.Width * Zoom, _spec.Height * Zoom);

    /// <summary>It goes on down into the taskbar where there is room for it (<see cref="SetBar"/>).</summary>
    public bool OnBar => _spec.OnBar;

    /// <summary>It is on the taskbar alone: with no room there it has nowhere to be.</summary>
    public bool OnlyOnBar => _spec.OnlyOnBar;

    /// <summary>How much of the view's height is on the taskbar, past <see cref="Strip"/> (DIPs of the view); 0 when nothing is.</summary>
    public double BarPart { get; private set; }

    double _barLeft, _barRight;

    /// <summary>
    /// The empty stretch of the taskbar it may draw on: the taskbar's thickness, and from where to where along the view
    /// (DIPs). A thickness of 0 for no room: the view is its strip alone, and the style finds barBox() empty. Whoever
    /// places the view makes it <see cref="BarPart"/> taller than its strip.
    /// </summary>
    public void SetBar(double thickness, double left, double right)
    {
        if (!OnBar || right - left < 1) thickness = 0;
        double wide = _barRight - _barLeft;
        (BarPart, _barLeft, _barRight) = (Math.Max(0, thickness), left, right);
        // Texts on the taskbar are fitted into the room there.
        if (Math.Abs(right - left - wide) > 0.5) Forget(key => _spec.Elements[key.Element] is LyricTextSpec t && IsOnBar(t));
    }

    /// <summary>A text whose place is the free stretch of the taskbar: "y=bar", or any with no y where there is nothing above it.</summary>
    bool IsOnBar(LyricTextSpec text) => text.Y == LyricSkinSpec.BarMiddle || (OnlyOnBar && double.IsNaN(text.Y));

    /// <summary>
    /// From where to where its words on the taskbar are now (DIPs of the view), (0, 0) when there are none: the progress
    /// bar fades under them. Letters the style moves itself aren't counted; what they stand on is its own affair.
    /// </summary>
    public (double Start, double End) WordsOnBar()
    {
        if (BarPart <= 0 || _time is not { Lines.Count: > 0 } time || _w <= 0) return (0, 0);
        double start = double.MaxValue, end = double.MinValue;
        for (int i = 0; i < _spec.Elements.Count; i++)
        {
            if (_spec.Elements[i] is not LyricTextSpec { Moves: false } spec || !IsOnBar(spec) || Shown(spec.Show) < 0.1) continue;
            var (key, seed) = (new Key(i, 0, -1), i);
            if (spec.What is LyricWhat.Line or LyricWhat.Sub)
            {
                int line = _line + spec.Step;
                if (line < 0 || line >= time.Lines.Count || (spec.Step == 0 && _line < 0) || _p > OffOf(spec, _line) + spec.Stay + spec.Out.Seconds) continue;
                (key, seed) = (new Key(i, line, -1), line);
            }
            else if (spec.What == LyricWhat.Word)
            {
                if (_line < 0 || _p > time.Lines[_line].Off) continue;
                int group = WordAt(_line) / spec.Count;
                (key, seed) = (new Key(i, _line, group), _line * 31 + group);
            }
            if (PictureOf(key) is not { Image: not null } picture) continue;
            var box = BoxOf(spec, picture.Layout, seed);
            (start, end) = (Math.Min(start, box.Left * Zoom), Math.Max(end, box.Right * Zoom));
        }
        return end > start ? (start, end) : (0, 0);
    }

    /// <summary>What a text's x and width are shares of (DIPs of the stage): the stage, or the taskbar's free stretch for a text on it.</summary>
    (double Left, double Width) Across(LyricTextSpec text)
    {
        if (BarPart <= 0 || !IsOnBar(text)) return (0, _w);
        double left = Math.Clamp(_barLeft / Zoom, 0, _w), right = Math.Clamp(_barRight / Zoom, 0, _w);
        return (left, Math.Max(1, right - left));
    }

    /// <summary>How large the style is shown, 1 as its maker drew it: the stage and everything on it grows together.</summary>
    public double Zoom { get; set; } = 1;

    public bool Centered => _spec.Centered;

    public void Configure(bool above, FontFamily font)
    {
        _above = above;
        _engine.SetEdge(above);
        var name = LyricFonts.NameOf(font);
        if (name == _font) return;
        _font = name;
        Forget(_ => true);
    }

    public void SetTrack(string title, string artist)
    {
        if (title == _title && artist == _artist) return;
        (_title, _artist) = (title, artist);
        Forget(key => _spec.Elements[key.Element] is LyricTextSpec { What: LyricWhat.Title or LyricWhat.Artist });
    }

    public void ShowLyrics(SyncedLyrics lyrics)
    {
        _time = new LyricTimeline(lyrics);
        Forget(_ => true);
        _target?.ResetState();
    }

    public void Clear()
    {
        _time = null;
        Forget(_ => true);
    }

    /// <summary>Lets go of pictures that no longer hold (another song, font or colours).</summary>
    void Forget(Func<Key, bool> which)
    {
        foreach (var key in _pictures.Keys.Where(which).ToList()) Retire(key);
        _glyphsFor = (-2, default, 0, 0);
    }

    /// <summary>
    /// A picture's pixels go at once rather than whenever the collector gets to them (they are Skia's, which it doesn't
    /// count). Only ever between frames, or for one this frame didn't draw; one still being drawn goes when it is done.
    /// </summary>
    void Retire(Key key)
    {
        if (!_pictures.Remove(key, out var slot)) return;
        slot.Picture.ContinueWith(t =>
        {
            if (!ReferenceEquals(t.Result, Blank)) t.Result.Dispose();
        }, TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    // ------------------------------------------------------------------ a frame

    public void Update(TimeSpan position, bool playing, ImageSource? cover)
    {
        _engine.SetState(Progress, timeline: true, playing);
        _engine.Tick();
        if (_time is not { Lines.Count: > 0 } time || ActualWidth < 8 || ActualHeight < 4) return;
        _assets.Check();
        if (_assets.Version != _assetsVersion)
        {
            _assetsVersion = _assets.Version;
            Forget(_ => true);
        }
        _p = Math.Max(0, position.TotalSeconds);
        _line = time.At(_p);
        _music = _engine.StyleTime;
        _wall = Clock?.Invoke() ?? _clock.Elapsed.TotalSeconds;
        double dt = double.IsNaN(_lastWall) ? 0 : Math.Clamp(_wall - _lastWall, 0, 0.25);
        _lastWall = _wall;
        _paused = Math.Clamp(_paused + (playing ? -dt : dt) / 0.4, 0, 1);

        (_w, _h, _sunk) = (ActualWidth / Zoom, ActualHeight / Zoom, BarPart / Zoom);
        var dpi = VisualTreeHelper.GetDpi(this);
        _s = Math.Clamp(dpi.DpiScaleX * Detail * Zoom, 0.25, 6);
        int width = Math.Max(1, (int)Math.Round(_w * _s)), height = Math.Max(1, (int)Math.Round(_h * _s));
        bool shader = Skin.Bytecode != null && SkinGpu.Shared != null;
        Fit(width, height, shader);
        if (shader || Skin.Mover != null)
        {
            SkinView.FillAudio(_engine, _audio);
            _inputs = InputsNow(playing);
        }

        foreach (var list in _ops) list.Clear();
        _wandered.Clear();
        for (int i = 0; i < _spec.Elements.Count; i++)
        {
            var element = _spec.Elements[i];
            // With no shader to hand a text to, it is drawn like the others.
            var into = _ops[(int)(element.Place == LyricPlace.Shader && !shader ? LyricPlace.Front : element.Place)];
            if (element is LyricTextSpec text) Text(i, text, into);
            else if (element is LyricLayerSpec layer) Layer(layer, into);
        }
        if (shader) Shade();
        else Paint();
        PrepareAhead();
    }

    void Fit(int width, int height, bool shader)
    {
        if (width == _pixelWidth && height == _pixelHeight && shader == (_target != null) && (shader || _bitmap != null)) return;
        Release();
        // Letters are drawn for a scale; another one needs them again.
        Forget(_ => true);
        (_pixelWidth, _pixelHeight) = (width, height);
        if (shader)
        {
            _canvas = new LyricCanvas(width, height);
            _target = new SkinTarget { Waits = Waits };
            _target.BitmapChanged += InvalidateVisual;
        }
        else
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _surface = new LyricSurface(width, height, _bitmap.BackBuffer, _bitmap.BackBufferStride);
        }
        InvalidateVisual();
    }

    void Release()
    {
        _surface?.Dispose();
        _canvas?.Dispose();
        _target?.Dispose();
        (_surface, _bitmap, _canvas, _target) = (null, null, null, null);
        (_pixelWidth, _pixelHeight) = (0, 0);
        _glyphsFor = (-2, default, 0, 0);
    }

    /// <summary>Everything into the one bitmap, back to front: only where it changed.</summary>
    void Paint()
    {
        var all = _ops[(int)LyricPlace.Back];
        all.AddRange(_ops[(int)LyricPlace.Front]);
        var dirty = _surface!.Changed(all);
        if (dirty.IsEmpty)
        {
            _surface.Draw(all, dirty);
            return;
        }
        _bitmap!.Lock();
        _surface.Draw(all, dirty);
        _bitmap.AddDirtyRect(new Int32Rect(dirty.Left, dirty.Top, dirty.Width, dirty.Height));
        _bitmap.Unlock();
    }

    /// <summary>The texts and layers to the card as pictures, and the shader's frame (which comes back a frame later).</summary>
    void Shade()
    {
        var canvas = _canvas!;
        for (int i = 0; i < 3; i++) canvas.Draw((LyricPlace)i, _ops[i]);
        if (_spec.ReadsGlyphs && _line >= 0) MapLetters(canvas);
        if (_letters != null) canvas.SetLetters(_letters);
        SkinGpu.Shared!.Draw(_target!, Skin.Bytecode!, _inputs, _audio, _pixelWidth, _pixelHeight, Skin.Features, canvas);
    }

    /// <summary>What the style's shader and its letter() are told this frame.</summary>
    SkinInputs InputsNow(bool playing)
    {
        double dt = double.IsNaN(_lastMusic) ? 1.0 / 60 : _music - _lastMusic;
        if (dt is < 0 or > 0.25) dt = 1.0 / 60;
        _lastMusic = _music;
        var (a, b, c) = _engine.ColorsNow();
        var (lineBox, wordBox, line, word) = Where();
        var inputs = new SkinInputs
        {
            Time = (float)(_music % 4096),
            Progress = (float)_engine.ProgressNow,
            Level = _engine.LevelNow,
            Beat = _engine.BeatNow,
            Playing = playing ? 1 : 0,
            Size = new System.Numerics.Vector2((float)_w, (float)_h),
            ColorA = SkinInputs.From(a),
            ColorB = SkinInputs.From(b),
            ColorC = SkinInputs.From(c),
            // rise(uv) is the way up from the taskbar's edge.
            BottomEdge = _above ? 1 : 0,
            Bar = new System.Numerics.Vector4(0, 1, 0, 0),
            Span = new System.Numerics.Vector2(0, 1),
            Engine = new System.Numerics.Vector4((float)dt, 1, SkinGpu.CoverAspect, SkinGpu.HasCover ? 1 : 0),
            Clock = SkinView.LocalClock(),
            LineBox = lineBox,
            WordBox = wordBox,
            Line = line,
            Word = word,
        };
        if (_sunk > 0)
        {
            // The taskbar's whole thickness, at the stage's far end from the screen's middle.
            float edge = (float)(_above ? 1 - _sunk / _h : _sunk / _h);
            inputs.BarBox = new System.Numerics.Vector4((float)Math.Clamp(_barLeft / ActualWidth, 0, 1), _above ? edge : 0,
                (float)Math.Clamp(_barRight / ActualWidth, 0, 1), _above ? 1 : edge);
        }
        if (_spec.ReadsTexts) Texts(ref inputs);
        return inputs;
    }

    // Where every text's letters are, when the style's code asks (LyricCanvas.Letters).
    float[]? _letters;

    /// <summary>One text's letters for letterBox(i, n): each box as tall as its row, in the stage's uv; how many there are at the row's end.</summary>
    void Letters(int text, LyricTextSpec spec, LyricLayout layout, int seed)
    {
        var (ax, ay, _) = Anchor(spec, seed);
        int row = text * LyricCanvas.LettersAcross * 4, n = Math.Min(LetterMover.Most, layout.Letters.Count);
        for (int i = 0; i < n; i++)
        {
            var letter = layout.Letters[i];
            double baseline = ay + layout.Rows[letter.Row].Baseline;
            int o = row + i * 4;
            _letters![o] = (float)((ax + letter.X) / _w);
            _letters[o + 1] = (float)((baseline - layout.CapHeight * 1.25) / _h);
            _letters[o + 2] = (float)((ax + letter.X + letter.Width) / _w);
            _letters[o + 3] = (float)((baseline + layout.Size * 0.22) / _h);
        }
        _letters![row + LetterMover.Most * 4] = n;
    }

    /// <summary>Where each of the style's texts is now, and how long it has been there (textBox(i) and the like).</summary>
    unsafe void Texts(ref SkinInputs inputs)
    {
        var lines = _time!.Lines;
        int n = 0;
        if (_spec.ReadsLetters)
        {
            _letters ??= new float[LyricCanvas.LettersAcross * SkinInputs.TextsMost * 4];
            Array.Clear(_letters);
        }
        for (int i = 0; i < _spec.Elements.Count && n < SkinInputs.TextsMost; i++)
        {
            if (_spec.Elements[i] is not LyricTextSpec spec) continue;
            int o = n++ * 8;
            (inputs.Texts[o + 4], inputs.Texts[o + 5], inputs.Texts[o + 7]) = (-1, -1000, -1000);
            if (spec.Show != LyricShow.Always && Shown(spec.Show) <= 0.004) continue;
            Key key;
            int seed, line = -1;
            double on, off, since;
            if (spec.What is LyricWhat.Line or LyricWhat.Sub)
            {
                line = _line + spec.Step;
                if (line < 0 || line >= lines.Count) continue;
                (key, seed) = (new Key(i, line, -1), line);
                (on, off) = (_line >= 0 ? lines[_line].On : 0, OffOf(spec, _line));
                since = _p - lines[line].Start;
                if (_p > off + spec.Stay) continue;
            }
            else if (spec.What == LyricWhat.Word)
            {
                if (_line < 0) continue;
                int group = WordAt(_line) / spec.Count, last = Math.Min(lines[_line].Words.Count, (group + 1) * spec.Count) - 1;
                (key, seed, line) = (new Key(i, _line, group), _line * 31 + group, _line);
                (on, off) = (lines[_line].Words[group * spec.Count].From, last + 1 < lines[_line].Words.Count ? lines[_line].Words[last + 1].From : lines[_line].Off);
                since = _p - on;
                if (_p > off) continue;
            }
            else
            {
                (key, seed) = (new Key(i, 0, -1), i);
                (on, off) = Spans(spec.Show).FirstOrDefault(span => _p >= span.On && _p <= span.Off, (double.NaN, 0));
                if (double.IsNaN(on)) continue;
                since = _p - on;
            }
            if (PictureOf(key) is { Image: not null } picture)
            {
                var box = BoxOf(spec, picture.Layout, seed);
                (inputs.Texts[o], inputs.Texts[o + 1], inputs.Texts[o + 2], inputs.Texts[o + 3]) =
                    ((float)(box.Left / _w), (float)(box.Top / _h), (float)(box.Right / _w), (float)(box.Bottom / _h));
                if (_letters != null) Letters(n - 1, spec, picture.Layout, seed);
            }
            (inputs.Texts[o + 4], inputs.Texts[o + 5], inputs.Texts[o + 6], inputs.Texts[o + 7]) =
                (line, (float)(_p - on), (float)Math.Clamp(off - _p, 0, 1000), (float)since);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Frame is { } bitmap) dc.DrawImage(bitmap, new Rect(0, 0, ActualWidth, ActualHeight));
    }

    /// <summary>The frame as it is on screen now, see-through round what is drawn.</summary>
    public WriteableBitmap? Frame => _target?.Bitmap ?? _bitmap;

    /// <summary>The box round everything drawn in the frame now (DIPs of the view), empty when nothing is.</summary>
    public unsafe Rect Ink()
    {
        if (Frame is not { } bitmap) return Rect.Empty;
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        var pixels = (byte*)bitmap.BackBuffer;
        for (int y = 0; y < bitmap.PixelHeight; y++)
            for (int x = 0; x < bitmap.PixelWidth; x++)
            {
                if (pixels[y * bitmap.BackBufferStride + x * 4 + 3] < 24) continue;
                (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
            }
        if (right < 0) return Rect.Empty;
        double k = ActualWidth / bitmap.PixelWidth;
        return new Rect(left * k, top * k, (right - left + 1) * k, (bottom - top + 1) * k);
    }

    public bool Covers(Point p)
    {
        if ((_target?.Bitmap ?? _bitmap) is not { } bitmap || p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight) return false;
        double pixels = bitmap.PixelWidth / Math.Max(1, ActualWidth);
        // Between two letters is on the line too: a few points round the pointer are looked at.
        int stride = bitmap.BackBufferStride;
        for (int dy = -8; dy <= 8; dy += 4)
            for (int dx = -12; dx <= 12; dx += 4)
            {
                int x = (int)((p.X + dx) * pixels), y = (int)((p.Y + dy) * pixels);
                if (x < 0 || y < 0 || x >= bitmap.PixelWidth || y >= bitmap.PixelHeight) continue;
                if (System.Runtime.InteropServices.Marshal.ReadByte(bitmap.BackBuffer, y * stride + x * 4 + 3) > 60) return true;
            }
        return false;
    }

    // ------------------------------------------------------------------ the texts

    // The times of words that aren't sung (a title, fixed words): never reached.
    const double Never = 1e7;

    LyricPicture? PictureOf(Key key)
    {
        if (!_pictures.TryGetValue(key, out var slot))
        {
            if (Make(key) is not { } made) return null;
            _pictures[key] = slot = new Slot { Picture = made };
        }
        slot.Used = Environment.TickCount64;
        if (!Waits && !slot.Picture.IsCompleted) return null;
        try
        {
            return slot.Picture.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Error($"Lyric style '{Skin.File}': a line could not be drawn", ex);
            _pictures[key] = new Slot { Picture = Task.FromResult(Blank), Used = slot.Used };
            return Blank;
        }
    }

    static readonly LyricPicture Blank = new()
    {
        Layout = new LyricLayout { Letters = [], Words = [], Rows = [], Size = 1, CapHeight = 1 },
        Units = [], Image = null, UnderChanges = false, Covers = true,
    };

    /// <summary>Lays the words out and draws them, on a pool thread; null when there are none.</summary>
    Task<LyricPicture>? Make(Key key)
    {
        var spec = (LyricTextSpec)_spec.Elements[key.Element];
        if (WordsOf(spec, key) is not { Count: > 0 } words) return null;
        double across = Across(spec).Width, most = spec.Width <= 1 ? spec.Width * across : spec.Width;
        // Never past the stage's own ends, whichever side it hangs from.
        double room = across * (spec.Align < 0 ? 1 - spec.X : spec.Align > 0 ? spec.X : 2 * Math.Min(spec.X, 1 - spec.X));
        // A text its letter() moves may be written wider than the stage: how it gets on it is the style's affair.
        if (spec.Arc == 0 && room > 40 && !(spec.Moves && spec.Width > 1)) most = Math.Min(most, room - 8);
        var (font, folder, scale, palette) = (_font, _assets.Folder, _s, _palette);
        return Task.Run(() =>
        {
            var face = LyricFonts.Resolve(spec.Font, spec.Weight, spec.Italic, font, folder);
            var layout = LyricLayout.Of(spec, words, face, most, spec.Grain == LyricBy.Char);
            return LyricPicture.Of(layout, spec, scale, palette);
        });
    }

    IReadOnlyList<SungWord>? WordsOf(LyricTextSpec spec, Key key)
    {
        IReadOnlyList<SungWord> Fixed(string text) => text.Trim().Length == 0 ? []
            : System.Text.RegularExpressions.Regex.Split(text.Trim(), @"(?<=\s)").Select(w => new SungWord(w, Never, Never + 1)).ToList();
        switch (spec.What)
        {
            case LyricWhat.Title: return Fixed(_title);
            case LyricWhat.Artist: return Fixed(_artist);
            case LyricWhat.Literal: return Fixed(spec.Literal);
        }
        var line = _time!.Lines[key.Line];
        return spec.What switch
        {
            LyricWhat.Sub => line.Sub,
            LyricWhat.Word => line.Words.Skip(key.Group * spec.Count).Take(spec.Count).ToList(),
            _ => line.Words,
        };
    }

    void Text(int element, LyricTextSpec spec, List<LyricOp> into)
    {
        var lines = _time!.Lines;
        double shown = spec.Show == LyricShow.Always ? 1 : Shown(spec.Show);
        switch (spec.What)
        {
            case LyricWhat.Line or LyricWhat.Sub:
                // The line before is still on its way out as this one comes in.
                int first = _line - 1;
                while (spec.Stay > 0 && first > 0 && first > _line - 8 && lines[first - 1].Off + spec.Stay + spec.Out.Seconds * 2 + 0.6 > _p) first--;
                for (int at = Math.Max(-1, first); at <= _line; at++)
                {
                    int i = at + spec.Step;
                    if (i < 0 || i >= lines.Count || (spec.Step == 0 && at < 0)) continue;
                    double on = at >= 0 ? lines[at].On : double.NegativeInfinity;
                    double off = OffOf(spec, at);
                    Place(new Key(element, i, -1), spec, on, off, i, shown, into);
                }
                // Lines to come, their letters already waiting where they will come from.
                for (int at = _line + 1; spec.Hang > 0 && spec.Step == 0 && at < Math.Min(lines.Count, _line + 4) && _p >= lines[at].On - spec.Hang; at++)
                    Place(new Key(element, at, -1), spec, lines[at].On, lines[at].Off, at, shown, into);
                break;
            case LyricWhat.Word:
                for (int at = Math.Max(0, _line - 1); at <= _line; at++)
                {
                    var words = lines[at].Words;
                    int groups = (words.Count + spec.Count - 1) / spec.Count;
                    for (int g = 0; g < groups; g++)
                    {
                        double on = g == 0 ? lines[at].On : words[g * spec.Count].From - 0.05;
                        double off = g + 1 < groups ? words[(g + 1) * spec.Count].From - 0.05 : lines[at].Off;
                        if (_p < on || _p > off + 1.5) continue;
                        Place(new Key(element, at, g), spec, on, off, at * 31 + g, shown, into);
                    }
                }
                break;
            default:
                if (spec.Show == LyricShow.Paused)
                {
                    Place(new Key(element, 0, -1), spec, double.NegativeInfinity, double.PositiveInfinity, element, shown, into);
                    break;
                }
                foreach (var (on, off) in Spans(spec.Show))
                    if (_p >= on && _p <= off + 4) Place(new Key(element, 0, -1), spec, on, off, element, 1, into);
                break;
        }
    }

    /// <summary>When a text goes off while the line <paramref name="at"/> is on: that line's with it, those next to it (and one that stays) when the next line comes.</summary>
    double OffOf(LyricTextSpec spec, int at)
    {
        var lines = _time!.Lines;
        if (spec.Step == 0 && !spec.StaysOn && at >= 0) return lines[at].Off;
        return at + 1 < lines.Count ? lines[at + 1].On : double.PositiveInfinity;
    }

    /// <summary>When something that isn't a line of the lyrics is on: the spans of the song, the one now and the one before.</summary>
    IEnumerable<(double On, double Off)> Spans(LyricShow show)
    {
        var singing = _time!.Singing;
        switch (show)
        {
            case LyricShow.Start:
                yield return (0, singing[0].From);
                break;
            case LyricShow.Singing:
                foreach (var span in singing) yield return span;
                break;
            case LyricShow.Break:
                for (int i = 0; i < singing.Count; i++)
                    yield return (singing[i].To, i + 1 < singing.Count ? singing[i + 1].From : double.PositiveInfinity);
                break;
            default:
                yield return (0, double.PositiveInfinity);
                break;
        }
    }

    /// <summary>How much of something shown only then is there, 0 to 1 (a third of a second to come and go).</summary>
    double Shown(LyricShow show)
    {
        if (show == LyricShow.Always) return 1;
        if (show == LyricShow.Paused) return Smooth(_paused);
        double best = 0;
        foreach (var (on, off) in Spans(show))
        {
            double k = (show == LyricShow.Start ? 1 : Math.Clamp((_p - on) / 0.35, 0, 1)) * Math.Clamp((off + 0.35 - _p) / 0.35, 0, 1);
            if (_p >= on) best = Math.Max(best, k);
        }
        return Smooth(best);
    }

    static double Smooth(double k)
    {
        k = Math.Clamp(k, 0, 1);
        return k * k * (3 - 2 * k);
    }

    /// <summary>A number from 0 to 1 that is always the same for the same place: what "random" means here, so a seek shows it again.</summary>
    static double Chance(int seed, int salt)
    {
        uint h = (uint)(seed * 374761393 + salt * 668265263 + 1274126177);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / (double)0x1000000;
    }

    /// <summary>A height on the stage, in DIPs from its top: <paramref name="y"/> from the taskbar's edge (below 0: on the taskbar), or none for the middle above it.</summary>
    double Down(double y)
    {
        if (y == LyricSkinSpec.BarMiddle || (double.IsNaN(y) && OnlyOnBar)) y = _sunk > 0 ? -_sunk / 2 : 12;
        if (double.IsNaN(y)) y = (_h - _sunk) / 2;
        return _above ? _h - _sunk - y : _sunk + y;
    }

    /// <summary>Where a text hangs, in DIPs from the stage's top left corner, with its line's own shift.</summary>
    (double X, double Y, double Turn) Anchor(LyricTextSpec spec, int seed)
    {
        double y = Down(spec.Y);
        var (from, wide) = Across(spec);
        double x = from + spec.X * wide, turn = spec.Rotate;
        if (spec.Random is not { X: 0, Y: 0, Turn: 0 })
        {
            x += (Chance(seed, 1) * 2 - 1) * spec.Random.X;
            y += (Chance(seed, 2) * 2 - 1) * spec.Random.Y;
            turn += (Chance(seed, 3) * 2 - 1) * spec.Random.Turn;
        }
        return (x, y, turn);
    }

    /// <summary>One text's pieces for this frame: on from <paramref name="on"/> to <paramref name="off"/> and a moment after, while it goes out.</summary>
    void Place(Key key, LyricTextSpec spec, double on, double off, int seed, double shown, List<LyricOp> into)
    {
        double lead = spec.What == LyricWhat.Line ? Math.Max(0, spec.Hang) : 0;
        if (_p < on - lead || shown <= 0.004) return;
        double ends = off;
        if (spec.What is LyricWhat.Line or LyricWhat.Sub) off += spec.Stay;
        double span = off - on;
        bool isSung = spec.What is LyricWhat.Line or LyricWhat.Word or LyricWhat.Sub;
        var move = spec.In;
        double inSeconds = double.IsInfinity(on) ? 0 : Math.Min(move.Seconds, span * 0.5), outSeconds = Math.Min(spec.Out.Seconds, span);
        if (spec.Out.Kind == LyricMotion.None) outSeconds = 0;
        if (_p > off + outSeconds * 2 + 0.6 || (_p > off && outSeconds <= 0)) return;
        if (PictureOf(key) is not { Image: not null } picture) return;

        var layout = picture.Layout;
        var (ax, ay, turn) = Anchor(spec, seed);
        float s = (float)_s;
        var stage = SKMatrix.CreateTranslation(MathF.Round((float)ax * s), MathF.Round((float)ay * s));
        if (turn != 0) stage = stage.PreConcat(SKMatrix.CreateRotationDegrees((float)turn));
        double middle = (layout.Left + layout.Right) / 2;
        if (spec.Beat != 0 && _engine.BeatNow > 0.004)
        {
            float grow = 1 + (float)(spec.Beat * Math.Clamp(_engine.BeatNow, 0, 1));
            stage = stage.PreConcat(SKMatrix.CreateScale(grow, grow, (float)middle * s, 0));
        }
        var blend = SkinLayerCanvas.BlendOf(spec.Blend);
        double size = layout.Size;
        int words = Math.Max(1, picture.WordCount), letters = Math.Max(1, picture.LetterCount);
        _under.Clear();
        _fill.Clear();

        // Along an arc: each letter where its place on the line falls on the circle, turned with it.
        SKMatrix Rest(LyricPicture.Unit unit)
        {
            if (spec.Arc == 0) return stage;
            double angle = (unit.Middle - middle) / spec.Arc;
            double x = middle + spec.Arc * Math.Sin(angle), y = spec.Arc * (1 - Math.Cos(angle));
            return stage.PreConcat(SKMatrix.CreateTranslation((float)(x * s), (float)(y * s))).PreConcat(SKMatrix.CreateRotation((float)angle))
                .PreConcat(SKMatrix.CreateTranslation((float)(-unit.Middle * s), 0));
        }

        IReadOnlyList<LyricPicture.Unit> units = picture.Units;
        float[]? said = null;
        bool deep = false;
        if (spec.Moves && Skin.Mover is { } mover && !LetterMover.Refused(mover))
        {
            // Not answered yet, the first time: it shows when it is, rather than jump there from its place.
            said = Ask(mover, key, picture, Rest, on, ends, seed, isSung);
            if (said == null) return;
            float Depth(LyricPicture.Unit unit) => unit.Letter < LetterMover.Most ? said[(LetterMover.Most + unit.Letter) * 4 + 1] : 0;
            deep = units.Any(u => Depth(u) != 0);
            if (deep) units = [.. units.OrderBy(Depth)];
        }
        var front = into;

        int row = -1;
        double edge = 0;
        foreach (var unit in units)
        {
            var (word, letter) = (unit.Word, unit.Letter);
            var m = Rest(unit);
            double alpha = spec.Opacity * shown;
            uint tint = 0xFFFFFFFF;

            // Where the style's own letter() says it is.
            if (said != null && letter < LetterMover.Most)
            {
                var home = m.MapPoint((float)(unit.Middle * s), (float)((layout.Rows[unit.Row].Baseline - layout.CapHeight / 2) * s));
                float Said(int part, int i, float otherwise) => said[(part * LetterMover.Most + letter) * 4 + i] is var v && float.IsFinite(v) ? v : otherwise;
                float R(int i) => Math.Clamp(Said(2, i, 1), 0, 1) * 255;
                alpha *= Math.Clamp(Said(2, 3, 1), 0, 1);
                tint = 0xFF000000 | (uint)MathF.Round(R(0)) << 16 | (uint)MathF.Round(R(1)) << 8 | (uint)MathF.Round(R(2));
                m = SKMatrix.CreateTranslation(Math.Clamp(Said(0, 0, home.X / s), -4000, 8000) * s, Math.Clamp(Said(0, 1, home.Y / s), -4000, 4000) * s)
                    .PreConcat(SKMatrix.CreateRotationDegrees(Said(1, 0, 0) % 360))
                    .PreConcat(SKMatrix.CreateScale(Math.Clamp(Said(0, 2, 1), -20, 20), Math.Clamp(Said(0, 3, 1), -20, 20)))
                    .PreConcat(SKMatrix.CreateTranslation(-home.X, -home.Y)).PreConcat(m);
                if (deep)
                {
                    // One letter whole after another, the near ones over the far ones; those behind go under what is on the stage.
                    front.AddRange(_under);
                    front.AddRange(_fill);
                    _under.Clear();
                    _fill.Clear();
                    front = Said(1, 1, 0) < 0 && into == _ops[(int)LyricPlace.Front] ? _ops[(int)LyricPlace.Back] : into;
                }
            }

            // Coming in and going out, the whole text, word by word or letter by letter.
            if (inSeconds > 0 && move.Kind != LyricMotion.None)
            {
                bool travels = move.Kind == LyricMotion.Fall || spec.From != null, hangs = travels && spec.Hang >= 0;
                double wait = Delay(move, inSeconds, word, words, letter, letters), since = _p - on - wait;
                if (move.AsSung && isSung)
                {
                    double sung = move.By == LyricBy.Char ? unit.From : WordFrom(layout, word);
                    // A short way in starts as the word is sung; one with some way to go is there by then.
                    since = _p - sung + (travels ? inSeconds : 0.04);
                    if (!hangs) since = Math.Min(_p - on, since);
                }
                double k = move.Kind == LyricMotion.Type ? (since >= 0 ? 1 : 0) : Math.Clamp(since / inSeconds, 0, 1);
                if (k < 1)
                {
                    var pivot = Pivot(move.By, unit, layout, middle);
                    if (!hangs && move.Kind != LyricMotion.Fall) alpha *= Move(ref m, move.Kind, k, true, size, pivot, seed * 97 + letter, s);
                    if (travels) Travel(ref m, move.Kind, spec.From, k, true, size, pivot, IndexOf(move.By, unit), CountOf(move.By, words, letters), seed, s);
                    if (hangs) alpha *= Smooth((_p - (on - lead) - wait) / 0.4);
                    else if (move.Kind == LyricMotion.Fall) alpha *= Math.Min(1, k * 4);
                }
            }
            if (outSeconds > 0 && _p > off)
            {
                double since = _p - off - Delay(spec.Out, outSeconds, word, words, letter, letters);
                double k = spec.Out.Kind == LyricMotion.Type ? (since >= 0 ? 1 : 0) : Math.Clamp(since / outSeconds, 0, 1);
                if (k > 0)
                {
                    var pivot = Pivot(spec.Out.By, unit, layout, middle);
                    if (spec.Out.Kind != LyricMotion.Fall) alpha *= Move(ref m, spec.Out.Kind, k, false, size, pivot, seed * 89 + letter, s);
                    else alpha *= 1 - Smooth((k - 0.45) / 0.5);
                    if (spec.Out.Kind == LyricMotion.Fall || spec.To != null) Travel(ref m, spec.Out.Kind, spec.To, k, false, size, pivot, IndexOf(spec.Out.By, unit), CountOf(spec.Out.By, words, letters), seed + 7, s);
                }
            }
            if (alpha <= 0.004) continue;

            // The word (or letter) being sung hops and swells.
            if (isSung && (spec.Jump != 0 || spec.Pop != 0))
            {
                var (from, to) = spec.By == LyricBy.Char ? (unit.From, unit.To) : (WordFrom(layout, word), layout.Words[word].To);
                double length = Math.Max(0.12, to - from);
                if (_p > from - 0.05 && _p < to + 0.4)
                {
                    if (spec.Jump != 0)
                    {
                        double k = Math.Clamp((_p - from) / Math.Clamp(length, 0.2, 0.5), 0, 1);
                        m = m.PreConcat(SKMatrix.CreateTranslation(0, (float)(-spec.Jump * Math.Sin(Math.PI * k) * s)));
                    }
                    if (spec.Pop != 0)
                    {
                        double k = Smooth((_p - from + 0.04) / 0.12) * (1 - Smooth((_p - to) / 0.2));
                        float grow = (float)(1 + spec.Pop * k);
                        var pivot = Pivot(spec.By, unit, layout, middle);
                        if (k > 0) m = m.PreConcat(SKMatrix.CreateScale(grow, grow, pivot.X * s, pivot.Y * s));
                    }
                }
            }
            if (spec.Wave != 0)
                m = m.PreConcat(SKMatrix.CreateTranslation(0, (float)(spec.Wave * s * Math.Sin(2 * Math.PI * (_music / spec.WavePeriod - unit.Middle / (size * 7))))));
            if (spec.Shake != 0)
            {
                int beat = (int)Math.Floor(_music * 22);
                m = m.PreConcat(SKMatrix.CreateTranslation((float)((Chance(letter + 1, beat) * 2 - 1) * spec.Shake * s), (float)((Chance(letter + 501, beat) * 2 - 1) * spec.Shake * s)));
            }

            if (unit.Row != row)
            {
                row = unit.Row;
                edge = SungEdge(layout, row);
            }
            int under = _under.Count, fill = _fill.Count;
            Light(picture, unit, spec, m, (float)alpha, blend, edge);
            if (tint != 0xFFFFFFFF)
            {
                for (int i = under; i < _under.Count; i++) _under[i] = _under[i] with { Tint = tint };
                for (int i = fill; i < _fill.Count; i++) _fill[i] = _fill[i] with { Tint = tint };
            }
            if (spec.Wanders && _spec.ReadsGlyphs && _line >= 0 && key.Element == MappedText()) Wander(unit, layout, m, letters);
        }
        front.AddRange(_under);
        front.AddRange(_fill);
    }

    /// <summary>A piece's letters where they are this frame, for glyph(uv); times are from the start of the line being sung, as its clock is.</summary>
    void Wander(LyricPicture.Unit unit, LyricLayout layout, in SKMatrix m, int letters)
    {
        double start = _time!.Lines[_line].Start;
        for (int i = 0; i < unit.Letters.Count; i++)
        {
            var letter = unit.Letters[i];
            double baseline = layout.Rows[letter.Row].Baseline;
            var box = m.MapRect(new SKRect((float)(letter.X * _s) - 1, (float)((baseline - layout.CapHeight * 1.5) * _s),
                (float)((letter.X + letter.Width) * _s) + 1, (float)((baseline + layout.Size * 0.32) * _s)));
            int index = unit.Letter + i;
            _wandered.Add((SKRectI.Ceiling(box), (float)index / letters, (index + 1f) / letters, (float)Chance(_line * 53 + index, 7),
                (float)Math.Max(-1000, letter.From - start), (float)Math.Max(-999, letter.To - start)));
        }
    }

    // ------------------------------------------------------------------ the style's own letter()

    sealed class Moving
    {
        public LetterMover.Job? Job, Spare;
        public double At = double.NaN;
        public long Used;
    }

    readonly Dictionary<Key, Moving> _moving = [];
    readonly List<(SKRectI Box, float From, float To, float Number, float Start, float End)> _wandered = [];
    SkinInputs _inputs;

    /// <summary>
    /// Asks the style where each letter of a text is this frame (<see cref="LetterMover"/>). Its answer, or the last one while
    /// it is late; null before the first.
    /// </summary>
    float[]? Ask(byte[] mover, Key key, LyricPicture picture, Func<LyricPicture.Unit, SKMatrix> rest, double on, double ends, int seed, bool isSung)
    {
        if (!_moving.TryGetValue(key, out var moving)) _moving[key] = moving = new Moving();
        moving.Used = Environment.TickCount64;
        if (moving.Spare is { Done: false } late)
        {
            // The one before still hasn't come back: nothing more is asked until it does.
            if (LetterMover.Late(late)) moving.Spare = null;
            return moving.Job is { Good: true } ? moving.Job.Out : null;
        }
        // The spare one came back after its frame had gone: it is the latest there is.
        if (moving.Spare is { Good: true } back && back.Posted > (moving.Job?.Posted ?? 0)) (moving.Job, moving.Spare) = (moving.Spare, moving.Job);
        var last = moving.Job is { Good: true } ? moving.Job.Out : null;
        bool jumped = double.IsNaN(moving.At) || _p < moving.At - 0.05 || _p > moving.At + 1;
        moving.At = _p;

        var job = moving.Spare ?? new LetterMover.Job();
        (job.Code, job.Inputs) = (mover, _inputs);
        if (_letters != null) _letters.CopyTo(job.Letters ??= new float[_letters.Length], 0);
        Array.Copy(_audio, job.Audio, _audio.Length);
        Array.Clear(job.In);
        var layout = picture.Layout;
        int count = Math.Min(LetterMover.Most, picture.Units.Count), text = _spec.Elements.Take(key.Element).Count(e => e is LyricTextSpec);
        void Tell(int row, int letter, double x, double y, double z, double w)
        {
            int o = (row * LetterMover.Most + letter) * 4;
            (job.In[o], job.In[o + 1], job.In[o + 2], job.In[o + 3]) = ((float)x, (float)y, (float)z, (float)w);
        }
        foreach (var unit in picture.Units)
        {
            int i = unit.Letter;
            if (i >= LetterMover.Most) continue;
            var home = rest(unit).MapPoint((float)(unit.Middle * _s), (float)((layout.Rows[unit.Row].Baseline - layout.CapHeight / 2) * _s));
            double from = isSung ? unit.From : on, to = isSung ? unit.To : on;
            Tell(0, i, home.X / _s, home.Y / _s, unit.Right - unit.Left, layout.CapHeight);
            Tell(1, i, i, count, unit.Word, Math.Max(1, picture.WordCount));
            Tell(2, i, key.Line, text, Chance(seed * 53 + i, 41), Math.Max(-1000, _p - from));
            Tell(3, i, Math.Max(-1000, _p - on), Math.Min(1000, ends - _p), isSung ? Math.Clamp((_p - from) / Math.Max(0.02, to - from), 0, 1) : 1, to - from);
            // What it wrote down for itself last frame; nothing at first, or when the song was moved.
            int memory = (3 * LetterMover.Most + i) * 4;
            if (last != null && !jumped) Tell(4, i, last[memory], last[memory + 1], last[memory + 2], last[memory + 3]);
        }
        LetterMover.Post(job, Waits ? 3000 : 12);
        if (job.Good)
        {
            (moving.Job, moving.Spare) = (job, moving.Job);
            return job.Out;
        }
        moving.Spare = job;
        return last;
    }

    static double WordFrom(LyricLayout layout, int word) => layout.Words[word].From;

    /// <summary>How long after the first piece this one starts to move.</summary>
    static double Delay(LyricMove move, double seconds, int word, int words, int letter, int letters) => move.Kind switch
    {
        LyricMotion.Type => letter * seconds / letters,
        _ => move.By switch
        {
            LyricBy.Word => word * Math.Min(0.09, 0.5 / words),
            LyricBy.Char => letter * Math.Min(0.05, 0.5 / letters),
            _ => 0,
        },
    };

    /// <summary>What a piece turns and grows about: the middle of the text, of its word, or its own.</summary>
    static SKPoint Pivot(LyricBy by, LyricPicture.Unit unit, LyricLayout layout, double middle)
    {
        double y = layout.Rows[unit.Row].Baseline - layout.CapHeight / 2;
        if (by == LyricBy.All) return new SKPoint((float)middle, (float)((layout.Top + layout.Bottom) / 2));
        if (by == LyricBy.Char) return new SKPoint((float)unit.Middle, (float)y);
        double left = double.MaxValue, right = double.MinValue;
        foreach (var letter in layout.Letters)
            if (letter.Word == unit.Word) (left, right) = (Math.Min(left, letter.X), Math.Max(right, letter.X + letter.Width));
        return new SKPoint((float)((left + right) / 2), (float)y);
    }

    static int IndexOf(LyricBy by, LyricPicture.Unit unit) => by switch { LyricBy.Char => unit.Letter, LyricBy.Word => unit.Word, _ => 0 };

    static int CountOf(LyricBy by, int words, int letters) => by switch { LyricBy.Char => letters, LyricBy.Word => words, _ => 1 };

    /// <summary>A step through <paramref name="count"/> places that visits every one before any twice, and never the next one along.</summary>
    static int Stride(int count)
    {
        static int Common(int a, int b) => b == 0 ? a : Common(b, a % b);
        int step = Math.Max(1, (int)Math.Round(count * 0.618));
        while (Common(step, count) != 1) step++;
        return step;
    }

    /// <summary>
    /// A piece on its way (<paramref name="k"/> 0 to 1) from somewhere on the stage to its place, or off to somewhere: each
    /// has a spot of its own there, spread evenly so they don't pile up. Falling, it swings from side to side and tilts
    /// like a leaf (still waiting, it stirs a little); with no place said it falls from above the line, or out below the
    /// stage, which is behind the taskbar.
    /// </summary>
    void Travel(ref SKMatrix m, LyricMotion kind, LyricFar? far, double k, bool entering, double size, SKPoint pivot, int index, int count, int seed, float s)
    {
        var home = m.MapPoint(pivot.X * s, pivot.Y * s);
        double homeX = home.X / s, homeY = home.Y / s, x, y;
        int own = seed * 131 + index;
        if (far != null)
        {
            // Across, as many places as there are pieces and one piece in each, in an order that looks like none; the lines
            // take turns being half a place aside, so one waiting and one leaving don't cover each other.
            double u = ((long)index * Stride(count) % count + (seed % 2 == 0 ? 0.28 : 0.72)) / count * 2 - 1;
            double v = Part(index * 0.5698402910 + Chance(seed, 32)) * 2 - 1;
            x = far.X * _w + u * far.Width;
            y = Down(far.Y) + v * far.Height * Math.Sqrt(Math.Max(0, 1 - u * u));
        }
        else
        {
            x = homeX + (Chance(own, 33) * 2 - 1) * size * 1.4;
            y = entering ? homeY - size * 2.6 : _h + size;
        }
        bool falls = kind == LyricMotion.Fall;
        // How much of the way is left to its place: all of it (1) at the far end.
        double left = entering ? (falls ? 1 - Smooth(k) : Math.Pow(1 - k, 3)) : falls ? Math.Pow(k, 1.7) : k * k;
        double dx = (x - homeX) * left, dy = (y - homeY) * left;
        if (falls)
        {
            double phase = Chance(own, 34) * Math.PI * 2, swing = Math.Sin(Math.PI * Math.Clamp(k, 0, 1)), turns = k * Math.PI * 3 + phase;
            double tilt = (Chance(own, 35) * 2 - 1) * 24 * left;
            dx += Math.Sin(turns) * size * 0.55 * swing;
            dy -= Math.Abs(Math.Cos(turns)) * size * 0.16 * swing;
            tilt += Math.Cos(turns) * 26 * swing;
            if (entering) tilt += Math.Sin(_music * 1.9 + phase) * 6 * left;
            m = m.PreConcat(SKMatrix.CreateRotationDegrees((float)tilt, pivot.X * s, pivot.Y * s));
        }
        if (far != null && far.Scale != 1)
        {
            float grow = (float)Math.Max(0.001, 1 + (far.Scale - 1) * left);
            m = m.PreConcat(SKMatrix.CreateScale(grow, grow, pivot.X * s, pivot.Y * s));
        }
        m = SKMatrix.CreateTranslation((float)(dx * s), (float)(dy * s)).PreConcat(m);
    }

    static double Part(double x) => x - Math.Floor(x);

    /// <summary>One step of coming in (<paramref name="k"/> 0 to 1) or going out: moves the piece and says how solid it is.</summary>
    static double Move(ref SKMatrix m, LyricMotion kind, double k, bool entering, double size, SKPoint pivot, int seed, float s)
    {
        // How far it still is from its place: 1 all the way off, 0 there.
        double away = entering ? Math.Pow(1 - k, 3) : k * k;
        double solid = entering ? Math.Min(1, k * 1.7) : 1 - k;
        double way = entering ? 1 : -1;
        void Shift(ref SKMatrix t, double x, double y) => t = t.PreConcat(SKMatrix.CreateTranslation((float)(x * s), (float)(y * s)));
        void Scale(ref SKMatrix t, double x, double y) => t = t.PreConcat(SKMatrix.CreateScale((float)Math.Max(0.001, x), (float)Math.Max(0.001, y), pivot.X * s, pivot.Y * s));
        void Turn(ref SKMatrix t, double degrees) => t = t.PreConcat(SKMatrix.CreateRotationDegrees((float)degrees, pivot.X * s, pivot.Y * s));
        switch (kind)
        {
            case LyricMotion.Rise: Shift(ref m, 0, way * away * size * 0.7); break;
            case LyricMotion.Drop: Shift(ref m, 0, -way * away * size * 0.7); break;
            case LyricMotion.Left: Shift(ref m, -away * size * 1.6, 0); break;
            case LyricMotion.Right: Shift(ref m, away * size * 1.6, 0); break;
            case LyricMotion.Pop:
                // In, a little past its size and back; out, a breath and gone.
                double back = entering ? 1 + 2.6 * Math.Pow(k - 1, 3) + 1.6 * Math.Pow(k - 1, 2) : 1 + 0.12 * Math.Sin(Math.Min(1, k * 2.4) * Math.PI) - away;
                Scale(ref m, back, back);
                solid = Math.Min(1, entering ? k * 3 : (1 - k) * 2);
                break;
            case LyricMotion.Grow: Scale(ref m, entering ? 1 - away * 0.5 : 1 + away * 0.5, entering ? 1 - away * 0.5 : 1 + away * 0.5); break;
            case LyricMotion.Shrink: Scale(ref m, entering ? 1 + away * 0.7 : 1 - away * 0.5, entering ? 1 + away * 0.7 : 1 - away * 0.5); break;
            case LyricMotion.Flip:
                Scale(ref m, 1, Math.Cos(Math.Min(1, away) * Math.PI / 2));
                solid = Math.Min(1, solid * 2);
                break;
            case LyricMotion.Spin:
                Turn(ref m, -way * away * 140);
                Scale(ref m, 1 - away * 0.6, 1 - away * 0.6);
                break;
            case LyricMotion.Scatter:
                double angle = Chance(seed, 11) * Math.PI * 2, far = (0.8 + Chance(seed, 12) * 1.6) * size * away;
                Shift(ref m, Math.Cos(angle) * far * 1.6, Math.Sin(angle) * far);
                Turn(ref m, (Chance(seed, 13) * 2 - 1) * 110 * away);
                break;
            case LyricMotion.Type: solid = entering ? (k >= 1 ? 1 : 0) : k >= 1 ? 0 : 1; break;
        }
        return solid;
    }

    /// <summary>How far along a row the singing is (DIPs from the anchor), letter by letter.</summary>
    double SungEdge(LyricLayout layout, int row)
    {
        bool backwards = layout.Rows[row].RightToLeft, any = false;
        double edge = backwards ? double.PositiveInfinity : double.NegativeInfinity;
        foreach (var letter in layout.Letters)
        {
            if (letter.Row != row || _p <= letter.From) continue;
            double k = Math.Clamp((_p - letter.From) / Math.Max(0.001, letter.To - letter.From), 0, 1);
            double at = backwards ? letter.X + letter.Width * (1 - k) : letter.X + letter.Width * k;
            edge = !any ? at : backwards ? Math.Min(edge, at) : Math.Max(edge, at);
            any = true;
        }
        return edge;
    }

    /// <summary>A piece in the look the singing gives it: plain, sung, part of each, or lit while it is sung.</summary>
    void Light(LyricPicture picture, LyricPicture.Unit unit, LyricTextSpec spec, in SKMatrix m, float alpha, SKBlendMode blend, double edge)
    {
        const int plain = LyricPicture.Plain, sung = LyricPicture.Sung, now = LyricPicture.Now;
        if (!spec.Lights)
        {
            Piece(_under, picture, unit.Under[plain], m, alpha, blend);
            Piece(_fill, picture, unit.Fill[plain], m, alpha, blend);
            return;
        }
        if (!picture.UnderChanges) Piece(_under, picture, unit.Under[plain], m, alpha, blend);
        bool hasNow = !unit.Fill[now].Empty;
        double to = unit.To;
        if (spec.Sing == LyricSing.Fill)
        {
            bool backwards = picture.Layout.Rows[unit.Row].RightToLeft;
            double done = double.IsInfinity(edge) ? 0 : backwards ? unit.Right - edge : edge - unit.Left;
            bool none = done <= 0.01, all = done >= unit.Right - unit.Left - 0.01;
            float cut = none || all ? 0 : (float)(edge * _s);
            float sungFrom = backwards && !all ? cut : float.NegativeInfinity, sungTo = backwards || all ? float.PositiveInfinity : cut;
            float plainFrom = backwards || none ? float.NegativeInfinity : cut, plainTo = backwards && !none ? cut : float.PositiveInfinity;
            if (picture.UnderChanges)
            {
                if (!all) Piece(_under, picture, unit.Under[plain], m, alpha, blend, plainFrom, plainTo);
                if (!none) Piece(_under, picture, unit.Under[sung], m, alpha, blend, sungFrom, sungTo);
            }
            if (!all) Piece(_fill, picture, unit.Fill[plain], m, alpha, blend, plainFrom, plainTo);
            if (none) return;
            double lit = hasNow ? 1 - Smooth((_p - to) / 0.2) : 0;
            if (lit < 1) Piece(_fill, picture, unit.Fill[sung], m, alpha, blend, sungFrom, sungTo);
            if (lit > 0) Piece(_fill, picture, unit.Fill[now], m, alpha * (float)lit, blend, sungFrom, sungTo);
            return;
        }
        double k = Smooth((_p - unit.From + 0.02) / Math.Clamp((to - unit.From) * 0.6, 0.05, 0.14));
        float gone = (float)(1 - k);
        if (picture.UnderChanges)
        {
            if (k < 1) Piece(_under, picture, unit.Under[plain], m, unit.Under[sung].Empty ? alpha * gone : alpha, blend);
            if (k > 0) Piece(_under, picture, unit.Under[sung], m, alpha * (float)k, blend);
        }
        double bright = hasNow ? k * (1 - Smooth((_p - to) / 0.2)) : 0;
        if (k < 1) Piece(_fill, picture, unit.Fill[plain], m, picture.Covers && !unit.Fill[sung].Empty ? alpha : alpha * gone, blend);
        if (k > 0 && bright < 1) Piece(_fill, picture, unit.Fill[sung], m, alpha * (float)k, blend);
        if (bright > 0) Piece(_fill, picture, unit.Fill[now], m, alpha * (float)bright, blend);
    }

    static void Piece(List<LyricOp> into, LyricPicture picture, LyricPicture.Cell cell, in SKMatrix m, float alpha, SKBlendMode blend,
                      float from = float.NegativeInfinity, float to = float.PositiveInfinity)
    {
        if (cell.Empty || alpha <= 0.004f) return;
        var box = new SKRect(cell.X, cell.Y, cell.X + cell.Source.Width, cell.Y + cell.Source.Height);
        into.Add(new LyricOp(picture.Image, cell.Source, box, m, Math.Min(1, alpha), blend, ClipFrom: from, ClipTo: to));
    }

    // ------------------------------------------------------------------ where the singing is

    /// <summary>The text that stands for the line being sung, for what follows it: the first "line" of the style, or else its first "word".</summary>
    int LeadText()
    {
        int word = -1;
        for (int i = 0; i < _spec.Elements.Count; i++)
        {
            if (_spec.Elements[i] is not LyricTextSpec t) continue;
            if (t is { What: LyricWhat.Line, Step: 0 }) return i;
            if (t.What == LyricWhat.Word && word < 0) word = i;
        }
        return word;
    }

    /// <summary>A word's box on the stage (DIPs), its top at the height of the capitals and its bottom on the baseline.</summary>
    Rect? WordBox(int line, int word)
    {
        int lead = LeadText();
        if (lead < 0 || line < 0 || line >= _time!.Lines.Count) return null;
        var spec = (LyricTextSpec)_spec.Elements[lead];
        bool grouped = spec.What == LyricWhat.Word;
        int group = grouped ? word / spec.Count : -1;
        if (PictureOf(new Key(lead, line, group)) is not { Image: not null } picture) return null;
        var (ax, ay, _) = Anchor(spec, grouped ? line * 31 + group : line);
        var layout = picture.Layout;
        int index = grouped ? word % spec.Count : word;
        double left = double.MaxValue, right = double.MinValue;
        int row = 0;
        foreach (var letter in layout.Letters)
            if (letter.Word == index) (left, right, row) = (Math.Min(left, letter.X), Math.Max(right, letter.X + letter.Width), letter.Row);
        if (right < left) return null;
        double baseline = layout.Rows[row].Baseline;
        return new Rect(ax + left, ay + baseline - layout.CapHeight, right - left, layout.CapHeight);
    }

    /// <summary>A line's box on the stage with room for its marks and tails, for a text of the style (the lead one, or the next line's).</summary>
    Rect? LineBox(int element, int line)
    {
        if (element < 0 || line < 0 || line >= _time!.Lines.Count) return null;
        var spec = (LyricTextSpec)_spec.Elements[element];
        int group = spec.What == LyricWhat.Word ? WordAt(line) / spec.Count : -1;
        if (PictureOf(new Key(element, line, group)) is not { Image: not null } picture) return null;
        return BoxOf(spec, picture.Layout, group >= 0 ? line * 31 + group : line);
    }

    /// <summary>The box round words laid out, where the text hangs on the stage.</summary>
    Rect BoxOf(LyricTextSpec spec, LyricLayout layout, int seed)
    {
        var (ax, ay, _) = Anchor(spec, seed);
        double top = layout.Top - layout.CapHeight * 0.25, bottom = layout.Bottom + layout.Size * 0.22;
        return new Rect(ax + layout.Left, ay + top, layout.Right - layout.Left, bottom - top);
    }

    /// <summary>The word of a line being sung now (the first before it starts, the last after).</summary>
    int WordAt(int line)
    {
        var words = _time!.Lines[line].Words;
        int at = 0;
        for (int i = 1; i < words.Count && words[i].From <= _p; i++) at = i;
        return at;
    }

    /// <summary>Whether two lines follow on with no break between them.</summary>
    bool Joined(int line) => line > 0 && _time!.Lines[line - 1].Off >= _time.Lines[line].On;

    /// <summary>Where something standing on the words is: on the one being sung, or in the air on the way to the next (the hop, 0 to 1).</summary>
    (double X, double Top, double Hop)? Standing()
    {
        if (_line < 0) return null;
        var lines = _time!.Lines;
        int line = _line, word = WordAt(line);
        var words = lines[line].Words;
        // The next word it will land on: in this line, or the next when that follows on.
        (int Line, int Word) from = (line, word), to = (line, word);
        double landing = double.NaN, left = words[word].From;
        if (_p < words[0].From)
        {
            if (Joined(line))
            {
                var before = lines[line - 1].Words;
                (from, landing, left) = ((line - 1, before.Count - 1), words[0].From, before[^1].From);
            }
        }
        else if (word + 1 < words.Count) (to, landing) = ((line, word + 1), words[word + 1].From);
        else if (line + 1 < lines.Count && Joined(line + 1)) (to, landing) = ((line + 1, 0), lines[line + 1].Words[0].From);

        if (WordBox(from.Line, from.Word) is not { } a) return null;
        double flight = double.IsNaN(landing) ? 0 : Math.Min(0.32, Math.Max(0.06, (landing - left) * 0.75));
        double k = flight > 0 ? Math.Clamp((_p - (landing - flight)) / flight, 0, 1) : 0;
        if (k <= 0 || WordBox(to.Line, to.Word) is not { } b) return (a.X + a.Width / 2, a.Top, 0);
        double x = a.X + a.Width / 2 + (b.X + b.Width / 2 - a.X - a.Width / 2) * k;
        return (x, a.Top + (b.Top - a.Top) * k, 4 * k * (1 - k));
    }

    /// <summary>The edge of what is sung on the stage, and the top of the row it is on.</summary>
    (double X, double Top)? Edge()
    {
        int lead = LeadText();
        if (_line < 0 || lead < 0) return null;
        var spec = (LyricTextSpec)_spec.Elements[lead];
        int word = WordAt(_line), group = spec.What == LyricWhat.Word ? word / spec.Count : -1;
        if (PictureOf(new Key(lead, _line, group)) is not { Image: not null } picture) return null;
        var (ax, ay, _) = Anchor(spec, group >= 0 ? _line * 31 + group : _line);
        var layout = picture.Layout;
        int row = layout.Letters.FirstOrDefault(l => l.Word == (group >= 0 ? word % spec.Count : word))?.Row ?? 0;
        double edge = SungEdge(layout, row);
        var (left, right, baseline, backwards) = layout.Rows[row];
        if (double.IsInfinity(edge)) edge = backwards ? right : left;
        return (ax + edge, ay + baseline - layout.CapHeight);
    }

    /// <summary>How solid what goes with the line is: there while it is on, a quarter of a second to come and go (none between lines that follow on).</summary>
    double WithLine()
    {
        if (_line < 0) return 0;
        var line = _time!.Lines[_line];
        double k = Joined(_line) ? 1 : Smooth((_p - line.On) / 0.25);
        return double.IsInfinity(line.Off) || (_line + 1 < _time.Lines.Count && Joined(_line + 1)) ? k : k * (1 - Smooth((_p - line.Off) / 0.25));
    }

    // ------------------------------------------------------------------ the layers

    void Layer(LyricLayerSpec layer, List<LyricOp> into)
    {
        var spec = layer.Base;
        if (_assets[spec.File] is not { } asset) return;
        double alpha = spec.Opacity * (spec.HideWhenPaused ? 1 - Smooth(_paused) : 1) * Shown(layer.Show);
        if (alpha <= 0.004) return;

        double t = spec.Always ? _wall : _music, own = t;
        if (layer.Restart != LyricRestart.None)
        {
            if (_line < 0) return;
            var line = _time!.Lines[_line];
            own = _p - (layer.Restart == LyricRestart.Line ? line.On : line.Words[WordAt(_line)].From);
        }
        own *= spec.Speed;
        if (!layer.Loop && asset.Length > 0) own = Math.Clamp(own, 0, asset.Length - 0.001);

        float s = (float)_s;
        var blend = SkinLayerCanvas.BlendOf(spec.Blend);
        double grow = 1 + spec.Beat * Math.Clamp(_engine.BeatNow, 0, 1);
        double bob = spec.BobHeight != 0 ? spec.BobHeight * Math.Sin(2 * Math.PI * t / spec.BobPeriod) : 0;
        double angle = spec.SwayDegrees != 0 ? spec.SwayDegrees * Math.Sin(2 * Math.PI * t / spec.SwayPeriod) : 0;
        double x, y, w, h;
        if (layer.Hug != LyricHug.None)
        {
            if (Hugged(layer) is not { } hug) return;
            alpha *= hug.Alpha;
            if (alpha <= 0.004) return;
            var box = hug.Box;
            (x, y, w, h) = (box.X + box.Width / 2 + layer.ShiftX, box.Y + box.Height / 2 - layer.ShiftY, box.Width + layer.PadX * 2, box.Height + layer.PadY * 2);
        }
        else
        {
            h = spec.Size > 0 ? spec.Size : 48;
            w = asset.Height > 0 ? h * asset.Width / asset.Height : h;
            if (layer.Follow is LyricFollow.Word or LyricFollow.Sung)
            {
                double hop = 0;
                (double X, double Top)? at;
                if (layer.Follow == LyricFollow.Sung) at = Edge();
                else
                {
                    var stand = Standing();
                    at = stand is { } st ? (st.X, st.Top) : null;
                    hop = (stand?.Hop ?? 0) * layer.Hop;
                }
                if (at is not { } spot) return;
                alpha *= WithLine();
                if (alpha <= 0.004) return;
                (x, y) = (spot.X + layer.ShiftX, spot.Top - layer.ShiftY - h / 2 - hop);
            }
            else
            {
                if (layer.Follow == LyricFollow.Progress) x = w / 2 + Math.Clamp(Progress, 0, 1) * Math.Max(0, _w - w);
                else if (spec.Across != 0)
                {
                    double run = t / Math.Abs(spec.Across) + spec.X, along = run - Math.Floor(run);
                    x = -w / 2 + along * (_w + w);
                    if (spec.Across < 0) x = _w - x;
                }
                else x = spec.X * _w;
                y = Down(spec.Y);
            }
        }
        y -= bob;

        var m = SKMatrix.CreateTranslation((float)(x * s), (float)(y * s));
        if (angle != 0) m = m.PreConcat(SKMatrix.CreateRotationDegrees((float)angle));
        m = m.PreConcat(SKMatrix.CreateScale((float)((spec.FlipX ? -grow : grow) * s), (float)((spec.FlipY ? -grow : grow) * s)));
        var to = new SKRect((float)(-w / 2), (float)(-h / 2), (float)(w / 2), (float)(h / 2));
        into.Add(new LyricOp(null, default, to, m, (float)Math.Min(1, alpha), blend, asset, asset.Moves ? own : 0, layer.Hug != LyricHug.None, layer.Slice));
    }

    /// <summary>What a layer is stretched round: it eases from the last line's box (or word's) to this one's.</summary>
    (Rect Box, double Alpha)? Hugged(LyricLayerSpec layer)
    {
        if (layer.Hug == LyricHug.Next)
        {
            int element = -1;
            for (int i = 0; i < _spec.Elements.Count && element < 0; i++)
                if (_spec.Elements[i] is LyricTextSpec { What: LyricWhat.Line, Step: 1 }) element = i;
            if (LineBox(element, _line + 1) is not { } next) return null;
            double turned = _line >= 0 ? Smooth((_p - _time!.Lines[_line].On) / 0.28) : 1;
            return (_line >= 0 && LineBox(element, _line) is { } was ? Between(was, next, turned) : next, 1);
        }
        if (_line < 0) return null;
        var lines = _time!.Lines;
        if (layer.Hug == LyricHug.Word)
        {
            int word = WordAt(_line);
            if (WordBox(_line, word) is not { } box) return null;
            double from = lines[_line].Words[word].From;
            var before = word > 0 ? WordBox(_line, word - 1) : null;
            return (before is { } b && _p < from + 0.12 ? Between(b, box, Smooth((_p - from + 0.02) / 0.12)) : box, WithLine());
        }
        int lead = LeadText();
        if (LineBox(lead, _line) is not { } now) return null;
        double k = Smooth((_p - lines[_line].On) / 0.28);
        if (k < 1 && Joined(_line) && LineBox(lead, _line - 1) is { } last) now = Between(last, now, k);
        return (now, WithLine());
    }

    static Rect Between(Rect a, Rect b, double k) =>
        new(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k, a.Width + (b.Width - a.Width) * k, a.Height + (b.Height - a.Height) * k);

    // ------------------------------------------------------------------ for the shader

    /// <summary>Where the singing is, as the shader reads it: boxes in the stage's uv, times in seconds.</summary>
    (System.Numerics.Vector4 LineBox, System.Numerics.Vector4 WordBox, System.Numerics.Vector4 Line, System.Numerics.Vector4 Word) Where()
    {
        System.Numerics.Vector4 Uv(Rect? box) => box is { } r
            ? new((float)(r.Left / _w), (float)(r.Top / _h), (float)(r.Right / _w), (float)(r.Bottom / _h)) : default;
        double singing = Shown(LyricShow.Singing);
        if (_line < 0)
        {
            var first = _time!.Lines[0];
            return (default, default, new(0, (float)(_p - first.Start), (float)(first.SungEnd - _p), 0), new((float)(_p - first.Start), -1, 0, 0));
        }
        var line = _time!.Lines[_line];
        int word = WordAt(_line);
        double off = double.IsInfinity(line.Off) ? line.SungEnd + 2 : line.Off;
        return (Uv(LineBox(LeadText(), _line)), Uv(WordBox(_line, word)),
            new((float)((Edge()?.X ?? 0) / _w), (float)(_p - line.Start), (float)Math.Max(0, off - _p),
                (float)Math.Clamp((_p - line.Start) / Math.Max(0.05, line.SungEnd - line.Start), 0, 1)),
            new((float)(_p - line.Words[word].From), _line, word, (float)singing));
    }

    /// <summary>The text glyph(uv) is about: the one the shader paints, else the line itself.</summary>
    int MappedText()
    {
        for (int i = 0; i < _spec.Elements.Count; i++)
            if (_spec.Elements[i] is LyricTextSpec { Place: LyricPlace.Shader, What: LyricWhat.Line or LyricWhat.Word, Step: 0 }) return i;
        return LeadText();
    }

    /// <summary>
    /// The map behind glyph(uv): drawn again when another line comes on, or every frame for letters that leave their places
    /// (where <see cref="Place"/> put them, those of a line still going or already waiting too).
    /// </summary>
    void MapLetters(LyricCanvas canvas)
    {
        int element = MappedText();
        if (element < 0) return;
        var spec = (LyricTextSpec)_spec.Elements[element];
        if (spec.Wanders)
        {
            _glyphsFor = (-2, default, 0, 0);
            canvas.DrawGlyphs(_wandered);
            return;
        }
        int group = spec.What == LyricWhat.Word ? WordAt(_line) / spec.Count : -1;
        var key = new Key(element, _line, group);
        var now = (_line, key, _pixelWidth, _pixelHeight);
        if (_glyphsFor == now || PictureOf(key) is not { } picture) return;
        _glyphsFor = now;
        var layout = picture.Layout;
        var (ax, ay, _) = Anchor(spec, group >= 0 ? _line * 31 + group : _line);
        double total = Math.Max(1, layout.Rows.Sum(r => r.Right - r.Left)), start = _time!.Lines[_line].Start;
        canvas.DrawGlyphs(layout.Letters.Select((letter, i) =>
        {
            var row = layout.Rows[letter.Row];
            double before = layout.Rows.Take(letter.Row).Sum(r => r.Right - r.Left);
            double from = (before + letter.X - row.Left) / total, to = from + letter.Width / total;
            if (row.RightToLeft) (from, to) = ((before + row.Right - letter.X) / total, (before + row.Right - letter.X - letter.Width) / total);
            var box = new SKRectI((int)Math.Floor((ax + letter.X) * _s - 1), (int)Math.Floor((ay + row.Baseline - layout.CapHeight * 1.5) * _s),
                (int)Math.Ceiling((ax + letter.X + letter.Width) * _s + 1), (int)Math.Ceiling((ay + row.Baseline + layout.Size * 0.32) * _s));
            return (box, (float)from, (float)to, (float)Chance(_line * 53 + i, 7), (float)(letter.From - start), (float)(letter.To - start));
        }));
    }

    // ------------------------------------------------------------------ ahead of time

    /// <summary>The next line's letters are drawn on a pool thread while this one is sung; pictures long unused go.</summary>
    void PrepareAhead()
    {
        var lines = _time!.Lines;
        for (int i = 0; i < _spec.Elements.Count; i++)
        {
            if (_spec.Elements[i] is not LyricTextSpec spec) continue;
            int next = _line + 1 + spec.Step;
            if (spec.What is not (LyricWhat.Line or LyricWhat.Word or LyricWhat.Sub) || next < 0 || next >= lines.Count) continue;
            int groups = spec.What == LyricWhat.Word ? (lines[next].Words.Count + spec.Count - 1) / spec.Count : 1;
            for (int g = 0; g < groups; g++)
            {
                var key = new Key(i, next, spec.What == LyricWhat.Word ? g : -1);
                if (_pictures.ContainsKey(key) || Make(key) is not { } made) continue;
                _pictures[key] = new Slot { Picture = made, Used = Environment.TickCount64 };
            }
        }
        long now = Environment.TickCount64;
        if (_moving.Count > 6)
            foreach (var key in _moving.Where(p => now - p.Value.Used > 3000).Select(p => p.Key).ToList()) _moving.Remove(key);
        if (_pictures.Count < 48) return;
        foreach (var key in _pictures.Where(p => now - p.Value.Used > 12000).Select(p => p.Key).ToList()) Retire(key);
    }
}
