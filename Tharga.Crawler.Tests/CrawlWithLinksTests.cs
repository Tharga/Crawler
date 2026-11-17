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
}
