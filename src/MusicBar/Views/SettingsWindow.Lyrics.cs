using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBar.Infrastructure;
using MusicBar.Models;

namespace MusicBar.Views;

/// <summary>
/// The lyrics page's styles (<see cref="AboveStyles"/>): a frame with a made-up desktop and taskbar where the chosen
/// style, or the one under the pointer, plays a short demo song as it would on the screen, and a tile for each style
/// with its own small live preview. A click on a tile uses that style; its own options show under the tiles. The styles
/// people make (SettingsWindow.LyricSkins.cs) are tiles like the others, after them.
/// </summary>
public partial class SettingsWindow
{
    // The frame's desktop, in DIPs of a small screen: the taskbar along its bottom, the player at its right end. The
    // frame looks at part of it, as close as the style in it allows (the camera), always with the frame's proportions.
    const double SceneWidth = 1280, Aspect = 2.8, SceneHeight = SceneWidth / Aspect, SceneBar = 48, PlayerLeft = 800, PlayerRight = 1120;

    sealed class LyricStyleTile
    {
        public required AboveStyles.Entry Entry;
        public required Border Tile;
        /// <summary>The tile's screen; its style's view comes into it when the page first shows it (DressNextTile).</summary>
        public required Grid Screen;
        public IAboveLyrics? View;
        /// <summary>For a style from a file: what shows its view in the tile, close enough to read.</summary>
        public LyricsCloseUp? Close;
        public TaskbarLine? Line;
    }

    readonly List<LyricStyleTile> _lyricTiles = [];
    /// <summary>The frame's own view of each style shown in it so far; a style from a file is told by the file as it was read.</summary>
    readonly Dictionary<object, IAboveLyrics> _stageViews = [];
    SyncedLyrics _demoSong = null!;
    ImageSource? _demoCover;
    Color _demoAccent;
    LyricStyleTile? _lyricHovered;
    AboveStyles.Entry? _staged;
    Canvas _stageStrip = null!;
    StackPanel _stageSong = null!;
    Border _stageCover = null!;
    TaskbarLine _stageLine = null!;
    TextBlock _stageLabel = null!;
    Grid _stageFrame = null!;
    readonly TranslateTransform _camMove = new();
    readonly ScaleTransform _camZoom = new();
    double _camWidth = -1, _camLeft, _camToWidth, _camToLeft;
    long _camTick;

    void BuildLyricStyles()
    {
        _demoSong = AboveStyles.DemoSong();
        var (primary, _, art) = Overlay?.PreviewPalette() ?? DemoPalette();
        _demoAccent = primary;
        _demoCover = art;
        BuildLyricStage();
        foreach (var entry in AboveStyles.All) LyricStyleGrid.Children.Add(MakeLyricTile(entry));
        LyricStyleGrid.Columns = Math.Min(3, AboveStyles.All.Length);
        // Open on the page that holds the style in use (one from a file comes a moment later, when the files are listed).
        ShowLyricPage(Math.Max(0, _lyricTiles.FindIndex(t => t.Entry.IsOn(_s))) / LyricPageSize);
        BuildLyricSkinTiles(open: true);
        ApplyLyricOptions();
        ApplyLyricText();
        RefreshLyricStyles();
        // The demo song is sung in the app's language.
        Loc.Changed += OnLyricLanguage;
        Closed += (_, _) => Loc.Changed -= OnLyricLanguage;
    }

    void OnLyricLanguage()
    {
        _demoSong = AboveStyles.DemoSong();
        foreach (var view in _lyricTiles.Select(t => t.View).Concat(_stageViews.Values))
            if (view != null) DressPreview(view);
        ((TextBlock)_stageSong.Children[0]).Text = Loc.T("LyrDemo_Title");
        RefreshLyricStyles();
    }

    // ------------------------------------------------------------------ the frame

    void BuildLyricStage()
    {
        var scene = new Grid { Width = SceneWidth, Height = SceneHeight, ClipToBounds = true, Background = Wallpaper };

        var bar = new Grid { Height = SceneBar, VerticalAlignment = VerticalAlignment.Bottom, Background = TaskbarBrush };
        bar.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Background = Hairline });
        var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var glyph in new[] { "", "", "", "", "", "" })
            icons.Children.Add(Glyph(glyph, 19, new Thickness(13, 0, 13, 0), 0.8));
        bar.Children.Add(icons);

        // The player, where the lyrics are on the taskbar: the line when no style is above it, else the song.
        var player = new Grid { Width = PlayerRight - PlayerLeft, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(PlayerLeft, 0, 0, 0) };
        player.Children.Add(_stageCover = Cover(32, 6));
        _stageSong = new StackPanel { Margin = new Thickness(44, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _stageSong.Children.Add(new TextBlock { Text = Loc.T("LyrDemo_Title"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        _stageSong.Children.Add(new TextBlock { Text = Loc.T("LyrDemo_Artist"), FontSize = 12, Foreground = Brushes.White, Opacity = 0.6 });
        player.Children.Add(_stageSong);
        _stageLine = new TaskbarLine { FontSize = 16, Margin = new Thickness(44, 0, 0, 0) };
        player.Children.Add(_stageLine);
        bar.Children.Add(player);

        var tray = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 16, 0) };
        tray.Children.Add(Glyph("", 14, new Thickness(0, 0, 12, 0), 0.85));
        tray.Children.Add(Glyph("", 14, new Thickness(0, 0, 16, 0), 0.85));
        var clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        clock.Children.Add(new TextBlock { Text = DateTime.Now.ToString("HH:mm"), FontSize = 12.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right });
        clock.Children.Add(new TextBlock { Text = DateTime.Now.ToString("dd/MM/yyyy"), FontSize = 12, Foreground = Brushes.White, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Right });
        tray.Children.Add(clock);
        bar.Children.Add(tray);

        scene.Children.Add(bar);
        _stageStrip = new Canvas();
        scene.Children.Add(_stageStrip);

        // The label stays at the window's own size, out of the scaled scene, so it reads crisp.
        _stageLabel = new TextBlock
        {
            FontSize = 11, Margin = new Thickness(14, 11, 14, 0), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Foreground = Brushes.White, IsHitTestVisible = false,
        };
        // The scene moved and scaled by the camera (render transforms: no layout while it glides).
        scene.HorizontalAlignment = HorizontalAlignment.Left;
        scene.VerticalAlignment = VerticalAlignment.Top;
        scene.RenderTransform = new TransformGroup { Children = { _camMove, _camZoom } };
        _stageFrame = new Grid { ClipToBounds = true };
        _stageFrame.Children.Add(new Canvas { Children = { scene } });
        _stageFrame.Children.Add(_stageLabel);
        LyricStage.SizeChanged += (_, e) =>
        {
            // As tall as the frame's proportions say for its width; the scene's scale follows.
            double inner = Math.Max(0, e.NewSize.Width - 2);
            _stageFrame.Height = Math.Round(inner / Aspect);
            _stageFrame.Clip = new RectangleGeometry(new Rect(0, 0, inner, _stageFrame.Height), 9, 9);
            MoveCamera(0);
        };
        LyricStage.Child = _stageFrame;
    }

    /// <summary>
    /// Where the camera goes for a style: close on the player for the taskbar's line, close enough on a style above
    /// the taskbar to read it with the taskbar under it, the whole width for a wide one; centred on a centred style,
    /// else at the right end where the player is.
    /// </summary>
    static (double Width, double Left) CameraFor(AboveStyles.Entry entry, IAboveLyrics? view)
    {
        if (view == null) return (640, SceneWidth - 640);
        double width = Math.Clamp(Math.Max(view.Strip.Width + 80, (view.Strip.Height + SceneBar + 16) * Aspect), 640, SceneWidth);
        // Nearly the whole width anyway: the whole screen, so the taskbar isn't cut off at its clock.
        if (width > SceneWidth * 0.85) width = SceneWidth;
        // One that goes down into the taskbar is where the player leaves it room, centred or not.
        if (view.Centered && view is not LyricsSkinView { OnBar: true }) return (width, (SceneWidth - width) / 2);
        if (view is LyricsSkinView { OnlyOnBar: true }) return (width, SceneWidth - width);
        // Over the player: to the screen's right end (the player and the clock in view), but never past the strip's
        // left end (a strip wider than the player hangs off to the left of it).
        double stripLeft = PlayerRight - Math.Min(view.Strip.Width, SceneWidth);
        return (width, Math.Max(0, Math.Min(SceneWidth - width, stripLeft - 40)));
    }

    /// <summary>The camera eases to where it is going (a jump the first time); <paramref name="dt"/> in seconds.</summary>
    void MoveCamera(double dt)
    {
        if (_camToWidth <= 0) return;
        if (_camWidth < 0) (_camWidth, _camLeft) = (_camToWidth, _camToLeft);
        else if (dt > 0)
        {
            double k = 1 - Math.Exp(-dt * 7);
            _camWidth += (_camToWidth - _camWidth) * k;
            _camLeft += (_camToLeft - _camLeft) * k;
        }
        double frameWidth = _stageFrame.ActualWidth > 0 ? _stageFrame.ActualWidth : LyricStage.ActualWidth;
        if (frameWidth <= 0 || _camWidth <= 0) return;
        double zoom = frameWidth / _camWidth;
        _camMove.X = -_camLeft;
        _camMove.Y = -(SceneHeight - _camWidth / Aspect);
        _camZoom.ScaleX = _camZoom.ScaleY = zoom;
    }

    /// <summary>The frame shows a style: its view lined up as the overlay places it (<c>PlaceAbove</c>), or the line in the player.</summary>
    void Stage(AboveStyles.Entry entry)
    {
        if (_staged != null && Same(_staged, entry)) return;
        _staged = entry;
        _stageStrip.Children.Clear();
        bool onBar = entry.Make == null;
        _stageLine.Visibility = onBar ? Visibility.Visible : Visibility.Collapsed;
        _stageSong.Visibility = onBar ? Visibility.Collapsed : Visibility.Visible;
        _stageCover.HorizontalAlignment = HorizontalAlignment.Left;
        if (onBar)
        {
            (_camToWidth, _camToLeft) = CameraFor(entry, null);
            return;
        }
        if (!_stageViews.TryGetValue(KeyOf(entry), out var view))
        {
            view = entry.Make!();
            DressPreview(view);
            AboveStyles.Apply(view, _s, _demoAccent);
            _stageViews[KeyOf(entry)] = view;
        }
        var el = (FrameworkElement)view;
        double w = Math.Min(view.Strip.Width, SceneWidth), h = view.Strip.Height;
        el.Width = w;
        el.Height = h;
        double left = Math.Clamp(view.Centered ? (SceneWidth - w) / 2 : PlayerRight - w, 0, SceneWidth - w);
        if (view is LyricsSkinView { OnBar: true } skin)
        {
            // It goes on down into the taskbar, where the song's name was: the cover steps aside to the player's far end.
            const double from = PlayerLeft - 10, to = PlayerRight - 42;
            _stageSong.Visibility = Visibility.Collapsed;
            _stageCover.HorizontalAlignment = HorizontalAlignment.Right;
            if (skin.OnlyOnBar) el.Width = w = Math.Min(w, to - from);
            left = to - w;
            skin.SetBar(SceneBar, Math.Max(0, from - left), w);
            el.Height = h + skin.BarPart;
        }
        Canvas.SetLeft(el, left);
        Canvas.SetTop(el, SceneHeight - SceneBar - h);
        _stageStrip.Children.Add(el);
        (_camToWidth, _camToLeft) = CameraFor(entry, view);
    }

    static object KeyOf(AboveStyles.Entry entry) => entry.Skin ?? (object)entry.Value;

    static bool Same(AboveStyles.Entry a, AboveStyles.Entry b) => a.Value == b.Value && ReferenceEquals(a.Skin, b.Skin);

    /// <summary>The style in use; one from a file that isn't listed yet (or is gone) counts as the taskbar's, where the lyrics then are.</summary>
    AboveStyles.Entry LyricStyleInUse() => _lyricTiles.FirstOrDefault(t => t.Entry.IsOn(_s))?.Entry ?? AboveStyles.Of(_s.LyricsAbove);

    // ------------------------------------------------------------------ the tiles

    Border MakeLyricTile(AboveStyles.Entry entry)
    {
        var screen = new Grid { Height = 78, Margin = new Thickness(6, 6, 6, 0), Background = Wallpaper, ClipToBounds = true };
        screen.SizeChanged += (_, _) => screen.Clip = new RectangleGeometry(new Rect(screen.RenderSize), 5, 5);
        var bar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Background = TaskbarBrush, BorderBrush = Hairline, BorderThickness = new Thickness(0, 1, 0, 0) };
        screen.Children.Add(bar);
        TaskbarLine? line = null;
        if (entry.Make != null || entry.Skin != null)
        {
            // A sliver of taskbar the style will stand on; the style itself comes in when the page shows (DressNextTile).
            bar.Height = 10;
        }
        else
        {
            // On the taskbar: a taller taskbar, the line in its player.
            bar.Height = 28;
            var player = new Grid { Margin = new Thickness(0, 0, 10, 0), HorizontalAlignment = HorizontalAlignment.Right, Width = 150 };
            player.Children.Add(Cover(17, 3.5));
            line = new TaskbarLine { FontSize = 10.5, Margin = new Thickness(24, 0, 0, 0) };
            player.Children.Add(line);
            bar.Child = player;
        }

        var body = new StackPanel();
        body.Children.Add(screen);
        body.Children.Add(new TextBlock
        {
            Text = entry.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(9, 6, 9, 7),
        });
        var tile = new Border
        {
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Background = TileIdle,
            Cursor = Cursors.Hand,
            Child = body,
            Focusable = true,
        };
        System.Windows.Automation.AutomationProperties.SetName(tile, entry.Name);
        var item = new LyricStyleTile { Entry = entry, Tile = tile, Screen = screen, Line = line };
        tile.MouseLeftButtonUp += (_, _) => ChooseLyricStyle(entry);
        tile.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            ChooseLyricStyle(entry);
            e.Handled = true;
        };
        tile.MouseEnter += (_, _) => HoverLyricTile(item, true);
        tile.MouseLeave += (_, _) => HoverLyricTile(item, false);
        tile.GotKeyboardFocus += (_, _) => HoverLyricTile(item, true);
        tile.LostKeyboardFocus += (_, _) => HoverLyricTile(item, false);
        _lyricTiles.Add(item);
        return tile;
    }

    const int LyricPageSize = 9;
    int _lyricPage;

    /// <summary>Nine tiles a page; the arrows and "1 / 2" show only when the styles don't fit on one.</summary>
    void ShowLyricPage(int page)
    {
        int pages = Math.Max(1, (_lyricTiles.Count + LyricPageSize - 1) / LyricPageSize);
        _lyricPage = Math.Clamp(page, 0, pages - 1);
        for (int i = 0; i < _lyricTiles.Count; i++)
            _lyricTiles[i].Tile.Visibility = i / LyricPageSize == _lyricPage ? Visibility.Visible : Visibility.Collapsed;
        LyricStylePager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        LyricPageText.Text = Loc.T("Set_LyrStyle_Page", _lyricPage + 1, pages);
        LyricPagePrev.IsEnabled = _lyricPage > 0;
        LyricPageNext.IsEnabled = _lyricPage < pages - 1;
    }

    void LyricPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string step } && int.TryParse(step, out int by)) ShowLyricPage(_lyricPage + by);
    }

    void HoverLyricTile(LyricStyleTile item, bool on)
    {
        if (on) _lyricHovered = item;
        else if (_lyricHovered == item) _lyricHovered = null;
        item.Tile.Background = on ? TileHover : TileIdle;
        RefreshLyricStyles();
    }

    void ChooseLyricStyle(AboveStyles.Entry entry)
    {
        // A file that can't be shown says why in the frame's line; there is nothing to use.
        if (entry.Skin is { Works: false }) return;
        // A style above the taskbar shows the lyrics: with them switched off it would show nothing.
        if (entry.Value != LyricsAbove.Off) _s.LyricsExpanded = true;
        entry.Choose(_s);
    }

    /// <summary>The frame round the chosen tile, the frame's style and label, and the line under the tiles.</summary>
    void RefreshLyricStyles()
    {
        if (_lyricTiles.Count == 0) return;
        var accent = (Brush)FindResource("Accent");
        foreach (var t in _lyricTiles) t.Tile.BorderBrush = t.Entry.IsOn(_s) ? accent : TileFrame;
        var inUse = LyricStyleInUse();
        var shown = _lyricHovered?.Entry ?? inUse;
        Stage(shown);
        bool trying = !Same(shown, inUse);
        _stageLabel.Inlines.Clear();
        _stageLabel.Inlines.Add(new Run(Loc.T(trying ? "Set_LyrStyle_Trying" : "Set_LyrStyle_InUse")) { FontWeight = FontWeights.Bold, Foreground = accent });
        _stageLabel.Inlines.Add(new Run("   " + shown.Name) { FontWeight = FontWeights.SemiBold });
        if (trying) _stageLabel.Inlines.Add(new Run("   " + Loc.T("Set_LyrStyle_ClickToUse")) { Foreground = new SolidColorBrush(Color.FromArgb(0xA8, 255, 255, 255)) });
        LyricStyleDetail.Inlines.Clear();
        LyricStyleDetail.Inlines.Add(new Run(shown.Name) { FontWeight = FontWeights.SemiBold });
        string detail = shown.Skin is { Works: false } broken ? Loc.T("Set_Skin_Broken", broken.Error ?? "") : shown.Description;
        LyricStyleDetail.Inlines.Add(new Run("   " + detail) { Foreground = new SolidColorBrush(Color.FromArgb(0xA8, 255, 255, 255)) });
        // The options below are the chosen style's, whatever the pointer is on.
        LyricOptionsTitle.Text = Loc.T("Set_LyrStyle_Options", inUse.Name);
        RefreshLyricSkinOptions(inUse);
    }

    // ------------------------------------------------------------------ keeping them going

    /// <summary>Every preview plays the demo song from its own start, looping; the frame's in step with its tile.</summary>
    void TickLyricStyles(double seconds)
    {
        long now = Environment.TickCount64;
        MoveCamera(_camTick == 0 ? 0 : Math.Min(0.1, (now - _camTick) / 1000.0));
        _camTick = now;
        CheckLyricFiles();
        DressNextTile();
        foreach (var t in _lyricTiles)
        {
            if (t.Tile.Visibility != Visibility.Visible) continue;
            var at = DemoAt(t.Entry, seconds);
            UpdatePreview(t.View, at);
            t.Close?.Follow();
            t.Line?.Update(_demoSong, at);
        }
        if (_staged is not { } entry) return;
        if (entry.Make != null && _stageViews.TryGetValue(KeyOf(entry), out var view)) UpdatePreview(view, DemoAt(entry, seconds));
        else if (entry.Make == null) _stageLine.Update(_demoSong, DemoAt(entry, seconds));
    }

    void UpdatePreview(IAboveLyrics? view, TimeSpan at)
    {
        if (view is LyricsSkinView skin) skin.Progress = at.TotalSeconds / AboveStyles.DemoLength;
        view?.Update(at, true, _demoCover);
    }

    /// <summary>
    /// One tile on the page gets its style's view: made at the settings window's opening, nine of them cost the window
    /// most of a second (a style builds its letters and glows the first time), so they come in one a frame once the
    /// lyrics page is on screen.
    /// </summary>
    void DressNextTile()
    {
        if (_lyricTiles.FirstOrDefault(t => t.View == null && t.Entry.Make != null && t.Tile.Visibility == Visibility.Visible) is not { } t) return;
        var view = t.Entry.Make!();
        t.View = view;
        if (view is LyricsSkinView skin)
        {
            DressPreview(view);
            AboveStyles.Apply(view, _s, _demoAccent);
            t.Close = new LyricsCloseUp(skin, SceneWidth) { Margin = new Thickness(0, 4, 0, skin.OnBar ? 0 : 10) };
            t.Screen.Children.Add(t.Close);
            return;
        }
        var el = (FrameworkElement)view;
        // A strip wider than a screen (flying comments ask for any width) gets the frame's screen.
        el.Width = Math.Min(view.Strip.Width, SceneWidth);
        el.Height = view.Strip.Height;
        DressPreview(view);
        AboveStyles.Apply(view, _s, _demoAccent);
        t.Screen.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform, Child = el, VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = view.Centered ? HorizontalAlignment.Center : HorizontalAlignment.Right,
            Margin = new Thickness(8, 4, view.Centered ? 8 : 14, 10),
        });
    }

    static TimeSpan DemoAt(AboveStyles.Entry entry, double seconds) =>
        TimeSpan.FromSeconds(entry.PreviewFrom + seconds % (AboveStyles.DemoLength - entry.PreviewFrom));

    void DressPreview(IAboveLyrics view)
    {
        view.Configure(true, BundledFonts.Resolve(_s.FontFamily));
        view.SetTrack(Loc.T("LyrDemo_Title"), Loc.T("LyrDemo_Artist"));
        view.ShowLyrics(_demoSong);
        if (view is LyricsSkinView skin)
        {
            var (primary, secondary, _) = Overlay?.PreviewPalette() ?? DemoPalette();
            skin.SetColors(primary, secondary, animate: false);
        }
    }

    /// <summary>The styles' own options (colours, cards) on every preview.</summary>
    void ApplyLyricOptions()
    {
        foreach (var view in _lyricTiles.Select(t => t.View).Concat(_stageViews.Values))
            if (view != null) AboveStyles.Apply(view, _s, _demoAccent);
    }

    /// <summary>The lyrics' font and colour: the taskbar's line in them, the styles in the font.</summary>
    void ApplyLyricText()
    {
        var font = BundledFonts.Resolve(_s.FontFamily);
        var color = ColorUtil.TryParse(_s.LyricColor, out var c) ? c : Colors.White;
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * _s.LyricOpacity), color.R, color.G, color.B));
        brush.Freeze();
        foreach (var line in _lyricTiles.Select(t => t.Line).Append(_stageLine))
        {
            if (line == null) continue;
            line.FontFamily = font;
            line.Foreground = brush;
        }
        foreach (var view in _lyricTiles.Select(t => t.View).Concat(_stageViews.Values))
            view?.Configure(true, font);
    }

    void OnLyricSettingChanged(string? name)
    {
        if (_lyricTiles.Count == 0) return;
        switch (name)
        {
            case nameof(AppSettings.LyricsAbove) or nameof(AppSettings.LyricsSkin):
                RefreshLyricStyles();
                break;
            case nameof(AppSettings.LyricsSkinScale):
                // Its strip changes size: the frame places it again.
                ApplyLyricOptions();
                _staged = null;
                RefreshLyricStyles();
                break;
            case var option when option != null && AboveStyles.OptionSettings.Contains(option):
                ApplyLyricOptions();
                break;
            case nameof(AppSettings.FontFamily) or nameof(AppSettings.LyricColor) or nameof(AppSettings.LyricOpacity):
                ApplyLyricText();
                break;
        }
    }

    // ------------------------------------------------------------------ the scenery

    Border Cover(double size, double radius) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(radius), HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        Background = _demoCover != null ? new ImageBrush(_demoCover) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(_demoAccent),
    };

    TextBlock Glyph(string glyph, double size, Thickness margin, double opacity) => new()
    {
        Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = size, Margin = margin, Opacity = opacity,
        Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
    };

    static readonly Brush TileIdle = Frozen(new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255)));
    static readonly Brush TileHover = Frozen(new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)));
    static readonly Brush TileFrame = Frozen(new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)));
    internal static readonly Brush TaskbarBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xF2, 0x1C, 0x1C, 0x21)));
    static readonly Brush Hairline = Frozen(new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)));

    /// <summary>A dark desktop with a soft blue glow up right and the app's coral down left.</summary>
    static readonly Brush Wallpaper = Frozen(MakeWallpaper());

    static Brush MakeWallpaper()
    {
        var unit = new RectangleGeometry(new Rect(0, 0, 1, 1));
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(0x0E, 0x15, 0x31), 0), new(Color.FromRgb(0x19, 0x22, 0x4E), 0.55), new(Color.FromRgb(0x2A, 0x1B, 0x40), 1),
        }, new Point(0, 0), new Point(1, 1)), null, unit));
        drawing.Children.Add(new GeometryDrawing(new RadialGradientBrush(Color.FromArgb(0x48, 0x4C, 0x6B, 0xFF), Color.FromArgb(0, 0x4C, 0x6B, 0xFF))
        {
            Center = new Point(0.8, 0.15), GradientOrigin = new Point(0.8, 0.15), RadiusX = 0.55, RadiusY = 0.95,
        }, null, unit));
        drawing.Children.Add(new GeometryDrawing(new RadialGradientBrush(Color.FromArgb(0x30, 0xFF, 0x6B, 0x6B), Color.FromArgb(0, 0xFF, 0x6B, 0x6B))
        {
            Center = new Point(0.12, 0.95), GradientOrigin = new Point(0.12, 0.95), RadiusX = 0.5, RadiusY = 0.85,
        }, null, unit));
        return new DrawingBrush(drawing) { Stretch = Stretch.Fill };
    }

    static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    /// <summary>
    /// The line being sung as the taskbar's player shows it when no style is above the taskbar: a new line rises into
    /// place as it fades in. Worked out from the position; only the rise carries from frame to frame.
    /// </summary>
    sealed class TaskbarLine : TextBlock
    {
        readonly TranslateTransform _rise = new();
        int _index = int.MinValue;
        double _shown = 1;
        long _lastTick;

        public TaskbarLine()
        {
            VerticalAlignment = VerticalAlignment.Center;
            TextTrimming = TextTrimming.CharacterEllipsis;
            RenderTransform = _rise;
            IsHitTestVisible = false;
        }

        public void Update(SyncedLyrics lyrics, TimeSpan position)
        {
            int i = lyrics.IndexAt(position);
            if (i != _index)
            {
                _index = i;
                Text = i >= 0 && !lyrics.Lines[i].IsBlank ? lyrics.Lines[i].Text : "♪";
                _shown = 0;
            }
            long now = Environment.TickCount64;
            double dt = _lastTick == 0 ? 0 : Math.Min(0.1, (now - _lastTick) / 1000.0);
            _lastTick = now;
            _shown = Math.Min(1, _shown + dt / 0.32);
            double e = 1 - Math.Pow(1 - _shown, 3);
            Opacity = e;
            _rise.Y = (1 - e) * FontSize * 0.45;
        }
    }
}
