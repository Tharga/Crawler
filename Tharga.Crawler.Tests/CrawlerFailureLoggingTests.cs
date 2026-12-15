using System.Collections.Concurrent;
using System.Net.Mime;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Tharga.Crawler.Downloader;
using Tharga.Crawler.Entity;
using Tharga.Crawler.PageProcessor;
using Tharga.Crawler.Scheduler;
using Xunit;

namespace Tharga.Crawler.Tests;

public class CrawlerFailureLoggingTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(20);
    private static readonly Uri GoodPage = new("http://aaa.bbb.ccc/good");
    private static readonly Uri FailingPage = new("http://aaa.bbb.ccc/failing");
    private const string Reason = "Failed to load page content, Timeout.";

    [Theory]
    [InlineData(0)]
    [InlineData(404)]
    [InlineData(500)]
    public async Task Page_that_fails_is_logged_with_the_downloader_message(int statusCode)
    {
        //Arrange
        var logger = new RecordingLogger();
        var sut = new Crawler(new MemoryScheduler(new UriService()), NoLinksPageProcessor(), new StatusDownloader(FailingPage, statusCode, Reason), logger);
        using var cts = new CancellationTokenSource(TestTimeout * 2);

        //Act
        await sut.StartAsync([GoodPage, FailingPage], new CrawlerOptions { NumberOfProcessors = 1 }, cts.Token).WaitAsync(TestTimeout);

        //Assert
        var failure = logger.Entries.Single(x => x.Level == LogLevel.Warning && x.Message.Contains(FailingPage.AbsoluteUri));
        failure.Message.Should().Contain(Reason);
        failure.State.Should().Contain(new KeyValuePair<string, object>("message", Reason));
    }

    [Fact]
    public async Task Page_that_is_retried_is_logged_with_the_downloader_message_on_every_attempt()
    {
        //Arrange
        var logger = new RecordingLogger();
        var sut = new Crawler(new MemoryScheduler(new UriService()), NoLinksPageProcessor(), new StatusDownloader(FailingPage, 503, Reason), logger);
        var options = new CrawlerOptions { NumberOfProcessors = 1, DownloadOptions = new DownloadOptions { RetryCount = 1 } };
        using var cts = new CancellationTokenSource(TestTimeout * 2);

        //Act
        await sut.StartAsync([FailingPage], options, cts.Token).WaitAsync(TestTimeout);

        //Assert
        var attempts = logger.Entries.Where(x => x.Message.Contains(FailingPage.AbsoluteUri) && x.Level >= LogLevel.Information && x.Message.Contains("failed to process")).ToArray();
        attempts.Should().HaveCount(2);
        attempts.Should().OnlyContain(x => x.Message.Contains(Reason));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(404)]
    [InlineData(500)]
    public async Task Page_that_fails_without_a_message_is_logged_with_an_empty_message(int statusCode)
    {
        //Arrange
        var logger = new RecordingLogger();
        var sut = new Crawler(new MemoryScheduler(new UriService()), NoLinksPageProcessor(), new StatusDownloader(FailingPage, statusCode, null), logger);
        using var cts = new CancellationTokenSource(TestTimeout * 2);

        //Act
        await sut.StartAsync([FailingPage], new CrawlerOptions { NumberOfProcessors = 1 }, cts.Token).WaitAsync(TestTimeout);

        //Assert
        logger.Entries.Should().ContainSingle(x => x.Level == LogLevel.Warning && x.Message.Contains(FailingPage.AbsoluteUri));
        logger.Entries.Should().NotContain(x => x.Message.Contains("(null)"));
    }

    private static IPageProcessor NoLinksPageProcessor()
    {
        var pageProcessor = new Mock<IPageProcessor>(MockBehavior.Strict);
        pageProcessor.Setup(x => x.ProcessAsync(It.IsAny<CrawlContent>(), It.IsAny<CrawlerOptions>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<ToCrawl>());
        return pageProcessor.Object;
    }

    private class StatusDownloader(Uri failingUri, int statusCode, string message) : IDownloader
    {
        public Task<CrawlContent> GetAsync(ToCrawl toCrawl, DownloadOptions downloadOptions, CancellationToken cancellationToken)
        {
            var failing = toCrawl.RequestUri == failingUri;
            return Task.FromResult(new CrawlContent
            {
                RequestUri = toCrawl.RequestUri,
                StatusCode = failing ? statusCode : 200,
                Redirects = [],
                ContentType = new ContentType("text/html"),
                Content = [],
                Parent = toCrawl.Parent,
                RetryCount = toCrawl.RetryCount,
                DownloadTime = TimeSpan.Zero,
                Title = null,
                Message = failing ? message : null
            });
        }
    }

    private record LogEntry(LogLevel Level, string Message, IReadOnlyList<KeyValuePair<string, object>> State);

    private class RecordingLogger : ILogger<Crawler>
    {
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            var values = state as IReadOnlyList<KeyValuePair<string, object>> ?? [];
            _entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), values));
        }
    }
}
