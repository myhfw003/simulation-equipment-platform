# syntax=docker/dockerfile:1

# ---------- 前端构建 ----------
FROM node:22-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

# ---------- 后端构建 ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json SimYard.slnx ./
COPY src/ src/
RUN dotnet publish src/SimYard.Host/SimYard.Host.csproj -c Release -o /app/publish

# ---------- 运行时 ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
COPY --from=web /web/dist ./wwwroot
# SQLite 落地目录要归非 root 用户，否则挂载卷不可写时启动即失败。
# curl 只为 compose 的 healthcheck 使用。
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /app/data \
    && chown -R app:app /app
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    ConnectionStrings__SimYard="Data Source=/app/data/simyard.db"
EXPOSE 8080 1883
# 官方镜像自带 app 用户（.NET 8+ 的非 root 默认账号）。
USER app
ENTRYPOINT ["dotnet", "SimYard.Host.dll"]
