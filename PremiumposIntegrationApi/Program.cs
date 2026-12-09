using Microsoft.EntityFrameworkCore;
using PremiumposIntegrationApi;
using PremiumposIntegrationApi.Authentication;
using PremiumposIntegrationApi.Services;

var builder = WebApplication.CreateBuilder(args);
var frontendOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

builder.Services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase("PremiumposIntegrationDb"));
builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        if (frontendOrigins.Length > 0)
        {
            policy.WithOrigins(frontendOrigins).AllowAnyHeader().AllowAnyMethod();
        }
    });
});

builder.Services.AddHttpClient("myfatoorah", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient("moyassar", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Moyassar:BaseUrl"] ?? "https://api.moyasar.com/");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient("redbox", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Redbox:BaseUrl"] ?? "https://api.redbox.example/");
});

builder.Services.AddScoped<RedboxClient>();
builder.Services.AddScoped<MyFatoorahClient>();
builder.Services.AddScoped<MoyassarClient>();
builder.Services.AddScoped<IPaymentProvider, MyFatoorahPaymentProvider>();
builder.Services.AddScoped<IPaymentProvider, MoyassarPaymentProvider>();
builder.Services.AddScoped<TenantSecretKeyValidator>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<DeliveryService>();

builder.Services.AddControllers();
builder.Services
    .AddAuthentication(SecretKeyAuthenticationHandler.SchemeName)
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, SecretKeyAuthenticationHandler>(
        SecretKeyAuthenticationHandler.SchemeName,
        _ => { });
builder.Services.AddAuthorization();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapControllers();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
}

app.Run();
