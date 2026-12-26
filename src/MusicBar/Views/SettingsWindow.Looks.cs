using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBar.Infrastructure;
using MusicBar.Models;
using MusicBar.Services;

namespace MusicBar.Views;

/// <summary>
/// The progress page's looks: the progress styles, the visualizers, the RGB LED strip and the decorations (skins made
/// to look good with no music) as small live tiles, one group at a time behind tabs, and the colors of the look that's
/// on (the song's, a preset, or three picked by hand). A skin file sits in the group its "//! kind:" names, after the
/// built-in looks of that group (2.0.4; before, every skin file sat in the skins tab).
/// </summary>
public partial class SettingsWindow
{
    enum LookGroup { Progress, Visualizer, Led, Skin }

    /// <summary>A tile in one of the galleries: a style (Skin null) or a skin, its live preview and its frame.</summary>
    sealed record Look(LookGroup Group, SeekStyle Style, SkinInfo? Skin, Border Tile, SeekRenderer Engine, SkinView? Shader, string Name, string Description)
    {
        public string Key => Skin != null ? StylePalettes.KeyForSkin(Skin.File) : StylePalettes.KeyFor(Style);
    }

    readonly List<Look> _looks = [];
    readonly List<(LookGroup Group, Border Tab, TextBlock Dot)> _lookTabs = [];
    readonly List<(string Value, Border Chip)> _paletteChips = [];
    LookGroup _lookGroup;
    Look? _hovered;
    Color _songA = ColorUtil.Brand, _songB = ColorUtil.Brand;

    void BuildLooks()
    {
        var (primary, secondary, art) = Overlay?.PreviewPalette() ?? DemoPalette();
        (_songA, _songB) = (primary, secondary);
        foreach (var option in SettingsOptions.SeekStyles) SeekGallery.Children.Add(StyleTile(LookGroup.Progress, option, art));
        foreach (var option in SettingsOptions.Visualizers) VisualizerGallery.Children.Add(StyleTile(LookGroup.Visualizer, option, art));
        foreach (var option in SettingsOptions.LedStrips) LedGallery.Children.Add(StyleTile(LookGroup.Led, option, art));
        BuildSkinTiles();
        BuildLookTabs();
        // As many columns as fit, so the tiles stay small however wide the window is.
        SeekGallery.SizeChanged += (_, e) =>
        {
            int columns = Math.Clamp((int)((e.NewSize.Width + 8) / 176), 2, 6);
            foreach (var grid in new[] { SeekGallery, VisualizerGallery, LedGallery, SkinGallery }) grid.Columns = columns;
        };
        PageScroll.ScrollChanged += (_, _) => _looksMoved = true;
        BuildPaletteChips();
        ShowLookGroup(CurrentLookGroup());
        RefreshLooks();
    }

    LookGroup CurrentLookGroup() =>
        _s.Skin.Length > 0 ? SkinGroup(_s.Skin)
        : SeekRenderer.IsLedStrip(_s.SeekStyle) ? LookGroup.Led
        : SeekRenderer.IsVisualizer(_s.SeekStyle) ? LookGroup.Visualizer
        : LookGroup.Progress;

    static LookGroup GroupOf(SkinKind kind) => kind switch
    {
        SkinKind.Visualizer => LookGroup.Visualizer,
        SkinKind.Led => LookGroup.Led,
        SkinKind.Decor => LookGroup.Skin,
        _ => LookGroup.Progress,
    };

    string _groupFile = "";
    LookGroup _groupOfFile;

    /// <summary>The group a skin file sits in: from its tile when it's listed, else read from its header once.</summary>
    LookGroup SkinGroup(string file)
    {
        if (_looks.FirstOrDefault(l => l.Skin?.File == file) is { } look) return look.Group;
        if (file != _groupFile)
        {
            _groupFile = file;
            _groupOfFile = GroupOf(SkinLibrary.KindOfFile(file));
        }
        return _groupOfFile;
    }

    UniformGrid GalleryOf(LookGroup group) => group switch
    {
        LookGroup.Visualizer => VisualizerGallery,
        LookGroup.Led => LedGallery,
        LookGroup.Skin => SkinGallery,
        _ => SeekGallery,
    };

    Border StyleTile(LookGroup group, SeekStyleOption option, BitmapSource? art)
    {
        var engine = new SeekRenderer { Look = option.Value, ClipToBounds = true, Intensity = _s.FillOpacity, Direction = _s.SeekDirection };
        engine.SetEdge(true);
        engine.SetArt(art);
        engine.SetTrack(option.Label);
        var value = option.Value;
        var tile = Tile(engine, option.Label, () =>
        {
            _s.SeekStyle = value;
            _s.Skin = "";
        });
        _looks.Add(new Look(group, value, null, tile, engine, null, option.Label, option.Description));
        return tile;
    }

    int _skinListing;

    /// <summary>
    /// The skins in the folder, each running live; one that didn't compile says why. All listed at once, those never
    /// compiled here saying they are being made ready: each takes its place as it is done (the one that is on at once, the
    /// others in turn, small ones first), for a big one takes half a minute and the others waited for it. A skin whose
    /// file hasn't changed keeps the tile it has.
    /// </summary>
    async void BuildSkinTiles()
    {
        int listing = ++_skinListing;
        var skins = (await Task.Run(SkinLibrary.ListNow)).ToList();
        // Listed again meanwhile (a skin deleted or brought in): that listing is the one to show.
        if (listing != _skinListing) return;
        ShowSkins(skins);
        var waiting = skins.Where(s => s.Pending).Select(s => s.File)
            .OrderBy(file => new FileInfo(Path.Combine(SkinLibrary.Folder, file)) is { Exists: true } f ? f.Length : 0).ToList();
        await Task.WhenAll(waiting.Select(async file =>
        {
            bool queued = file != _s.Skin;
            if (queued) await SkinLibrary.InTurn.WaitAsync();
            try
            {
                if (listing != _skinListing) return;
                var made = await Task.Run(() => SkinLibrary.Load(file));
                if (listing != _skinListing) return;
                int at = skins.FindIndex(s => s.File == file);
                if (made != null) skins[at] = made;
                else skins.RemoveAt(at);
                ShowSkins(skins);
            }
            finally
            {
                if (queued) SkinLibrary.InTurn.Release();
            }
        }));
    }

    /// <summary>A tile for each skin, in this order after the built-in looks of its group.</summary>
    void ShowSkins(List<SkinInfo> skins)
    {
        var had = _looks.Where(l => l.Skin != null).ToDictionary<Look, object>(l => l.Skin!, ReferenceEqualityComparer.Instance);
        _looks.RemoveAll(l => l.Skin != null);
        foreach (var skin in skins) _looks.Add(had.Remove(skin, out var look) ? look : SkinLook(skin));
        foreach (Look gone in had.Values) _lookScreens.Remove(gone.Tile);
        foreach (var group in new[] { LookGroup.Progress, LookGroup.Visualizer, LookGroup.Led, LookGroup.Skin })
        {
            var tiles = GalleryOf(group).Children;
            var want = _looks.Where(l => l.Group == group).Select(l => l.Tile).ToList();
            var keep = want.ToHashSet<UIElement>();
            for (int i = tiles.Count - 1; i >= 0; i--)
                if (!keep.Contains(tiles[i])) tiles.RemoveAt(i);
            for (int i = 0; i < want.Count; i++)
            {
                if (i < tiles.Count && ReferenceEquals(tiles[i], want[i])) continue;
                tiles.Remove(want[i]);
                tiles.Insert(i, want[i]);
            }
        }
        if (_hovered != null && !_looks.Contains(_hovered)) _hovered = null;
        SkinEmpty.Visibility = SkinGallery.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SizeLookScreens();
        FilterLooks();
        if (_lookTabs.Count > 0) BuildLookTabs();
        RefreshLooks();
    }

    Look SkinLook(SkinInfo skin)
    {
        // The engine keeps time and makes up music for the preview; the skin paints over it.
        var engine = new SeekRenderer { Look = skin.Visualizer ? SeekStyle.Equalizer : SeekStyle.Classic, Skinned = true, Visibility = Visibility.Hidden };
        engine.SetEdge(true);
        var shader = new SkinView();
        var stage = new Grid();
        stage.Children.Add(engine);
        stage.Children.Add(shader);
        if (skin.Pending)
            stage.Children.Add(new TextBlock
            {
                Text = Loc.T("Set_Skin_Pending"), FontSize = 11, Opacity = 0.55, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
        UIElement preview = skin.Works && skin.Headroom > 0 ? HeadroomStage(stage, shader, skin.Headroom) : stage;
        shader.SetSkin(skin.Works ? skin : null);
        var file = skin.File;
        string description = skin.Pending ? Loc.T("Set_Skin_PendingHint")
            : skin.Works
            ? (skin.Description.Length > 0 ? skin.Description : Loc.T(skin.Kind switch
            {
                SkinKind.Visualizer => "Set_Skin_KindVisualizer",
                SkinKind.Led => "Set_Skin_KindLed",
                SkinKind.Decor => "Set_Skin_KindDecor",
                _ => "Set_Skin_KindProgress",
            }))
              + (skin.Author.Length > 0 ? " · " + skin.Author : "")
            : Loc.T("Set_Skin_Broken", skin.Error ?? "");
        var tile = Tile(preview, skin.Name, () =>
        {
            // Chosen before it is ready, it goes on the moment it is.
            if (skin.Works || skin.Pending) _s.Skin = file;
        });
        AddDeleteButton(tile, skin);
        if (!skin.Works) tile.Opacity = 0.75;
        return new Look(GroupOf(skin.Kind), SeekStyle.Classic, skin, tile, engine, shader, skin.Name, description);
    }

    // A tile's screen: the bar 30 DIPs tall along its bottom; taller in a group holding a skin with headroom, so that skin
    // shows what it draws above the taskbar (the rest keep their bar along the bottom of the taller screen).
    const double LookBar = 30, LookTallScreen = 64;
    readonly Dictionary<Border, Border> _lookScreens = [];

    /// <summary>
    /// A skin with headroom on a tile: the bar's 48 DIPs and its headroom as on a real taskbar, on a stage as wide as a
    /// tall screen's shape needs for all of it to show, scaled down into the screen.
    /// </summary>
    static UIElement HeadroomStage(Grid stage, SkinView shader, int headroom)
    {
        const double bar = 48, screenAspect = 164 / LookTallScreen;
        stage.Height = bar + headroom;
        stage.Width = Math.Max(bar * 164 / LookBar, Math.Round((bar + headroom) * screenAspect));
        shader.SetStage(headroom, bar);
        return new Viewbox { Child = stage, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom, Tag = "tall" };
    }

    /// <summary>Every group with a skin that has headroom gets tall screens; the others keep the bar's height.</summary>
    void SizeLookScreens()
    {
        foreach (var group in new[] { LookGroup.Progress, LookGroup.Visualizer, LookGroup.Led, LookGroup.Skin })
        {
            bool tall = _looks.Any(l => l.Group == group && l.Skin is { Headroom: > 0 } skin && (skin.Works || skin.Pending));
            foreach (var look in _looks.Where(l => l.Group == group))
                if (_lookScreens.TryGetValue(look.Tile, out var screen)) screen.Height = tall ? LookTallScreen : LookBar;
        }
    }

    /// <summary>A gallery tile: a small dark screen with the live preview, and its name.</summary>
    Border Tile(UIElement preview, string name, Action choose)
    {
        // The bar keeps its height at the bottom of a taller screen; a stage with headroom fills it.
        if (preview is FrameworkElement bar && bar.Tag as string != "tall")
        {
            bar.Height = LookBar;
            bar.VerticalAlignment = VerticalAlignment.Bottom;
        }
        var screen = new Border
        {
            Height = LookBar,
            Margin = new Thickness(6, 6, 6, 0),
            Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0F)),
            Child = preview,
            ClipToBounds = true,
        };
        screen.SizeChanged += (_, _) => screen.Clip = new RectangleGeometry(new Rect(screen.RenderSize), 5, 5);
        var body = new StackPanel();
        body.Children.Add(screen);
        body.Children.Add(new TextBlock
        {
            Text = name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(9, 6, 9, 7),
        });
        var tile = new Border
        {
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255)),
            Cursor = Cursors.Hand,
            Child = body,
        };
        _lookScreens[tile] = screen;
        tile.MouseLeftButtonUp += (_, _) => choose();
        tile.MouseEnter += (_, _) =>
        {
            tile.Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255));
            _hovered = _looks.FirstOrDefault(l => l.Tile == tile);
            ShowLookDetail();
        };
        tile.MouseLeave += (_, _) =>
        {
            tile.Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255));
            if (_hovered?.Tile == tile) _hovered = null;
            ShowLookDetail();
        };
        return tile;
    }

    // ------------------------------------------------------------------ the groups

    void BuildLookTabs()
    {
        LookTabs.Children.Clear();
        _lookTabs.Clear();
        AddLookTab(LookGroup.Progress, Loc.T("Set_Progress_TabProgress"));
        AddLookTab(LookGroup.Visualizer, Loc.T("Set_Progress_GroupVisualizer"));
        AddLookTab(LookGroup.Led, Loc.T("Set_Progress_GroupLed"));
        AddLookTab(LookGroup.Skin, Loc.T("Set_Progress_TabSkins"));
        PaintLookTabs();
    }

    void AddLookTab(LookGroup group, string name)
    {
        int count = _looks.Count(l => l.Group == group && Matches(l));
        // A dot marks the group holding the look that's on, whichever tab is open.
        var dot = new TextBlock { Text = "●", FontSize = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 11, Opacity = 0.5, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var tab = new Border { Padding = new Thickness(12, 6, 13, 6), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand, Child = row };
        tab.MouseLeftButtonUp += (_, _) => ShowLookGroup(group);
        tab.MouseEnter += (_, _) => PaintLookTabs(hover: group);
        tab.MouseLeave += (_, _) => PaintLookTabs();
        _lookTabs.Add((group, tab, dot));
        LookTabs.Children.Add(tab);
    }

    void PaintLookTabs(LookGroup? hover = null)
    {
        var accent = (Brush)FindResource("Accent");
        var on = CurrentLookGroup();
        foreach (var (group, tab, dot) in _lookTabs)
        {
            tab.Background = group == _lookGroup ? new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255))
                : group == hover ? new SolidColorBrush(Color.FromArgb(0x10, 255, 255, 255))
                : Brushes.Transparent;
            ((TextBlock)((StackPanel)tab.Child).Children[1]).FontWeight = group == _lookGroup ? FontWeights.SemiBold : FontWeights.Normal;
            dot.Foreground = accent;
            dot.Visibility = group == on ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void ShowLookGroup(LookGroup group)
    {
        _lookGroup = group;
        SeekGallery.Visibility = group == LookGroup.Progress ? Visibility.Visible : Visibility.Collapsed;
        VisualizerGallery.Visibility = group == LookGroup.Visualizer ? Visibility.Visible : Visibility.Collapsed;
        LedGallery.Visibility = group == LookGroup.Led ? Visibility.Visible : Visibility.Collapsed;
        SkinPane.Visibility = group == LookGroup.Skin ? Visibility.Visible : Visibility.Collapsed;
        LookHint.Text = _looks.Any(Matches) ? Loc.T(group switch
        {
            LookGroup.Visualizer => "Set_Progress_VisualizerHint",
            LookGroup.Led => "Set_Progress_LedHint",
            LookGroup.Skin => "Set_Progress_SkinsHint",
            _ => "Set_Progress_StyleHint",
        }) : Loc.T("Set_Look_NoMatch", LookSearch.Text.Trim());
        // Where skin files go now: said under the tools on the tabs that aren't the decorations'.
        SkinToolsHint.Visibility = group == LookGroup.Skin ? Visibility.Collapsed : Visibility.Visible;
        _hovered = null;
        _looksMoved = true;
        PaintLookTabs();
        ShowLookDetail();
    }

    // ------------------------------------------------------------------ searching the looks

    string[] _lookWords = [];

    /// <summary>
    /// Shows only the looks whose name, description or author (or the group's name) has every word typed, in any
    /// group; accents and case don't count, so "hoang hon" finds "Hoàng hôn". The tabs count what's left, and
    /// when the open tab has nothing left the first one that does opens.
    /// </summary>
    void LookSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        LookSearchHint.Visibility = LookSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _lookWords = Plain(LookSearch.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        FilterLooks();
        BuildLookTabs();
        if (_lookWords.Length > 0 && !_looks.Any(l => l.Group == _lookGroup && Matches(l))
            && _looks.FirstOrDefault(Matches) is { } first)
            ShowLookGroup(first.Group);
        else
            ShowLookGroup(_lookGroup);
    }

    void LookSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || LookSearch.Text.Length == 0) return;
        LookSearch.Clear();
        e.Handled = true;
    }

    void FilterLooks()
    {
        foreach (var look in _looks) look.Tile.Visibility = Matches(look) ? Visibility.Visible : Visibility.Collapsed;
        _looksMoved = true;
    }

    bool Matches(Look look)
    {
        if (_lookWords.Length == 0) return true;
        string text = Plain(look.Name + " " + look.Description + " " + GroupName(look.Group));
        return _lookWords.All(text.Contains);
    }

    static string GroupName(LookGroup group) => Loc.T(group switch
    {
        LookGroup.Visualizer => "Set_Progress_GroupVisualizer",
        LookGroup.Led => "Set_Progress_GroupLed",
        LookGroup.Skin => "Set_Progress_TabSkins",
        _ => "Set_Progress_TabProgress",
    });

    /// <summary>Lower case without accents (đ as d), so Vietnamese can be typed with or without its marks.</summary>
    static string Plain(string text)
    {
        var decomposed = text.ToLowerInvariant().Replace('đ', 'd').Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>The line under the tiles: the one under the pointer, or else the one that's on.</summary>
    void ShowLookDetail()
    {
        var look = _hovered ?? _looks.FirstOrDefault(IsOn);
        LookDetail.Inlines.Clear();
        if (look == null) return;
        LookDetail.Inlines.Add(new System.Windows.Documents.Run(look.Name) { FontWeight = FontWeights.SemiBold });
        LookDetail.Inlines.Add(new System.Windows.Documents.Run("   " + look.Description) { Foreground = new SolidColorBrush(Color.FromArgb(0xA8, 255, 255, 255)) });
    }

    bool IsOn(Look look) => look.Skin != null ? _s.Skin == look.Skin.File : _s.Skin.Length == 0 && _s.SeekStyle == look.Style;

    void AddDeleteButton(Border tile, SkinInfo skin)
    {
        var remove = new Button
        {
            Content = "",
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 11,
            Padding = new Thickness(6, 3, 6, 3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 9, 9, 0),
            ToolTip = Loc.T("Set_Skin_Delete"),
            Opacity = 0.85,
        };
        remove.Click += (_, e) =>
        {
            e.Handled = true;
            var answer = MessageBox.Show(this, Loc.T("Set_Skin_DeleteAsk", skin.Name), Loc.T("Set_Skin_Delete"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
            if (_s.Skin == skin.File) _s.Skin = "";
            StylePalettes.Set(_s, StylePalettes.KeyForSkin(skin.File), "");
            SkinLibrary.Delete(skin.File);
            BuildSkinTiles();
            RefreshLooks();
        };
        var body = (StackPanel)tile.Child;
        tile.Child = null;
        var layered = new Grid();
        layered.Children.Add(body);
        layered.Children.Add(remove);
        tile.Child = layered;
    }

    /// <summary>The frame round the look that's on, each preview in its own colors, and the color picker for the look that's on.</summary>
    void RefreshLooks()
    {
        var accent = (Brush)FindResource("Accent");
        var idle = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
        foreach (var look in _looks)
        {
            look.Tile.BorderBrush = IsOn(look) ? accent : idle;
            if (StylePalettes.For(_s, look.Key) is { } own) look.Engine.SetColors(own.A, own.B, animate: false, own.C);
            else look.Engine.SetColors(_songA, _songB, animate: false);
        }
        PaintLookTabs();
        ShowLookDetail();
        RefreshPalettePicker();
    }

    // The tiles of the open tab in the page's view or close to it, worked out again when the page scrolls or its tiles change.
    readonly List<Look> _looksNear = [];
    bool _looksMoved = true;

    void FindNearLooks()
    {
        _looksMoved = false;
        _looksNear.Clear();
        var view = new Rect(PageScroll.RenderSize);
        view.Inflate(0, 40);
        foreach (var look in _looks)
        {
            if (look.Group != _lookGroup || look.Tile.Visibility != Visibility.Visible) continue;
            // Not laid out yet: ask again next frame.
            if (!look.Tile.IsArrangeValid || look.Tile.RenderSize.Height == 0 || !look.Tile.IsDescendantOf(PageScroll))
            {
                _looksMoved = true;
                continue;
            }
            if (look.Tile.TransformToAncestor(PageScroll).TransformBounds(new Rect(look.Tile.RenderSize)).IntersectsWith(view)) _looksNear.Add(look);
        }
    }

    /// <summary>
    /// Keeps the previews in view moving while the page is on screen, with made-up music. Only those: with a folder of a
    /// hundred skins, running the whole tab left no time between frames for a click to be heard.
    /// </summary>
    void TickLooks(double progress)
    {
        if (_looksMoved) FindNearLooks();
        foreach (var look in _looksNear)
        {
            look.Engine.SetState(progress, timeline: true, playing: true);
            look.Engine.Tick();
            look.Shader?.Update(look.Engine);
        }
    }

    // ------------------------------------------------------------------ colors of the look that's on

    void BuildPaletteChips()
    {
        PaletteChips.Children.Clear();
        _paletteChips.Clear();
        AddChip("", Loc.T("Pal_Song"), null);
        foreach (var preset in StylePalettes.Presets) AddChip("preset:" + preset.Id, Loc.T(preset.NameKey), preset.Colors);
        AddChip("custom", Loc.T("Pal_Custom"), null);
    }

    void AddChip(string value, string name, Palette3? colors)
    {
        var swatch = new Border { Width = 46, Height = 16, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 4) };
        if (colors is { } c) swatch.Background = new LinearGradientBrush(new GradientStopCollection { new(c.B, 0), new(c.A, 0.5), new(c.C, 1) }, 0);
        else if (value == "custom") swatch.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(0xFF, 0x5F, 0x6D), 0), new(Color.FromRgb(0xFF, 0xD1, 0x66), 0.33),
            new(Color.FromRgb(0x4C, 0xFF, 0xB0), 0.66), new(Color.FromRgb(0x47, 0xA9, 0xFF), 1),
        }, 0);
        var body = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        body.Children.Add(swatch);
        body.Children.Add(new TextBlock { Text = name, FontSize = 11, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center });
        var chip = new Border
        {
            MinWidth = 66,
            Padding = new Thickness(8, 7, 8, 6),
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1.5),
            Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255)),
            Cursor = Cursors.Hand,
            Child = body,
            Tag = swatch,
        };
        chip.MouseLeftButtonUp += (_, _) => ChoosePalette(value);
        _paletteChips.Add((value, chip));
        PaletteChips.Children.Add(chip);
    }

    void ChoosePalette(string value)
    {
        var key = StylePalettes.KeyFor(_s);
        if (value == "custom")
        {
            // Starts from what the look shows now, so the three boxes begin somewhere sensible.
            var now = StylePalettes.For(_s, key) ?? new Palette3(_songA, _songB, ColorUtil.ShiftHue(ColorUtil.Lerp(_songA, _songB, 0.5), 48, 0.04));
            StylePalettes.Set(_s, key, StylePalettes.Custom(now.A, now.B, now.C));
            return;
        }
        StylePalettes.Set(_s, key, value);
    }

    void RefreshPalettePicker()
    {
        string lookName = _s.Skin.Length > 0
            ? SkinLibrary.Load(_s.Skin, compile: false)?.Name ?? _s.Skin
            : (SettingsOptions.AllStyles.FirstOrDefault(o => o.Value == _s.SeekStyle)?.Label ?? _s.SeekStyle.ToString());
        // A rainbow, fire or a VU meter keeps its own colors: no palette to pick.
        bool ownColors = _s.Skin.Length == 0 && SeekRenderer.HasOwnColors(_s.SeekStyle);
        PaletteFor.Text = ownColors ? Loc.T("Set_Palette_Own") : Loc.T("Set_Palette_For", lookName);
        PaletteChips.Visibility = ownColors ? Visibility.Collapsed : Visibility.Visible;
        if (ownColors)
        {
            CustomPalette.Visibility = Visibility.Collapsed;
            return;
        }

        var saved = StylePalettes.Saved(_s, StylePalettes.KeyFor(_s));
        bool custom = saved.Length > 0 && !saved.StartsWith("preset:", StringComparison.Ordinal);
        var accent = (Brush)FindResource("Accent");
        var idle = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
        foreach (var (value, chip) in _paletteChips)
        {
            bool on = custom ? value == "custom" : value == saved;
            chip.BorderBrush = on ? accent : idle;
            // The song's chip shows the song's colors as they are now.
            if (value.Length == 0 && chip.Tag is Border swatch)
                swatch.Background = new LinearGradientBrush(new GradientStopCollection { new(_songB, 0), new(_songA, 1) }, 0);
        }
        CustomPalette.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (custom && StylePalettes.Parse(saved) is { } p)
        {
            PaletteA.Text = ColorUtil.ToHex(p.A);
            PaletteB.Text = ColorUtil.ToHex(p.B);
            PaletteC.Text = ColorUtil.ToHex(p.C);
            PaletteA.Background = Swatch(p.A);
            PaletteB.Background = Swatch(p.B);
            PaletteC.Background = Swatch(p.C);
        }
    }

    /// <summary>A text box tinted with its own color, faintly, so the three read as a palette.</summary>
    static Brush Swatch(Color c) => new LinearGradientBrush(ColorUtil.WithAlpha(c, 0.55), ColorUtil.WithAlpha(c, 0.12), 0);

    void PaletteBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SaveCustomPalette();
    }

    void PaletteBox_LostFocus(object sender, RoutedEventArgs e) => SaveCustomPalette();

    void SaveCustomPalette()
    {
        if (!ColorUtil.TryParse(PaletteA.Text, out var a) || !ColorUtil.TryParse(PaletteB.Text, out var b) || !ColorUtil.TryParse(PaletteC.Text, out var c))
        {
            RefreshPalettePicker();
            return;
        }
        StylePalettes.Set(_s, StylePalettes.KeyFor(_s), StylePalettes.Custom(a, b, c));
    }

    // ------------------------------------------------------------------ skin buttons

    void SkinImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("Set_Skin_Filter") + " (*.hlsl)|*.hlsl|*.*|*.*", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        var lines = new List<string>();
        var errors = new List<string>();
        SkinInfo? last = null;
        foreach (var path in dialog.FileNames)
        {
            try
            {
                var skin = SkinLibrary.Import(path);
                if (skin.Works) last = skin;
                else errors.Add($"{Path.GetFileName(path)}: {skin.Error}");
                lines.Add(skin.Works ? Loc.T("Set_Skin_Imported", skin.Name) : Loc.T("Set_Skin_ImportFailed", Path.GetFileName(path), skin.Error ?? ""));
            }
            catch (Exception ex)
            {
                Log.Error("Importing a skin failed", ex);
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                lines.Add(Loc.T("Set_Skin_ImportFailed", Path.GetFileName(path), ex.Message));
            }
        }
        BuildSkinTiles();
        // One skin brought in and working: it goes on, which is what bringing it in was for.
        if (last != null && dialog.FileNames.Length == 1) _s.Skin = last.File;
        RefreshLooks();
        ShowSkinStatus(string.Join("\n", lines));
        // The compiler's words, ready to paste to an AI or into an issue instead of a screenshot.
        _skinErrors = string.Join("\n", errors);
        SkinCopyError.Visibility = errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    string _skinErrors = "";

    void SkinCopyError_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_skinErrors);
            ShowSkinStatus(Loc.T("Set_Skin_CopiedError"));
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            Log.Error("Copying the skin error failed", ex);
        }
    }

    void SkinSamples_Click(object sender, RoutedEventArgs e)
    {
        int added = SkinLibrary.InstallSamples();
        BuildSkinTiles();
        RefreshLooks();
        ShowSkinStatus(Loc.T(added > 0 ? "Set_Skin_SamplesAdded" : "Set_Skin_SamplesThere", added));
    }

    void SkinFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(SkinLibrary.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SkinLibrary.Folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Opening the skins folder failed", ex);
        }
    }

    void SkinGuide_Click(object sender, RoutedEventArgs e) => Open(GuideUrl("skins"));

    /// <summary>A guide on the website ("skins", "lyrics"), in the app's language.</summary>
    static string GuideUrl(string page) => $"{Community.Server}/guide/{page}?lang={(Loc.Instance.Language == AppLanguage.Vietnamese ? "vi" : "en")}";

    void ShowSkinStatus(string text)
    {
        SkinStatus.Text = text;
        SkinStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SkinCopyError.Visibility = Visibility.Collapsed;
    }
}
