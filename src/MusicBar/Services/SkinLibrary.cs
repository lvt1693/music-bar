using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Media;
using MusicBar.Infrastructure;
using MusicBar.Models;

namespace MusicBar.Services;

/// <summary>
/// What a skin is for, from "//! kind: ...": it decides the tab it is listed under and how it behaves with no music.
/// <list type="bullet">
/// <item>progress (also no kind, or one not known): shows where the song is.</item>
/// <item>visualizer: moves with the music.</item>
/// <item>led: an RGB LED strip (listed with the built-in strips).</item>
/// <item>skin (also decor): a decoration, made to look good with no music at all. It stays on when nothing plays (even
/// with "hide when no music is playing"), and its clock and frames keep their full pace then (2.0.4).</item>
/// <item>lyrics: not on the taskbar at all but a way of showing the lyrics above it (2.2, docs/lyrics.md): texts and
/// pictures its header places on a stage (<see cref="LyricSkinSpec"/>), and a shader only if it wants one.</item>
/// </list>
/// </summary>
public enum SkinKind { Progress, Visualizer, Led, Decor, Lyrics }

/// <summary>
/// A skin as MusicBar knows it: what its header says, and its compiled shader (or why it didn't compile).
/// <paramref name="Headroom"/>: how far (DIPs) it may draw above the taskbar, from "//! headroom: N"; 0 for most.
/// <paramref name="Pending"/>: only its header has been read, its shader is still to be compiled (<see cref="SkinLibrary.ListNow"/>).
/// </summary>
public sealed record SkinInfo(string File, string Name, string Author, string Description, SkinKind Kind, byte[]? Bytecode, string? Error, int Headroom = 0,
                              SkinFeatures? Features = null, LyricSkinSpec? Lyrics = null, byte[]? Mover = null, bool Pending = false)
{
    /// <summary>It can be shown. A lyric style needs no shader for that: its texts and pictures are drawn without one.</summary>
    public bool Works => Bytecode != null || (Lyrics != null && Error == null && !Pending);

    /// <summary>The files kept in the folder named after it: its layers, and a lyric style's own fonts.</summary>
    public IReadOnlyList<string> Files => Lyrics?.Files ?? (Features?.Layers ?? []).Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Moves with the music rather than showing progress (a visualizer or an LED strip): its previews get made-up music.</summary>
    public bool Visualizer => Kind is SkinKind.Visualizer or SkinKind.Led;

    public bool Decor => Kind == SkinKind.Decor;
}

/// <summary>
/// What a skin asks of the 2.0 engine (Direct3D 11 only) in its header:
/// "//! feedback" (it reads its own previous frame), "//! feedback: state" (two passes a frame: one works out the
/// state it keeps, one paints the picture from it), "//! cover" (the song's cover as a picture to sample),
/// "//! bloom: strength [threshold]" (a soft glow round what is bright, several passes on the card),
/// "//! layer: ..." (a picture laid over or under what the shader paints; see <see cref="SkinLayerSpec"/>),
/// "//! daytime" (2.0.4: the PC's local clock, daytime() in hours, so a scene can follow the real day; every 2.0
/// engine skin gets it, this line asks for the engine when nothing else does).
/// </summary>
public sealed record SkinFeatures(bool Feedback, bool StatePass, bool Cover, float Bloom, float BloomThreshold,
                                  IReadOnlyList<SkinLayerSpec>? Layers = null, bool Daytime = false)
{
    public bool Any => Feedback || Cover || Bloom > 0 || HasLayers || Daytime;
    public bool HasLayers => Layers is { Count: > 0 };
}

/// <summary>
/// One picture a skin lays in front of (front, the default) or behind (back) what its shader paints, from a header line
/// "//! layer: file [front|back] key=value ...". The file is a Lottie animation (.json, .lottie), an SVG (still, or
/// animated with SMIL), or a picture (.png, .jpg, .webp, .gif, .bmp; animated GIF and WebP play), kept in the folder
/// named after the skin next to it (Skins\aurora.hlsl, Skins\aurora\bird.lottie). Measured in DIPs on the screen:
/// <list type="bullet">
/// <item>x: where its middle is across the bar, 0 the left end, 1 the right (0.5).</item>
/// <item>y: how far its middle is from the taskbar's edge, out towards the desktop (into the headroom) when above 0,
/// in on the bar below it (default: the middle of the bar).</item>
/// <item>size: its height (the bar's height); its width follows the picture.</item>
/// <item>flip: x, y or xy, mirrored. opacity: 0 to 1. blend: normal, add, screen, multiply, overlay, lighten, darken.</item>
/// <item>speed: how fast it plays (1). across: seconds to cross the whole bar, left to right (right to left when below 0);
/// x is then where on the way it starts. bob: height,seconds (a rise and fall). sway: degrees,seconds (a rock).
/// beat: how much it swells on the beat (0.1 is a tenth).</item>
/// <item>clock: music (the default: it moves on the skin's clock, which slows to a crawl when the music is paused) or
/// always. paused: stay (the default) or hide (it fades out while the music is paused).</item>
/// <item>follow=progress: it is the song's progress, from the left end of the bar at the start to the right end at the
/// finish (x and across are then not used); it glides there after a seek.</item>
/// </list>
/// </summary>
public sealed record SkinLayerSpec(string File, bool Front, double X, double Y, double Size, bool FlipX, bool FlipY,
                                   double Opacity, string Blend, double Speed, double Across, double BobHeight, double BobPeriod,
                                   double SwayDegrees, double SwayPeriod, double Beat, bool Always, bool HideWhenPaused,
                                   bool FollowProgress = false)
{
    /// <summary>The most layers a skin may have.</summary>
    public const int Max = 8;

    /// <summary>A layer from what follows "//! layer:" (null when it names no file).</summary>
    public static SkinLayerSpec? Parse(string value)
    {
        var words = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var file = Path.GetFileName(words[0]);
        if (file.Length == 0) return null;
        bool front = true, flipX = false, flipY = false, always = false, hide = false, follow = false;
        double x = 0.5, y = double.NaN, size = 0, opacity = 1, speed = 1, across = 0, bobH = 0, bobT = 2, swayD = 0, swayT = 3, beat = 0;
        string blend = "normal";
        foreach (var word in words.Skip(1))
        {
            var w = word.ToLowerInvariant();
            if (w is "front" or "back")
            {
                front = w == "front";
                continue;
            }
            int eq = w.IndexOf('=');
            if (eq < 0) continue;
            var key = w[..eq];
            var parts = w[(eq + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries);
            double Number(int i, double fallback) =>
                i < parts.Length && double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : fallback;
            switch (key)
            {
                case "x": x = Number(0, x); break;
                case "y": y = Number(0, 0); break;
                case "size": size = Math.Clamp(Number(0, 0), 0, 400); break;
                case "flip":
                    flipX = parts.Length > 0 && parts[0].Contains('x');
                    flipY = parts.Length > 0 && parts[0].Contains('y');
                    break;
                case "opacity": opacity = Math.Clamp(Number(0, 1), 0, 1); break;
                case "blend": blend = parts.Length > 0 ? parts[0] : "normal"; break;
                case "speed": speed = Math.Clamp(Number(0, 1), -8, 8); break;
                case "across": across = Number(0, 0); break;
                case "bob": (bobH, bobT) = (Number(0, 0), Math.Max(0.1, Number(1, 2))); break;
                case "sway": (swayD, swayT) = (Number(0, 0), Math.Max(0.1, Number(1, 3))); break;
                case "beat": beat = Math.Clamp(Number(0, 0), 0, 1); break;
                case "clock": always = parts.Length > 0 && parts[0] == "always"; break;
                case "paused": hide = parts.Length > 0 && parts[0] == "hide"; break;
                case "follow": follow = parts.Length > 0 && parts[0] == "progress"; break;
            }
        }
        if (Math.Abs(across) is > 0 and < 0.5) across = Math.Sign(across) * 0.5;
        return new SkinLayerSpec(file, front, x, y, size, flipX, flipY, opacity, blend, speed, across, bobH, bobT, swayD, swayT, beat, always, hide,
                                 follow);
    }
}

/// <summary>
/// Skins people make, or have an AI write (docs/skins.md is written for that): one pixel shader in
/// HLSL that paints the taskbar's layer on the GPU, Shadertoy style. MusicBar adds the inputs (time,
/// progress, loudness, beat, the spectrum and the waveform, three palette colors) in front of the
/// file, compiles it with the shader compiler every Windows 10 and 11 has (d3dcompiler_47), and
/// runs it under the taskbar. A shader can only draw: it reads no files and reaches no network.
/// Skins live in %LOCALAPPDATA%\MusicBar\Skins as .hlsl files.
/// </summary>
public static class SkinLibrary
{
    public static string Folder => Path.Combine(AppPaths.DataDir, "Skins");

    /// <summary>Put in front of every skin: its inputs and a few helpers. Kept in step with docs/skins.md.</summary>
    public const string Prelude = """
        sampler2D implicitInput : register(s0);
        sampler2D audioTexture : register(s1);
        float time : register(c0);
        float progress : register(c1);
        float level : register(c2);
        float playing : register(c3);
        float2 size : register(c4);
        float4 colorA : register(c5);
        float4 colorB : register(c6);
        float4 colorC : register(c7);
        float beat : register(c8);
        float bottomEdge : register(c9);
        float2 musicbarSpan : register(c10);
        float spectrum(float x) { return tex2D(audioTexture, float2(saturate(x), 0.25)).r; }
        float wave(float x) { return tex2D(audioTexture, float2(saturate(x), 0.75)).r * 2 - 1; }
        float rise(float2 uv) { return bottomEdge > 0.5 ? 1 - uv.y : uv.y; }
        float4 paint(float3 rgb, float alpha) { alpha = saturate(alpha); return float4(saturate(rgb) * alpha, alpha); }

        """;

    /// <summary>
    /// The same inputs and helpers for Direct3D 11 (shader model 5): one constant buffer laid out register by
    /// register as WPF fills them, so a skin reads the same values either way, and the audio as a texture.
    /// </summary>
    public const string Prelude11 = """
        cbuffer MusicBarInputs : register(b0)
        {
            float time : packoffset(c0);
            float progress : packoffset(c1);
            float level : packoffset(c2);
            float playing : packoffset(c3);
            float2 size : packoffset(c4);
            float4 colorA : packoffset(c5);
            float4 colorB : packoffset(c6);
            float4 colorC : packoffset(c7);
            float beat : packoffset(c8);
            float bottomEdge : packoffset(c9);
            float2 musicbarSpan : packoffset(c10);
        };
        Texture2D musicbarAudio : register(t1);
        SamplerState musicbarAudioSampler : register(s1);
        float spectrum(float x) { return musicbarAudio.SampleLevel(musicbarAudioSampler, float2(saturate(x), 0.25), 0).r; }
        float wave(float x) { return musicbarAudio.SampleLevel(musicbarAudioSampler, float2(saturate(x), 0.75), 0).r * 2 - 1; }
        float rise(float2 uv) { return bottomEdge > 0.5 ? 1 - uv.y : uv.y; }
        float4 paint(float3 rgb, float alpha) { alpha = saturate(alpha); return float4(saturate(rgb) * alpha, alpha); }

        """;

    /// <summary>
    /// What a skin with headroom gets on top of the prelude: where the bar is in the part being drawn
    /// (musicbarBar: x the bar's start and y its height, as shares of the part; z the headroom on screen now,
    /// in the units of size, 0 while it is hidden). Skins without headroom never see it, so they compile to
    /// exactly what they did before and the kept shaders stay good.
    /// </summary>
    static readonly string HeadroomPrelude = Prelude + """
        float4 musicbarBar : register(c11);
        float headroom() { return musicbarBar.z; }

        """;

    // The same register in the one constant buffer (SkinInputs.Bar).
    static readonly string HeadroomPrelude11 = Prelude11.Replace(
        "float2 musicbarSpan : packoffset(c10);",
        "float2 musicbarSpan : packoffset(c10);\n    float4 musicbarBar : packoffset(c11);") + """
        float headroom() { return musicbarBar.z; }

        """;

    /// <summary>
    /// What a skin that uses the 2.0 engine gets on top of the headroom prelude (Direct3D 11): its previous frame
    /// (or its kept state), the song's cover, the time since the last frame. previous() takes the skin's own uv
    /// (measured on the bar) and finds the point in this stretch's picture.
    /// </summary>
    static readonly string EnginePrelude11 = Prelude11.Replace(
        "float2 musicbarSpan : packoffset(c10);",
        "float2 musicbarSpan : packoffset(c10);\n    float4 musicbarBar : packoffset(c11);\n    float4 musicbarV2 : packoffset(c12);\n    float4 musicbarLayers : packoffset(c13);\n    float4 musicbarClock : packoffset(c14);") + """
        #define MUSICBAR_DAYTIME 1
        float daytime() { return musicbarClock.x; }
        float yearday() { return musicbarClock.y; }
        bool weekend() { return musicbarClock.z > 0.5; }
        Texture2D musicbarPrev : register(t2);
        Texture2D musicbarCover : register(t3);
        Texture2D musicbarLayerBack : register(t4);
        Texture2D musicbarLayerFront : register(t5);
        SamplerState musicbarLinear : register(s2);
        float2 musicbarLayerUV(float2 uv) { return float2(uv.x, musicbarLayers.x + uv.y * musicbarLayers.y); }
        float4 musicbarLayer(Texture2D t, bool on, float2 uv) { float2 l = musicbarLayerUV(uv); return on && all(l >= 0) && all(l <= 1) ? t.SampleLevel(musicbarLinear, l, 0) : float4(0, 0, 0, 0); }
        float4 layerBack(float2 uv) { return musicbarLayer(musicbarLayerBack, musicbarLayers.z > 0.5, uv); }
        float4 layerFront(float2 uv) { return musicbarLayer(musicbarLayerFront, musicbarLayers.w > 0.5, uv); }
        float headroom() { return musicbarBar.z; }
        float2 musicbarPartUV(float2 uv) { float h = musicbarBar.y > 0 ? musicbarBar.y : 1; return float2((uv.x - musicbarSpan.x) / musicbarSpan.y, uv.y * h + musicbarBar.x); }
        float4 previous(float2 uv) { return musicbarPrev.SampleLevel(musicbarLinear, musicbarPartUV(uv), 0); }
        bool statePass() { return musicbarV2.y < 0.5; }
        float frameDelta() { return musicbarV2.x; }
        bool hasCover() { return musicbarV2.w > 0.5; }
        float coverAspect() { return musicbarV2.z > 0 ? musicbarV2.z : 1; }
        float4 coverBlur(float2 p, float lod) { return hasCover() ? musicbarCover.SampleLevel(musicbarLinear, saturate(p), lod) : float4(lerp(colorB.rgb, colorA.rgb, saturate(p.x * 0.7 + p.y * 0.3)), 1); }
        float4 cover(float2 p) { return coverBlur(p, 0); }

        """;

    /// <summary>
    /// What a lyric style's shader gets on top of the engine's prelude (docs/lyrics.md, "Shader"): the texts handed to
    /// it, a map of the letters of the line being sung, and where the singing is. Its uv covers the whole stage.
    /// </summary>
    static readonly string LyricsPrelude11 = EnginePrelude11.Replace(
        "float4 musicbarClock : packoffset(c14);",
        "float4 musicbarClock : packoffset(c14);\n    float4 musicbarLineBox : packoffset(c15);\n    float4 musicbarWordBox : packoffset(c16);\n    float4 musicbarLine : packoffset(c17);\n    float4 musicbarWord : packoffset(c18);\n    float4 musicbarTexts[16] : packoffset(c19);\n    float4 musicbarBarBox : packoffset(c35);") + """
        Texture2D musicbarLyrics : register(t6);
        Texture2D musicbarGlyphs : register(t7);
        Texture2D<float4> musicbarLetterBoxes : register(t9);
        float4 barBox() { return musicbarBarBox; }
        float barHeight() { return (musicbarBarBox.w - musicbarBarBox.y) * size.y; }
        float4 lineBox() { return musicbarLineBox; }
        float4 wordBox() { return musicbarWordBox; }
        float sungX() { return musicbarLine.x; }
        float lineAge() { return musicbarLine.y; }
        float lineLeft() { return musicbarLine.z; }
        float lineProgress() { return musicbarLine.w; }
        float wordAge() { return musicbarWord.x; }
        float lineIndex() { return musicbarWord.y; }
        float wordIndex() { return musicbarWord.z; }
        float singing() { return musicbarWord.w; }
        float4 textBox(int i) { return i >= 0 && i < 8 ? musicbarTexts[i * 2] : float4(0, 0, 0, 0); }
        float4 musicbarText(int i) { return i >= 0 && i < 8 ? musicbarTexts[i * 2 + 1] : float4(-1, -1000, 0, -1000); }
        bool textShown(int i) { return textBox(i).z > textBox(i).x; }
        float textLine(int i) { return musicbarText(i).x; }
        float textAge(int i) { return musicbarText(i).y; }
        float textLeft(int i) { return musicbarText(i).z; }
        float textSince(int i) { return musicbarText(i).w; }
        int textLetters(int i) { return i >= 0 && i < 8 ? (int)(musicbarLetterBoxes.Load(int3(256, i, 0)).x + 0.5) : 0; }
        float4 letterBox(int i, int n) { return n >= 0 && n < textLetters(i) ? musicbarLetterBoxes.Load(int3(n, i, 0)) : float4(0, 0, 0, 0); }
        float4 lyrics(float2 uv) { return all(uv >= 0) && all(uv <= 1) ? musicbarLyrics.SampleLevel(musicbarLinear, uv, 0) : float4(0, 0, 0, 0); }
        float4 glyph(float2 uv)
        {
            uint musicbarW, musicbarH;
            musicbarGlyphs.GetDimensions(musicbarW, musicbarH);
            float4 g = all(uv >= 0) && all(uv < 1) ? musicbarGlyphs.Load(int3(uv * float2(musicbarW, musicbarH), 0)) : float4(0, 0, 0, 0);
            return g.w > 0 ? float4(g.x, g.y, saturate((musicbarLine.y - g.z) / max(g.w - g.z, 0.01)), 1) : float4(0, 0, 0, 0);
        }
        struct Letter
        {
            float2 pos;
            float2 scale;
            float angle;
            float depth;
            float4 color;
            float4 memory;
            float2 home;
            float2 box;
            float index;
            float count;
            float word;
            float words;
            float lineNumber;
            float text;
            float random;
            float since;
            float age;
            float left;
            float sung;
            float length;
        };

        """;

    /// <summary>
    /// Put after a lyric style that moves its letters itself (letter(inout Letter l), docs/lyrics.md): a pixel shader that
    /// fills a table, a column for each letter, a row for each four numbers of its answer (LetterMover reads it back).
    /// </summary>
    const string MoverEntry = """

        #line 1 "musicbar"
        Texture2D<float4> musicbarLetters : register(t8);
        float4 musicbarMove(float2 uv : TEXCOORD0, float4 musicbarPosition : SV_Position) : SV_Target
        {
            int i = (int)musicbarPosition.x, part = (int)musicbarPosition.y;
            float4 a = musicbarLetters.Load(int3(i, 0, 0)), b = musicbarLetters.Load(int3(i, 1, 0));
            float4 c = musicbarLetters.Load(int3(i, 2, 0)), d = musicbarLetters.Load(int3(i, 3, 0));
            if (i >= (int)b.y) return 0;
            Letter l;
            l.pos = l.home = a.xy;
            l.box = a.zw;
            l.scale = 1;
            l.angle = l.depth = 0;
            l.color = 1;
            l.memory = musicbarLetters.Load(int3(i, 4, 0));
            l.index = b.x; l.count = b.y; l.word = b.z; l.words = b.w;
            l.lineNumber = c.x; l.text = c.y; l.random = c.z; l.since = c.w;
            l.age = d.x; l.left = d.y; l.sung = d.z; l.length = d.w;
            letter(l);
            return part == 0 ? float4(l.pos, l.scale) : part == 1 ? float4(l.angle, l.depth, 0, 1) : part == 2 ? l.color : l.memory;
        }
        """;

    /// <summary>The letter() of a lyric style, compiled (and kept) on its own; WARP runs it, so always shader model 5.</summary>
    static byte[]? Mover(string source, bool compile, out string? error)
    {
        error = null;
        var path = KeptPath(source, $"letters-{Hash(LyricsPrelude11 + MoverEntry)}");
        try
        {
            if (File.Exists(path)) return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        if (!compile) return null;
        var code = Compile(source + MoverEntry, "musicbarMove", true, out error, "ps_5_0");
        if (code != null) Keep(path, code);
        return code;
    }

    /// <summary>The same names on WPF (no previous frame, no cover, no second pass, no clock: mid afternoon), so such a skin still compiles there.</summary>
    static readonly string EnginePrelude = HeadroomPrelude + """
        float daytime() { return 15.0; }
        float yearday() { return 180.0; }
        bool weekend() { return false; }
        float4 previous(float2 uv) { return float4(0, 0, 0, 0); }
        bool statePass() { return false; }
        float frameDelta() { return 1.0 / 60.0; }
        bool hasCover() { return false; }
        float coverAspect() { return 1; }
        float4 coverBlur(float2 p, float lod) { return float4(lerp(colorB.rgb, colorA.rgb, saturate(p.x * 0.7 + p.y * 0.3)), 1); }
        float4 cover(float2 p) { return coverBlur(p, 0); }
        float4 layerBack(float2 uv) { return float4(0, 0, 0, 0); }
        float4 layerFront(float2 uv) { return float4(0, 0, 0, 0); }

        """;

    /// <summary>The folder a skin's layer files are kept in: named after the skin, next to it.</summary>
    public static string AssetFolder(string file) => Path.Combine(Folder, Path.GetFileNameWithoutExtension(Path.GetFileName(file)));

    /// <summary>What the header asks of the 2.0 engine (null when nothing).</summary>
    public static SkinFeatures? FeaturesOf(string source)
    {
        bool feedback = false, state = false, cover = false, daytime = false;
        float bloom = 0, threshold = 0.6f;
        List<SkinLayerSpec>? layers = null;
        foreach (var raw in source.Split('\n').Take(40))
        {
            var line = raw.Trim();
            if (!line.StartsWith("//!", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            var key = (colon < 0 ? line[3..] : line[3..colon]).Trim().ToLowerInvariant();
            var value = colon < 0 ? "" : line[(colon + 1)..].Trim().ToLowerInvariant();
            switch (key)
            {
                case "layer":
                    // The file name as written: the rest of the line is read without regard to case.
                    if (SkinLayerSpec.Parse(line[(colon + 1)..].Trim()) is { } layer && (layers ??= []).Count < SkinLayerSpec.Max)
                        layers.Add(layer);
                    break;
                case "feedback":
                    feedback = value is not ("off" or "no" or "0");
                    state = value == "state";
                    break;
                case "cover":
                    cover = value is not ("off" or "no" or "0");
                    break;
                case "daytime":
                    daytime = value is not ("off" or "no" or "0");
                    break;
                case "bloom":
                    var parts = value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var b)) bloom = Math.Clamp(b, 0, 4);
                    if (parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var th)) threshold = Math.Clamp(th, 0, 4);
                    break;
            }
        }
        var f = new SkinFeatures(feedback, feedback && state, cover, bloom, threshold, layers, daytime);
        return f.Any ? f : null;
    }

    /// <summary>The code put round a skin for a target: the prelude in front, the entry point after.</summary>
    static (string Prelude, string Entry) Wrap(string source, bool direct3D11)
    {
        // A lyric style's shader is for Direct3D 11 only; with none, its texts and pictures show without it.
        if (KindOf(source) == SkinKind.Lyrics) return (LyricsPrelude11, HeadroomEntry11);
        if (FeaturesOf(source) != null) return direct3D11 ? (EnginePrelude11, HeadroomEntry11) : (EnginePrelude, HeadroomEntry);
        if (HeadroomOf(source) > 0) return direct3D11 ? (HeadroomPrelude11, HeadroomEntry11) : (HeadroomPrelude, HeadroomEntry);
        return direct3D11 ? (Prelude11, Entry11) : (Prelude, Entry);
    }

    /// <summary>The most a skin may ask to draw above the taskbar, in DIPs.</summary>
    public const int MaxHeadroom = 200;

    /// <summary>What "//! headroom: N" in the first lines asks for, clamped to 0..<see cref="MaxHeadroom"/>.</summary>
    public static int HeadroomOf(string source)
    {
        foreach (var raw in source.Split('\n').Take(40))
        {
            var line = raw.Trim();
            if (!line.StartsWith("//!", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            if (colon < 0 || !line[3..colon].Trim().Equals("headroom", StringComparison.OrdinalIgnoreCase)) continue;
            return int.TryParse(line[(colon + 1)..].Trim(), out var n) ? Math.Clamp(n, 0, MaxHeadroom) : 0;
        }
        return 0;
    }

    /// <summary>
    /// What skins are compiled for, chosen once at start before the first skin compiles: WPF's ps_3_0
    /// effects, Direct3D 11's shader model 5 (next to no size limits, drawn by <see cref="Views.SkinGpu"/>),
    /// or each skin the first of them it fits (<see cref="SkinRenderer.Auto"/>). <paramref name="pixelTarget"/>
    /// is the shader model the card has for Direct3D 11, null when it has none (then it's WPF for all).
    /// </summary>
    public static void UseRenderer(SkinRenderer renderer, string? pixelTarget)
    {
        _renderer = pixelTarget == null ? SkinRenderer.Wpf : renderer;
        _target11 = pixelTarget;
        _compilerKey = null;
    }

    static SkinRenderer _renderer = SkinRenderer.Wpf;
    static string? _target11;

    /// <summary>
    /// The most instructions a ps_3_0 skin gets before Auto sends it to Direct3D 11. A card refuses a WPF effect
    /// past a limit of its own: an RTX 2060 drew 3254 and refused 3321; this leaves room for cards with less.
    /// </summary>
    const int WpfInstructionBudget = 2800;

    /// <summary>A shader compiled for Direct3D 11 (its bytecode is a DXBC container; ps_3_0 bytecode is a bare token stream).</summary>
    public static bool IsDirect3D11(byte[]? code) => code is { Length: > 4 } && code[0] == 'D' && code[1] == 'X' && code[2] == 'B' && code[3] == 'C';

    /// <summary>How many instructions a ps_3_0 shader holds (its defs and comments aside).</summary>
    public static int Instructions(byte[] code)
    {
        int count = 0;
        for (int i = 1; i < code.Length / 4;)
        {
            uint token = BitConverter.ToUInt32(code, i * 4);
            uint op = token & 0xFFFF;
            if (op == 0xFFFF) break;                                               // end
            if (op == 0xFFFE) { i += 1 + (int)((token >> 16) & 0x7FFF); continue; }  // comment
            if (op != 0x51 && op != 0x1F) count++;                                  // not def, not dcl
            i += 1 + (int)((token >> 24) & 0x0F);
        }
        return count;
    }

    static readonly Dictionary<string, (DateTime Written, SkinInfo Info)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every skin in the folder, compiled (once per change of the file); with <paramref name="compile"/> false, the ones
    /// that need no compiling. The lyric styles are kept in the same folder but listed on their own (<paramref name="lyrics"/>).
    /// </summary>
    public static IReadOnlyList<SkinInfo> List(bool compile = true, bool lyrics = false)
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "*.hlsl")
            .Where(path => KindOfFile(Path.GetFileName(path)) == SkinKind.Lyrics == lyrics)
            .Select(path => Load(Path.GetFileName(path), compile))
            .OfType<SkinInfo>()
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Every skin in the folder without compiling any: one never compiled here comes with what its header says and
    /// <see cref="SkinInfo.Pending"/>. A big skin compiles for ten seconds and more, and the settings listed nothing at all
    /// until every one was done.
    /// </summary>
    public static IReadOnlyList<SkinInfo> ListNow()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "*.hlsl")
            .Select(path => Path.GetFileName(path))
            .Where(file => KindOfFile(file) != SkinKind.Lyrics)
            .Select(file => Load(file, compile: false) ?? Waiting(file))
            .OfType<SkinInfo>()
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static SkinInfo? Waiting(string file)
    {
        try
        {
            var source = File.ReadAllText(Path.Combine(Folder, file));
            var (name, author, description) = Header(file, source);
            return new SkinInfo(file, name, author, description, KindOf(source), null, null, HeadroomOf(source), FeaturesOf(source), Pending: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// One skin by its file name; null when the file is gone. With <paramref name="compile"/> false, also null
    /// when it would have to be compiled (compiling one can take seconds): the UI thread asks that way, and
    /// compiles on a pool thread when it gets nothing.
    /// </summary>
    public static SkinInfo? Load(string file, bool compile = true)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        var path = Path.Combine(Folder, Path.GetFileName(file));
        if (!File.Exists(path)) return null;
        var written = File.GetLastWriteTimeUtc(path);
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var hit) && hit.Written == written) return hit.Info;
        }
        string source;
        try
        {
            source = File.ReadAllText(path);
        }
        catch (IOException ex)
        {
            return new SkinInfo(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path), "", "", SkinKind.Progress, null, ex.Message);
        }
        var info = Read(Path.GetFileName(path), source, compile);
        if (info == null) return null;
        if (info.Error != null) Log.Error($"Skin '{info.File}' did not compile: {info.Error}");
        lock (Cache) Cache[path] = (written, info);
        return info;
    }

    /// <summary>Copies a skin into the folder once it compiles; otherwise says why not.</summary>
    public static SkinInfo Import(string path)
    {
        var info = Read(Path.GetFileName(path), File.ReadAllText(path))!;
        if (!info.Works) return info;
        Directory.CreateDirectory(Folder);
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name) + ".hlsl";
        File.Copy(path, Path.Combine(Folder, name), overwrite: true);
        // A skin with layers brings the folder of its pictures along, when it sits beside it (a lyric style, its fonts too).
        var assets = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
        if (info.Files.Count > 0 && Directory.Exists(assets) && !SameFolder(assets, AssetFolder(name)))
        {
            var into = AssetFolder(name);
            Directory.CreateDirectory(into);
            foreach (var file in Directory.EnumerateFiles(assets))
                File.Copy(file, Path.Combine(into, Path.GetFileName(file)), overwrite: true);
        }
        Log.Info($"Skin imported: {name}");
        return Load(name)!;
    }

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public static void Delete(string file)
    {
        var path = Path.Combine(Folder, Path.GetFileName(file));
        if (File.Exists(path)) File.Delete(path);
        // Its layers' folder goes with it (only ever a folder named after the skin, inside the skins folder).
        var assets = AssetFolder(file);
        if (Path.GetFileNameWithoutExtension(file).Length > 0 && Directory.Exists(assets)) Directory.Delete(assets, recursive: true);
        lock (Cache) Cache.Remove(path);
    }

    /// <summary>Writes the sample skins that ship with MusicBar into the folder (a skin of the same name is left alone).</summary>
    public static int InstallSamples() => InstallSamples("MusicBar.Skins.");

    /// <summary>The same for the sample lyric styles, with the folders of their pictures and fonts.</summary>
    public static int InstallLyricSamples() => InstallSamples("MusicBar.LyricSkins.");

    /// <returns>How many skins were added (their pictures and fonts aside).</returns>
    static int InstallSamples(string prefix)
    {
        int added = 0;
        var assembly = Assembly.GetExecutingAssembly();
        // Pictures first, as when one is downloaded: a style never shows up without them.
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
                     .OrderBy(n => n.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)))
        {
            var target = Path.Combine(Folder, resource[prefix.Length..]);
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var file = File.Create(target);
            stream.CopyTo(file);
            if (target.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)) added++;
        }
        return added;
    }

    /// <summary>A skin read from its text rather than from the folder (a gallery tile's preview); compiles when it has to.</summary>
    public static SkinInfo FromSource(string file, string source) => Read(file, source)!;

    /// <summary>What the header says of the skin: its name (else the file's), who made it, and the line about it.</summary>
    static (string Name, string Author, string Description) Header(string file, string source)
    {
        string name = Path.GetFileNameWithoutExtension(file), author = "", description = "";
        foreach (var raw in source.Split('\n').Take(40))
        {
            var line = raw.Trim();
            if (!line.StartsWith("//!", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            var key = line[3..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "name": name = value; break;
                case "author": author = value; break;
                case "description": description = value; break;
            }
        }
        return (name, author, description);
    }

    /// <summary>Reads the header ("//! name: ...") and compiles the shader (null when it isn't kept and <paramref name="compile"/> is false).</summary>
    static SkinInfo? Read(string file, string source, bool compile = true)
    {
        var (name, author, description) = Header(file, source);
        string? error = null;
        var kind = KindOf(source);
        if (kind == SkinKind.Lyrics)
        {
            var lyrics = LyricSkinSpec.Parse(source);
            byte[]? code = null;
            // With no Direct3D 11 to run it, a shader isn't compiled: the texts and pictures show without it.
            if (lyrics.HasMain && _target11 != null)
            {
                code = Kept(source) ?? (compile ? CompileKept(source, out error) : null);
                if (code == null && !compile) return null;
            }
            byte[]? mover = null;
            if (lyrics.HasLetter && error == null)
            {
                mover = Mover(source, compile, out error);
                if (mover == null && !compile) return null;
            }
            // Nothing on the stage and nothing to paint it: what is wrong with its lines is why.
            if (!lyrics.HasMain && lyrics.Elements.Count == 0) error = string.Join("\n", lyrics.Problems);
            return new SkinInfo(file, name, author, description, kind, code, error, 0, FeaturesOf(source), lyrics, mover);
        }
        var bytecode = Kept(source) ?? (compile ? CompileKept(source, out error) : null);
        if (bytecode == null && !compile) return null;
        return new SkinInfo(file, name, author, description, kind, bytecode, error, HeadroomOf(source), FeaturesOf(source));
    }

    /// <summary>What a skin is for, from its header's "//! kind: ..." (progress when it has none or one not known).</summary>
    public static SkinKind KindOf(string source)
    {
        foreach (var raw in source.Split('\n').Take(40))
        {
            var line = raw.Trim();
            if (!line.StartsWith("//!", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            if (colon < 0 || !line[3..colon].Trim().Equals("kind", StringComparison.OrdinalIgnoreCase)) continue;
            return ParseKind(line[(colon + 1)..]);
        }
        return SkinKind.Progress;
    }

    public static SkinKind ParseKind(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "visualizer" => SkinKind.Visualizer,
        "led" => SkinKind.Led,
        "skin" or "decor" or "decoration" => SkinKind.Decor,
        "lyrics" or "lyric" => SkinKind.Lyrics,
        _ => SkinKind.Progress,
    };

    /// <summary>The kind of a skin in the folder, read from its header alone (no compiling); progress when it can't be read.</summary>
    public static SkinKind KindOfFile(string file)
    {
        try
        {
            var path = Path.Combine(Folder, Path.GetFileName(file));
            if (!File.Exists(path)) return SkinKind.Progress;
            using var reader = new StreamReader(path);
            var head = new System.Text.StringBuilder();
            for (int i = 0; i < 40 && reader.ReadLine() is { } line; i++) head.Append(line).Append('\n');
            return KindOf(head.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SkinKind.Progress;
        }
    }

    static string KeptFolder => Path.Combine(AppPaths.DataDir, "Cache", "Skins");

    // Kept shaders are filed by what they were compiled for, not by the renderer chosen: a skin that stays a WPF
    // effect under Auto finds the very file 1.8.2 kept for it, so updating compiles nothing again. A skin with
    // headroom, or one using the 2.0 engine, is compiled with more around it, so it has keys of its own.
    static string WpfKey(string source)
    {
        var (prelude, entry) = Wrap(source, false);
        return $"{TargetWpf}-{Hash(prelude + entry)}";
    }

    static string? Direct3DKey(string source)
    {
        if (_target11 == null) return null;
        var (prelude, entry) = Wrap(source, true);
        return $"{_target11}-{Hash(prelude + entry)}";
    }

    static string KeptPath(string source, string key) => Path.Combine(KeptFolder,
        $"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..32]}-{key}.cso");

    /// <summary>The shader compiled from this source before, if it was kept, as the renderer chosen would compile it now.</summary>
    static byte[]? Kept(string source)
    {
        try
        {
            byte[]? Read(string? key) => key != null && File.Exists(KeptPath(source, key)) ? File.ReadAllBytes(KeptPath(source, key)) : null;
            if (KindOf(source) == SkinKind.Lyrics) return Read(Direct3DKey(source));
            if (_renderer == SkinRenderer.Wpf) return Read(WpfKey(source));
            if (_renderer == SkinRenderer.Direct3D11) return Read(Direct3DKey(source));
            // Auto: a 2.0 skin goes to Direct3D 11; others the WPF effect when it fits, else the Direct3D 11 shader.
            if (FeaturesOf(source) != null) return Read(Direct3DKey(source));
            var wpf = Read(WpfKey(source));
            return wpf != null && Instructions(wpf) <= WpfInstructionBudget ? wpf : Read(Direct3DKey(source));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Compiles a skin and keeps the shader by the source's checksum (and what the compiler was given), so it is
    /// compiled once, not at every start and every opening of the settings: some take two or three seconds,
    /// twenty skins took ten, and that froze the bar and the settings window (#17). Asked for by two at once (the bar
    /// putting a skin on, the settings listing it), it compiles once: the second waits and finds it kept.
    /// </summary>
    public static byte[]? CompileKept(string source, out string? error)
    {
        lock (Compiling.GetOrAdd(Hash(source), _ => new object())) return CompileOnce(source, out error);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Compiling = new();

    /// <summary>
    /// Compiling nobody waits for (the gallery's previews, the list in the settings) takes its turn here, two at a time for
    /// the whole app: a big skin takes a core for half a minute and 150 to 230 MB meanwhile, and with every part of the app
    /// compiling a few of its own the PC and the skin just chosen were both waiting. The chosen skin doesn't queue here.
    /// </summary>
    public static SemaphoreSlim InTurn { get; } = new(Math.Clamp(Environment.ProcessorCount / 4, 1, 2));

    static readonly SemaphoreSlim Chosen = new(3);

    /// <summary>
    /// A skin just chosen and never compiled here. Chosen quickly one after another, three are made ready at once; one still
    /// waiting its turn when another is chosen (<paramref name="wanted"/> says no by then) is dropped, and null comes back:
    /// every click used to start a compile of its own, all of them side by side.
    /// </summary>
    public static async System.Threading.Tasks.Task<SkinInfo?> LoadChosenAsync(string file, Func<bool> wanted)
    {
        await Chosen.WaitAsync();
        try
        {
            return wanted() ? await System.Threading.Tasks.Task.Run(() => Load(file)) : null;
        }
        finally
        {
            Chosen.Release();
        }
    }

    static byte[]? CompileOnce(string source, out string? error)
    {
        var kept = Kept(source);
        error = null;
        if (kept != null) return kept;
        var bytecode = Compile(source, out error);
        var key = IsDirect3D11(bytecode) ? Direct3DKey(source) : WpfKey(source);
        if (bytecode != null && key != null) Keep(KeptPath(source, key), bytecode);
        return bytecode;
    }

    /// <summary>Writes a compiled shader to the cache: aside first and moved in, so a half-written one is never read back.</summary>
    internal static void Keep(string path, byte[] bytecode)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var aside = path + "." + Environment.CurrentManagedThreadId + ".tmp";
            File.WriteAllBytes(aside, bytecode);
            File.Move(aside, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Put after every skin: the real entry point. It hands the skin's main the point it would be
    /// at on the whole bar, so a bar cut into stretches between the icons is one skin across them
    /// all (musicbarSpan: where this stretch starts along the bar, and its share of it).
    /// </summary>
    const string Entry = """

        #line 1 "musicbar"
        float4 musicbarMain(float2 uv : TEXCOORD) : COLOR { return main(float2(musicbarSpan.x + uv.x * musicbarSpan.y, uv.y)); }
        """;

    /// <summary>
    /// The entry point for Direct3D 11: the vertex shader hands over the texture coordinate first and the
    /// position after it, so a skin whose own main takes only the coordinate still lines up with it.
    /// </summary>
    const string Entry11 = """

        #line 1 "musicbar"
        float4 musicbarMain(float2 uv : TEXCOORD0, float4 musicbarPosition : SV_Position) : SV_Target { return main(float2(musicbarSpan.x + uv.x * musicbarSpan.y, uv.y)); }
        """;

    /// <summary>
    /// The entry point of a skin with headroom: y measured on the bar too, so it runs past 0 or 1 above the
    /// taskbar (rise(uv) &gt; 1 there) when the part being drawn is the headroom. A bar never told where it is
    /// (musicbarBar all 0) is the whole part.
    /// </summary>
    const string HeadroomEntry = """

        #line 1 "musicbar"
        float4 musicbarMain(float2 uv : TEXCOORD) : COLOR { float musicbarH = musicbarBar.y > 0 ? musicbarBar.y : 1; return main(float2(musicbarSpan.x + uv.x * musicbarSpan.y, (uv.y - musicbarBar.x) / musicbarH)); }
        """;

    const string HeadroomEntry11 = """

        #line 1 "musicbar"
        float4 musicbarMain(float2 uv : TEXCOORD0, float4 musicbarPosition : SV_Position) : SV_Target { float musicbarH = musicbarBar.y > 0 ? musicbarBar.y : 1; return main(float2(musicbarSpan.x + uv.x * musicbarSpan.y, (uv.y - musicbarBar.x) / musicbarH)); }
        """;

    /// <summary>
    /// Compiles a skin as a pixel shader (ps_3_0, or ps_2_0 where the GPU has nothing newer; or shader model 5
    /// once skins go to Direct3D 11), with the prelude in front and line numbers that still point into the
    /// skin's own file.
    /// </summary>
    public static byte[]? Compile(string source, out string? error)
    {
        if (KindOf(source) == SkinKind.Lyrics) return Compile(source, true, out error);
        if (_renderer != SkinRenderer.Auto) return Compile(source, _renderer == SkinRenderer.Direct3D11, out error);
        // Auto: a skin using the 2.0 engine (its previous frame, the cover, bloom) only has them on Direct3D 11.
        if (FeaturesOf(source) != null && _target11 != null) return Compile(source, true, out error);
        // Otherwise WPF's effect when the skin fits it (lighter: no second graphics device), Direct3D 11 when it
        // doesn't compile for ps_3_0 (out of registers) or is longer than a card may take.
        var wpf = Compile(source, false, out var wpfError);
        if (wpf != null && Instructions(wpf) <= WpfInstructionBudget)
        {
            error = null;
            return wpf;
        }
        var d3d = Compile(source, true, out var d3dError);
        if (d3d != null)
        {
            error = null;
            return d3d;
        }
        // Not for either: shader model 5's complaint is about the skin itself, not about ps_3_0's limits.
        error = d3dError ?? wpfError;
        return wpf;
    }

    /// <summary>The same, for the target asked for whichever is in use (for comparing the two).</summary>
    public static byte[]? Compile(string source, bool direct3D11, out string? error)
    {
        bool headroom = HeadroomOf(source) > 0 || FeaturesOf(source) != null || KindOf(source) == SkinKind.Lyrics;
        var (_, entry) = Wrap(source, direct3D11);
        var wrapped = Compile(source + entry, "musicbarMain", direct3D11, out error);
        // A main of another shape won't take the entry point; on its own, its errors are its own. Never for a skin
        // with headroom: without the entry its y isn't measured on the bar, and the part above the taskbar would show
        // the bar stretched. When the entry doesn't fit (ps_3_0 out of temp registers, a few more than the bare main
        // needs), that error stands and Auto takes Direct3D 11.
        if (wrapped != null || headroom) return wrapped;
        return Compile(source, "main", direct3D11, out error);
    }

    static string TargetWpf => _target ??= RenderCapability.IsPixelShaderVersionSupported(3, 0) ? "ps_3_0" : "ps_2_0";

    static string? _target;

    /// <summary>
    /// What a compiled skin depends on besides its own file: the renderer chosen, the shader models and the code
    /// put around it. (Kept shaders say which kind they are by their bytes: see <see cref="IsDirect3D11"/>.)
    /// </summary>
    public static string CompilerKey => _compilerKey ??= _renderer switch
    {
        SkinRenderer.Wpf => $"{TargetWpf}-{Hash(Prelude + Entry)}",
        SkinRenderer.Direct3D11 => $"{_target11}-{Hash(Prelude11 + Entry11)}",
        _ => $"auto-{TargetWpf}-{_target11}-{Hash(Prelude + Entry + Prelude11 + Entry11)}",
    };

    static string Hash(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();

    static string? _compilerKey;

    static byte[]? Compile(string source, string entry, bool direct3D11, out string? error, string? model = null)
    {
        error = null;
        var target = model ?? (direct3D11 ? _target11 ?? "ps_5_0" : TargetWpf);
        var (prelude, _) = Wrap(source, direct3D11);
        var text = Encoding.UTF8.GetBytes(prelude + "#line 1 \"skin\"\n" + source);
        // Shader model 5 takes the older syntax skins are written in (COLOR, TEXCOORD) only when asked to.
        uint flags = OptimizationLevel3 | (direct3D11 ? BackwardsCompatibility : 0);
        try
        {
            int hr = D3DCompile(text, (IntPtr)text.Length, "skin", IntPtr.Zero, IntPtr.Zero, entry, target,
                flags, 0, out var code, out var errors);
            if (hr < 0 || code == null)
            {
                error = errors != null ? BlobText(errors) : $"0x{hr:X8}";
                return null;
            }
            var bytes = new byte[(int)code.GetBufferSize()];
            Marshal.Copy(code.GetBufferPointer(), bytes, 0, bytes.Length);
            return bytes;
        }
        catch (DllNotFoundException)
        {
            error = "d3dcompiler_47.dll is missing";
            return null;
        }
    }

    static string BlobText(ID3DBlob blob)
    {
        var text = Marshal.PtrToStringAnsi(blob.GetBufferPointer(), (int)blob.GetBufferSize()) ?? "";
        // "skin(12,5): error X3004: undeclared identifier 'foo'" → "line 12: undeclared identifier 'foo'"
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase))
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"^.*?\((\d+),\d+(?:-\d+)?\):\s*error\s+X\d+:\s*", "line $1: "))
            .Take(3);
        var joined = string.Join("\n", lines);
        return joined.Length > 0 ? joined : text.Trim();
    }

    const uint OptimizationLevel3 = 1 << 15;
    const uint BackwardsCompatibility = 1 << 12;

    /// <summary>Compiles HLSL MusicBar wrote itself (the Direct3D 11 vertex shader); throws with the compiler's words.</summary>
    internal static byte[] CompileOwn(string source, string entry, string target)
    {
        var text = Encoding.UTF8.GetBytes(source);
        int hr = D3DCompile(text, (IntPtr)text.Length, "musicbar", IntPtr.Zero, IntPtr.Zero, entry, target,
            OptimizationLevel3, 0, out var code, out var errors);
        if (hr < 0 || code == null) throw new InvalidOperationException(errors != null ? BlobText(errors) : $"0x{hr:X8}");
        var bytes = new byte[(int)code.GetBufferSize()];
        Marshal.Copy(code.GetBufferPointer(), bytes, 0, bytes.Length);
        return bytes;
    }

    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ID3DBlob
    {
        [PreserveSig] IntPtr GetBufferPointer();
        [PreserveSig] IntPtr GetBufferSize();
    }

    [DllImport("d3dcompiler_47.dll")]
    static extern int D3DCompile(byte[] source, IntPtr size, string name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target,
        uint flags1, uint flags2, out ID3DBlob code, out ID3DBlob errors);
}
