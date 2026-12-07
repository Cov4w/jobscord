FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Jobscord.Shared/Jobscord.Shared.csproj Jobscord.Shared/
COPY MainServer/MainServer.csproj MainServer/
RUN dotnet restore MainServer/MainServer.csproj
COPY Jobscord.Shared/ Jobscord.Shared/
COPY MainServer/ MainServer/
RUN dotnet publish MainServer/MainServer.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "MainServer.dll"]
