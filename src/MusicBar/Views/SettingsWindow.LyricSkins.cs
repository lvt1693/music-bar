using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MusicBar.Infrastructure;
using MusicBar.Models;
using MusicBar.Services;

namespace MusicBar.Views;

/// <summary>
/// The lyric styles people make ("//! kind: lyrics", docs/lyrics.md) on the lyrics page: a tile for each one in the Skins
/// folder after the built-in ones, bringing one in from a file, the samples, the online gallery, and the picture and clip
/// one is shared with. A file saved while the page is open is read again at once, so its maker watches it change.
/// </summary>
public partial class SettingsWindow
{
    int _lyricListing;
    string _lyricFiles = "";
    long _lyricFilesAt;

    /// <summary>
    /// The styles in the folder, listed on a pool thread (one with a shader may have to be compiled). A style whose file
    /// hasn't changed keeps the tile it has. With <paramref name="open"/>, the page with the one in use comes up; with
    /// <paramref name="files"/>, the one where the styles from files begin.
    /// </summary>
    async void BuildLyricSkinTiles(bool open = false, bool files = false)
    {
        int listing = ++_lyricListing;
        _lyricFiles = LyricFilesNow();
        var skins = await Task.Run(() => SkinLibrary.List(lyrics: true));
        if (listing != _lyricListing) return;
        foreach (var tile in _lyricTiles.Where(t => t.Entry.Skin != null && !skins.Contains(t.Entry.Skin, ReferenceEqualityComparer.Instance)).ToList())
        {
            _lyricTiles.Remove(tile);
            LyricStyleGrid.Children.Remove(tile.Tile);
            _stageViews.Remove(KeyOf(tile.Entry));
            if (_lyricHovered == tile) _lyricHovered = null;
        }
        for (int i = 0; i < skins.Count; i++)
        {
            int at = AboveStyles.All.Length + i;
            if (at < _lyricTiles.Count && ReferenceEquals(_lyricTiles[at].Entry.Skin, skins[i])) continue;
            var entry = AboveStyles.Of(skins[i]);
            var tile = MakeLyricTile(entry);
            AddLyricDelete(tile, entry.Skin!);
            if (!entry.Skin!.Works) tile.Opacity = 0.75;
            // MakeLyricTile put it at the end; its place is by name, among the other files.
            var item = _lyricTiles[^1];
            _lyricTiles.RemoveAt(_lyricTiles.Count - 1);
            _lyricTiles.Insert(Math.Min(at, _lyricTiles.Count), item);
            LyricStyleGrid.Children.Insert(Math.Min(at, LyricStyleGrid.Children.Count), tile);
        }
        ShowLyricPage(open ? Math.Max(0, _lyricTiles.FindIndex(t => t.Entry.IsOn(_s))) / LyricPageSize
            : files ? AboveStyles.All.Length / LyricPageSize : _lyricPage);
        RefreshLyricStyles();
    }

    /// <summary>The lyric styles' files and when each was saved: another list, and there is something to read again.</summary>
    static string LyricFilesNow()
    {
        try
        {
            if (!Directory.Exists(SkinLibrary.Folder)) return "";
            return string.Join("|", new DirectoryInfo(SkinLibrary.Folder).EnumerateFiles("*.hlsl").Select(f => $"{f.Name}:{f.LastWriteTimeUtc.Ticks}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>Every second and a half while the page is on screen: a style's file saved, added or taken away shows.</summary>
    void CheckLyricFiles()
    {
        long now = Environment.TickCount64;
        if (now - _lyricFilesAt < 1500) return;
        _lyricFilesAt = now;
        if (LyricFilesNow() != _lyricFiles) BuildLyricSkinTiles();
    }

    void AddLyricDelete(Border tile, SkinInfo skin)
    {
        var remove = new Button
        {
            Content = "\uE74D", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11, Padding = new Thickness(6, 3, 6, 3),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 9, 0),
            ToolTip = Loc.T("Set_LyrSkin_Delete"), Opacity = 0.85,
        };
        remove.Click += (_, e) =>
        {
            e.Handled = true;
            var answer = MessageBox.Show(this, Loc.T("Set_Skin_DeleteAsk", skin.Name), Loc.T("Set_LyrSkin_Delete"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
            if (_s.LyricsAbove == LyricsAbove.Skin && _s.LyricsSkin == skin.File) _s.LyricsAbove = LyricsAbove.Off;
            SkinLibrary.Delete(skin.File);
            BuildLyricSkinTiles();
        };
        var body = tile.Child;
        tile.Child = null;
        var layered = new Grid();
        layered.Children.Add(body);
        layered.Children.Add(remove);
        tile.Child = layered;
    }

    /// <summary>The style in use, when it is somebody's: what to say about its file, and what is wrong with its lines.</summary>
    void RefreshLyricSkinOptions(AboveStyles.Entry inUse)
    {
        LyricsOverWindows.Visibility = inUse.Skin?.Lyrics is { OnlyOnBar: true } ? Visibility.Collapsed : Visibility.Visible;
        if (inUse.Skin is not { Lyrics: { } spec } skin) return;
        var notes = spec.Problems.ToList();
        foreach (var file in LyricSkinAssets.For(skin).Missing) notes.Add(Loc.T("Set_LyrSkin_Missing", file, Path.GetFileNameWithoutExtension(skin.File)));
        if (spec.HasMain && skin.Bytecode == null) notes.Add(Loc.T("Set_LyrSkin_NoShader"));
        LyricSkinFile.Description = skin.File + (notes.Count > 0 ? "\n" + string.Join("\n", notes) : "");
    }

    // ------------------------------------------------------------------ bringing one in

    void LyricSkinImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("Set_LyrSkin_Filter") + " (*.hlsl)|*.hlsl|*.*|*.*", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        BringLyricSkins(dialog.FileNames);
    }

    void BringLyricSkins(IReadOnlyList<string> paths)
    {
        var lines = new List<string>();
        var errors = new List<string>();
        SkinInfo? last = null;
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            try
            {
                var skin = SkinLibrary.Import(path);
                if (skin.Kind != SkinKind.Lyrics && skin.Works)
                {
                    // A skin for the bar picked here by mistake: it is in, on the page it belongs to.
                    lines.Add(Loc.T("Set_LyrSkin_NotLyrics", skin.Name));
                    BuildSkinTiles();
                    continue;
                }
                if (!skin.Works)
                {
                    errors.Add($"{name}: {skin.Error}");
                    lines.Add(Loc.T("Set_Skin_ImportFailed", name, skin.Error ?? ""));
                    continue;
                }
                last = skin;
                lines.Add(Loc.T("Set_Skin_Imported", skin.Name));
                // It works, but a line was left out or a file is missing: worth fixing, so it is said and can be copied.
                var notes = skin.Lyrics!.Problems.Concat(LyricSkinAssets.For(skin).Missing.Select(f => Loc.T("Set_LyrSkin_Missing", f, Path.GetFileNameWithoutExtension(skin.File)))).ToList();
                if (notes.Count == 0) continue;
                lines.AddRange(notes);
                errors.Add($"{name}:\n{string.Join("\n", notes)}");
            }
            catch (Exception ex)
            {
                Log.Error("Importing a lyric style failed", ex);
                errors.Add($"{name}: {ex.Message}");
                lines.Add(Loc.T("Set_Skin_ImportFailed", name, ex.Message));
            }
        }
        // One brought in and working goes on, which is what bringing it in was for.
        if (last != null && paths.Count == 1) ChooseLyricStyle(AboveStyles.Of(last));
        BuildLyricSkinTiles(open: true);
        ShowLyricSkinStatus(string.Join("\n", lines));
        _lyricSkinErrors = string.Join("\n", errors);
        LyricSkinCopyError.Visibility = errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    string _lyricSkinErrors = "";

    void ShowLyricSkinStatus(string text)
    {
        LyricSkinStatus.Text = text;
        LyricSkinStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void LyricSkinCopyError_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_lyricSkinErrors);
            ShowLyricSkinStatus(Loc.T("Set_Skin_CopiedError"));
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            Log.Error("Copying the lyric style's error failed", ex);
        }
    }

    void LyricSkinSamples_Click(object sender, RoutedEventArgs e)
    {
        int added = SkinLibrary.InstallLyricSamples();
        // They come after the built-in styles: that page comes up, or it looks as if nothing happened.
        BuildLyricSkinTiles(files: true);
        ShowLyricSkinStatus(Loc.T(added > 0 ? "Set_LyrSkin_SamplesAdded" : "Set_LyrSkin_SamplesThere", added));
    }

    void LyricSkinOnline_Click(object sender, RoutedEventArgs e)
    {
        _galleryCategory = "lyrics";
        bool asked = _galleryAsked;
        Page = GalleryPage;
        PaintGalleryTabs();
        // Opened before on another tab: the list is asked for again. The first time, opening the page asks.
        if (asked) LoadGallery();
    }

    void LyricSkinGuide_Click(object sender, RoutedEventArgs e) => Open(GuideUrl("lyrics"));

    /// <summary>The style's file in whatever edits text here; saved, it changes on the taskbar and on this page.</summary>
    void LyricSkinEdit_Click(object sender, RoutedEventArgs e)
    {
        if (LyricStyleInUse().Skin is not { } skin) return;
        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Path.Combine(SkinLibrary.Folder, skin.File)}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Opening the lyric style's file failed", ex);
        }
    }

    void LyricSkinShare_Click(object sender, RoutedEventArgs e)
    {
        if (LyricStyleInUse().Skin is not { } skin) return;
        Page = GalleryPage;
        BuildShareChoices();
        ShareWhat.SelectedItem = ((IEnumerable<ShareChoice>)ShareWhat.ItemsSource).FirstOrDefault(c => c.Skin?.File == skin.File);
        ShareName.Text = skin.Name;
        ShareDesc.Text = skin.Description;
        ShareName.BringIntoView();
        ShareName.Focus();
    }

    // ------------------------------------------------------------------ its picture and clip for the gallery

    /// <summary>
    /// A lyric style for the gallery: the demo song sung over a made-up desktop and taskbar in the gallery's tall frame,
    /// 6 s at 30 frames a second, and a picture out of it. Every frame is drawn at its exact time and waited for, so the
    /// clip is as smooth as the style is on screen, whatever this PC is doing meanwhile.
    /// </summary>
    async Task<(byte[]? Png, byte[]? Mp4)> LyricPreviewAsync(SkinInfo skin)
    {
        try
        {
            // The stretch of the demo song where three lines follow on.
            const double first = 10.4, seconds = 6;
            double now = 0;
            var view = new LyricsSkinView(skin) { Waits = true, Clock = () => now };
            view.Configure(true, BundledFonts.Resolve("Be Vietnam Pro"));
            view.SetColors(_songA, _songB, animate: false);
            view.SetTrack(Loc.T("LyrDemo_Title"), Loc.T("LyrDemo_Artist"));
            view.ShowLyrics(AboveStyles.DemoSong());
            double strip = Math.Min(view.Strip.Width, SceneWidth), high = view.Strip.Height;
            // A style that goes on down into the taskbar has the clip's all to itself.
            view.SetBar(SceneBar, 0, strip);
            view.Measure(new Size(strip, high + view.BarPart));
            view.Arrange(new Rect(0, 0, strip, high + view.BarPart));
            void Run(double from, double to)
            {
                for (double t = from; t < to; t += 1 / 60.0) Step(t);
            }
            void Step(double t)
            {
                now = t;
                view.Progress = t / AboveStyles.DemoLength;
                view.Update(TimeSpan.FromSeconds(t), true, null);
            }

            // How close to look: near enough that the words are read on a small card, and nothing drawn is cut off.
            var ink = Rect.Empty;
            for (double t = first; t < first + seconds; t += 0.5)
            {
                Step(t);
                if (view.Ink() is { IsEmpty: false } box) ink.Union(box);
            }
            if (ink.IsEmpty) return (null, null);
            const double aspect = (double)ClipW / TallClipH, bar = SceneBar;
            double middle = Math.Clamp(ink.Left + ink.Width / 2, 0, strip);
            double width = Math.Max(Math.Max(ink.Width + 60, 460), (high - ink.Top + bar + 26) * aspect), height = width / aspect;
            double zoom = ClipW / width;
            view.Detail = zoom;

            var frames = new List<byte[]>((int)(seconds * ClipFps));
            byte[]? png = null;
            Run(first - 0.6, first);
            for (int i = 0; i < seconds * ClipFps; i++)
            {
                // Half a frame ago too: a shader that builds on its last picture moves as it does on a 60 Hz screen.
                Step(first + (i - 0.5) / ClipFps);
                Step(first + i / (double)ClipFps);
                var scene = new DrawingVisual();
                using (var dc = scene.RenderOpen())
                {
                    dc.DrawRectangle(Wallpaper, null, new Rect(0, 0, ClipW, TallClipH));
                    dc.PushTransform(new ScaleTransform(zoom, zoom));
                    var taskbar = new Rect(0, height - bar, width, bar);
                    dc.DrawRectangle(TaskbarBrush, null, taskbar);
                    dc.DrawRectangle(Hairline, null, new Rect(0, height - bar, width, 1));
                    // Icons a taskbar has in its middle, as plain rounded squares: the lyrics are what to look at.
                    for (int k = 0; k < 5 && view.BarPart <= 0; k++)
                        dc.DrawRoundedRectangle(ClipIcons, null, new Rect(width / 2 - 98 + k * 42, height - bar / 2 - 12, 24, 24), 6, 6);
                    dc.DrawImage(view.Frame, new Rect(width / 2 - middle, height - bar - high, strip, high + view.BarPart));
                    dc.Pop();
                }
                var shot = new RenderTargetBitmap(ClipW, TallClipH, 96, 96, PixelFormats.Pbgra32);
                shot.Render(scene);
                frames.Add(ClipPixels(shot, TallClipH, TallClipH));
                // The picture: the first line about half sung.
                if (i == (int)(1.7 * ClipFps))
                {
                    var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(shot) } };
                    using var stream = new MemoryStream();
                    encoder.Save(stream);
                    png = stream.ToArray();
                }
                if (i % 4 == 0) await Dispatcher.Yield(DispatcherPriority.Background);
            }
            byte[]? mp4 = null;
            try
            {
                mp4 = await ClipEncoder.Mp4Async(frames, ClipW, TallClipH, ClipFps);
            }
            catch (Exception ex)
            {
                Log.Error("Encoding the lyric style's clip failed", ex);
            }
            Log.Info($"The preview of {skin.File}: picture {png?.Length / 1024} KB, clip {(mp4 == null ? "none" : $"{mp4.Length / 1024} KB")}");
            return (png, mp4);
        }
        catch (Exception ex)
        {
            Log.Error("Drawing the lyric style's preview failed", ex);
            return (null, null);
        }
    }

    static readonly Brush ClipIcons = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)));
}
