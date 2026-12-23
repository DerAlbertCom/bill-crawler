using BillCrawler.Core.Shared.Text;

namespace BillCrawler.Tests.Core.Shared;

public class TextNormalizerTests
{
    [Fact]
    public void Control_characters_become_spaces()
    {
        Assert.Equal("Invoice number QJVHXXGJ 0004", TextNormalizer.Normalize("Invoice number QJVHXXGJ\00004"));
    }

    [Fact]
    public void Line_breaks_survive()
    {
        Assert.Equal("a\nb\n\nc", TextNormalizer.Normalize("a\r\nb\n\n\n\tc"));
    }
}
