using System.Net.Http.Json;
using Catalog.Search;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Catalog.Tests.Search;

// Catalog against a real Postgres with pgvector (Testcontainers, requires Docker) and a fake embeddings model:
// a small seeded catalog -> rebuild-groups -> index-embeddings.
public sealed class SearchFixture : IAsyncLifetime
{
    public const int Dimensions = 32;

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("softline")
        .Build();

    private WebApplicationFactory<Program> _factory = null!;

    public FakeEmbeddingGenerator Embeddings { get; } = new(Dimensions);

    public HttpClient Client { get; private set; } = null!;

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:db", ConnectionString);
            b.UseSetting("Feed:ImportOnStartup", "false");
            b.UseSetting("Llm:BaseUrl", "http://llm.test/v1");
            b.UseSetting("Llm:EmbeddingModel", "fake-embeddings");
            b.UseSetting("Llm:EmbeddingDimensions", Dimensions.ToString());
            b.UseSetting("Search:IndexIntervalSeconds", "3600");
            b.ConfigureTestServices(services =>
                services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(Embeddings));
        });
        Client = _factory.CreateClient();

        await SeedAsync();
        (await Client.PostAsync("/admin/rebuild-groups", null)).EnsureSuccessStatusCode();
        await IndexAsync();
    }

    public async Task<EmbeddingIndexResult> IndexAsync()
    {
        var response = await Client.PostAsync("/admin/index-embeddings", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<EmbeddingIndexResult>())!;
    }

    public async Task<SearchProductsResponse> SearchAsync(string query, SearchFilters? filters = null, int? limit = null)
    {
        var response = await Client.PostAsJsonAsync("/tools/search_products", new SearchProductsRequest(query, filters, limit));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SearchProductsResponse>())!;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
        await _container.DisposeAsync();
    }

    // Category tree: 1 Сеть и интернет > 2 Почтовые клиенты; 3 Антивирусы и безопасность > 4 Антивирусы для организаций;
    // 5 Российские операционные системы; 6 Ноутбуки; 7 Учёт; 8 Дистрибутивы Linux; 9 Бизнес-аналитика.
    // T-512: MeeGo (vendor "Linux Center") competes with Astra for "linux edition"; Power BI has no price while Power Automate
    // and Project are sellable; the KES offer URL carries the article code kl4863rakdq.
    private Task SeedAsync() => ExecuteAsync(
        """
        INSERT INTO catalog.categories (id, parent_id, name) VALUES
            (1, NULL, 'Сеть и интернет'), (2, 1, 'Почтовые клиенты'),
            (3, NULL, 'Антивирусы и безопасность'), (4, 3, 'Антивирусы для организаций'),
            (5, NULL, 'Российские операционные системы'), (6, NULL, 'Ноутбуки'),
            (7, NULL, 'Учёт'), (8, NULL, 'Дистрибутивы Linux'), (9, NULL, 'Бизнес-аналитика');

        INSERT INTO catalog.offers (id, group_id, name, vendor, category_id, url, price, available, description, params,
                                    users_max, term_months, license_type, org_type, in_ru_registry, product_type) VALUES
            (101, 10, 'MDaemon Technologies, Ltd. MDaemon Messaging Server Standard (лицензия на 1 год), 5 пользователей',
             'MDaemon Technologies, Ltd.', 2, 'https://store.test/mdaemon-101/', 1000, true, 'Почтовый сервер для Windows', '{}',
             5, 12, '{Полная версия}', '{}', false, 'софт'),
            (102, 10, 'MDaemon Technologies, Ltd. MDaemon Messaging Server Standard (лицензия на 1 год), 50 пользователей',
             'MDaemon Technologies, Ltd.', 2, 'https://store.test/mdaemon-102/', 5000, true, 'Почтовый сервер для Windows', '{}',
             50, 12, '{Полная версия}', '{}', false, 'софт'),
            (201, 20, 'Kaspersky Security для почтовых серверов, 50 пользователей', '«Лаборатория Касперского»', 4,
             'https://store.test/ksms/', 3000, true, 'Защита почты от вирусов и спама', '{}', 50, 12, '{}', '{Коммерческая}', false, 'софт'),
            (202, 21, 'Kaspersky Endpoint Security для бизнеса Стандартный', '«Лаборатория Касперского»', 4,
             'https://store.test/kaspersky/kl4863rakdq-202/', 2000, true, 'Антивирус для рабочих станций и файловых серверов', '{}', NULL, 12, '{}',
             '{Государственная}', false, 'софт'),
            (301, 30, 'Astra Linux Special Edition', 'Группа Астра', 5, 'https://store.test/astra/', 10000, true,
             'Операционная система', '{}', NULL, NULL, '{}', '{}', true, 'софт'),
            (302, 31, 'РОСА ХРОМ', 'РОСА', 5, 'https://store.test/rosa/', 0, false, 'Операционная система', '{}',
             NULL, NULL, '{}', '{}', true, 'софт'),
            (401, NULL, 'Ноутбук ASUS ExpertBook B1 15.6in', 'ASUS', 6, 'https://store.test/asus/', 80000, true,
             '15.6in • 16 ГБ • SSD 512 ГБ', '{}', NULL, NULL, '{}', '{}', false, 'электроника'),
            (402, 40, 'Dr.Web Security Space', 'Доктор Веб', 4, 'https://store.test/drweb/', 0, false,
             'Антивирус для дома', '{}', NULL, NULL, '{}', '{}', false, 'софт'),
            (501, 50, 'Microsoft Exchange Server 2019 Standard', 'Microsoft Corporation', 2, 'https://store.test/exchange/',
             90000, true, 'Почтовый сервер', '{}', NULL, NULL, '{}', '{}', false, 'софт'),
            (601, 60, 'Модуль о контролируемых сделках, включено в реестр рос. ПО №5469', 'ООО «Тест Софт»', 7,
             'https://store.test/deals/', 4000, true, 'Учёт сделок', '{}', NULL, NULL, '{}', '{}', false, 'софт'),
            (701, 70, 'Конвертер XML-файлов, предоставляемых Росреестром', 'RosreestrXML', 7,
             'https://store.test/rosreestr/', 1500, true, 'Конвертер выписок', '{}', NULL, NULL, '{}', '{}', false, 'софт'),
            (801, 80, 'MeeGo Linuxcenter Edition 1.1 (техподдержка)', 'Linux Center', 8, 'https://store.test/meego/', 900, true,
             'Дистрибутив Linux', '{}', NULL, NULL, '{}', '{}', false, 'софт'),
            (901, 90, 'Microsoft Power BI Pro', 'Microsoft Corporation', 9, 'https://store.test/powerbi/', 0, false,
             'Бизнес-аналитика', '{}', NULL, NULL, '{}', '{}', false, 'софт'),
            (911, 91, 'Microsoft Power Automate', 'Microsoft Corporation', 9, 'https://store.test/automate/', 7000, true,
             'Автоматизация процессов', '{}', NULL, NULL, '{}', '{}', false, 'софт'),
            (921, 92, 'Microsoft Project Professional 2024', 'Microsoft Corporation', 9, 'https://store.test/project/', 60000, true,
             'Управление проектами', '{}', NULL, NULL, '{}', '{}', false, 'софт');
        """);
}

[CollectionDefinition(Name)]
public sealed class SearchCollection : ICollectionFixture<SearchFixture>
{
    public const string Name = "search";
}
