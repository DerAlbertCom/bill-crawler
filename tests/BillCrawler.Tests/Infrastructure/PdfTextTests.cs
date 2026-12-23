using BillCrawler.Infrastructure.Text;

namespace BillCrawler.Tests.Infrastructure;

public class PdfTextTests
{
    [Fact]
    public void Unmapped_glyphs_get_their_actual_text_in_order()
    {
        var text = PdfHtmlTextExtractor.ReplaceUnmappedGlyphs("QJVHXXGJ\00004 #380\06343 +\01", ["-", "-", "+"]);
        Assert.Equal("QJVHXXGJ-0004 #380-6343 ++1", text);
    }

    [Fact]
    public void Unmapped_glyphs_without_actual_text_stay_unmapped()
    {
        Assert.Equal("A\0B-C", PdfHtmlTextExtractor.ReplaceUnmappedGlyphs("A\0B\0C", [null, "-"]));
    }

    [Fact]
    public void A_count_mismatch_leaves_the_text_alone()
    {
        Assert.Equal("A\0B\0C", PdfHtmlTextExtractor.ReplaceUnmappedGlyphs("A\0B\0C", ["-"]));
    }
}
