using System.Net;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests;

[Collection("api")]
public sealed class HealthEndpointsTests(PostgresApiFixture fixture)
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_return_200_with_database_available(string path)
    {
        using var client = fixture.Factory.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
