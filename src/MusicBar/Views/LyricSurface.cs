using System;
using System.Collections.Generic;
using MusicBar.Infrastructure;
using MusicBar.Services;
using SkiaSharp;

namespace MusicBar.Views;

/// <summary>
/// One thing to draw on a lyric style's stage this frame: a piece of a text's picture (<see cref="LyricPicture"/>), or a
/// layer's Lottie, SVG or picture. Two frames' lists are compared to find what changed, so everything that can change
/// what is seen is in here.
/// </summary>
/// <param name="From">The text's picture (null for a layer), and the piece of it.</param>
/// <param name="To">Where it goes, in its own units before <paramref name="Matrix"/> (which ends in the stage's pixels).</param>
/// <param name="Asset">The layer (null for a text), at <paramref name="Time"/> seconds of its own.</param>
/// <param name="Slice">The corners a stretched picture keeps, in its pixels; with <paramref name="Stretch"/> the layer fills its box whatever its shape.</param>
/// <param name="Tint">A colour the picture's own are multiplied by (white: left as they are).</param>
/// <param name="ClipFrom">Only the part between these is drawn, across <paramref name="To"/> (the sung and unsung sides of a line being filled).</param>
public readonly record struct LyricOp(SKImage? From, SKRectI Source, SKRect To, SKMatrix Matrix, float Alpha, SKBlendMode Blend,
                                      ILayerAsset? Asset = null, double Time = 0, bool Stretch = false, (int Left, int Top, int Right, int Bottom) Slice = default,
                                      float ClipFrom = float.NegativeInfinity, float ClipTo = float.PositiveInfinity, uint Tint = 0xFFFFFFFF)
{
    public SKRect Bounds
    {
        get
        {
            var box = To;
            if (ClipFrom > box.Left) box.Left = ClipFrom;
            if (ClipTo < box.Right) box.Right = ClipTo;
            return box.Right <= box.Left ? SKRect.Empty : Matrix.MapRect(box);
        }
    }

    public void Draw(SKCanvas canvas)
    {
        canvas.Save();
        canvas.Concat(Matrix);
        if (!float.IsInfinity(ClipFrom) || !float.IsInfinity(ClipTo))
            canvas.ClipRect(new SKRect(Math.Max(ClipFrom, To.Left), To.Top, Math.Min(ClipTo, To.Right), To.Bottom), SKClipOperation.Intersect, antialias: true);
        if (From != null)
        {
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Alpha * 255)), BlendMode = Blend };
            using var tint = Tint == 0xFFFFFFFF ? null : SKColorFilter.CreateBlendMode((SKColor)Tint, SKBlendMode.Modulate);
            paint.ColorFilter = tint;
            // At rest a piece sits on whole pixels and is copied as it was drawn; moving, it is smoothed.
            bool still = Matrix is { ScaleX: 1, ScaleY: 1, SkewX: 0, SkewY: 0 } && Matrix.TransX == MathF.Floor(Matrix.TransX) && Matrix.TransY == MathF.Floor(Matrix.TransY);
            canvas.DrawImage(From, Source, To, still ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
        }
        else if (Asset != null)
        {
            bool layered = Alpha < 0.999f || Blend != SKBlendMode.SrcOver;
            if (layered)
            {
                using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Alpha * 255)), BlendMode = Blend };
                canvas.SaveLayer(To, paint);
            }
            try
            {
                if (Slice != default && Asset is ImageAsset image) image.DrawSliced(canvas, To, Time, Slice);
                else if (Slice != default && Asset.Width > 0 && Asset.Height > 0) DrawSliced(canvas, Asset, To, Time, Slice);
                else if (Stretch && Asset.Width > 0 && Asset.Height > 0) Stretched(canvas, Asset, To, Time);
                else if (Asset is SvgAsset { Moves: false }) Still(canvas, Asset, To);
                else Asset.Draw(canvas, To, Time);
            }
            catch (Exception ex)
            {
                Log.Error("Drawing a lyric style's layer failed", ex);
            }
            if (layered) canvas.Restore();
        }
        canvas.Restore();
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ILayerAsset, List<SKImage>> Stills = new();

    /// <summary>
    /// An SVG that doesn't move, drawn once at the size it is shown and copied from then on: letters flying over it have it
    /// drawn again every frame, and a tree of a few hundred petals took milliseconds each time.
    /// </summary>
    static void Still(SKCanvas canvas, ILayerAsset asset, SKRect to)
    {
        var m = canvas.TotalMatrix;
        float across = MathF.Sqrt(m.ScaleX * m.ScaleX + m.SkewY * m.SkewY), down = MathF.Sqrt(m.SkewX * m.SkewX + m.ScaleY * m.ScaleY);
        int w = (int)MathF.Ceiling(to.Width * across), h = (int)MathF.Ceiling(to.Height * down);
        if (w < 1 || h < 1 || w > 4096 || h > 2048)
        {
            asset.Draw(canvas, to, 0);
            return;
        }
        // One a little larger does too (a layer that swells on the beat); a tile's and the taskbar's are kept side by side.
        var known = Stills.GetOrCreateValue(asset);
        var image = known.Find(i => i.Width >= w && i.Height >= h && i.Width <= w * 1.25f + 2);
        if (image == null)
        {
            if (known.Count >= 4)
            {
                known[0].Dispose();
                known.RemoveAt(0);
            }
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            asset.Draw(surface.Canvas, new SKRect(0, 0, w, h), 0);
            image = surface.Snapshot();
            known.Add(image);
        }
        // Straight and at its own size it goes on whole pixels, as sharp as it was drawn.
        bool straight = m is { SkewX: 0, SkewY: 0, ScaleX: > 0, ScaleY: > 0 } && image.Width == w && image.Height == h;
        if (straight)
        {
            float x = MathF.Round(m.TransX + to.Left * m.ScaleX), y = MathF.Round(m.TransY + to.Top * m.ScaleY);
            canvas.Save();
            canvas.ResetMatrix();
            canvas.DrawImage(image, x, y, new SKSamplingOptions(SKFilterMode.Nearest));
            canvas.Restore();
        }
        else canvas.DrawImage(image, new SKRect(0, 0, image.Width, image.Height), to, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
    }

    static void Stretched(SKCanvas canvas, ILayerAsset asset, SKRect to, double time)
    {
        canvas.Save();
        canvas.Translate(to.Left, to.Top);
        canvas.Scale(to.Width / asset.Width, to.Height / asset.Height);
        asset.Draw(canvas, new SKRect(0, 0, asset.Width, asset.Height), time);
        canvas.Restore();
    }

    /// <summary>
    /// An SVG or a Lottie with its corners kept, as a picture's are: drawn once for each of the nine parts, each part
    /// stretched its own way (a frame drawn as a vector stays sharp at any size).
    /// </summary>
    static void DrawSliced(SKCanvas canvas, ILayerAsset asset, SKRect to, double time, (int Left, int Top, int Right, int Bottom) slice)
    {
        // Corners too big for the box shrink together.
        float k = Math.Min(1, Math.Min(to.Width / Math.Max(1, slice.Left + slice.Right), to.Height / Math.Max(1, slice.Top + slice.Bottom)));
        ReadOnlySpan<float> fromX = [0, Math.Min(slice.Left, asset.Width), Math.Max(slice.Left, asset.Width - slice.Right), asset.Width];
        ReadOnlySpan<float> fromY = [0, Math.Min(slice.Top, asset.Height), Math.Max(slice.Top, asset.Height - slice.Bottom), asset.Height];
        ReadOnlySpan<float> toX = [to.Left, to.Left + slice.Left * k, to.Right - slice.Right * k, to.Right];
        ReadOnlySpan<float> toY = [to.Top, to.Top + slice.Top * k, to.Bottom - slice.Bottom * k, to.Bottom];
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 3; column++)
            {
                float fw = fromX[column + 1] - fromX[column], fh = fromY[row + 1] - fromY[row];
                float tw = toX[column + 1] - toX[column], th = toY[row + 1] - toY[row];
                if (fw <= 0 || fh <= 0 || tw <= 0 || th <= 0) continue;
                canvas.Save();
                // Not smoothed: two soft edges side by side would show the seam between the parts.
                canvas.ClipRect(new SKRect(toX[column], toY[row], toX[column + 1], toY[row + 1]), SKClipOperation.Intersect, antialias: false);
                canvas.Translate(toX[column], toY[row]);
                canvas.Scale(tw / fw, th / fh);
                canvas.Translate(-fromX[column], -fromY[row]);
                asset.Draw(canvas, new SKRect(0, 0, asset.Width, asset.Height), time);
                canvas.Restore();
            }
    }
}

/// <summary>
/// Pixels a list of <see cref="LyricOp"/> is drawn into, frame after frame: only the rectangle where this frame's list
/// differs from the last one's is cleared and drawn again (most frames of a line being sung change one word).
/// </summary>
public sealed class LyricSurface : IDisposable
{
    readonly SKSurface _surface;
    readonly SKRectI _all;
    readonly List<LyricOp> _shown = [];
    bool _whole = true;

    public LyricSurface(int width, int height, IntPtr pixels, int stride)
    {
        _all = new SKRectI(0, 0, width, height);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(info, pixels, stride) ?? throw new InvalidOperationException("Skia could not draw into the lyrics' bitmap");
    }

    /// <summary>Everything is drawn again next time (the pixels were touched by someone else).</summary>
    public void Invalidate() => _whole = true;

    /// <summary>What has to be drawn again for this frame's list: empty when nothing changed.</summary>
    public SKRectI Changed(List<LyricOp> ops)
    {
        if (_whole) return _all;
        var dirty = SKRect.Empty;
        void Add(SKRect box)
        {
            if (box.IsEmpty) return;
            dirty = dirty.IsEmpty ? box : SKRect.Union(dirty, box);
        }
        int count = Math.Max(ops.Count, _shown.Count);
        for (int i = 0; i < count; i++)
        {
            bool now = i < ops.Count, before = i < _shown.Count;
            if (now && before && ops[i].Equals(_shown[i])) continue;
            if (now) Add(ops[i].Bounds);
            if (before) Add(_shown[i].Bounds);
        }
        if (dirty.IsEmpty) return SKRectI.Empty;
        var box = new SKRectI((int)Math.Floor(dirty.Left) - 1, (int)Math.Floor(dirty.Top) - 1, (int)Math.Ceiling(dirty.Right) + 1, (int)Math.Ceiling(dirty.Bottom) + 1);
        return SKRectI.Intersect(box, _all);
    }

    /// <summary>Draws the frame's list into <paramref name="dirty"/> (from <see cref="Changed"/>).</summary>
    public void Draw(List<LyricOp> ops, SKRectI dirty)
    {
        _shown.Clear();
        _shown.AddRange(ops);
        _whole = false;
        if (dirty.IsEmpty) return;
        var canvas = _surface.Canvas;
        canvas.Save();
        canvas.ClipRect(dirty);
        canvas.Clear(SKColors.Transparent);
        foreach (var op in ops)
        {
            var box = op.Bounds;
            if (box.IsEmpty || !box.IntersectsWith(dirty)) continue;
            op.Draw(canvas);
        }
        canvas.Restore();
        canvas.Flush();
    }

    public void Dispose() => _surface.Dispose();
}

/// <summary>
/// A lyric style's pictures for its shader (<see cref="SkinGpu"/>): what is behind and in front of what it paints, the
/// texts handed to it (lyrics(uv)), and a map of the letters of the line being sung (glyph(uv)).
/// </summary>
public sealed class LyricCanvas : LayerCanvas, IDisposable
{
    readonly LyricSurface?[] _surfaces = new LyricSurface?[3];
    readonly SKBitmap?[] _bitmaps = new SKBitmap?[3];

    public LyricCanvas(int width, int height)
    {
        PixelWidth = Math.Max(1, width);
        PixelHeight = Math.Max(1, height);
        // The stage is the whole picture: a point of it is the same point of these.
        MapA = 0;
        MapK = 1;
    }

    /// <summary>The texts the shader paints itself, premultiplied BGRA (null when there are none).</summary>
    public SKBitmap? Lyrics => _bitmaps[(int)LyricPlace.Shader];

    /// <summary>For each pixel four half floats: the place in the line, the letter's own number, and when it is sung (from, to, in seconds from the line's start); 0 outside letters.</summary>
    public Half[]? Glyphs { get; private set; }
    public int GlyphVersion { get; private set; }

    /// <summary>A row for each text: the box of each of its letters (four numbers, in the stage's uv), and at the end how many there are (letterBox(i, n), textLetters(i)).</summary>
    public float[]? Letters { get; private set; }
    public int LettersVersion { get; private set; }
    public const int LettersAcross = LetterMover.Most + 1;

    public void SetLetters(float[] letters)
    {
        if (Letters != null && letters.AsSpan().SequenceEqual(Letters)) return;
        Letters ??= new float[letters.Length];
        letters.CopyTo(Letters, 0);
        LettersVersion++;
    }

    /// <summary>One place's things for this frame.</summary>
    public void Draw(LyricPlace place, List<LyricOp> ops)
    {
        int i = (int)place;
        if (ops.Count == 0 && _surfaces[i] == null) return;
        if (_surfaces[i] == null)
        {
            var bitmap = _bitmaps[i] = new SKBitmap(new SKImageInfo(PixelWidth, PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
            _surfaces[i] = new LyricSurface(PixelWidth, PixelHeight, bitmap.GetPixels(), bitmap.RowBytes);
            if (place == LyricPlace.Back) Back = bitmap;
            else if (place == LyricPlace.Front) Front = bitmap;
        }
        var dirty = _surfaces[i]!.Changed(ops);
        _surfaces[i]!.Draw(ops, dirty);
        if (!dirty.IsEmpty) Version++;
    }

    /// <summary>The letters' map drawn again for a new line: <paramref name="letters"/> with their boxes in pixels.</summary>
    public void DrawGlyphs(IEnumerable<(SKRectI Box, float From, float To, float Number, float Start, float End)> letters)
    {
        Glyphs ??= new Half[PixelWidth * PixelHeight * 4];
        Array.Clear(Glyphs);
        foreach (var (box, from, to, number, start, end) in letters)
        {
            int left = Math.Max(0, box.Left), right = Math.Min(PixelWidth, box.Right);
            for (int y = Math.Max(0, box.Top); y < Math.Min(PixelHeight, box.Bottom); y++)
                for (int x = left; x < right; x++)
                {
                    int o = (y * PixelWidth + x) * 4;
                    Glyphs[o] = (Half)(from + (to - from) * (x + 0.5f - box.Left) / Math.Max(1, box.Width));
                    Glyphs[o + 1] = (Half)number;
                    Glyphs[o + 2] = (Half)start;
                    Glyphs[o + 3] = (Half)Math.Max(start + 0.01f, end);
                }
        }
        GlyphVersion++;
    }

    public void Dispose()
    {
        for (int i = 0; i < 3; i++)
        {
            _surfaces[i]?.Dispose();
            _bitmaps[i]?.Dispose();
            (_surfaces[i], _bitmaps[i]) = (null, null);
        }
        (Back, Front) = (null, null);
    }
}
