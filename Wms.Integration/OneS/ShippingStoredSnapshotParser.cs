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
        var original = Parse(refKey, originalDocumentJson);
        if (!original.IsSuccess) return original.Error!;
        if (current.RefKey != refKey) return false;
        return OneSReviewedDocument.ContentMatches(original.Value!.RawDocumentJson, current.RawDocumentJson, ComparedFields);
    }
}
