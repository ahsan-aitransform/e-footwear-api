using E_Footwear_Api.Middleware;
using EFootwear.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace E_Footwear_Api.Errors;

/// <summary>
/// The answer when a request cannot be bound to its model (a missing field, text where a number belongs): the same format as every other error,
/// with one plain message per field instead of the framework's technical text.
/// </summary>
public static class InvalidRequestResponse
{
    public static IActionResult Create(ActionContext context)
    {
        var problem = new ValidationProblemDetails(FieldMessages(context.ModelState))
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Validation failed",
            Instance = context.HttpContext.Request.Path,
        };
        problem.Extensions[ProblemDetailsWriter.ErrorCodeExtensionName] = ErrorCodes.ValidationFailed;
        if (context.HttpContext.Items[CorrelationIdMiddleware.ItemKey] is string correlationId)
            problem.Extensions[ProblemDetailsWriter.CorrelationIdExtensionName] = correlationId;
        return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
    }

    // "$.lines[0].quantity" is the field "lines[0].quantity"; "$" and "request" mean the body as a whole, which has no field to point at.
    private static Dictionary<string, string[]> FieldMessages(ModelStateDictionary modelState) =>
        modelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .Select(entry => (Field: entry.Key.StartsWith("$.", StringComparison.Ordinal) ? entry.Key[2..] : entry.Key, entry.Value!.Errors))
            .Where(entry => entry.Field is not ("" or "$" or "request"))
            .GroupBy(entry => entry.Field, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.SelectMany(entry => entry.Errors).Select(error => Plain(error.ErrorMessage)).Distinct().ToArray());

    private static string Plain(string message)
    {
        if (message.EndsWith("field is required.", StringComparison.Ordinal)) return UserMessages.ValueRequired;
        var isTechnical = message.Length == 0 || message.Contains("System.", StringComparison.Ordinal) || message.Contains("JSON", StringComparison.Ordinal)
                          || message.Contains("is not valid", StringComparison.Ordinal) || message.Contains("is invalid", StringComparison.Ordinal);
        return isTechnical ? UserMessages.ValueNotValid : message;
    }
}
