namespace Lantern.Core;

public sealed record OnlineVideo(Uri Source, bool Embedded = false)
{
    public static bool IsMediaFile(Uri uri) => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant()
        is ".mp4" or ".m4v" or ".webm" or ".mov" or ".ogv";

    public static OnlineVideo? FromLink(Uri uri)
    {
        if (!LinkPreviews.AllowedUri(uri)) return null;
        if (IsMediaFile(uri)) return new(uri);
        var host = uri.IdnHost.ToLowerInvariant();
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (host is "www.facebook.com" or "m.facebook.com" or "facebook.com" or "fb.watch")
        {
            var target = uri.AbsoluteUri;
            if (parts is ["watch"] && query["v"] is { Length: > 0 } id && id.All(char.IsAsciiDigit))
                target = "https://www.facebook.com/watch/?v=" + id;
            else if (!(host == "fb.watch" && parts.Length > 0 || parts is ["reel", _] or ["share", "v" or "r", _] || parts.Contains("videos") && parts[^1] != "videos"))
                return null;
            return new(new Uri("https://www.facebook.com/plugins/video.php?show_text=false&autoplay=true&href=" + Uri.EscapeDataString(target)), true);
        }
        string? youtubeId = host switch
        {
            "youtu.be" when parts is [var id] => id,
            "youtube.com" or "www.youtube.com" or "m.youtube.com" when parts is ["watch"] => query["v"],
            "youtube.com" or "www.youtube.com" or "m.youtube.com" when parts is ["shorts" or "embed" or "live", var id] => id,
            _ => null
        };
        return youtubeId is { Length: 11 } && youtubeId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? new(new Uri("https://www.youtube-nocookie.com/embed/" + youtubeId + "?autoplay=1"), true) : null;
    }
}
