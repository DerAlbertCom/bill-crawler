using BillCrawler.Core.Shared.Text;

namespace BillCrawler.Tests.Core.Shared;

public class TextNormalizerTests
{
    [Fact]
    public void Control_characters_become_spaces()
    {
        TextNormalizer.Normalize("Invoice number QJVHXXGJ\00004").Should().Be("Invoice number QJVHXXGJ 0004");
    }

    [Fact]
    public void Line_breaks_survive()
    {
        TextNormalizer.Normalize("a\r\nb\n\n\n\tc").Should().Be("a\nb\n\nc");
    }
}
