using VpnClient.Core.Models;
using VpnClient.Core.Services;
using Xunit;

namespace VpnClient.Core.Tests;

public class CountryCatalogTests
{
    [Fact]
    public void Contains_exactly_53_countries()
    {
        Assert.Equal(53, CountryCatalog.All.Count);
    }

    [Fact]
    public void Codes_are_unique()
    {
        var duplicates = CountryCatalog.All
            .GroupBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        Assert.Empty(duplicates);
    }

    [Theory]
    [InlineData("us")]
    [InlineData("ru")]
    [InlineData("hk")]
    [InlineData("tw")]
    [InlineData("my")]
    [InlineData("lk")]
    public void Supports_expected_codes(string code)
    {
        Assert.True(CountryCatalog.IsSupported(code));
    }

    [Fact]
    public void Lookup_is_case_insensitive()
    {
        var found = CountryCatalog.Find("DE");
        Assert.NotNull(found);
        Assert.Equal("Germany", found.Name);
    }

    [Fact]
    public void SortedByName_does_not_depend_on_catalog_order()
    {
        var sorted = CountryCatalog.SortedByName();
        Assert.Equal(sorted.Count, CountryCatalog.All.Count);
        Assert.Equal(sorted.OrderBy(c => c.Name, StringComparer.InvariantCulture), sorted);
    }
}
