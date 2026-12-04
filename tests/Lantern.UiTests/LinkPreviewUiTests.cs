using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lantern.App;
using Lantern.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal sealed partial class UiHarness
{
    private async Task CheckLiveLink(MainWindow window, PeerNode node, PeerNode remote, Uri link)
    {
        Call(window, "Refresh");
        Call(window, "ShowContact", remote.Identity.Id);
        var messages = (Panel)window.FindName("MessagesPanel");
        await remote.SendTextAsync(node.Identity.Id, link.AbsoluteUri);
        await Until(() => Visuals<LinkPreviewCard>(messages).Any(c => c.Link == link && Visuals<Image>(c).Any(i => i.Source is not null)), "Live OG image");
        var card = Visuals<LinkPreviewCard>(messages).Single(c => c.Link == link);
        Check(Visuals<TextBlock>(card).Any(t => t.Text.Length > 0), "Live link renders a preview image and text in the incoming bubble");
        Check(!Visuals<RichTextBox>(messages).Any(box => box.IsVisible), "An OG-only incoming message has no visible URL or caption row");
        if (!card.TryPlay()) return;
        var browser = Visuals<WebView2CompositionControl>(card).Single();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
            if (browser.CoreWebView2 is not null && await browser.ExecuteScriptAsync("Boolean(document.querySelector('video')?.currentTime > 0)") == "true")
            {
                Check(true, "Live video advances inside the incoming message");
                await CheckVideoSize(browser); return;
            }
        }
        if (browser.CoreWebView2 is not null)
            Console.Error.WriteLine(await browser.ExecuteScriptAsync("({title:document.title, text:document.body.innerText.slice(0,90), videos:[...document.querySelectorAll('video')].map(v=>({time:v.currentTime,ready:v.readyState,paused:v.paused, error:v.error?.code})),buttons:[...document.querySelectorAll('[role=button],button')].slice(0,8).map(b=>b.getAttribute('aria-label'))})"));
        throw new TimeoutException("Live video did not advance");
    }

    private async Task CheckChatPreviews(MainWindow window, PeerNode node, PeerNode remote, string? clipPath)
    {
        var bytes = clipPath is null ? null : await File.ReadAllBytesAsync(clipPath);
        Call(window, "Refresh");
        Call(window, "ShowContact", remote.Identity.Id);
        var messages = (Panel)window.FindName("MessagesPanel");
        var articleText = new RichTextContent { Paragraphs = [new() { Runs = [
            new() { Text = "Bài viết", Bold = true }, new() { Text = " https://example." },
            new() { Text = "test/design https://example.test/design", Italic = true }] }] };
        await node.SendTextAsync(remote.Identity.Id, articleText.PlainText(), richText: articleText);
        await remote.SendTextAsync(node.Identity.Id, "https://media.example.test/clip.mp4");
        await Until(() => Visuals<LinkPreviewCard>(messages).Count() == 2, "Inline cards for sent and received messages");
        var article = Visuals<LinkPreviewCard>(messages).Single(card => card.Link.Host == "example.test");
        await Until(() => Visuals<Image>(article).Any(i => i.Source is not null), "OG thumbnail in the message bubble");
        Check(Visuals<TextBlock>(article).Any(t => t.Text == "Thiết kế & màu sắc") &&
            Visuals<TextBlock>(article).Any(t => t.Text == "Mô tả bài viết") &&
            Visuals<TextBlock>(article).Any(t => t.Text == "example.test"), "Sent bubble shows a single OG image, title, description and domain for a repeated link");
        var captions = Visuals<RichTextBox>(messages).Where(box => box.IsVisible).ToArray();
        Check(captions.Any(box => EmojiAssets.SelectionText(box.Document.ContentStart, box.Document.ContentEnd) == "Bài viết" &&
            RichDocuments.Paragraphs(box.Document.Blocks).SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Span>()).Any(s => s.FontWeight == FontWeights.Bold)),
            "OG hides repeated URLs across styled runs and preserves the formatted caption");
        Check(captions.Any(box => EmojiAssets.SelectionText(box.Document.ContentStart, box.Document.ContentEnd) == "https://media.example.test/clip.mp4"),
            "Raw URL remains visible for media without page metadata");
        var clip = Visuals<LinkPreviewCard>(messages).Single(card => card.Link.Host == "media.example.test");
        Check(!Visuals<WebView2CompositionControl>(messages).Any() && clip.TryPlay(), "Received video creates a player only on request");
        var browser = Visuals<WebView2CompositionControl>(clip).Single();
        if (bytes is not null)
        {
            void ServeClip()
            {
                var core = browser.CoreWebView2!;
                core.AddWebResourceRequestedFilter(clip.Link.AbsoluteUri, CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) =>
                {
                    if (e.Request.Uri == clip.Link.AbsoluteUri)
                        e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(bytes, false), 200, "OK", "Content-Type: video/mp4");
                };
            }
            if (browser.CoreWebView2 is not null) ServeClip();
            else browser.CoreWebView2InitializationCompleted += (_, e) => { if (e.IsSuccess) ServeClip(); };
            var end = DateTime.UtcNow.AddSeconds(25);
            bool playing = false;
            while (DateTime.UtcNow < end && !playing)
            {
                await Task.Delay(150);
                if (browser.CoreWebView2 is not null)
                    playing = await browser.ExecuteScriptAsync("Boolean(document.querySelector('video')?.currentTime > 0)") == "true";
            }
            if (!playing) Console.Error.WriteLine(browser.CoreWebView2 is null ? "WebView2 did not initialize" :
                await browser.ExecuteScriptAsync("({url:location.href, status:document.readyState, error:document.querySelector('video')?.error?.message, media:document.querySelector('video')?.readyState, paused:document.querySelector('video')?.paused})"));
            Check(playing, "Embedded player decodes the MP4 response and advances playback time");
            await CheckVideoSize(browser);
        }
        var linkOnly = await remote.SendTextAsync(node.Identity.Id, "https://example.test/design");
        await Until(() => messages.Children.OfType<FrameworkElement>().Any(row => Equals(row.Tag, linkOnly.Id) &&
            Visuals<LinkPreviewCard>(row).Any(c => c.HasPagePreview) && !Visuals<RichTextBox>(row).Any(box => box.IsVisible)), "Collapse URL-only caption");
        Check(true, "A message consisting entirely of a resolved link collapses its text row");
        Check(ReferenceEquals(browser, Visuals<WebView2CompositionControl>(messages).Single()), "Incoming messages preserve the running player");
        Call(window, "ShowContact", new string('c', 64));
        Check(!clip.Playing && !Visuals<WebView2CompositionControl>(messages).Any(), "Switching chats closes the online video");
    }

    private async Task CheckVideoSize(WebView2CompositionControl browser)
    {
        var json = await browser.ExecuteScriptAsync("Array.from(document.querySelectorAll('video'), v => [v.videoWidth, v.videoHeight]).find(([w,h]) => w && h)");
        var dimensions = System.Text.Json.JsonSerializer.Deserialize<int[]>(json)!;
        double ratio = (double)dimensions[0] / dimensions[1];
        await Until(() => browser.ActualHeight > 0 && Math.Abs(browser.ActualWidth - browser.ActualHeight * ratio) <= 2,
            $"Frame aspect ratio for {dimensions[0]} × {dimensions[1]}");
        Check(browser.ActualWidth <= 501 && browser.ActualHeight <= 421,
            $"Video {dimensions[0]} × {dimensions[1]} fits a {browser.ActualWidth:F0} × {browser.ActualHeight:F0} chat frame");
    }
}
