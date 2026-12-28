using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using Microsoft.OpenApi.Models;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Services;


var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddScoped<IProductService, ProductService>();


builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<ReturnService>();

builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    // Expose X-User-Id header via Swagger's Authorize button for simulated role testing
    options.AddSecurityDefinition(AuthConstants.UserIdHeaderName, new OpenApiSecurityScheme
    {
        Name = AuthConstants.UserIdHeaderName,
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "Simulated caller user ID (e.g., Staff or Customer ID from Users table)"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = AuthConstants.UserIdHeaderName
                }
            },
            Array.Empty<string>()
        }
    });
});


var app = builder.Build();

// Support one-command database reset (--reset-db) and idempotent development seeding (DEV-04 / OTS-24)
if (args.Contains("--reset-db", StringComparer.OrdinalIgnoreCase))
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await dbContext.Database.MigrateAsync();
    await DbSeeder.ResetAndSeedAsync(dbContext);
    Console.WriteLine("Database reset and synthetic seed data applied successfully.");
    return;
}

if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await dbContext.Database.MigrateAsync();
    await DbSeeder.SeedAsync(dbContext);
}


// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthorization();

app.MapControllers();

app.Run();
