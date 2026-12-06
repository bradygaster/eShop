# eShop Tests

This directory contains a collection of unit and functional tests for validating the behavior of various components in the eShop application.

From the repository root, run the server tests:

```console
dotnet test --solution eShop.Web.slnf
```

The solution filter includes unit and functional tests. Functional tests use Aspire to start PostgreSQL, Redis, and RabbitMQ containers, so a supported container runtime must be running. See the [prerequisites](../README.md#prerequisites) for Docker and Podman setup.

The MAUI client tests in `ClientApp.UnitTests` are not part of `eShop.Web.slnf`. They reference the MAUI `ClientApp` project, so install the [.NET MAUI workload](../README.md#optional-ide-setup) first, then run them separately:

```console
dotnet test --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj
```

`Ordering.FunctionalTests` owns its PostgreSQL and RabbitMQ containers (including a unique event bus queue per run), so a container runtime must be running. Stock-result transition, retry and outbox-resolver coverage lives in `StockResultTests`; handler logic is covered in `Ordering.UnitTests`:

```console
dotnet test --project tests/Ordering.UnitTests/Ordering.UnitTests.csproj
dotnet test --project tests/Ordering.FunctionalTests/Ordering.FunctionalTests.csproj
```
