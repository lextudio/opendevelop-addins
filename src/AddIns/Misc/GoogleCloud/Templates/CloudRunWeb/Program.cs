var builder = WebApplication.CreateBuilder(args);

// Cloud Run tells the container which port to listen on through PORT; locally the usual launch settings apply.
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrEmpty(port))
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

var app = builder.Build();

app.MapGet("/", () => "Hello from Cloud Run");

app.Run();
