# Образ сервиса контроля качества карт вызова СМП:
# .NET-сервис (правила + ONNX-модель) + АРМ бригады + АРМ разметки (React, собирается здесь же).
# Модель в образ не входит: она монтируется в /model, чтобы её можно было заменить после переобучения.

# ---- 1. АРМ разметки (React + Vite)
FROM node:22-alpine AS ui
WORKDIR /ui
COPY ui/markup-arm/package.json ui/markup-arm/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY ui/markup-arm/ ./
RUN MARKUP_OUT=/ui/dist npm run build

# ---- 2. Сборка сервиса
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY service/ ./
RUN dotnet publish src/SmpValidator.Web/SmpValidator.Web.csproj -c Release -o /app /p:UseAppHost=false \
 && rm -rf /app/AiModel /app/wwwroot/markup
COPY --from=ui /ui/dist /app/wwwroot/markup

# ---- 3. Итоговый образ
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app ./
ENV Urls=http://+:8080 \
    Data__Directory=/data \
    Ai__ModelDirectory=/model \
    DOTNET_gcServer=0
VOLUME ["/data", "/model"]
EXPOSE 8080
ENTRYPOINT ["dotnet", "SmpValidator.Web.dll"]
