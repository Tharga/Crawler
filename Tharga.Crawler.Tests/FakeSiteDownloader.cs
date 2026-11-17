using System.Net.Mime;
using System.Text;
using Tharga.Crawler.Downloader;
using Tharga.Crawler.Entity;

namespace Tharga.Crawler.Tests;

/// <summary>
/// An in-memory site. Pages are served from a dictionary, so tests need no network. A page can report redirects, as a real download does.
/// </summary>
internal class FakeSiteDownloader : IDownloader
{
    private readonly Dictionary<Uri, (byte[] Body, string ContentType, Uri[] Redirects)> _pages = new();

    public FakeSiteDownloader Add(string uri, string html, string[] redirects = null, Encoding encoding = null, string contentType = "text/html")
    {
        _pages[new Uri(uri)] = ((encoding ?? Encoding.UTF8).GetBytes(html), contentType, (redirects ?? []).Select(x => new Uri(x)).ToArray());
        return this;
    }

    public Task<CrawlContent> GetAsync(ToCrawl toCrawl, DownloadOptions downloadOptions, CancellationToken cancellationToken)
    {
        var found = _pages.TryGetValue(toCrawl.RequestUri, out var page);
        return Task.FromResult(new CrawlContent
        {
            RequestUri = toCrawl.RequestUri,
            StatusCode = found ? 200 : 404,
            Redirects = found ? page.Redirects : [],
            ContentType = new ContentType(found ? page.ContentType : "text/html"),
            Content = found ? page.Body : [],
            Parent = toCrawl.Parent,
            RetryCount = toCrawl.RetryCount,
            DownloadTime = TimeSpan.Zero,
            Title = null,
            Message = null
        });
    }
}
