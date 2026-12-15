using System.ComponentModel.DataAnnotations;
using RagApi.Application.Ai;

namespace RagApi.UnitTests.Ai;

public sealed class AiPricingOptionsTests
{
    [Fact]
    public void Cost_is_tokens_times_price_per_million_and_null_without_tokens()
    {
        var pricing = new AiPricingOptions();

        Assert.Equal(0.00002m, AiPricingOptions.Cost(1000, pricing.EmbeddingPerMillionTokens));
        Assert.Null(AiPricingOptions.Cost(null, pricing.EmbeddingPerMillionTokens));
        Assert.Equal(0.0000045m, pricing.ChatCost(10, 5));
        Assert.Equal(0.0000015m, pricing.ChatCost(10, null));
        Assert.Null(pricing.ChatCost(null, null));
    }

    [Theory]
    [InlineData(-0.01, false)]
    [InlineData(1000.01, false)]
    [InlineData(0, true)]
    [InlineData(2.5, true)]
    public void Prices_are_validated(double price, bool valid)
    {
        var options = new AiPricingOptions { ChatOutputPerMillionTokens = (decimal)price };

        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true));
    }
}
