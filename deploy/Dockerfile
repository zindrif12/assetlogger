# ---- client ----
FROM node:22-alpine AS client
WORKDIR /src/clients/app
COPY clients/app/package*.json ./
RUN npm ci --no-audit --no-fund
COPY clients/app .
RUN npm run build

# ---- api ----
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY AssetLogger.sln .
COPY src/AssetLogger.Domain/AssetLogger.Domain.csproj src/AssetLogger.Domain/
COPY src/AssetLogger.Contracts/AssetLogger.Contracts.csproj src/AssetLogger.Contracts/
COPY src/AssetLogger.Infrastructure/AssetLogger.Infrastructure.csproj src/AssetLogger.Infrastructure/
COPY src/AssetLogger.Api/AssetLogger.Api.csproj src/AssetLogger.Api/
COPY tests/AssetLogger.Domain.Tests/AssetLogger.Domain.Tests.csproj tests/AssetLogger.Domain.Tests/
RUN dotnet restore
COPY . .
RUN dotnet test tests/AssetLogger.Domain.Tests -c Release --no-restore
RUN dotnet publish src/AssetLogger.Api -c Release -o /app --no-restore

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:8.0
RUN apt-get update && apt-get install -y --no-install-recommends wget tzdata && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
COPY --from=client /src/clients/app/dist ./wwwroot
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "AssetLogger.Api.dll"]
