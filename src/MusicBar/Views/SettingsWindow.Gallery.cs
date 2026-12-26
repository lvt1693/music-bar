using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MusicBar.Infrastructure;
using MusicBar.Models;
using MusicBar.Services;

namespace MusicBar.Views;

/// <summary>
/// The online gallery page: what others shared (live previews, one click to keep), the presets kept
/// here, and sharing one's own look or skin (uploaded here, finished in the browser with a Google account).
/// Also the sponsor's banner under the pages.
/// </summary>
public partial class SettingsWindow
{
    public const int GalleryPage = 5;

    sealed record GalleryTile(GalleryItem Item, Border Tile, SeekRenderer Engine, SkinView? Shader, Image? Picture, Button Get)
    {
        /// <summary>The bar and its headroom, scaled into the tile's screen; the heart button.</summary>
        public Grid? Stage { get; init; }
        public Button? Heart { get; init; }
        /// <summary>A lyric style's place on the screen, and its view once it is running there.</summary>
        public LyricSlot? Lyrics { get; init; }
    }

    sealed class LyricSlot
    {
        public required Grid Screen;
        public LyricsSkinView? View;
        public LyricsCloseUp? Close;
    }

    sealed record ShareChoice(string Label, SkinInfo? Skin);

    Community? _community;
    Community Hub => _community ??= new Community(_s);
    readonly List<GalleryTile> _galleryTiles = [];
    readonly List<(LookPreset Preset, Border Tile, SeekRenderer Engine)> _presetTiles = [];
    readonly List<(string Category, Border Tab)> _galleryTabs = [];
    string _galleryCategory = "";
    int _galleryPage = 1;
    bool _galleryAsked;
    CancellationTokenSource? _galleryCts;
    // Only the tiles on screen (or about to be) move, and a skin tile fetches and compiles its skin the first
    // time it comes near: a page of 30 live skins, all compiled at once, froze weaker PCs (#17).
    readonly HashSet<Border> _nearTiles = [];
    readonly Dictionary<Border, Func<Task>> _pendingPreviews = [];
    bool _nearStale = true;

    // ------------------------------------------------------------------ browsing

    /// <summary>The page opened: the first look at the gallery, and the presets kept here.</summary>
    void ShowGalleryPage()
    {
        if (_galleryTabs.Count == 0)
        {
            BuildGallerySorts();
            BuildGalleryTabs();
            PageScroll.ScrollChanged += (_, _) => _nearStale = true;
        }
        BuildPresetTiles();
        BuildShareChoices();
        if (!_galleryAsked)
        {
            LoadGallery();
            LoadMine();
        }
        _nearStale = true;
    }

    // Hot this week first: a new look people like comes up within days, not under the all-time downloads of older ones.
    string _gallerySort = "hot";
    string _galleryQuery = "";
    readonly List<(string Sort, Border Tab)> _gallerySorts = [];
    DispatcherTimer? _searchDelay;

    void BuildGallerySorts()
    {
        foreach (var (sort, key) in new[] { ("hot", "Set_Gal_SortHot"), ("new", "Set_Gal_SortNew"), ("downloads", "Set_Gal_SortDownloads"),
                                            ("likes", "Set_Gal_SortLikes") })
        {
            var tab = new Border { Padding = new Thickness(12, 6, 13, 6), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = Loc.T(key), FontSize = 12.5 } };
            tab.MouseLeftButtonUp += (_, _) =>
            {
                if (_gallerySort == sort) return;
                _gallerySort = sort;
                PaintGallerySorts();
                LoadGallery();
            };
            _gallerySorts.Add((sort, tab));
            GallerySorts.Children.Add(tab);
        }
        PaintGallerySorts();
    }

    void PaintGallerySorts()
    {
        foreach (var (sort, tab) in _gallerySorts)
        {
            bool on = sort == _gallerySort;
            tab.Background = on ? new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)) : Brushes.Transparent;
            ((TextBlock)tab.Child).FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>The search runs a moment after the typing stops (the gallery is asked once, not per letter).</summary>
    void GallerySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        GallerySearchHint.Visibility = GallerySearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_searchDelay == null)
        {
            _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _searchDelay.Tick += (_, _) =>
            {
                _searchDelay.Stop();
                var query = GallerySearch.Text.Trim();
                if (query == _galleryQuery) return;
                _galleryQuery = query;
                LoadGallery();
            };
        }
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    void GallerySearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _searchDelay?.Stop();
            _galleryQuery = GallerySearch.Text.Trim();
            LoadGallery();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && GallerySearch.Text.Length > 0)
        {
            GallerySearch.Clear();
            e.Handled = true;
        }
    }

    void BuildGalleryTabs()
    {
        foreach (var (category, key) in new[] { ("", "Set_Gal_All"), ("visualizer", "Set_Progress_GroupVisualizer"), ("progress", "Set_Progress_TabProgress"),
                                                ("led", "Set_Progress_GroupLed"), ("skin", "Set_Progress_TabSkins"), ("lyrics", "Set_Gal_TabLyrics") })
        {
            var tab = new Border { Padding = new Thickness(12, 6, 13, 6), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = Loc.T(key), FontSize = 12.5 } };
            tab.MouseLeftButtonUp += (_, _) =>
            {
                _galleryCategory = category;
                PaintGalleryTabs();
                LoadGallery();
            };
            _galleryTabs.Add((category, tab));
            GalleryTabs.Children.Add(tab);
        }
        PaintGalleryTabs();
    }

    void PaintGalleryTabs()
    {
        foreach (var (category, tab) in _galleryTabs)
        {
            bool on = category == _galleryCategory;
            tab.Background = on ? new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)) : Brushes.Transparent;
            ((TextBlock)tab.Child).FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    async void LoadGallery(bool more = false)
    {
        _galleryAsked = true;
        _galleryCts?.Cancel();
        var cts = _galleryCts = new CancellationTokenSource();
        if (!more)
        {
            _galleryPage = 1;
            GalleryGrid.Children.Clear();
            _galleryTiles.Clear();
            _pendingPreviews.Clear();
        }
        GalleryStatus.Text = Loc.T("Set_Gal_Loading");
        try
        {
            var (items, total) = await Hub.GalleryAsync(_galleryCategory, _gallerySort, _galleryQuery, _galleryPage, cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var item in items) GalleryGrid.Children.Add(GalleryTileFor(item, cts.Token));
            _nearStale = true;
            GalleryStatus.Text = total == 0
                ? (_galleryQuery.Length > 0 ? Loc.T("Set_Gal_NoMatch", _galleryQuery) : Loc.T("Set_Gal_Empty"))
                : Loc.T("Set_Gal_Count", total) + "  " + Loc.T("Set_Gal_SortHint_" + _gallerySort);
            GalleryMore.Visibility = _galleryTiles.Count < total ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (cts.IsCancellationRequested) return;
            GalleryStatus.Text = Loc.T("Set_Gal_Offline");
            Log.Info($"Gallery unreachable: {ex.Message}");
        }
    }

    // A gallery tile's little screen: the bar at a taskbar's 48 DIPs on a stage TileStageWidth wide, scaled down to the
    // tile, with the desktop above it, where a skin with headroom draws what it draws above the taskbar.
    const double TileScreenHeight = 92, TileStageWidth = 300, TileBar = 48, TileAspect = 2.2;

    Border GalleryTileFor(GalleryItem item, CancellationToken ct)
    {
        var engine = new SeekRenderer { ClipToBounds = true, Intensity = 0.8 };
        engine.SetEdge(true);
        var colors = item.Colors.Select(TryColor).OfType<Color>().ToArray();
        if (colors.Length == 3) engine.SetColors(colors[0], colors[1], animate: false, colors[2]);
        else engine.SetColors(_songA, _songB, animate: false);
        SkinView? shader = null;
        Image? picture = null;
        var stage = new Grid { Width = TileStageWidth, Height = TileBar };
        stage.Children.Add(engine);
        if (IsLyrics(item)) engine.Visibility = Visibility.Hidden;
        else if (item.IsSkin)
        {
            engine.Look = item.Category is "visualizer" or "led" ? SeekStyle.Equalizer : SeekStyle.Classic;
            engine.Skinned = true;
            engine.Visibility = Visibility.Hidden;
            shader = new SkinView();
            stage.Children.Add(shader);
        }
        else
        {
            engine.Look = Enum.TryParse<SeekStyle>(item.Style, out var style) ? style : SeekStyle.Spectrum;
        }

        var screen = new Grid { Height = TileScreenHeight, Margin = new Thickness(6, 6, 6, 0), ClipToBounds = true, Background = TileDesk };
        screen.SizeChanged += (_, _) => screen.Clip = new RectangleGeometry(new Rect(screen.RenderSize), 5, 5);
        // The desk lit by the look's own colours, as on the website's cards.
        var glow = colors.Length > 0 ? colors[0] : TryColor(item.Accent) ?? ColorUtil.Brand;
        screen.Children.Add(new Border
        {
            Background = new RadialGradientBrush(ColorUtil.WithAlpha(glow, 0.34), ColorUtil.WithAlpha(glow, 0))
            {
                Center = new Point(0.5, 1.05), GradientOrigin = new Point(0.5, 1.05), RadiusX = 0.75, RadiusY = 1.15,
            },
        });
        LyricSlot? lyrics = null;
        if (IsLyrics(item))
        {
            // The lyrics are above the taskbar: a sliver of it along the bottom for them to stand on, as on the lyrics page.
            var strip = new Grid { Margin = new Thickness(6, 4, 6, 9), ClipToBounds = true };
            screen.Background = Wallpaper;
            screen.Children.Add(new Border { Height = 9, VerticalAlignment = VerticalAlignment.Bottom, Background = TaskbarBrush, BorderBrush = Hairline, BorderThickness = new Thickness(0, 1, 0, 0) });
            screen.Children.Add(strip);
            lyrics = new LyricSlot { Screen = strip };
        }
        else screen.Children.Add(new Viewbox { Child = stage, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom });
        if (item.IsSkin && item.PreviewUrl != null)
        {
            // The gallery's picture of the skin: for one with layer files until it is installed here, for the others while
            // its shader compiles the first time (a big one takes seconds). The tall picture of a skin with headroom fills
            // the screen, a bar's lies along its bottom.
            picture = new Image { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            screen.Children.Add(picture);
        }
        screen.Children.Add(TileBadges(item));

        var get = new Button { Padding = new Thickness(12, 3, 12, 3), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var heart = new Button
        {
            Padding = new Thickness(6, 2, 7, 2), FontSize = 12, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
        };
        var tile = GalleryItemCard(item, screen, heart, get);
        var entry = new GalleryTile(item, tile, engine, shader, picture, get) { Stage = stage, Heart = heart, Lyrics = lyrics };
        if (lyrics != null) _pendingPreviews[tile] = () => PreviewLyricsAsync(entry, ct);
        else if (shader is { } view) _pendingPreviews[tile] = () => PreviewSkinAsync(entry, ct);
        PaintGet(entry);
        PaintHeart(entry);
        get.Click += async (_, e) =>
        {
            e.Handled = true;
            await InstallAsync(entry);
        };
        heart.Click += async (_, e) =>
        {
            e.Handled = true;
            await ToggleHeartAsync(entry);
        };
        // The whole card puts it on the taskbar too, the way the looks on the progress page do.
        tile.Cursor = Cursors.Hand;
        tile.MouseLeftButtonUp += async (_, _) => await InstallAsync(entry);
        tile.ToolTip = item.Description.Length > 0 ? item.Description : null;
        _galleryTiles.Add(entry);
        return tile;
    }

    static readonly Brush TileDesk = Frozen(new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0F)));

    /// <summary>
    /// The tile's stage for a skin with headroom: the bar's 48 DIPs and its headroom above, as on a real taskbar, as wide
    /// as the tile's shape needs for all of it to show (the screen scales it down to fit).
    /// </summary>
    static void StageHeadroom(GalleryTile t, int headroom)
    {
        if (t.Stage is not { } stage || t.Shader is not { } shader || headroom <= 0) return;
        stage.Height = TileBar + headroom;
        stage.Width = Math.Max(TileStageWidth, Math.Round((TileBar + headroom) * TileAspect));
        shader.SetStage(headroom, TileBar);
    }

    /// <summary>On the screen's corner: its rank on a ranked list (gold for the first, silver for the podium) and "new".</summary>
    static StackPanel TileBadges(GalleryItem item)
    {
        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 6, 0, 0), IsHitTestVisible = false,
        };
        Border Badge(string text, Brush back, Brush fore) => new()
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 0, 4, 0), Background = back,
            Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = fore },
        };
        if (item.Rank is int rank)
        {
            var fore = rank == 1 ? new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x4D)) : rank <= 3 ? new SolidColorBrush(Color.FromRgb(0xE4, 0xE7, 0xEE)) : Brushes.White;
            badges.Children.Add(Badge("#" + rank, new SolidColorBrush(Color.FromArgb(0xC0, 0x10, 0x10, 0x14)), fore));
        }
        if (item.Fresh) badges.Children.Add(Badge(Loc.T("Set_Gal_Fresh"), new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), Brushes.White));
        return badges;
    }

    /// <summary>
    /// A gallery tile: the screen; the name; who made it (their page on the website, when they have one) and how long
    /// ago it came in; its downloads (and what it gathered this week on the hot list), its hearts, and its button.
    /// </summary>
    Border GalleryItemCard(GalleryItem item, UIElement screen, Button heart, Button get)
    {
        var dim = new SolidColorBrush(Color.FromArgb(0x9C, 255, 255, 255));
        var info = new StackPanel { Margin = new Thickness(9, 6, 8, 8) };
        info.Children.Add(new TextBlock { Text = item.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });

        var who = new Grid { Margin = new Thickness(0, 1, 0, 0) };
        who.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        who.ColumnDefinitions.Add(new ColumnDefinition());
        var author = new TextBlock { Text = item.Author, FontSize = 11, Foreground = dim, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 130 };
        if (item.CreatorUrl is { } page)
        {
            // Their page on the website: a click there opens it, not the look.
            author.Cursor = Cursors.Hand;
            author.ToolTip = Loc.T("Set_Gal_CreatorPage", item.Author);
            author.MouseEnter += (_, _) => author.TextDecorations = TextDecorations.Underline;
            author.MouseLeave += (_, _) => author.TextDecorations = null;
            author.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Open(page);
            };
        }
        who.Children.Add(author);
        if (item.Arrived is { } arrived)
        {
            var age = new TextBlock
            {
                Text = "  ·  " + Ago(arrived), FontSize = 11, Foreground = dim, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = Loc.T("Set_Gal_Arrived", arrived.ToLocalTime().ToString("dd/MM/yyyy")),
            };
            Grid.SetColumn(age, 1);
            who.Children.Add(age);
        }
        info.Children.Add(who);

        var foot = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition());
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stats = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stats.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, Foreground = dim, VerticalAlignment = VerticalAlignment.Center });
        stats.Children.Add(new TextBlock
        {
            Text = Count(item.Downloads), FontSize = 11.5, Foreground = dim, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Set_Gal_Downloads", item.Downloads),
        });
        // On the hot list, what it gathered this week, short beside the total (the rest on hover): room stays for the heart.
        if (item.WindowDownloads > 0 && _gallerySort == "hot")
            stats.Children.Add(new TextBlock
            {
                Text = "+" + Count(item.WindowDownloads), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Accent"),
                ToolTip = Loc.T("Set_Gal_WeekTip", item.WindowDownloads, item.WindowLikes),
            });
        stats.Children.Add(heart);
        foot.Children.Add(stats);
        Grid.SetColumn(get, 1);
        foot.Children.Add(get);
        info.Children.Add(foot);

        var body = new StackPanel();
        body.Children.Add(screen);
        body.Children.Add(info);
        return new Border
        {
            Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255)), Child = body,
        };
    }

    /// <summary>1 234 as "1.2k" past a thousand, so a tile's numbers stay short.</summary>
    static string Count(int n) => n >= 10000 ? $"{n / 1000}k" : n >= 1000 ? (n / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "k" : n.ToString();

    /// <summary>How long ago, the way people say it: today, yesterday, 9 days, 3 weeks, 2 months, a year.</summary>
    static string Ago(DateTimeOffset at)
    {
        int days = (int)Math.Max(0, (DateTimeOffset.Now - at).TotalDays);
        return days < 1 ? Loc.T("Set_Gal_AgoToday") : days < 2 ? Loc.T("Set_Gal_AgoYesterday")
            : days < 14 ? Loc.T("Set_Gal_AgoDays", days) : days < 60 ? Loc.T("Set_Gal_AgoWeeks", days / 7)
            : days < 365 ? Loc.T("Set_Gal_AgoMonths", days / 30) : days < 730 ? Loc.T("Set_Gal_AgoYear") : Loc.T("Set_Gal_AgoYears", days / 365);
    }

    void PaintHeart(GalleryTile t)
    {
        if (t.Heart is not { } heart) return;
        var coral = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = t.Item.Liked ? "" : "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11.5,
            Foreground = t.Item.Liked ? coral : new SolidColorBrush(Color.FromArgb(0x9C, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = Count(t.Item.Likes), FontSize = 11.5, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Foreground = t.Item.Liked ? coral : new SolidColorBrush(Color.FromArgb(0x9C, 255, 255, 255)),
        });
        heart.Content = row;
        heart.ToolTip = Loc.T(t.Item.Liked ? "Set_Gal_Unheart" : "Set_Gal_Heart");
        System.Windows.Automation.AutomationProperties.SetName(heart, Loc.T(t.Item.Liked ? "Set_Gal_Unheart" : "Set_Gal_Heart") + ": " + t.Item.Name);
    }

    /// <summary>A heart given or taken back: shown at once, then set to what the gallery counted (back as it was if it can't be reached).</summary>
    async Task ToggleHeartAsync(GalleryTile t)
    {
        int index = _galleryTiles.IndexOf(t);
        var before = t.Item;
        bool want = !before.Liked;
        var shown = t with { Item = before with { Liked = want, Likes = Math.Max(0, before.Likes + (want ? 1 : -1)) } };
        Replace(index, shown);
        try
        {
            var (liked, count) = await Hub.HeartAsync(before, want, CancellationToken.None);
            Replace(index, t with { Item = before with { Liked = liked, Likes = count } });
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                       or KeyNotFoundException or InvalidOperationException)
        {
            Replace(index, t with { Item = before });
            Log.Info($"Heart on '{before.Slug}' didn't reach the gallery: {ex.Message}");
        }

        void Replace(int i, GalleryTile now)
        {
            if (i >= 0 && i < _galleryTiles.Count && _galleryTiles[i].Tile == t.Tile) _galleryTiles[i] = now;
            PaintHeart(now);
        }
    }

    /// <summary>
    /// A skin's preview: its code fetched and compiled off the UI thread, then running in the tile, with what it draws
    /// above the taskbar when it has headroom.
    /// </summary>
    async Task PreviewSkinAsync(GalleryTile t, CancellationToken ct)
    {
        var item = t.Item;
        if (t.Shader is not { } shader) return;
        var picture = t.Picture;
        try
        {
            // A skin with layer files can only be shown with them. Run bare, it draws what it draws when its files
            // are missing (often a warning stripe), so the tile runs the copy installed here, layers and all, and
            // until there is one it shows the gallery's picture of the skin (#19).
            if (HasLayerFiles(item))
            {
                if (await Task.Run(() => InstalledWithLayers(item), ct) is { } local)
                {
                    if (ct.IsCancellationRequested) return;
                    if (picture != null) picture.Visibility = Visibility.Collapsed;
                    StageHeadroom(t, local.Headroom);
                    shader.SetSkin(local);
                    return;
                }
                if (picture != null && item.PreviewUrl != null && await Hub.ImageAsync(item.PreviewUrl, ct) is { } bytes
                    && !ct.IsCancellationRequested && DecodePicture(bytes, 480) is { } image)
                {
                    picture.Source = image;
                    picture.Visibility = Visibility.Visible;
                    return;
                }
            }
            // Not compiled here before: the picture shows while it compiles.
            if (picture != null && item.PreviewUrl != null && !Community.PreviewShaderKept(item)
                && await Hub.ImageAsync(item.PreviewUrl, ct) is { } shot && !ct.IsCancellationRequested && DecodePicture(shot, 480) is { } still)
            {
                picture.Source = still;
                picture.Visibility = Visibility.Visible;
            }
            var (bytecode, headroom, features) = await Hub.PreviewShaderAsync(item, ct);
            if (bytecode != null && !ct.IsCancellationRequested)
            {
                if (picture != null) picture.Visibility = Visibility.Collapsed;
                StageHeadroom(t, headroom);
                // With its engine 2.0 features (daytime, bloom, feedback): a skin compiled for them draws nothing without.
                shader.SetSkin(new SkinInfo("gallery:" + item.Slug, item.Name, item.Author, item.Description, SkinLibrary.ParseKind(item.Category),
                    bytecode, null, headroom, features));
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidDataException or DecoderFallbackException or IOException)
        {
        }
    }

    static bool IsLyrics(GalleryItem item) => item.IsSkin && item.Category == "lyrics";

    /// <summary>
    /// A lyric style's preview: running the demo song in the tile when all it needs is its own file (or it is installed
    /// here, files and all), else the gallery's picture of it.
    /// </summary>
    async Task PreviewLyricsAsync(GalleryTile t, CancellationToken ct)
    {
        var item = t.Item;
        if (t.Lyrics is not { } slot) return;
        try
        {
            SkinInfo? skin = null;
            if (HasLayerFiles(item)) skin = await Task.Run(() => InstalledWithLayers(item), ct);
            if (skin == null && t.Picture is { } picture && item.PreviewUrl != null && await Hub.ImageAsync(item.PreviewUrl, ct) is { } bytes
                && !ct.IsCancellationRequested && DecodePicture(bytes, 480) is { } image)
            {
                picture.Source = image;
                picture.Visibility = Visibility.Visible;
            }
            if (skin == null && !HasLayerFiles(item))
            {
                var text = await Hub.FetchAsync(item, ct, preview: true);
                skin = await Task.Run(() => SkinLibrary.FromSource("gallery " + LookPresets.SafeName(item.Slug), text), ct);
            }
            if (skin is not { Works: true, Lyrics: not null } || ct.IsCancellationRequested) return;
            var view = new LyricsSkinView(skin);
            DressPreview(view);
            if (item.Colors.Select(TryColor).OfType<Color>().ToArray() is { Length: 3 } own) view.SetColors(own[0], own[1], animate: false, own[2]);
            slot.Screen.Children.Clear();
            slot.Close = new LyricsCloseUp(view, SceneWidth);
            slot.Screen.Children.Add(slot.Close);
            slot.View = view;
            if (t.Picture != null) t.Picture.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidDataException or DecoderFallbackException or IOException)
        {
        }
    }

    /// <summary>A gallery skin that draws with layer files (Lottie, SVG, pictures) kept beside it.</summary>
    static bool HasLayerFiles(GalleryItem item) => item.IsSkin && item.Assets is { Count: > 0 };

    /// <summary>
    /// The copy installed here of a gallery skin with layer files, when it is the gallery's version and all its files
    /// are beside it, compiled: a tile can run that one with its layers. Null otherwise. Off the UI thread.
    /// </summary>
    SkinInfo? InstalledWithLayers(GalleryItem item)
    {
        if (!UpToDate(item)) return null;
        var file = LookPresets.SafeName(item.Slug) + ".hlsl";
        var folder = SkinLibrary.AssetFolder(file);
        if (item.Assets!.Any(a => !File.Exists(Path.Combine(folder, a.Name)))) return null;
        return SkinLibrary.Load(file) is { Works: true, Error: null } info ? info : null;
    }

    /// <summary>A picture from the server for a tile, decoded small; null when it isn't one WPF can read.</summary>
    static BitmapImage? DecodePicture(byte[] bytes, int width)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The item is on disk as the gallery has it now. A look fixed on the gallery after it was downloaded has
    /// another checksum, so Apply brings the new one down instead of keeping the old copy for good.
    /// </summary>
    bool UpToDate(GalleryItem item)
    {
        var path = Path.Combine(item.IsSkin ? SkinLibrary.Folder : LookPresets.Folder,
            LookPresets.SafeName(item.Slug) + (item.IsSkin ? ".hlsl" : ".json"));
        if (!File.Exists(path)) return false;
        if (item.Sha256.Length == 0) return true;
        try
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() == item.Sha256;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The item is the look on the taskbar right now.</summary>
    bool InUse(GalleryItem item)
    {
        var name = LookPresets.SafeName(item.Slug);
        if (IsLyrics(item)) return _s.LyricsAbove == LyricsAbove.Skin && _s.LyricsSkin == name + ".hlsl";
        if (item.IsSkin) return _s.Skin == name + ".hlsl";
        return LookPresets.List().FirstOrDefault(p => p.File == name + ".json") is { } preset && LookPresets.IsOn(preset, _s);
    }

    void PaintGet(GalleryTile t)
    {
        bool on = InUse(t.Item);
        // One button, as on the website: it downloads the look when it isn't here yet, then puts it on.
        t.Get.Content = on ? Loc.T("Set_Gal_InUse") : Loc.T("Set_Gal_Apply");
        t.Tile.BorderBrush = on ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
    }

    /// <summary>
    /// A musicbar:// link from the website: the item is fetched by its slug (from the gallery, checked as
    /// always), kept and put on the taskbar, and this page says so.
    /// </summary>
    public async Task OpenFromLinkAsync(string slug)
    {
        Page = GalleryPage;
        GalleryStatus.Text = Loc.T("Set_Gal_Loading");
        try
        {
            if (await Hub.ItemAsync(slug, CancellationToken.None) is not { } item)
            {
                GalleryStatus.Text = Loc.T("Set_Gal_NoSuchItem");
                return;
            }
            // The item as the gallery has it this moment: a tile loaded earlier may carry an older checksum.
            var entry = _galleryTiles.FirstOrDefault(t => t.Item.Slug == slug) is { } tile
                ? tile with { Item = item }
                : new GalleryTile(item, new Border(), new SeekRenderer(), null, null, new Button());
            await InstallAsync(entry);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (!await ApplyDownloadedAsync(slug)) GalleryStatus.Text = Loc.T("Set_Gal_Offline");
        }
    }

    /// <summary>A look downloaded before, put on without the gallery (no connection, or the site is down).</summary>
    async Task<bool> ApplyDownloadedAsync(string slug)
    {
        var name = LookPresets.SafeName(slug);
        string called = slug;
        if (File.Exists(Path.Combine(SkinLibrary.Folder, name + ".hlsl")))
        {
            if (SkinLibrary.KindOfFile(name + ".hlsl") == SkinKind.Lyrics) UseLyricSkin(name + ".hlsl");
            else
            {
                _s.Skin = name + ".hlsl";
                BuildSkinTiles();
            }
            // Never compiled here (or not since an update), it isn't on the taskbar until that is done.
            GalleryStatus.Text = Loc.T("Set_Gal_GettingReadyHint", slug);
            if (await Task.Run(() => SkinLibrary.Load(name + ".hlsl")) is { } made)
            {
                if (!made.Works)
                {
                    GalleryStatus.Text = Loc.T("Set_Skin_Broken", made.Error ?? "");
                    return true;
                }
                called = made.Name;
            }
        }
        else if (LookPresets.List().FirstOrDefault(p => p.File == name + ".json") is { } preset)
        {
            LookPresets.Apply(preset, _s);
        }
        else
        {
            return false;
        }
        RefreshLooks();
        BuildPresetTiles();
        foreach (var g in _galleryTiles) PaintGet(g);
        GalleryStatus.Text = Loc.T("Set_Gal_Applied", called);
        Log.Info($"Gallery link '{slug}' applied from the copy on disk (the gallery didn't answer)");
        return true;
    }

    /// <summary>A lyric style's file goes on: the lyrics shown, above the taskbar, in it.</summary>
    void UseLyricSkin(string file)
    {
        _s.LyricsSkin = file;
        _s.LyricsExpanded = true;
        _s.LyricsAbove = LyricsAbove.Skin;
        BuildLyricSkinTiles(open: true);
    }

    // Several pressed one after another: the last one pressed is the one that goes on, whichever is ready first (each
    // used to go on as it was done, so the slowest won). Three are made ready at once; one waiting its turn when another
    // is pressed is dropped.
    int _picks;
    readonly SemaphoreSlim _pickTurns = new(3);

    async Task InstallAsync(GalleryTile t)
    {
        int pick = ++_picks;
        bool turn = false;
        try
        {
            t.Get.IsEnabled = false;
            // A big skin compiles for a while the first time: said at once, or a click looks like it did nothing.
            if (t.Item.IsSkin)
            {
                t.Get.Content = Loc.T("Set_Gal_GettingReady");
                GalleryStatus.Text = Loc.T("Set_Gal_GettingReadyHint", t.Item.Name);
            }
            await _pickTurns.WaitAsync();
            turn = true;
            if (pick != _picks) return;
            bool fetched = !UpToDate(t.Item);
            if (fetched) await Hub.InstallAsync(t.Item, CancellationToken.None);
            var name = LookPresets.SafeName(t.Item.Slug);
            if (pick != _picks)
            {
                // Here now, in the list, but no longer the one asked for.
                if (fetched && t.Item.IsSkin && !IsLyrics(t.Item)) BuildSkinTiles();
                return;
            }
            if (IsLyrics(t.Item))
            {
                UseLyricSkin(name + ".hlsl");
                if (HasLayerFiles(t.Item) && t.Lyrics is { View: null }) _ = PreviewLyricsAsync(t, CancellationToken.None);
            }
            else if (t.Item.IsSkin)
            {
                // A new copy of the skin that is already on: let go of it for a moment so the bar loads the new file.
                if (fetched && _s.Skin == name + ".hlsl") _s.Skin = "";
                _s.Skin = name + ".hlsl";
                BuildSkinTiles();
                // On disk already but never compiled here (or not since an update): the bar has it once that is done.
                var made = await Task.Run(() => SkinLibrary.Load(name + ".hlsl"));
                if (made is { Works: false }) throw new InvalidDataException(made.Error ?? "the skin doesn't compile");
                if (pick != _picks) return;
                // Its layer files are here now: the tile runs the skin with them instead of showing its picture.
                if (HasLayerFiles(t.Item) && t.Shader != null) _ = PreviewSkinAsync(t, CancellationToken.None);
            }
            else if (LookPresets.List().FirstOrDefault(p => p.File == name + ".json") is { } preset)
            {
                LookPresets.Apply(preset, _s);
            }
            RefreshLooks();
            BuildPresetTiles();
            BuildShareChoices();
            GalleryStatus.Text = Loc.T(IsLyrics(t.Item) ? "Set_Gal_AppliedLyrics" : "Set_Gal_Applied", t.Item.Name);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidDataException or IOException or DecoderFallbackException)
        {
            if (pick == _picks) GalleryStatus.Text = Loc.T("Set_Gal_Failed", t.Item.Name, ex.Message);
            Log.Error($"Installing '{t.Item.Slug}' from the gallery failed", ex);
        }
        finally
        {
            if (turn) _pickTurns.Release();
            t.Get.IsEnabled = true;
            // The one that was on before isn't any more.
            foreach (var g in _galleryTiles) PaintGet(g);
            if (!_galleryTiles.Contains(t)) PaintGet(t);
        }
    }

    /// <summary>A gallery card: the live preview on a little dark screen, the name, who made it, and its button.</summary>
    Border GalleryCard(UIElement preview, string name, string line, UIElement action)
    {
        var screen = new Border
        {
            Height = 34, Margin = new Thickness(6, 6, 6, 0), Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0F)),
            Child = preview, ClipToBounds = true,
        };
        screen.SizeChanged += (_, _) => screen.Clip = new RectangleGeometry(new Rect(screen.RenderSize), 5, 5);
        var text = new StackPanel { Margin = new Thickness(9, 6, 6, 8) };
        text.Children.Add(new TextBlock { Text = name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = line, FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(text);
        Grid.SetColumn((UIElement)action, 1);
        if (action is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(action);
        var body = new StackPanel();
        body.Children.Add(screen);
        body.Children.Add(row);
        return new Border
        {
            Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255)), Child = body,
        };
    }

    /// <summary>Keeps the gallery's previews moving while its page is on screen, the ones in view only.</summary>
    void TickGallery(double progress)
    {
        if (_nearStale) FindNearTiles();
        double demo = 4.4 + _previewClock.Elapsed.TotalSeconds % (AboveStyles.DemoLength - 4.4);
        foreach (var t in _galleryTiles)
        {
            if (!_nearTiles.Contains(t.Tile)) continue;
            if (t.Lyrics is { } lyrics)
            {
                UpdatePreview(lyrics.View, TimeSpan.FromSeconds(demo));
                lyrics.Close?.Follow();
                continue;
            }
            t.Engine.SetState(progress, timeline: true, playing: true);
            t.Engine.Tick();
            t.Shader?.Update(t.Engine);
        }
        foreach (var (_, tile, engine) in _presetTiles)
        {
            if (!_nearTiles.Contains(tile)) continue;
            engine.SetState(progress, timeline: true, playing: true);
            engine.Tick();
        }
    }

    /// <summary>
    /// The tiles in the page's view or close to it (a skin tile starts its preview the first time), worked out
    /// again when the page scrolls, resizes or gets new tiles.
    /// </summary>
    void FindNearTiles()
    {
        _nearStale = false;
        _nearTiles.Clear();
        var view = new Rect(PageScroll.RenderSize);
        view.Inflate(0, 160);
        foreach (var tile in _galleryTiles.Select(t => t.Tile).Concat(_presetTiles.Select(p => p.Tile)))
        {
            // Not laid out yet: ask again next frame rather than guess (a guess would start every preview).
            if (!tile.IsArrangeValid || tile.RenderSize.Height == 0)
            {
                _nearStale = true;
                continue;
            }
            if (!tile.TransformToAncestor(PageScroll).TransformBounds(new Rect(tile.RenderSize)).IntersectsWith(view)) continue;
            _nearTiles.Add(tile);
            if (_pendingPreviews.Remove(tile, out var start)) _ = start();
        }
    }

    void GalleryMore_Click(object sender, RoutedEventArgs e)
    {
        _galleryPage++;
        LoadGallery(more: true);
    }

    void GalleryRefresh_Click(object sender, RoutedEventArgs e) => LoadGallery();

    void GalleryWeb_Click(object sender, RoutedEventArgs e) => Open(Community.Server + "/gallery");

    // ------------------------------------------------------------------ what this PC shared

    string? _myPage;

    /// <summary>
    /// What this app sent to the gallery (and the rest of the account it was finished with), each with how it is doing:
    /// waiting for review, in the gallery (downloads, hearts, this week's, its place on the week's hot list) or turned
    /// down. Hidden when it sent nothing or the gallery can't be reached.
    /// </summary>
    async void LoadMine()
    {
        try
        {
            var items = await Hub.MineAsync(CancellationToken.None);
            MineList.Children.Clear();
            for (int i = 0; i < items.Count; i++) MineList.Children.Add(MineRow(items[i], last: i == items.Count - 1));
            MinePanel.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _myPage = items.FirstOrDefault(i => i.Status == "approved" && i.CreatorUrl != null)?.CreatorUrl;
            MineCreatorPage.Visibility = _myPage != null ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                       or KeyNotFoundException or InvalidOperationException)
        {
            MinePanel.Visibility = Visibility.Collapsed;
            Log.Info($"The gallery didn't say what this PC shared: {ex.Message}");
        }
    }

    /// <summary>One sending, on a row of the list: its name and state on the left, its numbers on the right.</summary>
    Border MineRow(GalleryItem item, bool last)
    {
        var dim = new SolidColorBrush(Color.FromArgb(0x9C, 255, 255, 255));
        bool live = item.Status == "approved";
        var grid = new Grid { Margin = new Thickness(14, 9, 14, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        left.Children.Add(new TextBlock
        {
            FontSize = 11.5, Margin = new Thickness(0, 1, 0, 0),
            Text = item.Status switch
            {
                "pending" => Loc.T("Set_Gal_StPending"),
                "rejected" => Loc.T("Set_Gal_StRejected"),
                _ => item.Arrived is { } at ? Loc.T("Set_Gal_StIn", Ago(at)) : Loc.T("Set_Gal_StIn", ""),
            },
            Foreground = item.Status switch
            {
                "pending" => new SolidColorBrush(Color.FromRgb(0xFF, 0xC3, 0x6B)),
                "rejected" => new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A)),
                _ => dim,
            },
        });
        grid.Children.Add(left);
        if (live)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            void Stat(string glyph, string text, Brush brush, string tip)
            {
                var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0), ToolTip = tip };
                if (glyph.Length > 0)
                    pair.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11.5, Foreground = brush,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
                pair.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
                right.Children.Add(pair);
            }
            if (item.WeekRank is int rank && rank <= 20)
                Stat("", Loc.T("Set_Gal_WeekRank", rank), new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x4D)), Loc.T("Set_Gal_SortHint_hot"));
            if (item.WeekDownloads > 0 || item.WeekLikes > 0)
                Stat("", Loc.T("Set_Gal_Week", Count(item.WeekDownloads)), (Brush)FindResource("Accent"), Loc.T("Set_Gal_WeekTip", item.WeekDownloads, item.WeekLikes));
            Stat("", Count(item.Downloads), dim, Loc.T("Set_Gal_Downloads", item.Downloads));
            Stat("", Count(item.Likes), dim, Loc.T("Set_Gal_Hearts", item.Likes));
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
        }
        var row = new Border
        {
            Child = grid, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)),
        };
        if (live)
        {
            // Its page on the website: the numbers in full, the hearts, the comments of a look.
            row.Cursor = Cursors.Hand;
            row.ToolTip = Loc.T("Set_Gal_OpenPage");
            row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Color.FromArgb(0x0A, 255, 255, 255));
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => Open(item.PageUrl);
        }
        return row;
    }

    void MineCreatorPage_Click(object sender, RoutedEventArgs e)
    {
        if (_myPage != null) Open(_myPage);
    }

    // ------------------------------------------------------------------ presets kept here

    void BuildPresetTiles()
    {
        PresetGrid.Children.Clear();
        _presetTiles.Clear();
        var accent = (Brush)FindResource("Accent");
        foreach (var preset in LookPresets.List())
        {
            var engine = new SeekRenderer { Look = preset.Style, ClipToBounds = true, Intensity = preset.Intensity, Direction = preset.Direction };
            engine.SetEdge(true);
            engine.SetColors(preset.Colors[0], preset.Colors[1], animate: false, preset.Colors[2]);
            var remove = new Button { Content = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11, Padding = new Thickness(6, 3, 6, 3), ToolTip = Loc.T("Set_Gal_Remove") };
            var tile = GalleryCard(engine, preset.Name, preset.Style.ToString(), remove);
            tile.Cursor = Cursors.Hand;
            if (LookPresets.IsOn(preset, _s)) tile.BorderBrush = accent;
            var p = preset;
            tile.MouseLeftButtonUp += (_, _) =>
            {
                LookPresets.Apply(p, _s);
                RefreshLooks();
                BuildPresetTiles();
            };
            remove.Click += (_, e) =>
            {
                e.Handled = true;
                LookPresets.Delete(p.File);
                BuildPresetTiles();
                foreach (var t in _galleryTiles) PaintGet(t);
            };
            _presetTiles.Add((preset, tile, engine));
            PresetGrid.Children.Add(tile);
        }
        PresetsEmpty.Visibility = _presetTiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _nearStale = true;
    }

    // ------------------------------------------------------------------ sharing

    void BuildShareChoices()
    {
        var choices = new List<ShareChoice>();
        if (_s.Skin.Length == 0) choices.Add(new ShareChoice(Loc.T("Set_Gal_ShareLook", _s.SeekStyle), null));
        // Only skins compiled already (the Looks page compiles the rest on a pool thread): compiling here froze the page.
        foreach (var skin in SkinLibrary.List(compile: false).Where(k => k.Works)) choices.Add(new ShareChoice(Loc.T("Set_Gal_ShareSkin", skin.Name), skin));
        foreach (var skin in SkinLibrary.List(compile: false, lyrics: true).Where(k => k.Works)) choices.Add(new ShareChoice(Loc.T("Set_Gal_ShareLyrics", skin.Name), skin));
        var was = (ShareWhat.SelectedItem as ShareChoice)?.Label;
        ShareWhat.ItemsSource = choices;
        ShareWhat.SelectedItem = choices.FirstOrDefault(c => c.Label == was) ?? choices.FirstOrDefault();
    }

    /// <summary>
    /// Uploads the look as a draft, then opens the gallery's page for it in the browser: the person signs in with Google
    /// there and sends it for review, under their account's name. No nickname is needed here any more.
    /// </summary>
    async void Share_Click(object sender, RoutedEventArgs e)
    {
        string name = ShareName.Text.Trim(), about = ShareDesc.Text.Trim();
        if (name.Length < 2) { ShowShare(Loc.T("Set_Gal_NeedName"), false); return; }
        if (ShareWhat.SelectedItem is not ShareChoice choice) return;

        byte[] file;
        string fileName, category;
        byte[]? picture = null, clip = null;
        List<(string Name, byte[] Data)>? layers = null;
        if (choice.Skin is { } skin)
        {
            file = await File.ReadAllBytesAsync(Path.Combine(SkinLibrary.Folder, skin.File));
            fileName = skin.File;
            // A skin with layers goes with their files (Lottie, SVG, pictures from its own folder), or not at all.
            if (skin.Files.Count > 0)
            {
                var (found, missing) = Community.LayerFiles(skin);
                if (missing != null) { ShowShare(Loc.T("Set_Gal_LayerMissing", missing), false); return; }
                if (found.Count > Community.LayerFilesMax || found.Sum(l => (long)l.Data.Length) > Community.LayerBytesMax)
                {
                    ShowShare(Loc.T("Set_Gal_LayersTooBig"), false);
                    return;
                }
                layers = found;
            }
            category = skin.Kind switch
            {
                SkinKind.Visualizer => "visualizer",
                SkinKind.Led => "led",
                SkinKind.Decor => "skin",
                SkinKind.Lyrics => "lyrics",
                _ => "progress",
            };
            ShareButton.IsEnabled = false;
            ShowShare(Loc.T("Set_Gal_Preparing"), true);
            (picture, clip) = skin.Kind == SkinKind.Lyrics ? await LyricPreviewAsync(skin) : await SkinPreviewAsync(skin);
        }
        else
        {
            var (a, b, _) = Overlay?.PreviewPalette() ?? DemoPalette();
            var json = LookPresets.FromSettings(_s, name, about, a, b);
            if (json == null) return;
            file = Encoding.UTF8.GetBytes(json);
            fileName = LookPresets.SafeName(name) + ".json";
            category = SeekRenderer.IsLedStrip(_s.SeekStyle) ? "led" : SeekRenderer.IsVisualizer(_s.SeekStyle) ? "visualizer" : "progress";
            ShareButton.IsEnabled = false;
            ShowShare(Loc.T("Set_Gal_Preparing"), true);
            var preset = LookPresets.Parse(json, fileName);
            picture = PreviewPng(preset);
            clip = await PresetClipAsync(preset);
        }

        ShareButton.IsEnabled = false;
        ShowShare(Loc.T("Set_Gal_Sending"), true);
        var result = await Hub.SubmitAsync(fileName, file, name, about, category, picture, clip, CancellationToken.None, layers);
        ShareButton.IsEnabled = true;
        if (result is { Ok: true, FinishUrl: { } page })
        {
            Open(page);
            ShowShare(Loc.T("Set_Gal_Finish", name) + (result.Findings.Count > 0 ? "\n" + string.Join("\n", result.Findings) : ""), true);
            // The browser may not have come to the front, or the tab got closed: the same page again, a click away.
            var again = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(Loc.T("Set_Gal_FinishAgain"))) { NavigateUri = new Uri(page) };
            again.RequestNavigate += Link_RequestNavigate;
            ShareStatus.Inlines.Add(new System.Windows.Documents.LineBreak());
            ShareStatus.Inlines.Add(again);
        }
        else ShowShare(Loc.T(result.Message switch { "rate" => "Set_Gal_TooMany", "network" => "Set_Gal_Offline", _ => "Set_Gal_Refused" })
                       + (result.Findings.Count > 0 && result.Message != "network" ? "\n" + string.Join("\n", result.Findings) : ""), false);
    }

    void ShowShare(string text, bool good)
    {
        ShareStatus.Text = text;
        ShareStatus.Foreground = good ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A));
        ShareStatus.Visibility = Visibility.Visible;
    }

    /// <summary>The preset drawn a moment into its song, as the picture the gallery shows until someone adds a clip.</summary>
    static byte[]? PreviewPng(LookPreset? preset)
    {
        if (preset == null) return null;
        const double w = 960, h = 40;
        double time = 0;
        var engine = new SeekRenderer { Look = preset.Style, Intensity = preset.Intensity, Direction = preset.Direction, Width = w, Height = h, Clock = () => time };
        engine.SetEdge(true);
        engine.SetColors(preset.Colors[0], preset.Colors[1], animate: false, preset.Colors[2]);
        var host = new Grid { Width = w, Height = h, Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0F)) };
        host.Children.Add(engine);
        var stage = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
            SizeToContent = SizeToContent.WidthAndHeight, Content = host,
        };
        try
        {
            stage.Show();
            for (int i = 0; i < 150; i++)
            {
                time = 10 + i / 60.0;
                engine.SetState(0.62, timeline: true, playing: true);
                engine.Tick();
            }
            host.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)w * 2, (int)h * 2, 192, 192, PixelFormats.Pbgra32);
            rtb.Render(host);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception ex)
        {
            Log.Error("Drawing the preset's preview failed", ex);
            return null;
        }
        finally
        {
            stage.Close();
        }
    }

    // The gallery's animated preview, made as the admin's capture tool makes them: 6 s at 30 frames a second, 760 × 84,
    // the made-up song moving from 18 % to 82 % of the way through.
    const int ClipW = 760, ClipH = 84, ClipFps = 30, ClipFrames = 6 * ClipFps;
    // A skin with headroom gets the gallery's tall card: 760 × 332, the bar along the bottom and what it draws above it
    // over the desktop's colour, as the gallery's other tall previews (and the website's own clipper) show them.
    const int TallClipH = 332;
    static readonly Color ClipDesktop = Color.FromRgb(0x16, 0x1C, 0x28);

    /// <summary>A grabbed picture as one frame of the clip: ClipW × ClipH BGRA, top row first, whatever the screen's scale.</summary>
    static byte[] ClipPixels(BitmapSource shot) => ClipPixels(shot, ClipH, ClipH);

    /// <summary>
    /// A grabbed picture as one frame of a clip <paramref name="frameH"/> rows tall: scaled to ClipW × <paramref name="drawnH"/>,
    /// at the bottom of the frame, the desktop's colour above it (or its top cut off when it is taller).
    /// </summary>
    static byte[] ClipPixels(BitmapSource shot, int drawnH, int frameH)
    {
        BitmapSource source = shot;
        if (source.PixelWidth != ClipW || source.PixelHeight != drawnH)
            source = new TransformedBitmap(source, new ScaleTransform((double)ClipW / source.PixelWidth, (double)drawnH / source.PixelHeight));
        if (source.Format != PixelFormats.Bgra32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[ClipW * frameH * 4];
        int pad = Math.Max(0, frameH - drawnH), cut = Math.Max(0, drawnH - frameH);
        for (int i = 0; i < pad * ClipW; i++)
        {
            pixels[i * 4] = ClipDesktop.B;
            pixels[i * 4 + 1] = ClipDesktop.G;
            pixels[i * 4 + 2] = ClipDesktop.R;
            pixels[i * 4 + 3] = 255;
        }
        var drawn = new byte[ClipW * (drawnH - cut) * 4];
        source.CopyPixels(new Int32Rect(0, cut, ClipW, drawnH - cut), drawn, ClipW * 4, 0);
        Buffer.BlockCopy(drawn, 0, pixels, pad * ClipW * 4, drawn.Length);
        return pixels;
    }

    /// <summary>A shared look (a preset) as the gallery's 6 s clip, drawn by the engine; null if Windows can't encode it.</summary>
    static async Task<byte[]?> PresetClipAsync(LookPreset? preset)
    {
        if (preset == null) return null;
        double time = 0;
        var engine = new SeekRenderer { Look = preset.Style, Intensity = preset.Intensity, Direction = preset.Direction, Width = ClipW, Height = ClipH, Clock = () => time };
        engine.SetEdge(true);
        engine.SetColors(preset.Colors[0], preset.Colors[1], animate: false, preset.Colors[2]);
        var host = new Grid { Width = ClipW, Height = ClipH, Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0F)) };
        host.Children.Add(engine);
        var stage = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
            SizeToContent = SizeToContent.WidthAndHeight, Content = host,
        };
        try
        {
            stage.Show();
            var frames = new List<byte[]>(ClipFrames);
            for (int i = 0; i < ClipFrames; i++)
            {
                time = 20 + i / (double)ClipFps;
                engine.SetState(0.18 + 0.64 * i / (ClipFrames - 1), timeline: true, playing: true);
                engine.Tick();
                host.UpdateLayout();
                var rtb = new RenderTargetBitmap(ClipW, ClipH, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(host);
                frames.Add(ClipPixels(rtb));
                if (i % 30 == 0) await Dispatcher.Yield(DispatcherPriority.Background);
            }
            return await ClipEncoder.Mp4Async(frames, ClipW, ClipH, ClipFps);
        }
        catch (Exception ex)
        {
            Log.Error("Drawing the preset's clip failed", ex);
            return null;
        }
        finally
        {
            stage.Close();
        }
    }

    /// <summary>
    /// A skin for the gallery: its picture a moment into the song, and its 6 s animated clip (since 1.8.6, so a skin's
    /// author no longer has to make one). A shader only draws on the graphics card, so the skin runs in a window off
    /// screen (on the card) and each picture is taken as Windows composed it. Either may come back null.
    /// </summary>
    async Task<(byte[]? Png, byte[]? Mp4)> SkinPreviewAsync(SkinInfo skin)
    {
        // A skin with headroom is shown with it, in the gallery's tall frame: the biggest bar that still fits its whole
        // headroom there (84 DIP up to 141 DIP of headroom), the headroom scaled with the bar, as the capture tool draws
        // the gallery's own. A skin with layer files keeps a real taskbar's 48 DIP: its pictures are placed in DIPs.
        const double w = ClipW;
        int head = skin.Headroom;
        bool layered = skin.Features?.HasLayers == true;
        double bar = head <= 0 ? ClipH : layered ? 48 : Math.Min(ClipH, Math.Floor(TallClipH / (1 + head / 48.0)));
        double up = head <= 0 ? 0 : layered ? head : Math.Round(head * bar / 48);
        double h = bar + up;
        int frameH = head > 0 ? TallClipH : ClipH, drawnH = (int)Math.Round(h);
        double time = 0;
        var engine = new SeekRenderer { Look = skin.Visualizer ? SeekStyle.Equalizer : SeekStyle.Classic, Skinned = true,
            Visibility = Visibility.Hidden, Width = w, Height = h, Clock = () => time };
        engine.SetEdge(true);
        var palette = StylePalettes.For(_s, StylePalettes.KeyForSkin(skin.File));
        engine.SetColors(palette?.A ?? _songA, palette?.B ?? _songB, animate: false, palette?.C);
        var shader = new SkinView();
        shader.SetSkin(skin);
        if (up > 0) shader.SetStage(up, bar);
        var host = new Grid { Width = w, Height = h, Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0F)) };
        // Above the bar is the desktop: no ground of the bar's there.
        if (up > 0) host.Children.Add(new Border { Height = up, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(ClipDesktop) });
        host.Children.Add(engine);
        host.Children.Add(shader);
        var stage = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Left = -20000, Top = -20000, SizeToContent = SizeToContent.WidthAndHeight, Content = host,
        };
        try
        {
            stage.Show();
            for (int i = 0; i < 90; i++)
            {
                time = 10 + i / 30.0;
                engine.SetState(0.62, timeline: true, playing: true);
                engine.Tick();
                shader.Update(engine);
                if (i % 15 == 0) await Task.Delay(16);
            }
            await Task.Delay(150);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(stage).Handle;
            if (!Interop.Native.GetWindowRect(hwnd, out var r) || r.Width <= 0 || r.Height <= 0) return (null, null);
            // A heavy skin may not have drawn its first frame yet: the picture then comes back black, without
            // even the window's dark ground. Keep it running and look again; a black picture is never sent.
            BitmapSource? source = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                var shot = GrabWindow(hwnd, r.Width, r.Height);
                if (!IsBlack(shot))
                {
                    source = shot;
                    break;
                }
                for (int i = 0; i < 12; i++)
                {
                    time += 1 / 30.0;
                    engine.Tick();
                    shader.Update(engine);
                    await Task.Delay(16);
                }
            }
            if (source == null)
            {
                Log.Info($"The preview of {skin.File} stayed black: shared without a picture");
                return (null, null);
            }
            // A tall picture in the tall frame, so the gallery gives its card the tall shape too.
            if (head > 0)
            {
                var framed = ClipPixels(source, drawnH, frameH);
                source = BitmapSource.Create(ClipW, frameH, 96, 96, PixelFormats.Bgra32, null, framed, ClipW * 4);
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var png = stream.ToArray();

            // The clip: a frame on each step of a steady clock, each one waited for so it shows its own moment.
            var frames = new List<byte[]>(ClipFrames);
            for (int i = 0; i < ClipFrames; i++)
            {
                time = 20 + i / (double)ClipFps;
                engine.SetState(0.18 + 0.64 * i / (ClipFrames - 1), timeline: true, playing: true);
                engine.Tick();
                shader.Update(engine);
                await Dispatcher.Yield(DispatcherPriority.Background);
                await Task.Delay(30);
                frames.Add(ClipPixels(GrabWindow(hwnd, r.Width, r.Height), drawnH, frameH));
            }
            byte[]? mp4 = null;
            try
            {
                mp4 = await ClipEncoder.Mp4Async(frames, ClipW, frameH, ClipFps);
            }
            catch (Exception ex)
            {
                Log.Error("Encoding the skin's clip failed", ex);
            }
            Log.Info($"The preview of {skin.File}: picture {png.Length / 1024} KB, clip {(mp4 == null ? "none" : $"{mp4.Length / 1024} KB")}");
            return (png, mp4);
        }
        catch (Exception ex)
        {
            Log.Error("Drawing the skin's preview failed", ex);
            return (null, null);
        }
        finally
        {
            stage.Close();
        }
    }

    /// <summary>A window's picture as Windows composed it (works off screen, and for what the graphics card draws).</summary>
    static BitmapSource GrabWindow(IntPtr hwnd, int width, int height)
    {
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);
        PrintWindow(hwnd, memory, 2 /* PW_RENDERFULLCONTENT */);
        SelectObject(memory, old);
        var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        Interop.Native.DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(IntPtr.Zero, screen);
        return source;
    }

    /// <summary>Nothing drawn at all: every pixel black (the stage's ground alone is a dark grey, not black).</summary>
    static bool IsBlack(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] > 4 || pixels[i + 1] > 4 || pixels[i + 2] > 4) return false;
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    static Color? TryColor(string hex)
    {
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(hex, "^#[0-9A-Fa-f]{6}$") ? (Color)ColorConverter.ConvertFromString(hex) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ the sponsor's banner

    IReadOnlyList<AdBanner> _ads = [];
    readonly Dictionary<int, BitmapImage> _adImages = [];
    readonly HashSet<int> _adsSeen = [];
    DispatcherTimer? _adTimer;
    int _adIndex;

    /// <summary>Banners from the website, one at a time, sliding on when there are several. Nothing shows when none load.</summary>
    async void LoadAds()
    {
        var (ads, seconds) = await Hub.AdsAsync(CancellationToken.None);
        foreach (var ad in ads)
        {
            if (await Hub.ImageAsync(ad.ImageUrl, CancellationToken.None) is not { } bytes) continue;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 1400;
                image.StreamSource = new MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                _adImages[ad.Id] = image;
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException)
            {
            }
        }
        _ads = ads.Where(a => _adImages.ContainsKey(a.Id)).ToList();
        if (_ads.Count == 0 || !IsLoaded) return;
        AdDots.Children.Clear();
        if (_ads.Count > 1)
            foreach (var _ in _ads) AdDots.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(3, 0, 0, 0) });
        ShowAd(0, animate: false);
        AdBand.Visibility = Visibility.Visible;
        if (_ads.Count > 1)
        {
            _adTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            _adTimer.Tick += (_, _) => { if (!AdBand.IsMouseOver) ShowAd((_adIndex + 1) % _ads.Count, animate: true); };
            _adTimer.Start();
            Closed += (_, _) => _adTimer.Stop();
        }
    }

    void ShowAd(int index, bool animate)
    {
        _adIndex = index;
        var ad = _ads[index];
        AdImage.Source = _adImages[ad.Id];
        AdImage.ToolTip = ad.Alt.Length > 0 ? ad.Alt : ad.Title;
        AutomationProperties_SetName(ad.Alt.Length > 0 ? ad.Alt : ad.Title);
        for (int i = 0; i < AdDots.Children.Count; i++)
            ((Border)AdDots.Children[i]).Background = new SolidColorBrush(i == index ? Colors.White : Color.FromArgb(0x66, 255, 255, 255));
        if (animate) AdImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(450)));
        if (_adsSeen.Add(ad.Id)) _ = Hub.SeenAsync(ad);
    }

    void AutomationProperties_SetName(string name) => System.Windows.Automation.AutomationProperties.SetName(AdBand, name);

    void AdBand_Click(object sender, MouseButtonEventArgs e)
    {
        if (_ads.Count == 0) return;
        Open(_ads[_adIndex].ClickUrl);
    }
}
