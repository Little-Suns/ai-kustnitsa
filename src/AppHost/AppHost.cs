var builder = DistributedApplication.CreateBuilder(args);

// One PostgreSQL with pgvector, one database "softline", one schema per service.
// Services receive it as ConnectionStrings:db.
var postgres = builder.AddPostgres("postgres")
    .WithImage("pgvector/pgvector", "pg17")
    .WithDataVolume("ai-kustnitsa-pgdata");

var db = postgres.AddDatabase("db", databaseName: "softline");

// YML feed from the repo; Catalog imports it at startup when catalog.offers is empty.
var feedPath = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "materials", "feed", "store-softline-feed.xml.gz"));

var catalog = builder.AddProject<Projects.Catalog>("catalog")
    .WithReference(db)
    .WithEnvironment("Feed__Path", feedPath)
    .WaitFor(db)
    .WithHttpHealthCheck("/health");

var knowledge = builder.AddProject<Projects.Knowledge>("knowledge")
    .WithReference(db)
    .WaitFor(db)
    .WithHttpHealthCheck("/health");

var agent = builder.AddProject<Projects.Agent>("agent")
    .WithReference(db)
    .WithReference(catalog)
    .WithReference(knowledge)
    .WaitFor(db)
    .WithHttpHealthCheck("/health");

builder.AddProject<Projects.ChatGateway>("chat-gateway")
    .WithReference(agent)
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health");

builder.Build().Run();
