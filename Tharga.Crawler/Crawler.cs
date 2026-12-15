using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using Tharga.Crawler.Downloader;
using Tharga.Crawler.Entity;
using Tharga.Crawler.Helper;
using Tharga.Crawler.PageProcessor;
using Tharga.Crawler.Scheduler;

namespace Tharga.Crawler;

public class Crawler : ICrawler
{
    private readonly IScheduler _scheduler;
    private readonly IPageProcessor _pageProcessor;
    private readonly IDownloader _downloader;
    private readonly ILogger<Crawler> _logger;

    internal Crawler(IScheduler scheduler, IPageProcessor pageProcessor, IDownloader downloader, ILogger<Crawler> logger)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _pageProcessor = pageProcessor ?? throw new ArgumentNullException(nameof(pageProcessor));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _logger = logger;
    }

    public Crawler(IScheduler scheduler, IPageProcessor pageProcessor, IDownloader downloader)
    {
        _scheduler = scheduler ?? new MemoryScheduler(new UriService());
        _pageProcessor = pageProcessor ?? new BasicPageProcessor();
        _downloader = downloader ?? new HttpClientDownloader();
    }

    public IScheduler Scheduler => _scheduler;
    public event EventHandler<CrawlerCompleteEventArgs> CrawlerCompleteEvent;
    public event EventHandler<PageCompleteEventArgs> PageCompleteEvent;
    public event EventHandler<PageFailedEventArgs> PageFailedEvent;

    public async Task<CrawlerResult> StartAsync(Uri uri, CrawlerOptions options = null, CancellationToken cancellationToken = default)
    {
        return await StartAsync([uri], options, cancellationToken);
    }

    public async Task<CrawlerResult> StartAsync(Uri[] uris, CrawlerOptions options = null, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        options ??= new CrawlerOptions();
        if (options.NumberOfProcessors <= 0) throw new InvalidOperationException("Need at least one crawler.");

        using var linkedTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var initialItems = uris.Select(uri => new ToCrawl { RequestUri = uri, RetryCount = 0, Parent = null }).ToArray();
        await _scheduler.EnqueueAsync(initialItems, options.SchedulerOptions);

        //NOTE: Set a limitation in time to crawl
        if (options.MaxCrawlTime.HasValue)
        {
            var cts = linkedTokenSource;
            _ = Task.Run(async () =>
            {
                await Task.Delay(options.MaxCrawlTime.Value, cts.Token);
                _logger?.LogInformation("Crawl timeout reached after {timeoutMilliseconds} ms.", options.MaxCrawlTime.Value.TotalMicroseconds);
                await cts.CancelAsync();
            }, linkedTokenSource.Token);
        }

        await RunProcessorsAsync(_scheduler, _pageProcessor, _downloader, options, linkedTokenSource.Token);

        var pages = await _scheduler.GetAllCrawled().ToArrayAsync(CancellationToken.None);
        sw.Stop();

        var crawlerResult = new CrawlerResult
        {
            Pages = pages,
            IsCancelled = linkedTokenSource.IsCancellationRequested,
            Elapsed = sw.Elapsed
        };

        CrawlerCompleteEvent?.Invoke(this, new CrawlerCompleteEventArgs(crawlerResult));

        return crawlerResult;
    }

    async Task RunProcessorsAsync(IScheduler scheduler, IPageProcessor pageProcessor, IDownloader downloader, CrawlerOptions options, CancellationToken cancellationToken)
    {
        var crawlerStates = new CrawlerStates();

        var processorTasks = new List<Task>();
        for (var i = 0; i < options.NumberOfProcessors; i++)
        {
            var crawlerNo = i;
            crawlerStates.Crawlers[crawlerNo] = true;
            processorTasks.Add(Task.Run(() => RunProcessorAsync(crawlerNo, scheduler, pageProcessor, downloader, crawlerStates, options, cancellationToken), CancellationToken.None));
        }

        await Task.WhenAll(processorTasks);
    }

    async Task RunProcessorAsync(int crawlerNo, IScheduler scheduler, IPageProcessor pageProcessor, IDownloader downloader, CrawlerStates crawlerStates, CrawlerOptions options, CancellationToken cancellationToken)
    {
        try
        {
            await RunProcessorLoopAsync(crawlerNo, scheduler, pageProcessor, downloader, crawlerStates, options, cancellationToken);
        }
        finally
        {
            //NOTE: A worker that stops for any reason must not be counted as working, or the other workers never see the crawl as done.
            crawlerStates.Crawlers[crawlerNo] = false;
        }
    }

    async Task RunProcessorLoopAsync(int crawlerNo, IScheduler scheduler, IPageProcessor pageProcessor, IDownloader downloader, CrawlerStates crawlerStates, CrawlerOptions options, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // NOTE: Mark this worker busy before asking the scheduler for work. Marking it afterwards leaves a window where the page is taken
                // but no worker is flagged busy, so the others can conclude that the crawl is done. A worker that gets nothing clears the flag below.
                crawlerStates.Crawlers[crawlerNo] = true;

                // Take the next URL to crawl from the scheduler.
                using var scope = await scheduler.GetQueuedItemScope(cancellationToken);

                if (scope == null)
                {
                    crawlerStates.Crawlers[crawlerNo] = false;
                    _logger?.LogTrace("Crawler no {crawlerNo} is waiting for more work. There are {workerCount} other workers still working.", crawlerNo, crawlerStates.Crawlers.Count(x => x.Value));
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                    if (crawlerStates.Crawlers.Count(x => x.Value) == 0) return; //No workers are working, end the crawl
                }
                else
                {
                    var result = await DownloadAsync(crawlerNo, downloader, scope.ToCrawl, options, cancellationToken);
                    if (result == null) throw new NullReferenceException($"Downloader did not return anything for '{scope.ToCrawl.RequestUri.AbsoluteUri}'.");

                    if (result.StatusCode == 0)
                    {
                        _logger?.LogWarning("Crawler {crawlerNo} failed to process {uri} with status code {statusCode}. Giving up after {retryCount} retries. {message}", crawlerNo, result.RequestUri, result.StatusCode, result.RetryCount, result.Message ?? "");
                        OnPageFailed(result);
                        scope.Commit(result);
                        continue;
                    }

                    try
                    {
                        var responseCodeCategory = result.GetResponseCodeCategory();
                        switch (responseCodeCategory)
                        {
                            case ResponseCodeCategory.ServerError:
                            {
                                if (result.RetryCount < (options.DownloadOptions?.RetryCount ?? 0))
                                {
                                    _logger?.LogInformation("Crawler {crawlerNo} failed to process {uri} with status code {statusCode}. Retry no {retryCount}. {message}", crawlerNo, result.RequestUri, result.StatusCode, scope.ToCrawl.RetryCount, result.Message ?? "");
                                    scope.Retry();
                                }
                                else
                                {
                                    _logger?.LogWarning("Crawler {crawlerNo} failed to process {uri} with status code {statusCode}. Giving up after {retryCount} retries. {message}", crawlerNo, result.RequestUri, result.StatusCode, result.RetryCount, result.Message ?? "");
                                    OnPageFailed(result);
                                    scope.Commit(result);
                                }

                                break;
                            }
                            case ResponseCodeCategory.Redirection:
                            case ResponseCodeCategory.Information:
                            case ResponseCodeCategory.ClientError:
                                _logger?.LogWarning("Crawler {crawlerNo} failed to process {uri} with status code {statusCode}. {message}", crawlerNo, result.RequestUri, (HttpStatusCode)result.StatusCode, result.Message ?? "");
                                OnPageFailed(result);
                                scope.Commit(result);
                                break;
                            case ResponseCodeCategory.Success:
                                _logger?.LogInformation("Crawler {crawlerNo} processed {uri} with success.", crawlerNo, result.RequestUri);
                                OnPageComplete(result);
                                var discoveredLinks = await pageProcessor.ProcessAsync(result, options, cancellationToken).ToArrayAsync(cancellationToken);
                                await scheduler.EnqueueAsync(discoveredLinks, options.SchedulerOptions);

                                scope.Commit(result);

                                break;
                            default:
                                throw new ArgumentOutOfRangeException($"Unknown response category '{responseCodeCategory}'.");
                        }
                    }
                    catch (InvalidOperationException e)
                    {
                        _logger?.LogError("Crawler {crawlerNo} failed to process {uri} with status code {statusCode}. Giving up after {retryCount} retries. {message}", crawlerNo, result.RequestUri, result.StatusCode, result.RetryCount, e.Message);
                        OnPageFailed(result);
                        scope.Commit(result);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task<CrawlContent> DownloadAsync(int crawlerNo, IDownloader downloader, ToCrawl toCrawl, CrawlerOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return await downloader.GetAsync(toCrawl, options.DownloadOptions, cancellationToken);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            //NOTE: Cancelled without the crawl being cancelled, typically a request timeout. Count it as a failed download so the retry applies.
            _logger?.LogWarning("Crawler {crawlerNo} timed out downloading {uri}. {message}", crawlerNo, toCrawl.RequestUri, e.Message);
            return new CrawlContent
            {
                RequestUri = toCrawl.RequestUri,
                StatusCode = 599,
                Redirects = [],
                ContentType = null,
                Content = null,
                Parent = toCrawl.Parent,
                RetryCount = toCrawl.RetryCount,
                Message = e.Message,
                DownloadTime = null,
                Title = null
            };
        }
    }

    private void OnPageComplete(CrawlContent result)
    {
        try
        {
            PageCompleteEvent?.Invoke(this, new PageCompleteEventArgs(result));
        }
        catch (Exception e)
        {
            _logger?.LogError(e, "A {eventName} handler failed for {uri}. {message}", nameof(PageCompleteEvent), result.RequestUri, e.Message);
        }
    }

    private void OnPageFailed(CrawlContent result)
    {
        try
        {
            PageFailedEvent?.Invoke(this, new PageFailedEventArgs(result));
        }
        catch (Exception e)
        {
            _logger?.LogError(e, "A {eventName} handler failed for {uri}. {message}", nameof(PageFailedEvent), result.RequestUri, e.Message);
        }
    }
}