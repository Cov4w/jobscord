FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Jobscord.Shared/Jobscord.Shared.csproj Jobscord.Shared/
COPY RtcServer/RtcServer.csproj RtcServer/
RUN dotnet restore RtcServer/RtcServer.csproj
COPY Jobscord.Shared/ Jobscord.Shared/
COPY RtcServer/ RtcServer/
RUN dotnet publish RtcServer/RtcServer.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "RtcServer.dll"]
