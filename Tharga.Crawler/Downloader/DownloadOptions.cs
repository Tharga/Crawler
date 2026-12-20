namespace Tharga.Crawler.Downloader;

public record DownloadOptions
{
    /// <summary>
    /// Timeout per page download. When not set, a download times out after 100 seconds, the <see cref="HttpClient"/> default.
    /// A download that times out counts as failed (status code 599) and is retried.
    /// </summary>
    public TimeSpan? Timeout { get; init; }
    public int RetryCount { get; init; } = 3;
    public string UserAgent { get; init; } = UserAgentLibrary.Chrome;
}