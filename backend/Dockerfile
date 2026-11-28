# Build Api (ASP.NET Core) — khung + vòng lặp Paper (nến thật, mô phỏng).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json ./
COPY Directory.Build.props ./
COPY BinanceBot.slnx ./
COPY src/ ./src/
COPY tests/ ./tests/
RUN dotnet restore src/BinanceBot.Api/BinanceBot.Api.csproj
RUN dotnet publish src/BinanceBot.Api/BinanceBot.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://0.0.0.0:5080
EXPOSE 5080
ENTRYPOINT ["dotnet", "BinanceBot.Api.dll"]
