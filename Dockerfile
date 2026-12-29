FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.1.0
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Core src/Core
COPY src/Server src/Server
RUN dotnet publish src/Server -c Release -o /app -p:Version=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The plan and the tokens live here. The compose file keeps it on a volume.
RUN mkdir /data && chown $APP_UID /data
ENV DATA_DIR=/data
VOLUME /data
USER $APP_UID
EXPOSE 8080 8081
ENTRYPOINT ["dotnet", "MealPlanning.Server.dll"]
