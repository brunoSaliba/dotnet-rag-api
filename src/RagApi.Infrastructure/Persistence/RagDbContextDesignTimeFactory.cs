using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RagApi.Infrastructure.Persistence;

/// <summary>
/// Usada só pelo dotnet-ef para gerar migrations. Não abre conexão: a connection string é fictícia.
/// </summary>
public sealed class RagDbContextDesignTimeFactory : IDesignTimeDbContextFactory<RagDbContext>
{
    public RagDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<RagDbContext>()
            .UseNpgsql("Host=localhost;Database=ragapi_design", npgsql => npgsql.UseVector())
            .Options;

        return new RagDbContext(options);
    }
}
