FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Build.props ZBack.sln settings.yml ./
COPY ZBack.Core/ZBack.Core.csproj ZBack.Core/
COPY ZBack.Web/ZBack.Web.csproj ZBack.Web/
COPY ZBack.WindowsService/ZBack.WindowsService.csproj ZBack.WindowsService/
RUN dotnet restore ZBack.WindowsService/ZBack.WindowsService.csproj

COPY ZBack.Core/ ZBack.Core/
COPY ZBack.Web/ ZBack.Web/
COPY ZBack.WindowsService/ ZBack.WindowsService/
RUN dotnet publish ZBack.WindowsService/ZBack.WindowsService.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish/ ./
ENTRYPOINT ["dotnet", "ZBack.WindowsService.dll"]
