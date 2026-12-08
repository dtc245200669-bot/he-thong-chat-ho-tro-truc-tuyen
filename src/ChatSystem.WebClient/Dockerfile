FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/ChatSystem.WebClient/ChatSystem.WebClient.csproj src/ChatSystem.WebClient/
RUN dotnet restore src/ChatSystem.WebClient/ChatSystem.WebClient.csproj

COPY src/ChatSystem.WebClient/ src/ChatSystem.WebClient/
RUN dotnet publish src/ChatSystem.WebClient/ChatSystem.WebClient.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ChatSystem.WebClient.dll"]
