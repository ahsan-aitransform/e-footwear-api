using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using E_Footwear_Api.Routing;
using EFootwear.BLL.AskAi.Abstractions;
using EFootwear.BLL.AskAi.LanguageModel;
using EFootwear.Domain.Common;
using EFootwear.Domain.Security;
using EFootwear.Domain.Security.Permissions;
using EFootwear.Tests.Catalogue;
using EFootwear.Tests.Infrastructure;
using EFootwear.Tests.MasterData;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static EFootwear.Tests.Sales.SalesTestHelpers;

namespace EFootwear.Tests.AskAi;

/// <summary>
/// Ask AI (migration 1532): the permission, the read-only login limited to the asker's company and stores, the guard on the model's SQL,
/// the streamed answer and the log. The language model is scripted; the database and the API are real.
/// </summary>
[Collection(ApiIntegrationCollection.Name)]
public class AskAiApiTests(ApiTestEnvironment environment)
{
    private static readonly string StatusUrl = TestScenarioBuilder.Url(ApiRoutes.AskAi.Root, ApiRoutes.AskAi.Status);
    private static readonly string QuestionsUrl = TestScenarioBuilder.Url(ApiRoutes.AskAi.Root, ApiRoutes.AskAi.Questions);

    /// <summary>A copy of the API with Ask AI switched on: the test login of the ask_ai views and the scripted model.</summary>
    private HttpClient ClientWithAskAi(HttpClient signedInClient, ScriptedLanguageModelClient model)
    {
        var factory = environment.ApiFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:AskAiReader", environment.Database.AskAiReaderLoginConnectionString);
            builder.UseSetting("AskAi:ApiKey", "test-key");
            builder.ConfigureTestServices(services => services.AddSingleton<IAskAiLanguageModelClient>(model));
        });
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedInClient.DefaultRequestHeaders.Authorization;
        return client;
    }

    private static async Task<List<JsonElement>> AskAsync(HttpClient client, string question, object? history = null)
    {
        var response = await client.PostAsJsonAsync(QuestionsUrl, new { question, history, languageCode = "en" });
        await TestScenarioBuilder.EnsureSuccessAsync(response);
        Assert.StartsWith("application/x-ndjson", response.Content.Headers.ContentType?.ToString());
        var lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Select(line => JsonDocument.Parse(line).RootElement).ToList();
    }

    private static List<JsonElement> Steps(List<JsonElement> events) =>
        events.Where(e => e.GetProperty("type").GetString() == "step").Select(e => e.GetProperty("step")).ToList();

    private static List<string?> PreviewColumn(JsonElement step, int column) =>
        step.GetProperty("preview").GetProperty("rows").EnumerateArray().Select(row => row[column].ToString()).ToList();

    private Task<Guid> OwnerUserIdAsync(Guid companyId) =>
        environment.Database.QueryScalarAsOwnerAsync<Guid>(
            "select id from sec.users where company_id = $1 and role_code = $2", companyId, RoleCodes.CompanyOwner);

    [Fact]
    public async Task A_person_without_the_Ask_AI_permission_is_refused_and_an_unconfigured_server_answers_503()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var manager = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Dashboards.OwnerDashboard.View);

        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(StatusUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(QuestionsUrl, new { question = "Best seller?" })).StatusCode);

        // the owner holds every code; the test API has no key and no read-only login, so Ask AI is off
        var status = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync(StatusUrl));
        Assert.False(status.GetProperty("isConfigured").GetBoolean());
        var refused = await scenario.OwnerClient.PostAsJsonAsync(QuestionsUrl, new { question = "Best seller?" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal(ErrorCodes.AskAiNotConfigured, (await TestScenarioBuilder.ReadProblemAsync(refused)).GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task A_question_is_answered_from_the_rows_the_query_returned_and_logged_without_them()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CatalogueTestHelpers.CreateLookupsAsync(scenario.OwnerClient);
        var item = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Sandal", 1_500, 10);
        await PostSimpleCashSaleAsync(environment, scenario, item, 2);
        const string sql = "select product_name, sum(quantity) as pairs, sum(net_rs) as sales_rs from sale_lines where status = 'POSTED' group by product_name";
        var model = new ScriptedLanguageModelClient()
            .RepliesWithSql(sql)
            .RepliesWithText("**Gents Sandal** sold 2 pairs (Rs 3,000). Call 0300-1234567 for more.");
        var client = ClientWithAskAi(scenario.OwnerClient, model);

        var events = await AskAsync(client, "What is my best selling product?");

        var step = Assert.Single(Steps(events));
        Assert.True(step.GetProperty("succeeded").GetBoolean(), step.ToString());
        Assert.Equal(sql, step.GetProperty("sql").GetString());
        Assert.Equal(["Gents Sandal"], PreviewColumn(step, 0));
        Assert.Equal(["2.000"], PreviewColumn(step, 1));
        Assert.Equal(["3000"], PreviewColumn(step, 2));
        var done = events[^1];
        Assert.Equal("done", done.GetProperty("type").GetString());
        Assert.Equal("**Gents Sandal** sold 2 pairs (Rs 3,000). Call [phone] for more.", done.GetProperty("answer").GetString());

        // the model got the views in its instructions and the rows as the tool's result
        var requests = model.Requests.ToList();
        Assert.Contains("sale_lines", requests[0].Messages[0].Content);
        Assert.Contains("Gents Sandal", requests[1].Messages[^1].Content);

        var log = await environment.Database.QueryScalarAsOwnerAsync<string>(
            "select status || '|' || steps::text || '|' || answer from rpt.ask_ai_questions where company_id = $1", scenario.CompanyId);
        Assert.StartsWith("ANSWERED|", log);
        Assert.Contains("sum(quantity)", log);
        Assert.Contains("[phone]", log);
        Assert.DoesNotContain("3000", log.Split('|')[1]);   // the steps hold the SQL, not the rows
    }

    [Fact]
    public async Task The_model_sees_only_the_company_and_the_stores_of_the_person_asking()
    {
        var first = await OwnerCompanyScenario.CreateAsync(environment);
        var secondStoreId = await first.CreateStoreAsync("S2");
        var other = await OwnerCompanyScenario.CreateAsync(environment);
        var otherLookups = await CatalogueTestHelpers.CreateLookupsAsync(other.OwnerClient);
        await PostSimpleCashSaleAsync(environment, other, await CreateStockedItemAsync(environment, other, otherLookups, "Other Shoe", 900, 5), 1);
        const string sql = "select (select count(*) from stores) as store_count, (select count(*) from sales) as sale_count";

        var owner = ClientWithAskAi(first.OwnerClient, new ScriptedLanguageModelClient().RepliesWithSql(sql).RepliesWithText("ok"));
        var ownerStep = Assert.Single(Steps(await AskAsync(owner, "How many stores and sales?")));
        Assert.Equal(["2"], PreviewColumn(ownerStep, 0));   // both stores of the company, none of the other company
        Assert.Equal(["0"], PreviewColumn(ownerStep, 1));   // the other company's sale is invisible

        var secondStoreUser = await first.SignInUserWithPermissionsAsync(RoleCodes.StoreManager, [secondStoreId], PermissionCodes.Dashboards.AskAi.View);
        var manager = ClientWithAskAi(secondStoreUser,
            new ScriptedLanguageModelClient().RepliesWithSql("select id from stores").RepliesWithText("ok"));
        var managerStep = Assert.Single(Steps(await AskAsync(manager, "Which stores are there?")));
        Assert.Equal([secondStoreId.ToString()], PreviewColumn(managerStep, 0));
    }

    [Fact]
    public async Task Writing_reading_outside_ask_ai_or_changing_the_scope_fails_and_the_model_is_told_why()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var model = new ScriptedLanguageModelClient()
            .RepliesWithSql("delete from sales", "select count(*) from sales.invoices", "select set_config('app.company_id', '', true)", "select nope from stores")
            .RepliesWithText("I could not read that.");
        var client = ClientWithAskAi(scenario.OwnerClient, model);

        var steps = Steps(await AskAsync(client, "Delete all sales"));

        Assert.Equal(4, steps.Count);
        Assert.All(steps, step => Assert.False(step.GetProperty("succeeded").GetBoolean()));
        Assert.Contains("Only a SELECT", steps[0].GetProperty("errorMessage").GetString());
        Assert.Contains("permission denied for schema sales", steps[1].GetProperty("errorMessage").GetString());
        Assert.Contains("set_config", steps[2].GetProperty("errorMessage").GetString());
        Assert.Contains("nope", steps[3].GetProperty("errorMessage").GetString());
        Assert.Contains(model.Requests.Last().Messages, message => message.Content?.StartsWith("Error: ") == true);
    }

    [Fact]
    public async Task The_read_only_login_writes_nothing_and_sees_nothing_without_a_company_scope()
    {
        await using var connection = new NpgsqlConnection(environment.Database.AskAiReaderLoginConnectionString);
        await connection.OpenAsync();

        await using (var count = new NpgsqlCommand("select count(*) from ask_ai.stores", connection))
            Assert.Equal(0L, await count.ExecuteScalarAsync());   // no app.company_id: no rows at all
        await using (var direct = new NpgsqlCommand("select count(*) from core.stores", connection))
            Assert.Contains("permission denied", (await Assert.ThrowsAsync<PostgresException>(() => direct.ExecuteScalarAsync())).MessageText);
        await using (var write = new NpgsqlCommand("insert into rpt.ask_ai_questions (company_id, question, status) values (gen_random_uuid(), 'x', 'ANSWERED')", connection))
            await Assert.ThrowsAsync<PostgresException>(() => write.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task The_provider_limit_is_waited_out_and_the_hourly_limit_answers_429()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var model = new ScriptedLanguageModelClient().Fails(LanguageModelErrorKind.RateLimited, retryAfterSeconds: 1).RepliesWithText("Fine.");
        var client = ClientWithAskAi(scenario.OwnerClient, model);

        var events = await AskAsync(client, "Hello there?");
        Assert.Contains(events, e => e.TryGetProperty("code", out var code) && code.GetString() == "WAITING_FOR_PROVIDER_LIMIT");
        Assert.Equal("Fine.", events[^1].GetProperty("answer").GetString());

        var ownerUserId = await OwnerUserIdAsync(scenario.CompanyId);
        await environment.Database.ExecuteAsOwnerAsync(
            "insert into rpt.ask_ai_questions (company_id, user_id, question, status) select $1, $2, 'q', 'ANSWERED' from generate_series(1, 30)",
            scenario.CompanyId, ownerUserId);
        var refused = await client.PostAsJsonAsync(QuestionsUrl, new { question = "One more?" });
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var status = await OwnerCompanyScenario.ReadJsonAsync(await client.GetAsync(StatusUrl));
        Assert.Equal(0, status.GetProperty("questionsLeftThisHour").GetInt32());
    }
}
