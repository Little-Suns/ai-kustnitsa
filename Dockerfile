# One multi-stage Dockerfile for every service: docker build --build-arg SERVICE=Catalog .
ARG SERVICE

# Exact tags: the stand is rebuilt reproducibly; bump them together (sdk 10.0.4xx ships runtime 10.0.x).
FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
ARG SERVICE
WORKDIR /repo
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/${SERVICE}/${SERVICE}.csproj -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS final
ARG SERVICE
ENV ASPNETCORE_HTTP_PORTS=8080 \
    SERVICE_DLL=${SERVICE}.dll
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
# The image has neither curl nor wget: bash /dev/tcp asks /alive (liveness, no DB) and expects 200.
HEALTHCHECK --interval=10s --timeout=3s --start-period=60s --retries=3 \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /alive HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["sh", "-c", "exec dotnet \"$SERVICE_DLL\""]
