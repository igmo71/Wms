using System.Text.Json;
using System.Text.Json.Nodes;
using Wms.Common;

namespace Wms.Integration.OneS;

internal static class OneSReviewedDocument
{
    internal static IReadOnlySet<string> FieldsForComparison(string selectedFields) => selectedFields.Split(',')
        .Where(field => field is not ("Статус" or "Posted"))
        .ToHashSet(StringComparer.Ordinal);

    internal static OperationResult<bool> ContentMatches(string reviewed, string current, IReadOnlySet<string> fields,
        Action<IReadOnlyList<string>>? reportDifferences = null)
    {
        try
        {
            if (JsonNode.Parse(reviewed) is not JsonObject before || JsonNode.Parse(current) is not JsonObject after)
                return OperationError.Conflict("Снимок ордера 1С для сверки нечитаем.");
            ProjectComparableFields(before, fields);
            ProjectComparableFields(after, fields);
            var matches = JsonNode.DeepEquals(before, after);
            if (!matches)
                reportDifferences?.Invoke(ChangedFields(before, after).ToArray());
            return matches;
        }
        catch (JsonException)
        {
            return OperationError.Conflict("Снимок ордера 1С для сверки нечитаем.");
        }
    }

    internal static string? FirstChangedField(JsonObject before, JsonObject after) =>
        ChangedFields(before, after).FirstOrDefault();

    private static IEnumerable<string> ChangedFields(JsonObject before, JsonObject after) => before.Concat(after)
        .Select(property => property.Key)
        .Distinct(StringComparer.Ordinal)
        .Where(name => before.ContainsKey(name) != after.ContainsKey(name)
            || !JsonNode.DeepEquals(before[name], after[name]));

    private static void ProjectComparableFields(JsonObject document, IReadOnlySet<string> fields)
    {
        foreach (var field in document.Select(property => property.Key)
            .Where(field => !fields.Contains(field)).ToArray())
            document.Remove(field);
        RemoveMetadata(document);
    }

    private static void RemoveMetadata(JsonNode node)
    {
        if (node is JsonObject objectNode)
        {
            foreach (var name in objectNode.Select(item => item.Key)
                .Where(field => field.StartsWith("@odata.", StringComparison.Ordinal)
                    || field.StartsWith("odata.", StringComparison.Ordinal)
                    || field.EndsWith("@navigationLinkUrl", StringComparison.Ordinal)).ToArray())
                objectNode.Remove(name);
            foreach (var child in objectNode.Select(item => item.Value).OfType<JsonNode>())
                RemoveMetadata(child);
        }
        else if (node is JsonArray array)
            foreach (var child in array.OfType<JsonNode>())
                RemoveMetadata(child);
    }
}
