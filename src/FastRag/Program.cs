using System.Diagnostics;
using FastRag.Components;
using FastRag.Services;
using FastRag.Services.Agents;
using FastRag.Services.Reading;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Picking a folder sends the browser's whole list of files at once, which can pass the default limit of 32 KB.
builder.Services.AddRazorComponents().AddInteractiveServerComponents().AddHubOptions(hub => hub.MaximumReceiveMessageSize = 1024 * 1024);

builder.Services.Configure<FastRagOptions>(builder.Configuration.GetSection("FastRag"));
builder.Services.AddSingleton(services => new Store(
    Path.Combine(services.GetRequiredService<IOptions<FastRagOptions>>().Value.ResolveDataFolder(), "fastrag.db")));
builder.Services.AddSingleton<OllamaService>();
builder.Services.AddSingleton<ILanguageModel>(services => services.GetRequiredService<OllamaService>());
builder.Services.AddSingleton<QdrantServer>();
builder.Services.AddSingleton<IVectorIndex, QdrantIndex>();
builder.Services.AddSingleton<IPageOcr, PageOcr>();
builder.Services.AddSingleton<DocumentService>();
builder.Services.AddSingleton<Sentry>();
builder.Services.AddSingleton<Scout>();
builder.Services.AddSingleton<Scribe>();
builder.Services.AddSingleton<Arbiter>();
builder.Services.AddSingleton<AgentTeam>();

var app = builder.Build();

if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// Page references open the saved PDF at the cited page.
app.MapGet("/pdf/{id:long}", (long id, DocumentService documents) =>
    File.Exists(documents.PathOf(id))
        ? Results.File(documents.PathOf(id), "application/pdf", enableRangeProcessing: true)
        : Results.NotFound());

// start.bat asks for this, so the browser opens only once the app is ready to answer.
if (app.Configuration.GetValue<bool>("OpenBrowser"))
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            Process.Start(new ProcessStartInfo(app.Urls.First()) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            app.Logger.LogWarning(error, "Open {Url} in your browser", app.Urls.First());
        }
    });

app.Run();
