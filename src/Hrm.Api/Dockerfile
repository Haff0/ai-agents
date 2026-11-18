# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
ARG VERSION=0.1.0-dev
ARG REVISION=unknown

# Build context = gốc repo (ConnectAI nằm trong libs/, không cần thư mục ngoài repo)
COPY . .

# Publish Hrm.Api
RUN dotnet restore src/Hrm.Api/Hrm.Api.csproj \
 && dotnet publish src/Hrm.Api/Hrm.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false -p:Version="$VERSION" -p:SourceRevisionId="$REVISION"

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
ARG VERSION=0.1.0-dev
ARG REVISION=unknown
LABEL org.opencontainers.image.version=$VERSION \
      org.opencontainers.image.revision=$REVISION

RUN mkdir -p /var/hrm/artifacts && chown 10001:10001 /var/hrm/artifacts && chmod 700 /var/hrm/artifacts
ENV RunDiagnostics__RootPath=/var/hrm/artifacts
ENV DOTNET_EnableDiagnostics=0
ENV ASPNETCORE_URLS=http://+:8080

COPY --from=build /app/publish ./

EXPOSE 8080
ENTRYPOINT ["dotnet", "Hrm.Api.dll"]
