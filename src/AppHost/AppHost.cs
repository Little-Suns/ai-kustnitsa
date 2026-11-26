var builder = DistributedApplication.CreateBuilder(args);

// One PostgreSQL with pgvector, one database "softline", one schema per service.
// Services receive it as ConnectionStrings:db.
var postgres = builder.AddPostgres("postgres")
    .WithImage("pgvector/pgvector", "pg17")
    .WithDataVolume("ai-kustnitsa-pgdata");

var db = postgres.AddDatabase("db", databaseName: "softline");

// YML feed from the repo; Catalog imports it at startup when catalog.offers is empty.
var feedPath = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "materials", "feed", "store-softline-feed.xml.gz"));

// Knowledge base crawl snapshot from the repo; Knowledge indexes it at startup when knowledge.chunks is empty.
var kbSnapshotPath = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "materials", "kb-snapshot"));

// Model provider (OpenAI-compatible API), passed to services as the Llm section.
// Values live in user-secrets, e.g.: dotnet user-secrets set "Parameters:llm-api-key" "<key>" --project src/AppHost
// Only configured parameters are added: an unset parameter would block the services (ValueMissing),
// while without them services start and fail only on the first model call.
var llmParameters = new (string Name, string Env, bool Secret)[]
    {
        ("llm-base-url", "Llm__BaseUrl", false),
        ("llm-api-key", "Llm__ApiKey", true),
        ("llm-chat-model", "Llm__ChatModel", false),
        ("llm-embedding-model", "Llm__EmbeddingModel", false),
        ("llm-embedding-dimensions", "Llm__EmbeddingDimensions", false),
    }
    .Where(p => !string.IsNullOrWhiteSpace(builder.Configuration[$"Parameters:{p.Name}"]))
    .Select(p => (p.Env, Parameter: builder.AddParameter(p.Name, secret: p.Secret)))
    .ToList();

IResourceBuilder<ProjectResource> WithLlm(IResourceBuilder<ProjectResource> project)
{
    foreach (var (env, parameter) in llmParameters)
    {
        project = project.WithEnvironment(env, parameter);
    }

    return project;
}

var catalog = WithLlm(builder.AddProject<Projects.Catalog>("catalog"))
    .WithReference(db)
    .WithEnvironment("Feed__Path", feedPath)
    .WaitFor(db)
    .WithHttpHealthCheck("/health");

var knowledge = WithLlm(builder.AddProject<Projects.Knowledge>("knowledge"))
    .WithReference(db)
    .WithEnvironment("Knowledge__SnapshotPath", kbSnapshotPath)
    .WaitFor(db)
    .WithHttpHealthCheck("/health");

var agent = WithLlm(builder.AddProject<Projects.Agent>("agent"))
    .WithReference(db)
    .WithReference(catalog)
    .WithReference(knowledge)
    .WaitFor(db)
    .WithHttpHealthCheck("/health");

builder.AddProject<Projects.ChatGateway>("chat-gateway")
    .WithReference(db)
    .WithReference(agent)
    .WithReference(catalog)
    .WithReference(knowledge) // cabinet «База знаний»: /api/manager/kb → knowledge /api/kb
    .WaitFor(db)
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health");

builder.Build().Run();
