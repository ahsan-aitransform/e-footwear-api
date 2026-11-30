using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using E_Footwear_Api.Errors;
using E_Footwear_Api.Middleware;
using E_Footwear_Api.Routing;
using EFootwear.Domain.Common;
using EFootwear.Tests.MasterData;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace EFootwear.Tests.Infrastructure;

/// <summary>What a person reads when something fails: a sentence they can act on, never the database's or the framework's own text.</summary>
public class ApiErrorMessageTests
{
    private static async Task<(int Status, JsonElement Problem)> HandleAsync(Exception exception)
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        context.Response.Body = new MemoryStream();
        await new ApiExceptionHandler(NullLogger<ApiExceptionHandler>.Instance).TryHandleAsync(context, exception, CancellationToken.None);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, await JsonSerializer.DeserializeAsync<JsonElement>(context.Response.Body));
    }

    private static PostgresException Database(string sqlState, string message, string? constraintName = null) =>
        new(message, "ERROR", "ERROR", sqlState, constraintName: constraintName);

    private static void AssertProblem((int Status, JsonElement Problem) answer, HttpStatusCode status, string errorCode, string detail)
    {
        Assert.Equal((int)status, answer.Status);
        Assert.Equal(errorCode, answer.Problem.GetProperty("errorCode").GetString());
        Assert.Equal(detail, answer.Problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_database_that_cannot_be_reached_says_so_even_when_the_failure_is_wrapped()
    {
        var wrapped = new InvalidOperationException("likely due to a transient failure", new NpgsqlException("Failed to connect to 10.0.0.1:5432"));

        AssertProblem(await HandleAsync(wrapped), HttpStatusCode.ServiceUnavailable, ErrorCodes.DatabaseUnavailable, UserMessages.DatabaseUnavailable);
        AssertProblem(await HandleAsync(Database("57P01", "terminating connection")), HttpStatusCode.ServiceUnavailable, ErrorCodes.DatabaseUnavailable, UserMessages.DatabaseUnavailable);
    }

    [Fact]
    public async Task A_missing_table_asks_for_an_update_and_an_unknown_fault_gives_a_plain_sentence()
    {
        AssertProblem(await HandleAsync(Database("42P01", "relation \"inv.shopping_bag_stock\" does not exist")),
            HttpStatusCode.InternalServerError, ErrorCodes.DatabaseOutOfDate, UserMessages.DatabaseOutOfDate);
        AssertProblem(await HandleAsync(new NullReferenceException("secret internals")),
            HttpStatusCode.InternalServerError, ErrorCodes.InternalServerError, UserMessages.ServerFault);
    }

    [Fact]
    public async Task A_table_constraint_is_not_shown_but_the_sentence_of_a_database_function_is()
    {
        AssertProblem(await HandleAsync(Database("23514", "new row for relation \"stores\" violates check constraint \"stores_code_check\"", "stores_code_check")),
            HttpStatusCode.UnprocessableEntity, ErrorCodes.DatabaseRuleViolation, UserMessages.ValueNotAllowed);
        AssertProblem(await HandleAsync(Database("23514", "Not enough shopping bags: 1 in stock, 2 needed.")),
            HttpStatusCode.UnprocessableEntity, ErrorCodes.DatabaseRuleViolation, "Not enough shopping bags: 1 in stock, 2 needed.");
    }
}

[Collection(ApiIntegrationCollection.Name)]
public class ApiErrorFormatTests(ApiTestEnvironment environment)
{
    [Fact]
    public async Task A_value_of_the_wrong_kind_and_an_unknown_address_answer_in_the_same_plain_format()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var url = $"{TestScenarioBuilder.Url(ApiRoutes.Inventory.Root)}/{ApiRoutes.Inventory.ShoppingBagAdditions}";

        var invalid = await scenario.OwnerClient.PostAsJsonAsync(url, new { storeId = scenario.FirstStoreId, quantity = "many", clientTransactionId = Guid.NewGuid() });
        var unknown = await scenario.OwnerClient.GetAsync($"{TestScenarioBuilder.Url(ApiRoutes.Inventory.Root)}/no-such-thing");

        TestScenarioBuilder.AssertStatus(HttpStatusCode.BadRequest, invalid);
        var problem = await OwnerCompanyScenario.ReadJsonAsync(invalid);
        Assert.Equal(ErrorCodes.ValidationFailed, problem.GetProperty("errorCode").GetString());
        Assert.Equal(UserMessages.ValueNotValid, problem.GetProperty("errors").GetProperty("quantity")[0].GetString());
        TestScenarioBuilder.AssertStatus(HttpStatusCode.NotFound, unknown);
        Assert.Equal(UserMessages.AddressNotFound, (await OwnerCompanyScenario.ReadJsonAsync(unknown)).GetProperty("detail").GetString());
    }
}
