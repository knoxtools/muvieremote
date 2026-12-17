FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY ["MuvieRemote.Server/MuvieRemote.Server.csproj", "MuvieRemote.Server/"]
COPY ["MuvieRemote.Shared/MuvieRemote.Shared.csproj", "MuvieRemote.Shared/"]
RUN dotnet restore "MuvieRemote.Server/MuvieRemote.Server.csproj"

COPY . .
RUN dotnet publish "MuvieRemote.Server/MuvieRemote.Server.csproj" \
    --configuration Release \
    --output /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://0.0.0.0:10000
EXPOSE 10000

ENTRYPOINT ["dotnet", "MuvieRemote.Server.dll"]
