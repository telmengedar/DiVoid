# ── Stage 1: Build ──────────────────────────────
FROM node:20-alpine AS build

WORKDIR /app

COPY package.json package-lock.json ./
RUN npm ci

COPY . .

# All VITE_* vars are baked at build time.
# Pass them as --build-arg to docker build.
ARG VITE_AUTH_MODE=api-key
ARG VITE_KEYCLOAK_AUTHORITY=
ARG VITE_KEYCLOAK_CLIENT_ID=
ARG VITE_API_BASE_URL=/api
ARG VITE_OIDC_REDIRECT_URI=
ARG VITE_OIDC_POST_LOGOUT_REDIRECT_URI=
ARG VITE_TASKS_GROUP_NAME=
ARG VITE_EXCLUDED_STATUSES=

ENV VITE_AUTH_MODE=$VITE_AUTH_MODE
ENV VITE_KEYCLOAK_AUTHORITY=$VITE_KEYCLOAK_AUTHORITY
ENV VITE_KEYCLOAK_CLIENT_ID=$VITE_KEYCLOAK_CLIENT_ID
ENV VITE_API_BASE_URL=$VITE_API_BASE_URL
ENV VITE_OIDC_REDIRECT_URI=$VITE_OIDC_REDIRECT_URI
ENV VITE_OIDC_POST_LOGOUT_REDIRECT_URI=$VITE_OIDC_POST_LOGOUT_REDIRECT_URI
ENV VITE_TASKS_GROUP_NAME=$VITE_TASKS_GROUP_NAME
ENV VITE_EXCLUDED_STATUSES=$VITE_EXCLUDED_STATUSES

RUN npm run build

# ── Stage 2: Serve ──────────────────────────────
FROM nginx:1.27-alpine

# SPA routing: all paths -> index.html
# NGINX_CONF selects the server config; compose.yaml passes nginx.compose.conf.
ARG NGINX_CONF=nginx.conf
COPY ${NGINX_CONF} /etc/nginx/conf.d/default.conf

COPY --from=build /app/dist /usr/share/nginx/html

EXPOSE 80

CMD ["nginx", "-g", "daemon off;"]
