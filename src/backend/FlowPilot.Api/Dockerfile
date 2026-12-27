FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/backend/FlowPilot.Api/FlowPilot.Api.csproj src/backend/FlowPilot.Api/
RUN dotnet restore src/backend/FlowPilot.Api/FlowPilot.Api.csproj
COPY src/backend/FlowPilot.Api/ src/backend/FlowPilot.Api/
RUN dotnet publish src/backend/FlowPilot.Api/FlowPilot.Api.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
RUN useradd --create-home --uid 10001 flowpilot && mkdir -p /app/data /app/keys && chown -R flowpilot:flowpilot /app
COPY --from=build /out ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER 10001
ENTRYPOINT ["dotnet", "FlowPilot.Api.dll"]
