using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lantern.Core;

namespace Lantern.App;

internal sealed class LinkPreviewCard : StackPanel
{
    private readonly Button card = new() { Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Action<LinkPreviewCard>? start;
    private readonly Action open;
    private OnlineVideo? video;
    private InlineVideoPlayer? player;
    internal Uri Link { get; }
    internal bool Playing => player is not null;
    internal bool HasPagePreview { get; private set; }
    internal Action? PreviewShown { private get; set; }

    internal LinkPreviewCard(Uri uri, LinkPreviews previews, Action open, Action<LinkPreviewCard>? start = null)
    {
        Link = uri;
        this.open = open;
        this.start = start;
        video = OnlineVideo.FromLink(uri);
        Margin = start is null ? new Thickness(0, 0, 0, 12) : new Thickness(0, 6, 0, 0);
        if (start is not null) { HorizontalAlignment = HorizontalAlignment.Left; card.Width = 340; }
        Children.Add(card);
        card.ToolTip = uri.AbsoluteUri;
        var stack = new StackPanel();
        card.Content = stack;
        var hero = new Image { Height = start is null ? 112 : 172, Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        hero.SizeChanged += (_, e) => hero.Clip = new RectangleGeometry(new Rect(new Point(), e.NewSize), 6, 6);
        stack.Children.Add(hero);
        var text = new StackPanel { Margin = new Thickness(10) };
        stack.Children.Add(text);
        var fallbackTitle = video?.Embedded == true ? "Video · " + uri.Host : uri.GetLeftPart(UriPartial.Path);
        var title = Label(fallbackTitle, "TextBrush", 14);
        title.FontWeight = FontWeights.SemiBold;
        var description = Label("", "MutedBrush", 12);
        description.Visibility = Visibility.Collapsed;
        var site = Label(uri.Host, "AccentBrush", 11);
        var play = Label("▶  Phát trong chat", "AccentBrush", 13);
        play.FontWeight = FontWeights.SemiBold;
        play.Visibility = start is not null && video is not null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var label in new[] { title, description, site, play }) text.Children.Add(label);
        card.Click += (_, _) => { if (!TryPlay()) open(); };

        bool started = false;
        async void Load()
        {
            if (started || !IsVisible) return;
            started = true;
            var preview = await previews.GetAsync(uri);
            if (preview is null) return;
            if (preview.Title.Length > 0) title.Text = preview.Title;
            if (preview.Description.Length > 0)
            {
                description.Text = preview.Description;
                description.Visibility = Visibility.Visible;
            }
            if (!string.Equals(preview.SiteName, uri.Host, StringComparison.OrdinalIgnoreCase) && preview.SiteName.Length > 0)
                site.Text = preview.SiteName + " · " + uri.Host;
            video = preview.Video ?? video;
            if (start is not null && video is not null) play.Visibility = Visibility.Visible;
            if (preview.ImageBytes is { Length: > 0 } bytes)
            {
                try
                {
                    using var stream = new MemoryStream(bytes);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 680;
                    bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                    hero.Source = bitmap; hero.Visibility = Visibility.Visible;
                }
                catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or IOException) { }
            }
            HasPagePreview = preview.FromPage && (preview.Title.Length > 0 || preview.Description.Length > 0 || hero.Source is not null);
            if (HasPagePreview && preview.Title.Length == 0) title.Text = preview.SiteName.Length > 0 ? preview.SiteName : uri.Host;
            if (HasPagePreview) PreviewShown?.Invoke();
        }
        Loaded += (_, _) => Load();
        IsVisibleChanged += (_, _) => Load();
    }

    internal bool TryPlay()
    {
        if (start is null || video is null || !IsVisible) return false;
        if (player is not null) return true;
        start(this);
        player = new InlineVideoPlayer(video, open, Stop);
        card.Visibility = Visibility.Collapsed;
        Children.Add(player);
        return true;
    }

    internal void Stop()
    {
        if (player is null) return;
        player.Dispose();
        Children.Remove(player);
        player = null;
        card.Visibility = Visibility.Visible;
    }

    private static TextBlock Label(string value, string brush, double size)
    {
        var label = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = size * 3.2, Margin = new Thickness(0, 2, 0, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return label;
    }
}
