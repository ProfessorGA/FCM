FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY backend/FriendsPlatform.Domain/*.csproj backend/FriendsPlatform.Domain/
COPY backend/FriendsPlatform.Application/*.csproj backend/FriendsPlatform.Application/
COPY backend/FriendsPlatform.Infrastructure/*.csproj backend/FriendsPlatform.Infrastructure/
COPY backend/FriendsPlatform.Api/*.csproj backend/FriendsPlatform.Api/
RUN dotnet restore backend/FriendsPlatform.Api
COPY backend/ backend/
RUN dotnet publish backend/FriendsPlatform.Api -c Release --no-restore -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg && rm -rf /var/lib/apt/lists/*
RUN mkdir -p /var/fcm/mail && chown app:app /var/fcm/mail
COPY --from=build /out .
USER app
ENTRYPOINT ["dotnet", "FriendsPlatform.Api.dll"]
