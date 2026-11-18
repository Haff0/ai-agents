# syntax=docker/dockerfile:1
# Build context = gốc repo: dashboard import client sinh từ OpenAPI ở clients/typescript/api.ts (plan 038).

FROM node:24-alpine AS build
WORKDIR /src
COPY clients/typescript/api.ts clients/typescript/api.ts
COPY web/package.json web/package-lock.json web/
RUN npm ci --prefix web --ignore-scripts --no-audit --no-fund
COPY web/ web/
RUN npm run build --prefix web

FROM nginxinc/nginx-unprivileged:1.27-alpine AS runtime
ARG VERSION=0.1.0-dev
ARG REVISION=unknown
LABEL org.opencontainers.image.version=$VERSION \
      org.opencontainers.image.revision=$REVISION
ENV HRM_API_UPSTREAM=http://hrm-api:8080
COPY web/deploy/default.conf.template /etc/nginx/templates/default.conf.template
COPY web/deploy/security-headers.conf /etc/nginx/hrm/security-headers.conf
COPY --from=build /src/web/dist/hrm-dashboard/browser /usr/share/nginx/html
EXPOSE 8080
