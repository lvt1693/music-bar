using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MusicBar.Infrastructure;

namespace MusicBar.Services;

/// <summary>What a "//! text:" line shows: a lyric line (the one being sung or one near it), the words being sung, the romanization, the song's name, or fixed words.</summary>
public enum LyricWhat { Line, Word, Sub, Title, Artist, Literal }

/// <summary>Where an element is drawn: behind what the shader paints, in front of it, or handed to the shader to paint (lyrics(uv)).</summary>
public enum LyricPlace { Back, Front, Shader }

public enum LyricShow { Always, Singing, Break, Start, Paused }

/// <summary>What moves or lights as one: the whole line, each word, each letter.</summary>
public enum LyricBy { All, Word, Char }

public enum LyricMotion { None, Fade, Rise, Drop, Left, Right, Pop, Grow, Shrink, Flip, Spin, Scatter, Type, Fall }

/// <summary>How the sung part takes its colour: filling from the left, a word or a letter at a time, or not at all.</summary>
public enum LyricSing { None, Fill, Word, Char }

/// <summary>How a line comes in or goes out; <paramref name="AsSung"/>: each word (or letter) as it is sung, not one after another at the start.</summary>
public readonly record struct LyricMove(LyricMotion Kind, double Seconds, LyricBy By, bool AsSung = false);

/// <summary>
/// Where the pieces of a text come from or go to: a place on the stage (x as a share of it, y from the taskbar's edge),
/// how far round it they are spread (DIPs), and their size there (1 as on the line).
/// </summary>
public sealed record LyricFar(double X, double Y, double Width, double Height, double Scale);

/// <summary>A colour: fixed, or one of the three from the song's cover (Cover 'A', 'B' or 'C', with the alpha in Argb).</summary>
public readonly record struct LyricColor(char Cover, uint Argb)
{
    public static readonly LyricColor White = new('\0', 0xFFFFFFFF);
    public bool Clear => Argb >> 24 == 0;
}

/// <summary>A text's paint: one colour, or a gradient down its height (across its width with <paramref name="Across"/>).</summary>
public sealed record LyricPaint(IReadOnlyList<LyricColor> Stops, bool Across = false)
{
    public static readonly LyricPaint White = new([LyricColor.White]);
    public bool Clear => Stops.All(s => s.Clear);

    // The lists are compared by what is in them, so two lines written alike share their picture.
    public bool Equals(LyricPaint? other) => other is not null && Across == other.Across && Stops.SequenceEqual(other.Stops);
    public override int GetHashCode() => Stops.Aggregate(Across ? 1 : 0, HashCode.Combine);
}

public sealed record LyricEdge(double Size, LyricColor Color);

public sealed record LyricShadow(double X, double Y, double Blur, LyricColor Color);

/// <summary>One thing on a lyric style's stage: a text or a picture, in the order the file lists them.</summary>
public abstract record LyricElement
{
    public LyricPlace Place { get; init; } = LyricPlace.Front;
    public LyricShow Show { get; init; }
}

/// <summary>A "//! text:" line (docs/lyrics.md). Sizes and places are in DIPs; y is measured from the taskbar's edge out.</summary>
public sealed record LyricTextSpec : LyricElement
{
    public LyricWhat What { get; init; }
    /// <summary>For a line: 0 the one being sung, 1 the next, -1 the last one.</summary>
    public int Step { get; init; }
    public string Literal { get; init; } = "";
    /// <summary>For the words being sung: how many show together.</summary>
    public int Count { get; init; } = 1;

    public double X { get; init; } = 0.5;
    public double Y { get; init; } = double.NaN;
    /// <summary>Which side of the text sits at x: -1 its left, 0 its middle, 1 its right.</summary>
    public int Align { get; init; }
    public double Size { get; init; } = 32;
    public double Width { get; init; } = 0.94;
    public int Lines { get; init; } = 1;
    public double Spacing { get; init; }
    public double Leading { get; init; } = 1.1;
    public double Rotate { get; init; }
    public double Arc { get; init; }
    public (double X, double Y, double Turn) Random { get; init; }

    public string Font { get; init; } = "user";
    public int Weight { get; init; } = 700;
    public bool Italic { get; init; }
    /// <summary>1 all capitals, -1 all small.</summary>
    public int Case { get; init; }
    public LyricPaint Color { get; init; } = LyricPaint.White;
    public LyricPaint Sung { get; init; } = LyricPaint.White;
    public LyricPaint Now { get; init; } = LyricPaint.White;
    public LyricEdge? Outline { get; init; }
    public LyricEdge? Glow { get; init; }
    public LyricShadow? Shadow { get; init; }
    public LyricEdge? SungOutline { get; init; }
    public LyricEdge? SungGlow { get; init; }
    public double Opacity { get; init; } = 1;
    public string Blend { get; init; } = "normal";

    public LyricSing Sing { get; init; }
    public double Jump { get; init; }
    public double Pop { get; init; }
    public LyricBy By { get; init; } = LyricBy.Word;
    public double Wave { get; init; }
    public double WavePeriod { get; init; } = 2;
    public double Shake { get; init; }
    public double Beat { get; init; }
    public LyricMove In { get; init; } = new(LyricMotion.Fade, 0.3, LyricBy.All);
    public LyricMove Out { get; init; } = new(LyricMotion.Fade, 0.2, LyricBy.All);
    public LyricFar? From { get; init; }
    public LyricFar? To { get; init; }
    /// <summary>How many seconds a line stays after its time, before it goes out.</summary>
    public double Stay { get; init; }
    /// <summary>It stays until the next line comes, however long the pause ("stay=next").</summary>
    public bool StaysOn { get; init; }
    /// <summary>The style's own letter() says where each of its letters is.</summary>
    public bool Moves { get; init; }
    /// <summary>The pieces wait in sight at <see cref="From"/> for their turn, from this many seconds before the line; negative: they don't.</summary>
    public double Hang { get; init; } = -1;
    /// <summary>Its letters leave their places by more than a step: the map glyph(uv) reads has to follow them.</summary>
    public bool Wanders => Moves || From != null || To != null || In.Kind == LyricMotion.Fall || Out.Kind == LyricMotion.Fall;

    /// <summary>Its look changes as it is sung.</summary>
    public bool Lights => Sing != LyricSing.None && (!Sung.Equals(Color) || !Now.Equals(Color) || SungGlow != Glow || SungOutline != Outline);

    /// <summary>The smallest piece of it that moves or lights by itself: what its picture is cut into.</summary>
    public LyricBy Grain
    {
        get
        {
            if (Moves || Arc != 0 || Wave != 0 || Shake != 0) return LyricBy.Char;
            var by = LyricBy.All;
            void Need(LyricBy b) { if (b > by) by = b; }
            if (In.Kind != LyricMotion.None) Need(In.Kind == LyricMotion.Type ? LyricBy.Char : In.By);
            if (Out.Kind != LyricMotion.None) Need(Out.Kind == LyricMotion.Type ? LyricBy.Char : Out.By);
            if (Jump != 0 || Pop != 0) Need(By);
            if (Sing == LyricSing.Word || (Sing == LyricSing.Fill && !Now.Equals(Sung))) Need(LyricBy.Word);
            if (Sing == LyricSing.Char) Need(LyricBy.Char);
            return by;
        }
    }

    /// <summary>It moves by itself all the time (a wave, a shake, the beat), not only when the singing moves on.</summary>
    public bool Restless => Wave != 0 || Shake != 0 || Beat != 0;
}

public enum LyricFollow { None, Progress, Word, Sung }

public enum LyricHug { None, Line, Next, Word }

public enum LyricRestart { None, Line, Word }

/// <summary>A "//! layer:" line of a lyric style: a skin's layer (<see cref="SkinLayerSpec"/>) that can also stand on the word being sung, start over with each line, or be stretched round the line.</summary>
public sealed record LyricLayerSpec : LyricElement
{
    public required SkinLayerSpec Base { get; init; }
    /// <summary>Its x and y as written, 0 when they aren't (for a layer that follows the words they are a shift).</summary>
    public double ShiftX { get; init; }
    public double ShiftY { get; init; }
    public LyricFollow Follow { get; init; }
    public double Hop { get; init; } = 16;
    public LyricRestart Restart { get; init; }
    public bool Loop { get; init; } = true;
    public LyricHug Hug { get; init; }
    public double PadX { get; init; } = 18;
    public double PadY { get; init; } = 10;
    /// <summary>Its corners kept as they are when it is stretched, in its own units (a picture's pixels): left, top, right, bottom.</summary>
    public (int Left, int Top, int Right, int Bottom) Slice { get; init; }
}

/// <summary>
/// What a lyric style's header asks for ("//! kind: lyrics", docs/lyrics.md): the stage above the taskbar, and the texts
/// and pictures on it in the order they are listed. Lines it can't make sense of are said in <see cref="Problems"/> (with
/// their number in the file) and left out; the rest still works.
/// </summary>
public sealed record LyricSkinSpec(double Width, double Height, bool Centered, IReadOnlyList<LyricElement> Elements, IReadOnlyList<string> Problems, bool HasMain)
{
    /// <summary>Its shader asks which letter a point is on (glyph(uv)): the map of them is only drawn then.</summary>
    public bool ReadsGlyphs { get; init; }

    /// <summary>It has a letter() of its own, for the texts marked "move".</summary>
    public bool HasLetter { get; init; }

    /// <summary>Its code asks where its texts are (textBox(i) and the like): they are measured only then.</summary>
    public bool ReadsTexts { get; init; }

    /// <summary>Its code asks where single letters are (letterBox(i, n), textLetters(i)).</summary>
    public bool ReadsLetters { get; init; }

    /// <summary>
    /// Its stage goes on down into the taskbar ("//! stage: 460x170 player bar"), over the empty stretch where the
    /// lyrics are when nothing is above it: an input box under a chat, a keyboard under falling notes.
    /// </summary>
    public bool OnBar { get; init; }

    /// <summary>It is on the taskbar and nowhere else ("//! stage: 460x0 bar"): with nothing above it, nothing up there can hide it.</summary>
    public bool OnlyOnBar => OnBar && Height <= 0;

    /// <summary>A text's y for "y=bar": the middle of the taskbar, however thick it is.</summary>
    public const double BarMiddle = -10000;

    public const int MaxTexts = 8, MaxLayers = SkinLayerSpec.Max;

    /// <summary>A stage as wide as the screen asks for this much; the window cuts it to the screen.</summary>
    public const double FullWidth = 8000;

    public bool FullScreenWide => Width >= FullWidth;

    /// <summary>It moves with the sound (its shader may read it, or something swells on the beat), so there has to be listening.</summary>
    public bool Listens => HasMain || HasLetter || Texts.Any(t => t.Beat != 0) || Layers.Any(l => l.Base.Beat != 0);

    public IEnumerable<LyricTextSpec> Texts => Elements.OfType<LyricTextSpec>();
    public IEnumerable<LyricLayerSpec> Layers => Elements.OfType<LyricLayerSpec>();

    /// <summary>The files it is shared with: its pictures and its own fonts, each once.</summary>
    public IReadOnlyList<string> Files => Layers.Select(l => l.Base.File)
        .Concat(Texts.Where(t => IsFontFile(t.Font)).Select(t => Path.GetFileName(t.Font)))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static bool IsFontFile(string font) => font.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || font.EndsWith(".otf", StringComparison.OrdinalIgnoreCase);

    static readonly Regex Main = new(@"\bmain\s*\(", RegexOptions.Compiled);
    static readonly Regex Endless = new(@"\b(while|do)\b", RegexOptions.Compiled);
    static readonly Regex LetterFunction = new(@"\bvoid\s+letter\s*\(", RegexOptions.Compiled);
    static readonly Regex TextCalls = new(@"\btext(Box|Shown|Line|Age|Left|Since)\s*\(", RegexOptions.Compiled);
    static readonly Regex LetterCalls = new(@"\b(letterBox|textLetters)\s*\(", RegexOptions.Compiled);
    static readonly Regex Comments = new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    public static LyricSkinSpec Parse(string source)
    {
        double width = 900, height = 120;
        bool centered = true, onBar = false;
        var elements = new List<LyricElement>();
        var problems = new List<string>();
        int number = 0, texts = 0, layers = 0;
        foreach (var raw in source.Split('\n'))
        {
            number++;
            var line = raw.Trim().TrimStart('\uFEFF');
            if (!line.StartsWith("//!", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            var key = (colon < 0 ? line[3..] : line[3..colon]).Trim().ToLowerInvariant();
            var value = colon < 0 ? "" : line[(colon + 1)..].Trim();
            // Everything past the first 40 lines goes unread, here as in a skin; a lyric line there is worth a word.
            if (number > 40)
            {
                if (key is "text" or "layer" or "stage") problems.Add(Loc.T("LyrSkin_TooFarDown", number));
                continue;
            }
            int at = number;
            void Problem(string id, params object[] args) => problems.Add(Loc.T("LyrSkin_AtLine", at, Loc.T(id, args)));
            switch (key)
            {
                case "stage":
                    ParseStage(value, ref width, ref height, ref centered, ref onBar, Problem);
                    break;
                case "text":
                    if (texts >= MaxTexts) Problem("LyrSkin_TooManyTexts", MaxTexts);
                    else if (ParseText(value, Problem) is { } text)
                    {
                        elements.Add(text);
                        texts++;
                    }
                    break;
                case "layer":
                    if (layers >= MaxLayers) Problem("LyrSkin_TooManyLayers", MaxLayers);
                    else if (ParseLayer(value, Problem) is { } layer)
                    {
                        elements.Add(layer);
                        layers++;
                    }
                    break;
            }
        }
        var code = Comments.Replace(source, " ");
        bool main = Main.IsMatch(code);
        bool letter = LetterFunction.IsMatch(code), moved = elements.Any(e => e is LyricTextSpec { Moves: true });
        if (elements.Count == 0 && !main) problems.Add(Loc.T("LyrSkin_Nothing"));
        if (moved && !letter) problems.Add(Loc.T("LyrSkin_NoLetter"));
        if (letter && !moved) problems.Add(Loc.T("LyrSkin_NothingMoves"));
        // Nothing can stop a letter() that never ends once it runs, so what could make one isn't run.
        if (letter && Endless.IsMatch(code))
        {
            problems.Add(Loc.T("LyrSkin_Endless"));
            letter = false;
        }
        return new LyricSkinSpec(width, height, centered, elements, problems, main)
        {
            ReadsGlyphs = main && code.Contains("glyph", StringComparison.Ordinal), HasLetter = letter && moved, OnBar = onBar,
            ReadsTexts = TextCalls.IsMatch(code) || LetterCalls.IsMatch(code), ReadsLetters = LetterCalls.IsMatch(code),
        };
    }

    delegate void Report(string id, params object[] args);

    static void ParseStage(string value, ref double width, ref double height, ref bool centered, ref bool onBar, Report problem)
    {
        var words = value.ToLowerInvariant().Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
        // Only a stage that goes on into the taskbar may have no height of its own.
        double least = words.Any(w => w is "bar" or "taskbar") ? 0 : 24;
        foreach (var word in words)
        {
            if (word is "center" or "centre" or "middle") centered = true;
            else if (word == "player") centered = false;
            else if (word is "bar" or "taskbar") onBar = true;
            else if (word.IndexOf('x') is var x and > 0)
            {
                var (w, h) = (word[..x], word[(x + 1)..]);
                if (w == "full") width = FullWidth;
                else if (Number(w) is { } n) width = Math.Clamp(n, 200, 1920);
                else problem("LyrSkin_Unknown", word, "stage: 900x120 center");
                if (Number(h) is { } m) height = Math.Clamp(m, least, 240);
                else problem("LyrSkin_Unknown", word, "stage: 900x120 center");
            }
            else problem("LyrSkin_Unknown", word, "stage: 900x120 center");
        }
    }

    static readonly string[] TextKeys =
    [
        "x", "y", "align", "size", "width", "lines", "spacing", "leading", "rotate", "arc", "random", "font", "weight", "italic", "case", "color",
        "sung", "now", "outline", "glow", "shadow", "sung-outline", "sung-glow", "opacity", "blend", "sing", "jump", "pop", "by", "wave", "shake",
        "beat", "in", "out", "from", "to", "hang", "stay", "move", "show", "count",
    ];

    static readonly string[] LayerKeys =
    [
        "x", "y", "size", "flip", "opacity", "blend", "speed", "across", "bob", "sway", "beat", "clock", "paused", "follow", "hop", "restart",
        "loop", "show", "hug", "pad", "slice",
    ];

    static readonly string[] Blends = ["normal", "add", "plus", "screen", "multiply", "overlay", "lighten", "darken"];

    static LyricTextSpec? ParseText(string value, Report problem)
    {
        var words = Split(value);
        if (words.Count == 0)
        {
            problem("LyrSkin_TextWhat");
            return null;
        }
        var what = words[0];
        var spec = new LyricTextSpec();
        var name = what.ToLowerInvariant();
        if (what.StartsWith('"')) spec = spec with { What = LyricWhat.Literal, Literal = what.Trim('"') };
        else if (name == "line") { }
        else if (name == "next") spec = spec with { Step = 1 };
        else if (name == "prev") spec = spec with { Step = -1 };
        else if (name.StartsWith("line", StringComparison.Ordinal) && int.TryParse(name[4..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var step) && Math.Abs(step) <= 4)
            spec = spec with { Step = step };
        else if (name == "word") spec = spec with { What = LyricWhat.Word };
        else if (name == "sub") spec = spec with { What = LyricWhat.Sub };
        else if (name == "title") spec = spec with { What = LyricWhat.Title };
        else if (name == "artist") spec = spec with { What = LyricWhat.Artist };
        else
        {
            problem("LyrSkin_TextWhat");
            return null;
        }

        var keys = Keys(words, TextKeys, problem, out var place);
        LyricPaint? sung = null, now = null;
        LyricSing? sing = null;
        LyricEdge? sungOutline = null, sungGlow = null;
        LyricShadow? shadow = new(0, 1.5, 3, new LyricColor('\0', 0x99000000));
        foreach (var (key, v) in keys)
        {
            var parts = v.Split(',');
            double Num(int i, double fallback, double min, double max)
            {
                if (i >= parts.Length) return fallback;
                if (Number(parts[i]) is { } n) return Math.Clamp(n, min, max);
                problem("LyrSkin_NotNumber", key, v);
                return fallback;
            }
            T Pick<T>(T fallback, params (string Word, T Value)[] options)
            {
                foreach (var (word, picked) in options)
                    if (v.Equals(word, StringComparison.OrdinalIgnoreCase)) return picked;
                problem("LyrSkin_NotOneOf", key, v, string.Join(", ", options.Select(o => o.Word)));
                return fallback;
            }
            LyricFar Far() => new(Num(0, 0.5, -2, 3), Num(1, 0, -400, 600), Num(2, 0, 0, 2000), Num(3, 0, 0, 400), Num(4, 1, 0, 6));
            switch (key)
            {
                case "x": spec = spec with { X = Num(0, 0.5, -1, 2) }; break;
                case "y": spec = spec with { Y = v.Equals("bar", StringComparison.OrdinalIgnoreCase) ? LyricSkinSpec.BarMiddle : Num(0, 0, -200, 400) }; break;
                case "align": spec = spec with { Align = Pick(0, ("left", -1), ("center", 0), ("right", 1)) }; break;
                case "size": spec = spec with { Size = Num(0, 32, 6, 200) }; break;
                case "width": spec = spec with { Width = Num(0, 0.94, 0.05, 1920) }; break;
                case "lines": spec = spec with { Lines = (int)Num(0, 1, 1, 3) }; break;
                case "count": spec = spec with { Count = (int)Num(0, 1, 1, 12) }; break;
                case "spacing": spec = spec with { Spacing = Num(0, 0, -20, 60) }; break;
                case "leading": spec = spec with { Leading = Num(0, 1.1, 0.5, 3) }; break;
                case "rotate": spec = spec with { Rotate = Num(0, 0, -180, 180) }; break;
                case "arc":
                    double arc = Num(0, 0, -20000, 20000);
                    spec = spec with { Arc = arc != 0 && Math.Abs(arc) < 60 ? Math.Sign(arc) * 60 : arc };
                    break;
                case "random": spec = spec with { Random = (Num(0, 0, 0, 1000), Num(1, 0, 0, 200), Num(2, 0, 0, 180)) }; break;
                case "font": spec = spec with { Font = IsFontFile(v) ? Path.GetFileName(v) : v }; break;
                case "weight": spec = spec with { Weight = (int)Num(0, 700, 100, 900) }; break;
                case "italic": spec = spec with { Italic = v.ToLowerInvariant() is not ("no" or "off" or "0") }; break;
                case "case": spec = spec with { Case = Pick(0, ("upper", 1), ("lower", -1), ("none", 0)) }; break;
                case "color": if (Paint(v, key, problem) is { } c) spec = spec with { Color = c }; break;
                case "sung": sung = Paint(v, key, problem); break;
                case "now": now = Paint(v, key, problem); break;
                case "outline": spec = spec with { Outline = Edge(v, key, 0, 12, problem) }; break;
                case "glow": spec = spec with { Glow = Edge(v, key, 0, 40, problem) }; break;
                case "sung-outline": sungOutline = Edge(v, key, 0, 12, problem) ?? new LyricEdge(0, default); break;
                case "sung-glow": sungGlow = Edge(v, key, 0, 40, problem) ?? new LyricEdge(0, default); break;
                case "shadow":
                    if (v.Equals("none", StringComparison.OrdinalIgnoreCase)) shadow = null;
                    else if (parts.Length >= 4 && One(parts[3]) is { } dark)
                        shadow = new LyricShadow(Num(0, 0, -40, 40), Num(1, 1.5, -40, 40), Num(2, 3, 0, 40), dark);
                    else problem("LyrSkin_BadColor", key, v);
                    break;
                case "opacity": spec = spec with { Opacity = Num(0, 1, 0, 1) }; break;
                case "blend": spec = spec with { Blend = Pick("normal", [.. Blends.Select(b => (b, b))]) }; break;
                case "sing": sing = Pick(LyricSing.None, ("fill", LyricSing.Fill), ("word", LyricSing.Word), ("char", LyricSing.Char), ("none", LyricSing.None)); break;
                case "jump": spec = spec with { Jump = Num(0, 0, -80, 80) }; break;
                case "pop": spec = spec with { Pop = Num(0, 0, -0.9, 3) }; break;
                case "by": spec = spec with { By = Pick(LyricBy.Word, ("word", LyricBy.Word), ("char", LyricBy.Char)) }; break;
                case "wave": spec = spec with { Wave = Num(0, 0, -60, 60), WavePeriod = Num(1, 2, 0.2, 60) }; break;
                case "shake": spec = spec with { Shake = Num(0, 0, 0, 30) }; break;
                case "beat": spec = spec with { Beat = Num(0, 0, 0, 1) }; break;
                case "in": spec = spec with { In = Move(v, spec.In, problem) }; break;
                case "out": spec = spec with { Out = Move(v, spec.Out, problem) }; break;
                case "from": spec = spec with { From = Far() }; break;
                case "to": spec = spec with { To = Far() }; break;
                case "move": spec = spec with { Moves = v.ToLowerInvariant() is not ("no" or "off" or "0") }; break;
                case "stay":
                    if (v.Equals("next", StringComparison.OrdinalIgnoreCase)) spec = spec with { StaysOn = true, Stay = 0 };
                    else spec = spec with { StaysOn = false, Stay = Num(0, 0, 0, 20) };
                    break;
                case "hang":
                    spec = spec with { Hang = v.ToLowerInvariant() switch { "yes" or "on" => 1, "no" or "off" => -1, _ => Num(0, 1, 0, 6) } };
                    break;
                case "show": spec = spec with { Show = ShowOf(v, problem) }; break;
            }
        }
        // "sung" follows "color" and "now" follows "sung" when they aren't said; a colour for the sung part is a reason to light it.
        var lit = sung ?? spec.Color;
        return spec with
        {
            Place = place ?? LyricPlace.Front,
            Sung = lit,
            Now = now ?? lit,
            SungOutline = sungOutline ?? spec.Outline,
            SungGlow = sungGlow ?? spec.Glow,
            Shadow = shadow,
            Sing = sing ?? (sung != null || now != null || sungOutline != null || sungGlow != null ? LyricSing.Fill : LyricSing.None),
        };
    }

    static LyricLayerSpec? ParseLayer(string value, Report problem)
    {
        var words = Split(value);
        if (words.Count == 0 || SkinLayerSpec.Parse(value) is not { } spec)
        {
            problem("LyrSkin_LayerWhat");
            return null;
        }
        if (Path.GetExtension(spec.File).ToLowerInvariant() is not (".json" or ".lottie" or ".svg" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp"))
        {
            problem("LyrSkin_LayerWhat");
            return null;
        }
        var keys = Keys(words, LayerKeys, problem, out var place);
        if (place == LyricPlace.Shader) problem("LyrSkin_LayerShader");
        var layer = new LyricLayerSpec { Base = spec, Place = place == LyricPlace.Back ? LyricPlace.Back : LyricPlace.Front };
        foreach (var (key, v) in keys)
        {
            var parts = v.Split(',');
            double Num(int i, double fallback, double min, double max) =>
                i < parts.Length && Number(parts[i]) is { } n ? Math.Clamp(n, min, max) : fallback;
            switch (key)
            {
                case "x": layer = layer with { ShiftX = Num(0, 0, -2000, 2000) }; break;
                case "y": layer = layer with { ShiftY = Num(0, 0, -400, 400) }; break;
                case "follow":
                    layer = layer with
                    {
                        Follow = v.ToLowerInvariant() switch { "word" => LyricFollow.Word, "sung" => LyricFollow.Sung, "progress" => LyricFollow.Progress, _ => LyricFollow.None },
                    };
                    if (layer.Follow == LyricFollow.None) problem("LyrSkin_NotOneOf", key, v, "word, sung, progress");
                    break;
                case "hop": layer = layer with { Hop = Num(0, 16, 0, 200) }; break;
                case "restart":
                    layer = layer with { Restart = v.ToLowerInvariant() switch { "line" => LyricRestart.Line, "word" => LyricRestart.Word, _ => LyricRestart.None } };
                    if (layer.Restart == LyricRestart.None) problem("LyrSkin_NotOneOf", key, v, "line, word");
                    break;
                case "loop": layer = layer with { Loop = v.ToLowerInvariant() is not ("no" or "off" or "0") }; break;
                case "show": layer = layer with { Show = ShowOf(v, problem) }; break;
                case "hug":
                    layer = layer with { Hug = v.ToLowerInvariant() switch { "line" => LyricHug.Line, "next" => LyricHug.Next, "word" => LyricHug.Word, _ => LyricHug.None } };
                    if (layer.Hug == LyricHug.None) problem("LyrSkin_NotOneOf", key, v, "line, next, word");
                    break;
                case "pad": layer = layer with { PadX = Num(0, 18, -100, 300), PadY = Num(1, Num(0, 10, -100, 100), -100, 100) }; break;
                case "slice":
                    int all = (int)Num(0, 0, 0, 4000);
                    layer = layer with { Slice = (all, (int)Num(1, all, 0, 4000), (int)Num(2, all, 0, 4000), (int)Num(3, all, 0, 4000)) };
                    break;
                case "blend" when !Blends.Contains(v.ToLowerInvariant()):
                    problem("LyrSkin_NotOneOf", key, v, string.Join(", ", Blends));
                    break;
            }
        }
        return layer;
    }

    /// <summary>The words of a line; a quoted piece is one word, quotes kept.</summary>
    static List<string> Split(string value)
    {
        var words = new List<string>();
        foreach (Match m in Regex.Matches(value, "\"[^\"]*\"|\\S+")) words.Add(m.Value);
        return words;
    }

    /// <summary>The "key=value" words after the first; anything else there is front, back or shader, or a problem.</summary>
    static List<(string Key, string Value)> Keys(List<string> words, string[] known, Report problem, out LyricPlace? place)
    {
        place = null;
        var keys = new List<(string, string)>();
        foreach (var word in words.Skip(1))
        {
            switch (word.ToLowerInvariant())
            {
                case "front": place = LyricPlace.Front; continue;
                case "back": place = LyricPlace.Back; continue;
                case "shader": place = LyricPlace.Shader; continue;
            }
            int eq = word.IndexOf('=');
            var key = (eq < 0 ? word : word[..eq]).ToLowerInvariant();
            if (key is "italic" or "move" && eq < 0 && known.Contains(key))
            {
                keys.Add((key, "yes"));
                continue;
            }
            if (eq < 0 || !known.Contains(key))
            {
                var near = known.Select(k => (Key: k, Distance: Distance(k, key))).OrderBy(k => k.Distance).First();
                if (near.Distance <= 2 && key.Length > 2) problem("LyrSkin_UnknownNear", word, near.Key);
                else problem("LyrSkin_UnknownKey", word);
                continue;
            }
            keys.Add((key, word[(eq + 1)..]));
        }
        return keys;
    }

    /// <summary>How many letters apart two short words are, to guess what a misspelt key meant.</summary>
    static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int before = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int kept = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), before + (a[i - 1] == b[j - 1] ? 0 : 1));
                before = kept;
            }
        }
        return row[b.Length];
    }

    static double? Number(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    /// <summary>One colour: #RGB, #RRGGBB, #RRGGBBAA, white, black, none, or A, B, C (the cover's), these with two more digits for how solid ("A80").</summary>
    static LyricColor? One(string text)
    {
        text = text.Trim();
        switch (text.ToLowerInvariant())
        {
            case "white": return LyricColor.White;
            case "black": return new LyricColor('\0', 0xFF000000);
            case "none" or "transparent": return new LyricColor('\0', 0);
        }
        bool Hex(string digits, out uint value) => uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        if (text.Length is 1 or 3 && char.ToUpperInvariant(text[0]) is 'A' or 'B' or 'C' && text[0] != '#')
        {
            uint solid = 255;
            if (text.Length == 3 && !Hex(text[1..], out solid)) return null;
            return new LyricColor(char.ToUpperInvariant(text[0]), solid << 24);
        }
        if (!text.StartsWith('#')) return null;
        var hex = text[1..];
        if (hex.Length is 3 or 4) hex = string.Concat(hex.Select(c => new string(c, 2)));
        if (hex.Length is not (6 or 8) || !Hex(hex, out var v)) return null;
        return new LyricColor('\0', hex.Length == 6 ? 0xFF000000 | v : (v & 0xFF) << 24 | v >> 8);
    }

    /// <summary>A colour, or a gradient: "x&gt;y" down the text, "x&gt;&gt;y" across it.</summary>
    static LyricPaint? Paint(string value, string key, Report problem)
    {
        bool across = value.Contains(">>", StringComparison.Ordinal);
        var stops = value.Split(across ? ">>" : ">").Select(One).ToList();
        if (stops.Count is 0 or > 6 || stops.Any(s => s == null))
        {
            problem("LyrSkin_BadColor", key, value);
            return null;
        }
        return new LyricPaint(stops.Select(s => s!.Value).ToList(), across);
    }

    /// <summary>"thickness,colour" of an outline or a glow; null for none.</summary>
    static LyricEdge? Edge(string value, string key, double min, double max, Report problem)
    {
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = value.Split(',');
        if (parts.Length == 2 && Number(parts[0]) is { } size && One(parts[1]) is { } color)
            return size <= 0 || color.Clear ? null : new LyricEdge(Math.Clamp(size, min, max), color);
        problem("LyrSkin_BadEdge", key, value);
        return null;
    }

    static LyricMove Move(string value, LyricMove fallback, Report problem)
    {
        var parts = value.ToLowerInvariant().Split(',');
        if (!Enum.TryParse<LyricMotion>(parts[0], ignoreCase: true, out var kind) || char.IsDigit(parts[0][0]))
        {
            problem("LyrSkin_NotOneOf", "in/out", parts[0], string.Join(", ", Enum.GetNames<LyricMotion>().Select(n => n.ToLowerInvariant())));
            return fallback;
        }
        double seconds = fallback.Seconds;
        if (parts.Length > 1)
        {
            if (Number(parts[1]) is { } s) seconds = Math.Clamp(s, 0, 4);
            else problem("LyrSkin_NotNumber", "in/out", value);
        }
        var by = LyricBy.All;
        bool asSung = false;
        if (parts.Length > 2)
        {
            if (parts[2] is "all" or "word" or "char") by = Enum.Parse<LyricBy>(parts[2], ignoreCase: true);
            else if (parts[2] == "sung") (by, asSung) = (parts.Length > 3 && parts[3] == "char" ? LyricBy.Char : LyricBy.Word, true);
            else problem("LyrSkin_NotOneOf", "in/out", parts[2], "all, word, char, sung");
        }
        return new LyricMove(seconds <= 0 ? LyricMotion.None : kind, seconds, by, asSung);
    }

    static LyricShow ShowOf(string value, Report problem)
    {
        if (Enum.TryParse<LyricShow>(value, ignoreCase: true, out var show) && !char.IsDigit(value[0])) return show;
        problem("LyrSkin_NotOneOf", "show", value, "always, singing, break, start, paused");
        return LyricShow.Always;
    }
}
