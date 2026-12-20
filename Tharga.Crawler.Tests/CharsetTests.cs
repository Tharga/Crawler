using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using AwesomeAssertions;
using Tharga.Crawler.Downloader;
using Tharga.Crawler.Entity;
using Tharga.Crawler.Helper;
using Tharga.Crawler.PageProcessor;
using Tharga.Crawler.Scheduler;
using Xunit;

namespace Tharga.Crawler.Tests;

public class CharsetTests
{
    private const string Text = "Blåbär på ägg";

    private static byte[] Windows1252(string text) => CodePagesEncodingProvider.Instance.GetEncoding("windows-1252")!.GetBytes(text);

    [Fact]
    public void Windows1252_body_is_decoded_with_its_charset()
    {
        //Act
        var result = Windows1252(Text).ToStringContent(new ContentType("text/html; charset=windows-1252"));

        //Assert
        result.Should().Be(Text);
    }

    [Fact]
    public void Iso88591_body_is_decoded_with_its_charset()
    {
        //Act
        var result = Encoding.Latin1.GetBytes(Text).ToStringContent(new ContentType("text/html; charset=iso-8859-1"));

        //Assert
        result.Should().Be(Text);
    }

    [Theory]
    [InlineData("no-such-charset")]
    public void Unknown_charset_falls_back_to_utf8(string charset)
    {
        //Act
        var result = Encoding.UTF8.GetBytes(Text).ToStringContent(new ContentType($"text/html; charset={charset}"));

        //Assert
        result.Should().Be(Text);
    }

    [Fact]
    public void ContentType_keeps_the_charset_of_the_response_header()
    {
        //Act
        var result = HttpClientDownloader.CreateContentType(MediaTypeHeaderValue.Parse("text/html; charset=windows-1252"));

        //Assert
        result.MediaType.Should().Be("text/html");
        result.CharSet.Should().Be("windows-1252");
    }

    [Fact]
    public void ContentType_keeps_a_quoted_charset()
    {
        //Act
        var result = HttpClientDownloader.CreateContentType(MediaTypeHeaderValue.Parse("text/html; charset=\"iso-8859-1\""));

        //Assert
        result.CharSet.Should().Be("iso-8859-1");
    }

    [Fact]
    public void ContentType_without_header_is_octet_stream()
    {
        //Act
        var result = HttpClientDownloader.CreateContentType(null);

        //Assert
        result.MediaType.Should().Be("application/octet-stream");
    }

    [Fact]
    public async Task Link_with_non_ascii_characters_is_followed_on_a_windows1252_page()
    {
        //Arrange
        var downloader = new FakeSiteDownloader()
            .Add("http://example.com/", "<a href='/blåbär'>b</a>", encoding: CodePagesEncodingProvider.Instance.GetEncoding("windows-1252"), contentType: "text/html; charset=windows-1252")
            .Add("http://example.com/bl%C3%A5b%C3%A4r", "no links");
        var sut = new Crawler(new MemoryScheduler(new UriService()), new BasicPageProcessor(), downloader);

        //Act
        var result = await sut.StartAsync(new Uri("http://example.com/"), new CrawlerOptions { NumberOfProcessors = 1 }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        //Assert
        result.Pages.Should().HaveCount(2);
        result.Pages.Should().OnlyContain(x => x.StatusCode == 200);
    }
}
