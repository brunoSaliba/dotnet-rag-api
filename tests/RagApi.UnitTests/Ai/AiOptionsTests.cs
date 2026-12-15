using System.ComponentModel.DataAnnotations;
using RagApi.Application.Ai;

namespace RagApi.UnitTests.Ai;

public sealed class AiOptionsTests
{
    private const string Key = "teste-SENTINELA-UNIT-5D1A";

    [Theory]
    [InlineData("OpenAI", Key, null, 64, true)]
    [InlineData("AzureOpenAI", Key, "https://recurso.openai.azure.com", 64, true)]
    [InlineData("OpenAI", null, null, 64, false)]
    [InlineData("OpenAI", "  ", null, 64, false)]
    [InlineData("Gemini", Key, null, 64, false)]
    [InlineData("AzureOpenAI", Key, null, 64, false)]
    [InlineData("AzureOpenAI", Key, "http://recurso.openai.azure.com", 64, false)]
    [InlineData("AzureOpenAI", Key, "https://user:senha@recurso.openai.azure.com", 64, false)]
    [InlineData("AzureOpenAI", Key, "https://recurso.openai.azure.com/?x=1", 64, false)]
    [InlineData("AzureOpenAI", Key, "https://recurso.openai.azure.com/openai/v1/", 64, false)]
    [InlineData("AzureOpenAI", Key, "recurso.openai.azure.com", 64, false)]
    [InlineData("OpenAI", Key, null, 0, false)]
    [InlineData("OpenAI", Key, null, 257, false)]
    public void Ai_options_are_validated_without_echoing_the_key(string provider, string? key, string? endpoint, int batch, bool valid)
    {
        var options = new AiOptions { Provider = provider, ApiKey = key, Endpoint = endpoint, EmbeddingBatchSize = batch };
        var results = new List<ValidationResult>();

        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true));
        Assert.DoesNotContain(results, r => r.ErrorMessage!.Contains(Key, StringComparison.Ordinal));
        Assert.DoesNotContain(Key, options.ToString(), StringComparison.Ordinal);
    }
}
