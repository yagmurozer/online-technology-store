# Online Technology Store API

A backend Web API developed for TechNova Retail, a simulated
independent technology retailer, as part of the Software
Engineering Semester Project.

The project follows Kanban, Test-Driven Development (TDD)
and Continuous Integration (CI) practices.

## 1. Technology Stack

- Programming Language: C#
- Framework: .NET 8 Web API
- ORM: Entity Framework Core
- Database: SQL Server LocalDB
- Testing Database: SQLite In-Memory
- Testing Framework: xUnit
- CI Pipeline: GitHub Actions
- API Documentation: Swagger / OpenAPI

## 2. Prerequisites

- .NET 8 SDK
- Visual Studio 2022
- SQL Server Express LocalDB
- Git

Verify the installation using the following commands:

```powershell
dotnet --version
git --version
sqllocaldb versions
```

## 3. Project Structure

```text
online-technology-store/
├── .github/
│   └── workflows/
│       └── ci.yml
├── OnlineTechStore/
│   ├── OnlineTechStore.Api/
│   ├── OnlineTechStore.Tests/
│   └── OnlineTechStore.sln
└── README.md
```

## 4. Clone the Repository

```powershell
git clone https://github.com/yagmurozer/online-technology-store.git
cd online-technology-store
cd OnlineTechStore
```

Run the following commands from the directory containing
OnlineTechStore.sln.

## 5. Restore, Build and Test

Restore dependencies:

```powershell
dotnet restore
```

Build the solution:

```powershell
dotnet build --configuration Release
```

Run automated tests:

```powershell
dotnet test --configuration Release
```

Automated tests use isolated SQLite in-memory databases.

## 6. Database Configuration

The database connection is configured in:

`OnlineTechStore.Api/appsettings.json`

Default connection string:

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=(localdb)\\MSSQLLocalDB;Database=OnlineTechStoreDb;Trusted_Connection=True;TrustServerCertificate=True;"
  }
}
```

SQL Server LocalDB is used for local development.

Entity Framework Core migrations are applied automatically
when the application starts in the Development environment.

Synthetic data is also initialized automatically through
DbSeeder.

## 7. Running the Application

Trust the local HTTPS development certificate:

```powershell
dotnet dev-certs https --trust
```

Start the API:

```powershell
dotnet run --project OnlineTechStore.Api --launch-profile https
```

Open Swagger UI in a browser:

https://localhost:7078/swagger/index.html

If the configured port differs, use the HTTPS address
displayed in the terminal.

## 8. Synthetic Seed Data

The initial dataset contains:

| Entity | Initial Count |
|--------|---------------|
| Categories | 3 |
| Products | 6 |
| Users | 2 |

Available categories:

- Laptops
- Smartphones
- Accessories

Seeded users:

| Name | Role |
|------|------|
| Alice Customer | Customer |
| Sam Staff | Staff |

## 9. Simulated Authorization

Protected endpoints use the X-User-Id HTTP header.

Retrieve the current user IDs using SQL Server Object Explorer
or SQL Server Management Studio:

```sql
SELECT Id, Name, Role FROM Users;
SELECT Id, Name FROM Categories;
```

Role values:

- 0 = Customer
- 1 = Staff

The role value and user ID are different fields.

In Swagger, click Authorize and enter the actual user ID.

Expected authorization responses:

- 401 Unauthorized: Missing, invalid or unknown user ID.
- 403 Forbidden: Insufficient user permissions.

## 10. API Usage Examples

### List Products

```http
GET /api/products
```

Expected response: 200 OK

### Create a Product

A valid Staff identity is required.

```http
POST /api/products
Content-Type: application/json
X-User-Id: <StaffUserId>
```

Example request body:

```json
{
  "name": "OTS-38 Demo Mouse",
  "price": 29.90,
  "stockQuantity": 4,
  "categoryId": 3
}
```

Replace the example category ID with an existing category ID
from the database.

Expected response: 201 Created

Verify the created product by listing products again.

## 11. Database Reset

WARNING: The reset operation permanently deletes existing
application data and restores the synthetic seed dataset.

Use this operation only on a disposable development database.
Never execute it against shared or production databases.

For an independent setup test, configure a separate database
in PowerShell before starting the application:

```powershell
$env:ConnectionStrings__DefaultConnection = 'Server=(localdb)\MSSQLLocalDB;Database=OTS38_TestDb;Trusted_Connection=True;TrustServerCertificate=True;'
```

Ensure that OTS38_TestDb is a new, disposable database.

Start the application in the same terminal, create a test
product and verify its persistence.

Stop the application using Ctrl+C.

Confirm the selected database before executing the reset
command in the same PowerShell session:

```powershell
if ($env:ConnectionStrings__DefaultConnection -eq 'Server=(localdb)\MSSQLLocalDB;Database=OTS38_TestDb;Trusted_Connection=True;TrustServerCertificate=True;') {
    dotnet run --project OnlineTechStore.Api --launch-profile https -- --reset-db
} else {
    throw "Reset cancelled. Check the disposable database configuration."
}
```

Verify the restored dataset using the following queries:

```sql
SELECT COUNT(*) FROM Categories;
SELECT COUNT(*) FROM Products;
SELECT COUNT(*) FROM Users;
```

Expected verification results:

| Stage | Categories | Products | Users |
|-------|------------|----------|-------|
| Initial setup | 3 | 6 | 2 |
| After product creation | 3 | 7 | 2 |
| After reset | 3 | 6 | 2 |

User IDs and category IDs may change after resetting the
database. Retrieve the current IDs before sending new requests.

## 12. Continuous Integration

GitHub Actions automatically restores dependencies,
builds the solution and executes automated tests.

Workflow configuration:

`.github/workflows/ci.yml`

The build-and-test check must pass before merging changes
into the main branch.

## 13. Independent Setup Verification

A team member other than the original developer should:

1. Obtain a clean copy of the revision under review.
2. Restore dependencies and build the solution.
3. Run automated tests.
4. Configure a disposable database.
5. Start the API and open Swagger.
6. Create a product using a Staff identity.
7. Verify the product through GET /api/products.
8. Reset the disposable database.
9. Verify the restored seed data.
10. Record actual results, issues and suggested improvements
    in the pull request.