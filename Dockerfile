# Photobox: satu image berisi aplikasi Vue (hasil build) + server ASP.NET Core.
# Build: docker compose build   (lihat DEPLOY.md)

# ---------- 1. Build aplikasi web (Vue + Vite) ----------
FROM node:22-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
# Aplikasi admin/kiosk, lalu editor tamu (build terpisah di /g/, satu-satunya kode web di port publik).
RUN npx vite build --outDir /out/wwwroot --emptyOutDir \
 && npx vite build --config vite.guest.config.js --outDir /out/wwwroot/g --emptyOutDir

# ---------- 2. Build server (.NET) ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS server
WORKDIR /src/server
COPY server/Photobox.Server.csproj ./
RUN dotnet restore
COPY server/ ./
RUN dotnet publish -c Release -o /out/app --no-restore

# ---------- 3. Image akhir (hanya runtime, tanpa SDK) ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=server /out/app ./
COPY --from=web /out/wwwroot ./wwwroot

# Foto, sesi, dan config disimpan di /data (volume), bukan di dalam image.
RUN mkdir -p /data && chown app:app /data
VOLUME /data

ENV StorageDir=/data \
    ListenAnyIP=true \
    ASPNETCORE_HTTP_PORTS=

# 4000 = admin (aplikasi + /api), 3000 = publik (/p /f /d /s). Lihat docker-compose.yml.
EXPOSE 4000 3000
USER app
ENTRYPOINT ["dotnet", "Photobox.Server.dll"]
