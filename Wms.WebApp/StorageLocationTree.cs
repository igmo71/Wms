using MudBlazor;

namespace Wms.WebApp;

internal static class StorageLocationTree
{
    internal static IReadOnlyCollection<ITreeItemData<T>> Build<T>(
        IReadOnlyList<T> locations, Func<T, Guid> getId, Func<T, Guid?> getParentId, bool expand = false)
        where T : class
    {
        var items = locations.ToDictionary(getId, location => new TreeItemData<T> { Value = location });
        var childrenByParent = locations.ToLookup(getParentId, location => (ITreeItemData<T>)items[getId(location)]);

        foreach (var (id, item) in items)
        {
            var children = childrenByParent[id].ToArray();
            item.Children = children;
            item.Expandable = children.Length > 0;
            item.Expanded = expand && item.Expandable;
        }

        return childrenByParent[null].ToArray();
    }
}
