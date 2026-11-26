# docker build -f tools/WebimMock/Dockerfile .   (context — repository root, for global.json and Directory.*.props)
FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /repo
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY tools/WebimMock/ tools/WebimMock/
RUN dotnet publish tools/WebimMock/WebimMock.csproj -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS final
ENV ASPNETCORE_HTTP_PORTS=8080
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "WebimMock.dll"]
