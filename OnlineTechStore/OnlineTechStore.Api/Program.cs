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

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
