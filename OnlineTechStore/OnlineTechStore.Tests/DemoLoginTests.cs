using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Tests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace OnlineTechStore.Tests;

public sealed class DemoLoginTests(ITestOutputHelper output)
{
    private const string Route = "/api/demo/login";

    // Public demonstration values only. No real credentials or persistent session.
    [Theory]
    [InlineData("alice", "demo-alice", "Customer")]
    [InlineData("sam", "demo-sam", "Staff")]
    public async Task ReturnsTheStoredDemoIdentity(string username, string password, string expectedRole)
    {
        using var store = new Store();
        var expected = username == "alice" ? store.Customer : store.Staff;
        using var response = await store.Client.PostAsJsonAsync(Route, new { username, password });
        CheckStatus(response, 200);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = json.RootElement;
        Assert.Equal(expected.Id, data.GetProperty("userId").GetInt32());
        Assert.Equal(expected.Name, data.GetProperty("name").GetString());
        Assert.Equal(expectedRole, data.GetProperty("role").GetString());
        Assert.Equal(new[] { "name", "role", "userId" },
            data.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData("alice", "demo-sam", 401)]
    [InlineData("sam", "demo-alice", 401)]
    [InlineData("unknown", "demo-alice", 401)]
    [InlineData(" ", "demo-alice", 400)]
    [InlineData("alice", "", 400)]
    public async Task RejectsInvalidInput(string username, string password, int expected)
    {
        using var store = new Store();
        using var response = await store.Client.PostAsJsonAsync(Route, new { username, password });
        CheckStatus(response, expected);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("\"userId\"", body);
        Assert.DoesNotContain("demo-alice", body);
        Assert.DoesNotContain("demo-sam", body);
    }

    [Fact]
    public async Task DoesNotTrustAStaffRoleProvidedByTheBrowser()
    {
        using var store = new Store();
        using var response = await store.Client.PostAsJsonAsync(Route, new
        {
            username = "alice", password = "demo-alice", role = "Staff", userId = store.Staff.Id
        });
        CheckStatus(response, 200);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(store.Customer.Id, json.RootElement.GetProperty("userId").GetInt32());
        Assert.Equal("Customer", json.RootElement.GetProperty("role").GetString());
    }

    [Fact]
    public async Task DemoLoginIsUnavailableInProduction()
    {
        using var store = new Store("Production");
        using var response = await store.Client.PostAsJsonAsync(Route,
            new { username = "alice", password = "demo-alice" });
        CheckStatus(response, 404);
    }

    private void CheckStatus(HttpResponseMessage response, int expected)
    {
        output.WriteLine($"POST {Route} expected={expected} HTTP={(int)response.StatusCode}");
        Assert.Equal(expected, (int)response.StatusCode);
    }

    private sealed class Store : IDisposable
    {
        private readonly TestDbContextFactory db = new();
        private readonly WebApplicationFactory<ProductsController> host = new();
        private readonly WebApplicationFactory<ProductsController> app;
        public HttpClient Client { get; }
        public User Customer { get; } = new() { Id = 41, Name = DbSeeder.DefaultCustomerName, Role = UserRole.Customer };
        public User Staff { get; } = new() { Id = 76, Name = DbSeeder.DefaultStaffName, Role = UserRole.Staff };

        public Store(string environment = "Testing")
        {
            using var context = db.CreateContext();
            context.Users.AddRange(Customer, Staff);
            context.SaveChanges();
            app = host.WithWebHostBuilder(web =>
            {
                web.UseEnvironment(environment);
                web.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => db.CreateContext());
                });
            });
            Client = app.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
        }

        public void Dispose()
        {
            Client.Dispose();
            app.Dispose();
            host.Dispose();
            db.Dispose();
        }
    }
}
