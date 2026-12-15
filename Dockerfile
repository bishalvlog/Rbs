# syntax=docker/dockerfile:1
# Build context: backend/
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Rbs.sln ./
COPY src/Rbs.Domain/Rbs.Domain.csproj src/Rbs.Domain/
COPY src/Rbs.Application/Rbs.Application.csproj src/Rbs.Application/
COPY src/Rbs.Infrastructure/Rbs.Infrastructure.csproj src/Rbs.Infrastructure/
COPY src/Rbs.Api/Rbs.Api.csproj src/Rbs.Api/
RUN dotnet restore src/Rbs.Api/Rbs.Api.csproj
COPY src/ src/
RUN dotnet publish src/Rbs.Api/Rbs.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# Nepal time for BS dates and business-day cut-off; the API also converts explicitly (Rbs:TimeZone).
ENV TZ=Asia/Kathmandu \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true
COPY --from=build /app .
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Rbs.Api.dll"]
