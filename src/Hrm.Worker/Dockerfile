# syntax=docker/dockerfile:1

# Phiên bản Node dùng cho AI CLI. Claude Code yêu cầu Node >= 22 (xem engines của @anthropic-ai/claude-code).
ARG NODE_VERSION=22
ARG DOCKER_VERSION=28.4.0

# Stage chỉ để lấy bản Node chính thức (cùng Debian bookworm với image .NET runtime bên dưới).
FROM node:${NODE_VERSION}-bookworm-slim AS node

FROM docker:${DOCKER_VERSION}-cli AS dockerclient

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
ARG VERSION=0.1.0-dev
ARG REVISION=unknown

# Build context = gốc repo (ConnectAI nằm trong libs/, không cần thư mục ngoài repo)
COPY . .

# Publish Hrm.Worker
RUN dotnet restore src/Hrm.Worker/Hrm.Worker.csproj \
 && dotnet publish src/Hrm.Worker/Hrm.Worker.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false -p:Version="$VERSION" -p:SourceRevisionId="$REVISION"

FROM mcr.microsoft.com/dotnet/runtime:8.0-bookworm-slim AS runtime

# Docker backend controls sibling sandbox containers through the host daemon.
COPY --from=dockerclient /usr/local/bin/docker /usr/local/bin/docker

# --- AI CLI (plan 017) ---
# Phiên bản BẮT BUỘC ghim cụ thể (x.y.z); đổi bằng --build-arg khi cần nâng cấp có chủ đích.
# Tắt CLI không dùng để image nhỏ/build nhanh hơn: --build-arg INSTALL_GEMINI=false
ARG INSTALL_CLAUDE=true
ARG INSTALL_CODEX=true
ARG INSTALL_GEMINI=true
ARG CLAUDE_CODE_VERSION=2.1.287
ARG CODEX_VERSION=0.162.1
ARG GEMINI_CLI_VERSION=0.63.0

# git + ssh: GitWorkspaceProvisioner clone/worktree; ca-certificates: https tới git remote và API của CLI.
RUN apt-get update \
 && apt-get install -y --no-install-recommends git openssh-client ca-certificates \
 && rm -rf /var/lib/apt/lists/*

# Node + npm chép từ image chính thức (không curl | bash). prefix của npm global suy ra từ vị trí node = /usr/local.
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules
RUN ln -s ../lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
 && ln -s ../lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx \
 && node --version && npm --version

RUN set -eu; \
    pkgs=""; \
    if [ "$INSTALL_CLAUDE" = "true" ]; then pkgs="$pkgs @anthropic-ai/claude-code@${CLAUDE_CODE_VERSION}"; fi; \
    if [ "$INSTALL_CODEX" = "true" ]; then pkgs="$pkgs @openai/codex@${CODEX_VERSION}"; fi; \
    if [ "$INSTALL_GEMINI" = "true" ]; then pkgs="$pkgs @google/gemini-cli@${GEMINI_CLI_VERSION}"; fi; \
    for p in $pkgs; do \
      v="${p##*@}"; \
      case "$v" in \
        [0-9]*.[0-9]*.[0-9]*) ;; \
        *) echo "Phiên bản của ${p%@*} phải ghim cụ thể dạng x.y.z (nhận: '$v')" >&2; exit 1 ;; \
      esac; \
    done; \
    if [ -n "$pkgs" ]; then npm install -g --no-audit --no-fund --loglevel=error $pkgs; fi; \
    npm cache clean --force; \
    rm -rf /root/.npm /tmp/*; \
    if [ "$INSTALL_CLAUDE" = "true" ]; then claude --version; fi; \
    if [ "$INSTALL_CODEX" = "true" ]; then codex --version; fi; \
    if [ "$INSTALL_GEMINI" = "true" ]; then gemini --version; fi

# User không phải root. /workspaces tạo sẵn thuộc hrm: named volume mới gắn vào sẽ thừa hưởng chủ sở hữu này.
# Identity git hệ thống: prompt yêu cầu AI commit trên nhánh ai/*, thiếu identity thì `git commit` thất bại.
RUN groupadd --system --gid 10001 hrm \
 && useradd --system --uid 10001 --gid hrm --create-home --home-dir /home/hrm --shell /usr/sbin/nologin hrm \
 && mkdir -p /workspaces /var/hrm/artifacts \
 && chown hrm:hrm /workspaces /var/hrm/artifacts \
 && chmod 700 /var/hrm/artifacts \
 && git config --system user.name "hrm-worker" \
 && git config --system user.email "hrm-worker@localhost"

WORKDIR /app
ARG VERSION=0.1.0-dev
ARG REVISION=unknown
LABEL org.opencontainers.image.version=$VERSION \
      org.opencontainers.image.revision=$REVISION

# Không đặt khóa/token nào ở đây: secret chỉ đến qua biến môi trường lúc chạy (docker-compose.yml).
# DISABLE_AUTOUPDATER: phiên bản CLI đã ghim, không tự cập nhật trong container.
ENV DOTNET_EnableDiagnostics=0 \
    HOME=/home/hrm \
    Workspace__RootPath=/workspaces \
    RunDiagnostics__RootPath=/var/hrm/artifacts \
    DISABLE_AUTOUPDATER=1 \
    NPM_CONFIG_UPDATE_NOTIFIER=false

COPY --from=build /app/publish ./

USER hrm

# Không có ENTRYPOINT: `docker run --rm hrm-worker git --version` chạy lệnh đó; mặc định chạy Worker.
CMD ["dotnet", "Hrm.Worker.dll"]
