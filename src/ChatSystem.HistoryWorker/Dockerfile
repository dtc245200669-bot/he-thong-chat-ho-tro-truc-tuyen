FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/ChatSystem.Contracts/ChatSystem.Contracts.csproj src/ChatSystem.Contracts/
COPY src/ChatSystem.HistoryWorker/ChatSystem.HistoryWorker.csproj src/ChatSystem.HistoryWorker/
RUN dotnet restore src/ChatSystem.HistoryWorker/ChatSystem.HistoryWorker.csproj

COPY src/ChatSystem.Contracts/ src/ChatSystem.Contracts/
COPY src/ChatSystem.HistoryWorker/ src/ChatSystem.HistoryWorker/
RUN dotnet publish src/ChatSystem.HistoryWorker/ChatSystem.HistoryWorker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ChatSystem.HistoryWorker.dll"]
