# Manager cabinet: Vite build → static files behind nginx, /api proxied to chat-gateway (one origin: the session cookie works, no CORS).
FROM node:22.23.5-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
RUN npm run build

FROM nginx:1.27.5-alpine
# gateway address inside the compose network; envsubst renders templates/*.template into conf.d at start
ENV GATEWAY_UPSTREAM=http://chat-gateway:8080
COPY nginx.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 80
HEALTHCHECK --interval=10s --timeout=3s --retries=3 CMD wget -q -O /dev/null http://127.0.0.1/ || exit 1
