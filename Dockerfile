FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY DirectSigner.slnx ./
COPY src/SignService.Client/SignService.Client.csproj src/SignService.Client/
COPY src/DirectSigner.Web/DirectSigner.Web.csproj src/DirectSigner.Web/
RUN dotnet restore src/DirectSigner.Web/DirectSigner.Web.csproj

COPY src/ src/
RUN dotnet publish src/DirectSigner.Web/DirectSigner.Web.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app

RUN mkdir -p /app/data/storage && chown -R app:app /app/data
USER app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
ENV Storage__RootPath=/app/data/storage
EXPOSE 8080

ENTRYPOINT ["dotnet", "DirectSigner.Web.dll"]
