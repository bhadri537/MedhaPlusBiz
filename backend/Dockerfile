# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json MedhaPlus.slnx ./
COPY src/MedhaPlus.Core/MedhaPlus.Core.csproj src/MedhaPlus.Core/
COPY src/MedhaPlus.Api/MedhaPlus.Api.csproj src/MedhaPlus.Api/
RUN dotnet restore src/MedhaPlus.Api/MedhaPlus.Api.csproj
COPY src/ src/
RUN dotnet publish src/MedhaPlus.Api/MedhaPlus.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    Storage__MediaPath=/data/media \
    Storage__ExportPath=/data/exports
RUN mkdir -p /data/media /data/exports && chown -R app:app /data
COPY --from=build /app .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "MedhaPlus.Api.dll"]
