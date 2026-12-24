FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY OnlineTechStore/OnlineTechStore.Api/OnlineTechStore.Api.csproj OnlineTechStore/OnlineTechStore.Api/

RUN dotnet restore OnlineTechStore/OnlineTechStore.Api/OnlineTechStore.Api.csproj

COPY OnlineTechStore/OnlineTechStore.Api/ OnlineTechStore/OnlineTechStore.Api/

RUN dotnet publish OnlineTechStore/OnlineTechStore.Api/OnlineTechStore.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

USER app

ENTRYPOINT ["dotnet", "OnlineTechStore.Api.dll"]
