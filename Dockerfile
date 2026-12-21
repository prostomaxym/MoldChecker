FROM node:24.22.3-bookworm-slim AS client
WORKDIR /src
RUN npm install -g pnpm@11.25.0
COPY package.json pnpm-workspace.yaml pnpm-lock.yaml ./
RUN pnpm install --frozen-lockfile
COPY index.html tsconfig.json vite.config.ts ./
COPY ui ui
RUN pnpm build

FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS api
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY server server
RUN dotnet restore server --locked-mode && dotnet publish server -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=api /app .
COPY --from=client /src/dist wwwroot
ENV ASPNETCORE_HTTP_PORTS=8080 MOLDCHECKER_DATA=/tmp/moldchecker
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "MoldChecker.dll"]
