FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/ChatSystem.Contracts/ChatSystem.Contracts.csproj src/ChatSystem.Contracts/
COPY src/ChatSystem.ChatService/ChatSystem.ChatService.csproj src/ChatSystem.ChatService/
RUN dotnet restore src/ChatSystem.ChatService/ChatSystem.ChatService.csproj

COPY src/ChatSystem.Contracts/ src/ChatSystem.Contracts/
COPY src/ChatSystem.ChatService/ src/ChatSystem.ChatService/
RUN dotnet publish src/ChatSystem.ChatService/ChatSystem.ChatService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ChatSystem.ChatService.dll"]
