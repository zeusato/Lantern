using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lantern.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lantern.App;

internal sealed class InlineVideoPlayer : StackPanel, IDisposable
{
    private sealed class VideoFrame : Decorator
    {
        private Size natural = new(340, 191.25);

        internal void SetNaturalSize(int width, int height)
        {
            if (width is <= 0 or > 65535 || height is <= 0 or > 65535) return;
            var size = new Size(width, height);
            if (natural == size) return;
            natural = size;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size available)
        {
            var scale = Math.Min(1, Math.Min(Math.Min(500, available.Width) / natural.Width,
                Math.Min(420, available.Height) / natural.Height));
            var size = new Size(natural.Width * scale, natural.Height * scale);
            Child.Measure(size);
            return size;
        }
    }

    private readonly WebView2CompositionControl browser;
    private bool disposed;

    internal InlineVideoPlayer(OnlineVideo video, Action open, Action close)
    {
        browser = new WebView2CompositionControl
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                IsInPrivateModeEnabled = true,
                AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required",
                UserDataFolder = Path.Combine(App.DataDirectory, "WebView2Video")
            }
        };
        var frame = new VideoFrame { Child = browser, HorizontalAlignment = HorizontalAlignment.Left };
        Children.Add(frame);
        var status = new TextBlock { Text = "Đang mở video…", TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Children.Add(status);
        var actions = new WrapPanel();
        var external = new Button { Content = "Mở link gốc", Margin = new Thickness(0, 4, 6, 0) };
        external.Click += (_, _) => open();
        var stop = new Button { Content = "Đóng video", Margin = new Thickness(0, 4, 0, 0) };
        stop.Click += (_, _) => close();
        actions.Children.Add(external); actions.Children.Add(stop); Children.Add(actions);
        Loaded += Initialize;

        async void Initialize(object sender, RoutedEventArgs args)
        {
            Loaded -= Initialize;
            try
            {
                await browser.EnsureCoreWebView2Async();
                if (disposed) return;
                var core = browser.CoreWebView2;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
                var documentUrl = video.Source.Scheme + "://player.lantern.invalid/index.html";
                var playerUrl = video.Embedded ? video.Source : new Uri(documentUrl);
                core.WebMessageReceived += (_, e) =>
                {
                    if (disposed || !Uri.TryCreate(e.Source, UriKind.Absolute, out var origin) || origin != playerUrl) return;
                    var json = e.WebMessageAsJson;
                    if (json.Length > 96) return;
                    using var data = JsonDocument.Parse(json);
                    var root = data.RootElement;
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("videoWidth", out var w) && w.ValueKind == JsonValueKind.Number &&
                        root.TryGetProperty("videoHeight", out var h) && h.ValueKind == JsonValueKind.Number && w.TryGetInt32(out var width) && h.TryGetInt32(out var height))
                        frame.SetNaturalSize(width, height);
                };
                await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                    if (window === window.top) {
                      const report = ({target: video}) => {
                        if (video instanceof HTMLVideoElement && video.videoWidth && video.videoHeight)
                          window.chrome.webview.postMessage({videoWidth: video.videoWidth, videoHeight: video.videoHeight});
                      };
                      document.addEventListener('loadedmetadata', report, true);
                      document.addEventListener('resize', report, true);
                    }
                    """);
                if (disposed) return;
                core.NavigationStarting += (_, e) =>
                {
                    if (e.Uri != (video.Embedded ? video.Source.AbsoluteUri : documentUrl)) e.Cancel = true;
                };
                core.NavigationCompleted += (_, e) =>
                {
                    if (e.IsSuccess) status.Visibility = Visibility.Collapsed;
                    else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) Failed();
                };
                if (video.Embedded)
                {
                    // Facebook may preload the clip but leave it paused after the native Play click.
                    if (video.Source.Host == "www.facebook.com")
                    {
                        await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                            if (window === window.top) {
                              document.addEventListener('loadeddata', function start(event) {
                                if (!(event.target instanceof HTMLVideoElement)) return;
                                document.removeEventListener('loadeddata', start, true);
                                event.target.play().catch(() => {});
                              }, true);
                            }
                            """);
                        if (disposed) return;
                    }
                    var request = core.Environment.CreateWebResourceRequest(video.Source.AbsoluteUri, "GET", null,
                        "Referer: https://github.com/zeusato/Lantern");
                    core.NavigateWithWebResourceRequest(request);
                }
                else
                {
                    var src = WebUtility.HtmlEncode(video.Source.AbsoluteUri);
                    var html = $$"""
                        <!doctype html><html lang="vi"><meta charset="utf-8">
                        <meta name="referrer" content="no-referrer">
                        <style>body{margin:0;overflow:hidden;background:#111;color:white;font:14px system-ui}video{display:block;width:100vw;height:100vh;object-fit:contain}video[hidden]{display:none}p{padding:12px}</style>
                        <video controls playsinline autoplay src="{{src}}" onerror="this.hidden=true;document.querySelector('p').hidden=false"></video>
                        <p hidden>Không phát được nguồn video này. Có thể mở link gốc để xem.</p></html>
                        """;
                    core.AddWebResourceRequestedFilter(documentUrl, CoreWebView2WebResourceContext.Document);
                    core.WebResourceRequested += (_, e) =>
                    {
                        if (e.Request.Uri == documentUrl)
                            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK",
                                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                    };
                    core.Navigate(documentUrl);
                }
            }
            catch (Exception) when (disposed) { }
            catch (Exception) { Failed(); }
        }

        void Failed()
        {
            frame.Visibility = Visibility.Collapsed;
            status.Visibility = Visibility.Visible;
            status.Text = "Không tải được trình phát. Có thể mở link gốc để xem.";
        }
    }

    public void Dispose()
    {
        disposed = true;
        browser.Dispose();
    }
}
