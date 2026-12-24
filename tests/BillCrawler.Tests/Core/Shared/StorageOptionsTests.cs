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
        resolved.Should().Be(StorageOptions.DefaultDataDirectory);
        Path.GetFileName(resolved).Should().Be("bill-crawler");
        Path.IsPathRooted(resolved).Should().BeTrue();
    }

    [Fact]
    public void Tilde_expands_to_the_home_folder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        new StorageOptions { DataDirectory = "~/invoices" }.ResolvedDataDirectory.Should().Be(Path.Combine(home, "invoices"));
    }

    [Fact]
    public void Absolute_path_is_used_as_given()
    {
        var path = Path.Combine(Path.GetTempPath(), "bc-data");
        new StorageOptions { DataDirectory = path }.ResolvedDataDirectory.Should().Be(path);
    }
}
