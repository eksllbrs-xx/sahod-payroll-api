# ---- build stage ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first (cached layer) using only project files.
COPY global.json Directory.Build.props Sahod.slnx ./
COPY src/Sahod.Domain/Sahod.Domain.csproj src/Sahod.Domain/
COPY src/Sahod.Api/Sahod.Api.csproj src/Sahod.Api/
RUN dotnet restore src/Sahod.Api/Sahod.Api.csproj

COPY .editorconfig ./
COPY src/ src/
RUN dotnet publish src/Sahod.Api/Sahod.Api.csproj -c Release -o /app --no-restore

# ---- runtime stage ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./

# The official image ships a non-root "app" user; never run as root.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Sahod.Api.dll"]
