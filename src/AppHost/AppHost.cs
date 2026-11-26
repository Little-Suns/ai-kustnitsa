var builder = DistributedApplication.CreateBuilder(args);

// One PostgreSQL with pgvector, one database "softline", one schema per service.
// Services receive it as ConnectionStrings:db.
var postgres = builder.AddPostgres("postgres")
    .WithImage("pgvector/pgvector", "pg17")
    .WithDataVolume("ai-kustnitsa-pgdata");

var db = postgres.AddDatabase("db", databaseName: "softline");

var catalog = builder.AddProject<Projects.Catalog>("catalog")
    .WithReference(db)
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
