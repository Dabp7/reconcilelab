FROM node:24-alpine AS web
WORKDIR /web
COPY apps/web/package*.json ./
RUN npm ci
COPY apps/web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props global.json ./
COPY src ./src
RUN dotnet publish src/ReconcileLab.Api -c Release -o /out/api
RUN dotnet publish src/ReconcileLab.Worker -c Release -o /out/worker
RUN dotnet publish src/ProviderSimulator -c Release -o /out/provider

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api ./
COPY --from=web /web/dist ./wwwroot
ENV ASPNETCORE_URLS=http://+:8080
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "ReconcileLab.Api.dll", "--migrate"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS provider
WORKDIR /app
COPY --from=build /out/provider ./
ENV ASPNETCORE_URLS=http://+:8080
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "ProviderSimulator.dll", "--migrate"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS worker
WORKDIR /app
COPY --from=build /out/worker ./
USER app
ENTRYPOINT ["dotnet", "ReconcileLab.Worker.dll"]
