namespace Transfers.UnitTests;

public class RuleBasedCategorizerTests
{
    private readonly RuleBasedCategorizer _categorizer = new();

    [Theory]
    [InlineData("Biedronka zakupy", "Groceries")]
    [InlineData("LIDL market", "Groceries")]
    [InlineData("Zabka wieczorem", "Groceries")]
    [InlineData("Żabka wieczorem", "Groceries")]   // polskie diakrytyki
    [InlineData("Netflix subscription", "Subscriptions")]
    [InlineData("Spotify Premium", "Subscriptions")]
    [InlineData("Czynsz listopad", "Housing")]
    [InlineData("coś zupełnie nieznanego", "Other")]
    [InlineData("", "Other")]
    public void Categorize_WithKeyword_ReturnsExpectedCategory(string description, string expectedCategory)
    {
        var category = _categorizer.Categorize(description);

        Assert.Equal(expectedCategory, category);
    }

    [Fact]
    public void Categorize_IsCaseInsensitive()
    {
        Assert.Equal("Groceries", _categorizer.Categorize("BIEDRONKA"));
        Assert.Equal("Groceries", _categorizer.Categorize("biedronka"));
    }
}
