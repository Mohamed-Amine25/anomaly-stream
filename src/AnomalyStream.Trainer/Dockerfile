# Multi-stage build for the ECS Fargate retraining task.
# Final image is ~120 MB on arm64 (Graviton).

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY ["src/AnomalyStream.Core/AnomalyStream.Core.csproj", "src/AnomalyStream.Core/"]
COPY ["src/AnomalyStream.Trainer/AnomalyStream.Trainer.csproj", "src/AnomalyStream.Trainer/"]
RUN dotnet restore "src/AnomalyStream.Trainer/AnomalyStream.Trainer.csproj"
COPY . .
RUN dotnet publish "src/AnomalyStream.Trainer/AnomalyStream.Trainer.csproj" \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

# ECS task role provides AWS credentials — no need to bake any
USER 1000:1000
ENTRYPOINT ["dotnet", "AnomalyStream.Trainer.dll"]
