# syntax=docker/dockerfile:1
FROM --platform=$BUILDPLATFORM node:22-alpine@sha256:83d923b3c7447fd998cbada9d918d67f64efc7375a104f4ce681f0e8cd496400 AS build
WORKDIR /src
COPY spa/caxadia/package.json spa/caxadia/package-lock.json spa/caxadia/.npmrc ./
# The npmrc secret is the login for the private registry of the shared packages (cloudbuild/packages.py). No install
# script may see it.
RUN --mount=type=cache,target=/root/.npm \
    --mount=type=secret,id=npmrc,target=/root/.npmrc \
    npm ci --ignore-scripts --no-audit --no-fund
COPY spa/caxadia/ ./
RUN npm run build -- --configuration=production

FROM nginxinc/nginx-unprivileged:1.31.7-alpine@sha256:b5047b9b76845eac124358373c6852377c52e4b05834a47647e955dd91cb8f1e AS runtime
# The base image can be weeks old: Alpine's fixes since then are installed here.
USER root
RUN apk upgrade --no-cache
USER 101
RUN rm -f /etc/nginx/conf.d/default.conf
ARG VERSION=0.0.0-dev
ARG REVISION=""
LABEL org.opencontainers.image.title="caxadia-frontend" \
      org.opencontainers.image.description="Caxadia web app" \
      org.opencontainers.image.source="https://github.com/jagveerllc/caxadia" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"
COPY --link docker/nginx/templates/ /etc/nginx/templates/
COPY --link docker/nginx/snippets/ /etc/nginx/snippets/
COPY --link --chmod=0755 docker/nginx/entrypoint/ /docker-entrypoint.d/
COPY --link --from=build /src/dist/caxadia/browser/ /usr/share/nginx/html/
ENV API_UPSTREAM="" \
    NGINX_API_MAX_BODY_SIZE="16m" \
    CSP_CONNECT_SRC="" \
    CSP_FRAME_SRC="" \
    CSP_SCRIPT_SRC="" \
    NGINX_ENTRYPOINT_LOCAL_RESOLVERS="1" \
    NGINX_ENVSUBST_FILTER="^(API_UPSTREAM|CSP_[A-Z_]+|NGINX_API_MAX_BODY_SIZE|NGINX_LOCAL_RESOLVERS|NGINX_API_SERVER|NGINX_API_SCHEME)$"
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
  CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/health"]
