# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# ---- build: SDK completo, só existe durante o build ----
# Tag + digest: build reprodutível; o Dependabot propõe atualizações do digest. SDK alinhado ao global.json.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src

# Restore em camada separada: só reexecuta quando dependências mudam.
COPY global.json NuGet.config Directory.Build.props Directory.Packages.props ./
COPY src/RagApi.Api/RagApi.Api.csproj src/RagApi.Api/packages.lock.json src/RagApi.Api/
COPY src/RagApi.Application/RagApi.Application.csproj src/RagApi.Application/packages.lock.json src/RagApi.Application/
COPY src/RagApi.Infrastructure/RagApi.Infrastructure.csproj src/RagApi.Infrastructure/packages.lock.json src/RagApi.Infrastructure/
RUN dotnet restore src/RagApi.Api/RagApi.Api.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/RagApi.Api/RagApi.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ---- runtime: chiseled = sem shell nem gerenciador de pacotes, usuário não-root por padrão ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled@sha256:2721816bf06e13da5a162a9e3ee759ae475697f75730e25cca647976034896e0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

ENTRYPOINT ["dotnet", "RagApi.Api.dll"]
