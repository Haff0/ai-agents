# syntax=docker/dockerfile:1
#
# Ảnh chạy AI CLI trong sandbox (plan 012). Dựng từ GỐC repo:
#   docker build -f docker/ai-cli-runner/Dockerfile -t hrm/ai-cli-runner:latest .
#
# Ảnh này KHÔNG chứa secret. Worker chạy nó bằng `docker run` với: --read-only, --cap-drop ALL,
# --security-opt no-new-privileges, user không root, giới hạn RAM/CPU/PID, mạng none hoặc mạng nội bộ có proxy lọc domain
# (xem src/Hrm.Infrastructure/Sandbox/Docker và documentation/security/sandbox.md). API key chỉ được truyền qua env lúc chạy.
#
# Các CLI ghim cùng phiên bản Worker; nâng cấp có chủ đích bằng --build-arg.

ARG NODE_VERSION=22
ARG DOTNET_SDK_VERSION=8.0

FROM node:${NODE_VERSION}-bookworm-slim AS node

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_SDK_VERSION} AS runner

# Chỉ các công cụ cần cho agent: git (commit trong worktree), CA certs, coreutils (timeout), procps.
# Cố ý không có curl/wget/ssh để giảm bề mặt tấn công (mạng vẫn bị chặn ở tầng Docker).
RUN apt-get update \
 && apt-get install -y --no-install-recommends git ca-certificates procps \
 && rm -rf /var/lib/apt/lists/*

# Node.js (cho các CLI npm) lấy từ ảnh node chính thức.
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules
RUN ln -s ../lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
 && ln -s ../lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx

ARG CLAUDE_CODE_VERSION=2.1.287
ARG CODEX_VERSION=0.162.1
ARG GEMINI_CLI_VERSION=0.63.0
RUN npm install -g --no-audit --no-fund \
      "@anthropic-ai/claude-code@${CLAUDE_CODE_VERSION}" \
      "@openai/codex@${CODEX_VERSION}" \
      "@google/gemini-cli@${GEMINI_CLI_VERSION}" \
 && npm cache clean --force

# Proxy lọc domain (chạy làm sidecar trong mạng nội bộ khi policy là Allowlist).
COPY docker/ai-cli-runner/proxy/filter-proxy.js /opt/sandbox/filter-proxy.js

# User không phải root. Worker thường ghi đè bằng --user <uid:gid> của chính nó để ghi được workspace bind-mount.
RUN useradd --uid 10001 --user-group --no-create-home --shell /usr/sbin/nologin runner \
 && mkdir -p /workspace /home/runner \
 && chown 10001:10001 /workspace /home/runner

# Filesystem gốc chạy --read-only: mọi thứ ghi được đều ở /workspace (bind), /tmp và $HOME (tmpfs).
ENV HOME=/home/runner \
    TMPDIR=/tmp \
    NPM_CONFIG_CACHE=/tmp/.npm \
    DOTNET_CLI_HOME=/home/runner \
    NUGET_PACKAGES=/home/runner/.nuget/packages \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    DISABLE_AUTOUPDATER=1 \
    CI=1

ARG VERSION=0.1.0-dev
ARG REVISION=unknown
LABEL org.opencontainers.image.version=$VERSION \
      org.opencontainers.image.revision=$REVISION

USER 10001:10001
WORKDIR /workspace

# Không có ENTRYPOINT: Worker truyền nguyên lệnh (timeout ... claude ...) để argv không bị shell đụng tới.
CMD ["bash"]
