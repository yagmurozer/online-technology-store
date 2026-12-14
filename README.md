# Online Technology Store API

Backend Web API for a small independent online technology retailer (*TechNova Retail* simulated client), developed as a Software Engineering semester project using **Kanban**, **Test-Driven Development (TDD)**, and **Continuous Integration (GitHub Actions)**.

## Technology Stack
* **Runtime & Framework:** .NET 8 Web API (C#)
* **ORM & Persistence:** Entity Framework Core (Code-First)
* **Local Database:** SQL Server LocalDB (`DefaultConnection` in `appsettings.json`)
* **Automated Testing:** xUnit + SQLite In-Memory (`TestDbContextFactory`)
* **CI Pipeline:** GitHub Actions (`.github/workflows/ci.yml` — restore, build, test)
* **Interactive API Exploration:** Swagger / OpenAPI UI

## Prerequisites
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
* SQL Server LocalDB (included with Visual Studio 2022) or SQL Server instance

## Quick Start (Local Setup)

1. **Clone the repository:**
   ```bash
   git clone https://github.com/yagmurozer/online-technology-store
   cd online-technology-store
