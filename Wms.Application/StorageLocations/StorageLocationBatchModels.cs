namespace Wms.Application.StorageLocations;

public sealed record StorageLocationRange(
    Guid WarehouseId,
    Guid ZoneId,
    Guid ParentId,
    int RoomFrom,
    int RoomTo,
    string RowFrom,
    string RowTo,
    int SectionFrom,
    int SectionTo,
    string CellFrom,
    string CellTo,
    int LevelFrom,
    int LevelTo);

public sealed record StorageLocationBatchPreview(
    string Signature,
    IReadOnlyList<string> Codes,
    IReadOnlyList<string> Conflicts)
{
    public int Count => Codes.Count;
    public bool CanCreate => Codes.Count > 0 && Conflicts.Count == 0;
}
