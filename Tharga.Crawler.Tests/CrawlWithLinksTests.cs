using AwesomeAssertions;
using Tharga.Crawler.Entity;
using Tharga.Crawler.PageProcessor;
using Tharga.Crawler.Scheduler;
using Xunit;

namespace Tharga.Crawler.Tests;

public class CrawlWithLinksTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Parent_of_a_crawled_page_does_not_keep_the_parent_content()
    {
        //Arrange
        var downloader = new FakeSiteDownloader()
            .Add("http://example.com/", "<a href='/a'>a</a>")
            .Add("http://example.com/a", "<a href='/b'>b</a>")
            .Add("http://example.com/b", "no links");
        var sut = new Crawler(new MemoryScheduler(new UriService()), new BasicPageProcessor(), downloader);

        //Act
        var result = await sut.StartAsync(new Uri("http://example.com/"), new CrawlerOptions { NumberOfProcessors = 1 }, CancellationToken.None).WaitAsync(TestTimeout);

        //Assert
        result.Pages.Should().HaveCount(3);
        var withParent = result.Pages.Where(x => x.Parent != null).ToArray();
        withParent.Should().HaveCount(2);
        foreach (var page in withParent)
        {
            for (var parent = page.Parent; parent != null; parent = parent.Parent)
            {
                (parent is CrawlContent { Content: not null }).Should().BeFalse("the parent of {0} must not hold the downloaded body", page.RequestUri);
            }
        }
    }

    [Fact]
    public async Task Links_are_followed_when_the_start_page_redirects_to_another_host_on_the_same_domain()
    {
        //Arrange
        var downloader = new FakeSiteDownloader()
            .Add("http://example.com/", "<a href='/a'>a</a>", redirects: ["http://www.example.com/"])
            .Add("http://www.example.com/a", "no links");
        var sut = new Crawler(new MemoryScheduler(new UriService()), new BasicPageProcessor(), downloader);

        //Act
        var result = await sut.StartAsync(new Uri("http://example.com/"), new CrawlerOptions { NumberOfProcessors = 1 }, CancellationToken.None).WaitAsync(TestTimeout);

        //Assert
        result.Pages.Select(x => x.RequestUri).Should().BeEquivalentTo([new Uri("http://example.com/"), new Uri("http://www.example.com/a")]);
    }

    [Fact]
    public async Task Links_to_a_foreign_host_are_still_skipped_after_a_redirect_on_the_same_domain()
    {
        //Arrange
        var downloader = new FakeSiteDownloader()
            .Add("http://example.com/", "<a href='/a'>a</a><a href='http://other.org/x'>x</a><a href='http://evil.example.com/y'>y</a>", redirects: ["http://www.example.com/"])
            .Add("http://www.example.com/a", "no links")
            .Add("http://other.org/x", "no links")
            .Add("http://evil.example.com/y", "no links");
        var sut = new Crawler(new MemoryScheduler(new UriService()), new BasicPageProcessor(), downloader);

        //Act
        var result = await sut.StartAsync(new Uri("http://example.com/"), new CrawlerOptions { NumberOfProcessors = 1 }, CancellationToken.None).WaitAsync(TestTimeout);

        //Assert
        result.Pages.Select(x => x.RequestUri).Should().BeEquivalentTo([new Uri("http://example.com/"), new Uri("http://www.example.com/a")]);
    }
}
