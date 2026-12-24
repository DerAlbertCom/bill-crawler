using BillCrawler.Infrastructure.Text;

namespace BillCrawler.Tests.Infrastructure;

public class PdfTextTests
{
    [Fact]
    public void Ci_probe() => 1.Should().Be(2);

    [Fact]
    public void Unmapped_glyphs_get_their_actual_text_in_order()
    {
        var text = PdfHtmlTextExtractor.ReplaceUnmappedGlyphs("QJVHXXGJ\00004 #380\06343 +\01", ["-", "-", "+"]);
        text.Should().Be("QJVHXXGJ-0004 #380-6343 ++1");
    }

    [Fact]
    public void Unmapped_glyphs_without_actual_text_stay_unmapped()
    {
        PdfHtmlTextExtractor.ReplaceUnmappedGlyphs("A\0B\0C", [null, "-"]).Should().Be("A\0B-C");
    }

    [Fact]
    public void A_count_mismatch_leaves_the_text_alone()
    {
        PdfHtmlTextExtractor.ReplaceUnmappedGlyphs("A\0B\0C", ["-"]).Should().Be("A\0B\0C");
    }
}
