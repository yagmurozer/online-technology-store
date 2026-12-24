# Online Technology Store API

A backend Web API developed for TechNova Retail, a simulated
independent technology retailer, as part of the Software
Engineering Semester Project.

The project follows Kanban, Test-Driven Development (TDD)
and Continuous Integration (CI) practices.

[Docker Compose quick start](#14-docker-compose-quick-start-ots-47) · [Test deployment and recovery](#15-automated-test-deployment-and-recovery)

## 1. Technology Stack

- Programming Language: C#
- Framework: .NET 8 Web API
- ORM: Entity Framework Core
- Database: SQL Server LocalDB or SQL Server 2022 Developer in Docker
- Testing Database: SQLite (in-memory or temporary files), optional SQL Server LocalDB
- Testing Framework: xUnit
- CI Pipeline: GitHub Actions
- API Documentation: Swagger / OpenAPI

## 2. Prerequisites for local .NET development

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
├── .dockerignore
├── .env.example
├── Dockerfile
├── compose.yaml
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

Automated tests use isolated SQLite databases by default.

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

For the LocalDB path, a team member other than the original developer should:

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

## 14. Docker Compose quick start (OTS-47)

Use Docker Desktop with Linux containers or Docker Engine on an x86-64 Linux host with Compose v2. Commands below use PowerShell. Run them from the repository root (the directory containing `compose.yaml`). This path uses SQL Server 2022 Developer in a container. The container runs the API in Development mode for local testing only. Port 5080 must be free. Starting the database accepts the SQL Server license terms through `ACCEPT_EULA=Y`. Review those terms before starting.

### Start from a clean checkout

Check out the revision being tested. Use a fresh shell without overrides for `API_IMAGE`, `MSSQL_SA_PASSWORD` or `COMPOSE_PROJECT_NAME`. The example file lists the required setting. Generate a local value once and keep it with the database volume.

```powershell
Set-Location (git rev-parse --show-toplevel)
docker info --format '{{.ServerVersion}}'
docker compose version
if (!(Test-Path .env)) {
    $password = "Ots47!" + [guid]::NewGuid().ToString("N")
    "MSSQL_SA_PASSWORD=$password" | Set-Content .env -Encoding ascii
}
git check-ignore .env
docker compose config --quiet
docker compose up -d --build --wait
docker compose ps
```

Keep `.env` private. Do not commit it or publish expanded Compose configuration. SQL Server is reachable inside the Compose network as `db`. Its readiness check runs a SQL query. The API then applies EF Core migrations and seeds synthetic data. The API may take a few seconds to respond after the container starts.

### Verify API and database behavior

Open [Swagger](http://127.0.0.1:5080/swagger/index.html). Check the catalogue and retrieve IDs without printing the database password.

```powershell
function Invoke-Ots47Sql([string]$Query) {
    $Query | docker compose exec -T db bash -c 'export SQLCMDPASSWORD=$MSSQL_SA_PASSWORD; /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -d OnlineTechStoreDb -b -W'
    if ($LASTEXITCODE -ne 0) { throw "SQL verification failed" }
}
Invoke-Ots47Sql 'SELECT MigrationId FROM [__EFMigrationsHistory]; SELECT Id, Name, Role FROM Users; SELECT Id, Name FROM Categories;'
$url = 'http://127.0.0.1:5080/api/products'
$catalogue = Invoke-WebRequest -UseBasicParsing -Uri $url
$catalogue.StatusCode
($catalogue.Content | ConvertFrom-Json).Count
```

On a fresh volume expect HTTP 200 and six products. Follow section 10 in Swagger using the actual Staff and category IDs. Record the HTTP 201 response and the new product ID. Run the following before and after recreating the containers. Expect the same new product and seven products in total if exactly one was added. The category and user counts should remain three and two.

```powershell
Invoke-Ots47Sql 'SELECT Id, Name, Price, StockQuantity FROM Products ORDER BY Id; SELECT COUNT(*) AS Categories FROM Categories; SELECT COUNT(*) AS Users FROM Users;'
docker compose up -d --force-recreate --no-build --wait
Invoke-Ots47Sql 'SELECT Id, Name, Price, StockQuantity FROM Products ORDER BY Id; SELECT COUNT(*) AS Categories FROM Categories; SELECT COUNT(*) AS Users FROM Users;'
Invoke-RestMethod -Uri $url
```

If the API is still starting, retry the GET after a few seconds. For startup failures inspect `docker compose ps -a` and local service logs. Remove credentials and sensitive details before sharing diagnostics. Use `docker compose down` to stop the stack while retaining its named volume.

### Reset only an isolated test database

Reset removes all application data in the selected database. Use a new project name and a separate volume. Run this block from the same checkout after building the API image. The one-off API jobs do not publish ports.

```powershell
$testProject = "ots47-reset-" + [guid]::NewGuid().ToString("N")
docker compose -p $testProject up -d --wait db
if ($LASTEXITCODE -ne 0) { throw "Test SQL Server did not start" }
docker compose -p $testProject run --rm --no-deps api --reset-db
if ($LASTEXITCODE -ne 0) { throw "Initialization failed" }
function Invoke-Ots47ResetSql([string]$Query) {
    if ($testProject -notmatch '^ots47-reset-[a-f0-9]{32}$') { throw "Invalid test project" }
    $Query | docker compose -p $testProject exec -T db bash -c 'export SQLCMDPASSWORD=$MSSQL_SA_PASSWORD; /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -d OnlineTechStoreDb -b -W'
    if ($LASTEXITCODE -ne 0) { throw "Test query failed" }
}
Invoke-Ots47ResetSql "UPDATE Products SET StockQuantity=999 WHERE Name='UltraBook Pro 14'; SELECT StockQuantity FROM Products WHERE Name='UltraBook Pro 14';"
docker compose -p $testProject run --rm --no-deps api --reset-db
if ($LASTEXITCODE -ne 0) { throw "Reset failed" }
Invoke-Ots47ResetSql "SELECT StockQuantity FROM Products WHERE Name='UltraBook Pro 14'; SELECT (SELECT COUNT(*) FROM Products) AS Products, (SELECT COUNT(*) FROM Categories) AS Categories, (SELECT COUNT(*) FROM Users) AS Users;"
```

Confirm the stock changed from 999 to 10 and the counts returned to 6, 3 and 2. Check that the original catalogue is unchanged. After saving evidence, remove only the temporary project and its disposable volume.

```powershell
if ($testProject -match '^ots47-reset-[a-f0-9]{32}$') {
    docker compose -p $testProject down --volumes
}
```

## 15. Automated test deployment and recovery

The workflow runs `build-and-test` on branch pushes and pull requests targeting main. On a successful push to main or the OTS-47 rehearsal branch, `package` builds the Linux image tagged with the full commit SHA. A failed build or test skips both downstream jobs. On pull requests, package and deploy are intentionally skipped even when the tests pass.

The `deploy` job verifies the archive checksum, loads the saved image, compares the image ID with the running container and starts temporary Compose services on the Ubuntu runner. It checks migrations, creates a product as Staff, lists it and requires one matching SQL row. It uploads sanitized evidence before cleanup. The temporary deployment ends with the job.

- `ci-evidence-*` contains test results, service coverage and a summary.
- `ots47-image-*` contains the image archive, checksum, image ID and revision metadata. Save a known-good copy before the 14-day retention period expires.
- `ots47-evidence-*` contains deployment status, migration history, release metadata and smoke results.

### Recovery procedure for a disposable test environment

Use a previous successful, tested image and the matching Compose revision. Run #67 (revision `14c78326399aaaaaaeb098111ffdbba4e644c4f3`) is the rehearsal reference. For final delivery, record the actual release tag, SHA, CI run and chosen recovery version in the evidence index.

1. Save the failed run and diagnostics. Stop the test stack with `docker compose down` to free port 5080. Keep its volume. Use a separate checkout of the recovery revision and prepare its local environment file as in section 14.
2. Extract the known-good image artifact outside the repository. Run the following from the recovery checkout. Verify the expected SHA against the trusted successful run before starting the API.

```powershell
$bundle = Read-Host "Full path to the extracted image artifact directory"
$sha = (git rev-parse HEAD).Trim()
if ($sha -notmatch '^[0-9a-f]{40}$') { throw "Invalid revision" }
$archive = Join-Path $bundle 'api.tar'
$expected = ((Get-Content (Join-Path $bundle 'api.tar.sha256') -Raw) -split '\s+')[0]
if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $expected) { throw "Checksum mismatch" }
docker load -i $archive
if ($LASTEXITCODE -ne 0) { throw "Image load failed" }
$env:API_IMAGE = "online-tech-store-api:$sha"
try {
    $expectedId = (Get-Content (Join-Path $bundle 'image.id') -Raw).Trim()
    $actualId = docker image inspect --format '{{.Id}}' $env:API_IMAGE
    if (!$actualId -or $actualId -ne $expectedId) { throw "Wrong image or revision" }
    $recovery = "ots47-recovery-" + [guid]::NewGuid().ToString("N")
    docker compose -p $recovery up -d --no-build --wait
    if ($LASTEXITCODE -ne 0) { throw "Recovery startup failed" }
    docker compose -p $recovery ps
    $container = docker compose -p $recovery ps -q api
    $running = docker inspect --format '{{.Image}}' $container
    if ($running -ne $expectedId) { throw "Unexpected running image" }
    "Recovery project: $recovery | Running image: $running"
} finally {
    Remove-Item Env:API_IMAGE -ErrorAction SilentlyContinue
}
```

3. Repeat the HTTP catalogue check and product creation in section 14. For SQL checks use `docker compose -p $recovery exec` in the SQL helper so queries reach the recovery database. Save the revision, running image ID, migration list and actual results. Stop the rehearsal with `docker compose -p $recovery down`.
4. This procedure reconstructs a synthetic test database on a fresh volume. It does not restore business data or reverse migrations. Before reusing existing data, verify schema compatibility and restore a compatible backup in isolation if needed. Keep the original volume intact until verification is complete.
