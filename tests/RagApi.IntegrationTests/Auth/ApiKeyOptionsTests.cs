using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using RagApi.Api.Auth;

namespace RagApi.IntegrationTests.Auth;

/// <summary>Validação da configuração (I29) e correção do verificador (I30). Sem banco nem host.</summary>
public sealed class ApiKeyOptionsTests
{
    private static readonly string ValidHash = ApiKeyVerifier.HashOf("rag_qualquer");

    public static TheoryData<string, string, string[]> InvalidEntries() => new()
    {
        { "", ValidHash, ["read"] },
        { "id com espaço", ValidHash, ["read"] },
        { "ok", "rag_a-chave-em-vez-do-hash", ["read"] },
        { "ok", ValidHash[..63], ["read"] },
        { "ok", ValidHash, [] },
        { "ok", ValidHash, ["admin"] },
    };

    [Theory]
    [MemberData(nameof(InvalidEntries))]
    public void Invalid_configuration_is_rejected(string id, string hash, string[] scopes)
    {
        Assert.NotEmpty(Validate(new ApiKeyEntry { Id = id, Hash = hash, Scopes = [.. scopes] }));
    }

    [Fact]
    public void Empty_list_and_duplicated_ids_or_hashes_are_rejected()
    {
        Assert.NotEmpty(Validate());
        Assert.NotEmpty(Validate(Entry("a", "k1"), Entry("a", "k2")));
        Assert.NotEmpty(Validate(Entry("a", "k1"), Entry("b", "k1")));
        Assert.Empty(Validate(Entry("a", "k1"), Entry("b", "k2")));
    }

    [Fact]
    public void Verifier_matches_any_configured_key_and_rejects_near_misses()
    {
        var verifier = new ApiKeyVerifier(Options.Create(new ApiKeyOptions { ApiKeys = [Entry("a", "rag_primeira"), Entry("b", "rag_ultima")] }));

        Assert.Equal("b", verifier.Verify("rag_ultima")?.Id);
        Assert.Equal(["read"], verifier.Verify("rag_primeira")?.Scopes);
        Assert.Null(verifier.Verify("rag_ultim"));
        Assert.Null(verifier.Verify("rag_ultima "));
        Assert.Null(verifier.Verify(ApiKeyVerifier.HashOf("rag_ultima")));
        Assert.Null(verifier.Verify(""));
        Assert.Null(verifier.Verify(new string('x', ApiKeyVerifier.MaxKeyLength + 1)));
    }

    private static ApiKeyEntry Entry(string id, string key) => new() { Id = id, Hash = ApiKeyVerifier.HashOf(key), Scopes = ["read"] };

    private static List<ValidationResult> Validate(params ApiKeyEntry[] entries)
    {
        var options = new ApiKeyOptions { ApiKeys = [.. entries] };
        return [.. options.Validate(new ValidationContext(options))];
    }
}
