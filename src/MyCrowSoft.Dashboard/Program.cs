using MyCrowSoft.Core;
using MyCrowSoft.Core.Config;
using MyCrowSoft.Dashboard;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] 🐦‍⬛ {Message:lj}{NewLine}{Exception}")
    .MinimumLevel.Information()
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddRazorPages();
builder.Services.AddServerSideBlazor();

// Register MyCrowSoft services
builder.Services.AddMyCrowSoft(c =>
{
    // Config loaded from file
});

// Dashboard-specific services
builder.Services.AddSingleton<DashboardState>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseStaticFiles();
app.UseRouting();

app.MapBlazorHub();
app.MapFallbackToPage("/_Host");

var config = new MyCrowSoftConfig();
Log.Information("🐦‍⬛ Dashboard starting on http://127.0.0.1:7777");

app.Run("http://127.0.0.1:7777");
