FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY app/Employee.Api/Employee.Api.csproj app/Employee.Api/
RUN dotnet restore app/Employee.Api/Employee.Api.csproj
COPY app/Employee.Api/ app/Employee.Api/
RUN dotnet publish app/Employee.Api/Employee.Api.csproj -c Release -o /app/publish --no-restore
RUN curl --fail --silent --show-error https://truststore.pki.rds.amazonaws.com/global/global-bundle.pem -o /tmp/rds-global-bundle.pem

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
COPY --from=build /tmp/rds-global-bundle.pem /usr/local/share/ca-certificates/rds-global-bundle.crt
RUN update-ca-certificates
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Employee.Api.dll"]
