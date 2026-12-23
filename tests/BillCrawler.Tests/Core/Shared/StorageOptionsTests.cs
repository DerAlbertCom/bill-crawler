using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Tests.Core.Shared;

public class StorageOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Empty_uses_the_per_user_app_data_folder(string? configured)
    {
        var resolved = new StorageOptions { DataDirectory = configured }.ResolvedDataDirectory;
        Assert.Equal(StorageOptions.DefaultDataDirectory, resolved);
        Assert.Equal("bill-crawler", Path.GetFileName(resolved));
        Assert.True(Path.IsPathRooted(resolved));
    }

    [Fact]
    public void Tilde_expands_to_the_home_folder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, "invoices"), new StorageOptions { DataDirectory = "~/invoices" }.ResolvedDataDirectory);
    }

    [Fact]
    public void Absolute_path_is_used_as_given()
    {
        var path = Path.Combine(Path.GetTempPath(), "bc-data");
        Assert.Equal(path, new StorageOptions { DataDirectory = path }.ResolvedDataDirectory);
    }
}
