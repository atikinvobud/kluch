FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
ARG SERVICE
COPY Directory.Build.props global.json ./
COPY src/Shared/ src/Shared/
COPY src/$SERVICE/ src/$SERVICE/
RUN dotnet publish "src/$SERVICE/$SERVICE.csproj" -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends curl fonts-dejavu-core && rm -rf /var/lib/apt/lists/*
ARG SERVICE
ENV SERVICE_DLL="${SERVICE}.dll"
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["sh", "-c", "exec dotnet \"$SERVICE_DLL\""]
