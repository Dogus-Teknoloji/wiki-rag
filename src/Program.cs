using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using WikiRAG.Data;
using WikiRAG.Services;
using Azure.AI.OpenAI;
using Azure;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddOpenApi();
builder.Services.AddControllers();
builder.Services.AddProblemDetails();

// Configure PostgreSQL with PgVector
builder.Services.AddDbContext<WikiRagDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"),
        o => o.UseVector()));

// Configure Azure OpenAI
var azureOpenAIEndpoint = builder.Configuration["AzureOpenAI:Endpoint"];
var azureOpenAIApiKey = builder.Configuration["AzureOpenAI:ApiKey"];

if (!string.IsNullOrEmpty(azureOpenAIEndpoint) && !string.IsNullOrEmpty(azureOpenAIApiKey))
{
    builder.Services.AddSingleton(provider =>
    {
        return new AzureOpenAIClient(new Uri(azureOpenAIEndpoint), new AzureKeyCredential(azureOpenAIApiKey));
    });
    
    builder.Services.AddScoped<IEmbeddingService, AzureOpenAIEmbeddingService>();
    builder.Services.AddScoped<SemanticChunkingService>();
}

// Add memory cache for embedding caching
builder.Services.AddMemoryCache();

// Register services
builder.Services.AddScoped<IDocumentService, DocumentService>();
builder.Services.AddScoped<IChunkingService>(provider =>
{
    var context = provider.GetRequiredService<WikiRagDbContext>();
    
    // Try to get SemanticChunkingService if Azure OpenAI is configured
    var semanticService = provider.GetService<SemanticChunkingService>();
    
    return new ChunkingService(context, semanticService);
});

// Add health checks with database check
builder.Services.AddHealthChecks()
    .AddDbContextCheck<WikiRagDbContext>();

// Add CORS for development
builder.Services.AddCors(options =>
{
    options.AddPolicy("Development", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseCors("Development");
    app.MapScalarApiReference();
}

app.UseHttpsRedirection();

// Map controllers
app.MapControllers();

// Health check endpoint
app.MapHealthChecks("/api/health");

app.UseStatusCodePages();
app.Run();
