using System.Text.Json;

namespace Homey.Connectors.OneHome;

public enum GraphQlErrorKind
{
    None,
    /// <summary>A field we ask for no longer exists in the live schema. Needs a code change.</summary>
    SchemaDrift,
    /// <summary>Some data came back but part of it failed server-side. Usable, but log it.</summary>
    PartialData,
    /// <summary>Any other GraphQL error with no usable data.</summary>
    Other,
}

public sealed record GraphQlErrorResult(GraphQlErrorKind Kind, string Message);

public sealed class OneHomeSchemaException(string message) : Exception(message);

public static class GraphQlErrors
{
    public static GraphQlErrorResult Classify(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() == 0)
            return new GraphQlErrorResult(GraphQlErrorKind.None, "");

        var first = errors[0];
        var message = first.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        var classification = first.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("classification", out var c)
            ? c.GetString() : null;

        if (classification == "ValidationError" || message.StartsWith("Validation error", StringComparison.Ordinal))
            return new GraphQlErrorResult(GraphQlErrorKind.SchemaDrift, message);

        var hasData = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object;
        return new GraphQlErrorResult(hasData ? GraphQlErrorKind.PartialData : GraphQlErrorKind.Other, message);
    }
}
