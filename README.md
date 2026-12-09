# PunchServer

ASP.NET Core attendance management application targeting .NET 8.

## Local configuration

Copy `appsettings.example.json` to `appsettings.json` and configure your local
administrator and server settings. For HTTPS, provide your certificate path and
password through local configuration or environment variables.

Local settings, databases, certificates, uploaded photos, and generated deployment
files are excluded from source control. Keep these files when updating an existing
deployment. The repository does not include production data.

## Build and test

```powershell
dotnet build .\PunchServer.csproj
dotnet test .\PunchServer.Tests\PunchServer.Tests.csproj
```

## 1C exchange

Optional data exchange with 1C:Enterprise, off by default. API, behaviour and the Punch-side
implementation are described in [docs/1c-exchange.md](docs/1c-exchange.md).

## Publish for Windows

```powershell
dotnet publish .\PunchServer.csproj -c Release -r win-x64 --self-contained true
```

## Browser smoke tests

Copy `.env.playwright.example` to `.env.playwright` and enter the test server URL
and account credentials locally. Start the application before running:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\run-playwright-smoke.ps1
```
