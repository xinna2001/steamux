namespace SteaMux.Core.Adapters;

public sealed class GameCatalog
{
    private readonly Dictionary<uint, IGameAdapter> _byAppId = new();
    private readonly List<IGameAdapter> _ordered = new();

    public GameCatalog(IEnumerable<IGameAdapter> adapters)
    {
        foreach (var adapter in adapters)
        {
            if (_byAppId.ContainsKey(adapter.AppId))
            {
                throw new ArgumentException($"Duplicate game adapter registered for Steam AppID {adapter.AppId}");
            }
            _byAppId[adapter.AppId] = adapter;
            _ordered.Add(adapter);
        }
    }

    public IReadOnlyList<IGameAdapter> All => _ordered;

    public IGameAdapter GetRequired(uint appId) =>
        _byAppId.TryGetValue(appId, out var adapter)
            ? adapter
            : throw new KeyNotFoundException($"Unsupported Steam AppID: {appId}");

    public IGameAdapter? FindByAppId(uint appId) =>
        _byAppId.TryGetValue(appId, out var adapter) ? adapter : null;
}
