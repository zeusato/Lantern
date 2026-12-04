using System.Net;
using System.Net.Http.Headers;
using Lantern.Core;

internal static class PreviewTests
{
    internal static async Task Run(Action<bool, string> check)
    {
        var metadata = LinkPreviews.Parse("<meta content='Thiết kế &amp; màu sắc' property='og:title'><meta property=og:image content='/cover.png'><meta content='Lantern' property='og:site_name'>", new Uri("https://example.com/page"));
        check(metadata.Title == "Thiết kế & màu sắc" && metadata.ImageUrl?.AbsoluteUri == "https://example.com/cover.png", "Open Graph parses reversed attributes, entities and relative images");
        check(LinkPreviews.Parse("<title>Fallback title</title>", new Uri("https://example.com/page")).Title == "Fallback title", "Link preview falls back to page title without Open Graph");
        var page = new Uri("https://example.com/watch/");
        var og = LinkPreviews.Parse("<meta name=description content='Fallback'><meta property='og:description' content='Một &amp; hai'><meta property='og:video' content='/stream?id=7'><meta property='og:video:type' content='video/mp4'>", page);
        check(og.Description == "Một & hai" && og.Video == new OnlineVideo(new Uri("https://example.com/stream?id=7")), "OG description and extensionless typed video source");
        var native = LinkPreviews.Parse("<picture><source src='wrong.png'></picture><video controls><source type='video/webm' src='clip.webm'></video>", page);
        check(native.Video?.Source == new Uri(page, "clip.webm"), "HTML video sources resolve relative to the page");
        check(LinkPreviews.Parse("<meta property='og:video' content='https://example.org/player'><meta property='og:video:type' content='text/html'><video src='http://127.0.0.1/a.mp4'></video>", page).Video is null, "Arbitrary embeds and local video sources are rejected");
        var facebook = OnlineVideo.FromLink(new Uri("https://www.facebook.com/watch/?v=123456&notif_t=watch_follower_video"));
        check(facebook is { Embedded: true, Source.AbsolutePath: "/plugins/video.php" } && System.Web.HttpUtility.ParseQueryString(facebook.Source.Query)["href"] == "https://www.facebook.com/watch/?v=123456", "Facebook watch links keep the video ID and drop notification tracking");
        check(OnlineVideo.FromLink(new Uri("https://youtu.be/dQw4w9WgXcQ"))?.Source.Host == "www.youtube-nocookie.com" && OnlineVideo.FromLink(new Uri("https://facebook.com.example.org/watch/?v=123")) is null, "Only recognized provider hosts create embedded players");
        check(!LinkPreviews.AllowedUri(new Uri("http://127.0.0.1/")) && !LinkPreviews.AllowedUri(new Uri("http://169.254.169.254/")) && !LinkPreviews.IsPublicAddress(IPAddress.Parse("::ffff:192.168.1.1")) && !LinkPreviews.AllowedUri(new Uri("https://name:secret@example.com/")), "Link previews reject local endpoints and embedded credentials");
        var handler = new PreviewHandler(); using var previews = new LinkPreviews(handler);
        check((await previews.GetAsync(new Uri("https://example.org/CLIP.MP4?token=123")))?.Video?.Source.Query == "?token=123" && handler.Requests == 0, "Direct video retains signed query and is not downloaded for the preview");
        var first = await previews.GetAsync(new Uri("https://example.com/page")); var second = await previews.GetAsync(new Uri("https://example.com/page"));
        check(first?.Title == "Sample title" && first.ImageBytes?.Length == 4 && ReferenceEquals(first, second) && handler.Requests == 2, "Link preview fetches image once and reuses cached metadata");
        check(await previews.GetAsync(new Uri("https://example.com/redirect")) is null && handler.LocalRequests == 0, "Redirects cannot make the preview fetch a private address");
        var message = new ChatMessage { Text = "Private body", SenderName = "Private sender" };
        var full = MessageNotifications.Create(message, "Private sender", "full", false);
        var hidden = MessageNotifications.Create(message, "Private sender", "private", false);
        var locked = MessageNotifications.Create(message, "Private sender", "full", true);
        check(full.Title == "Private sender" && full.Body == "Private body", "Full toast includes sender and message");
        check(!hidden.Title.Contains("Private") && !hidden.Body.Contains("Private") && hidden == locked, "Private or locked toast reveals neither sender nor message");
        check(Codec.Decode<AppSettings>(Codec.Encode(new AppSettings { MessageToasts = true, MessageToastMode = "private" })).MessageToastMode == "private", "Toast privacy choice persists in settings");
        check(!new AppSettings().CloseToTray && Codec.Decode<AppSettings>(Codec.Encode(new AppSettings { CloseToTray = true })).CloseToTray, "Close-to-tray is opt-in and persists in settings");
    }
    private sealed class PreviewHandler : HttpMessageHandler
    {
        internal int Requests, LocalRequests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++; if (request.RequestUri!.Host == "127.0.0.1") LocalRequests++;
            if (request.RequestUri.AbsolutePath == "/redirect") { var redirect = new HttpResponseMessage(HttpStatusCode.Found); redirect.Headers.Location = new Uri("http://127.0.0.1/private"); return Task.FromResult(redirect); }
            HttpContent content = request.RequestUri.AbsolutePath == "/image.png" ? new ByteArrayContent([1, 2, 3, 4]) : new StringContent("<meta property='og:title' content='Sample title'><meta property='og:image' content='/image.png'>");
            content.Headers.ContentType = new MediaTypeHeaderValue(request.RequestUri.AbsolutePath == "/image.png" ? "image/png" : "text/html"); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
