FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
ARG PROJECT
RUN dotnet publish "${PROJECT}/${PROJECT}.csproj" -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /out .
ARG PROJECT
ENV APP_PROJECT=${PROJECT}
ENTRYPOINT ["sh", "-c", "dotnet ${APP_PROJECT}.dll"]
