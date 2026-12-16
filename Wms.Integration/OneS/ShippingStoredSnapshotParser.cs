using Wms.Application.Picking;
using Wms.Common;

namespace Wms.Integration.OneS;

public sealed class ShippingStoredSnapshotParser : IShippingStoredSnapshotParser
{
    internal static readonly IReadOnlySet<string> ComparedFields =
        OneSReviewedDocument.FieldsForComparison(ShippingSourceReader.SelectedFields);

    public OperationResult<ShippingSourceSnapshot> Parse(
        Guid refKey, string storedDocumentJson) =>
        ShippingSourceParser.Parse(refKey, "{\"value\":[" + storedDocumentJson + "]}");

    public OperationResult<bool> UnchangedApartFromStatusAndPosting(
        Guid refKey, string originalDocumentJson,
        ShippingSourceSnapshot current)
    {
        using var activity = PickingTracing.Source.StartActivity("Compare shipping source with frozen snapshot");
        activity?.SetTag("RefKey", refKey);
        var original = Parse(refKey, originalDocumentJson);
        if (!original.IsSuccess) return original.Error!;
        if (current.RefKey != refKey) return false;
        var result = OneSReviewedDocument.ContentMatches(
            original.Value!.RawDocumentJson, current.RawDocumentJson, ComparedFields,
            activity is null ? null : fields => activity.SetTag("ChangedFields", fields));
        if (result.IsSuccess)
            activity?.SetTag("Matched", result.Value);
        return result;
    }
}
