FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

# Copy solution and project files
COPY MyCrowSoft.sln .
COPY src/MyCrowSoft.Core/MyCrowSoft.Core.csproj src/MyCrowSoft.Core/
COPY src/MyCrowSoft.Gateway/MyCrowSoft.Gateway.csproj src/MyCrowSoft.Gateway/
COPY src/MyCrowSoft.Channels/MyCrowSoft.Channels.csproj src/MyCrowSoft.Channels/
COPY src/MyCrowSoft.Tools/MyCrowSoft.Tools.csproj src/MyCrowSoft.Tools/
COPY src/MyCrowSoft.CLI/MyCrowSoft.CLI.csproj src/MyCrowSoft.CLI/
COPY src/MyCrowSoft.Skills/MyCrowSoft.Skills.csproj src/MyCrowSoft.Skills/
COPY src/MyCrowSoft.Tests/MyCrowSoft.Tests.csproj src/MyCrowSoft.Tests/

# Restore
RUN dotnet restore

# Copy everything and build
COPY . .
RUN dotnet publish src/MyCrowSoft.Gateway/MyCrowSoft.Gateway.csproj -c Release -o /app/publish

# Runtime image
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app

# Install Playwright dependencies for browser control
RUN apt-get update && apt-get install -y --no-install-recommends \
    libglib2.0-0 libnss3 libnspr4 libdbus-1-3 libatk1.0-0 \
    libatk-bridge2.0-0 libcups2 libdrm2 libxkbcommon0 libatspi2.0-0 \
    libxcomposite1 libxdamage1 libxfixes3 libxrandr2 libgbm1 libpango-1.0-0 \
    libcairo2 libasound2 && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

# Default data volume
VOLUME /data
ENV MYCROWSOFT_HOME=/data

EXPOSE 18789

ENTRYPOINT ["dotnet", "MyCrowSoft.Gateway.dll"]
