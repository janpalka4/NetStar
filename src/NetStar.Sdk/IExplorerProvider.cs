namespace NetStar.Sdk;

public sealed record ExplorerNode(
    string Id,
    string Name,
    string FullPath,
    bool IsDirectory,
    string IconKey,
    bool HasChildren);

public interface IExplorerProvider
{
    string Id { get; }
    string DisplayName { get; }

    /// <summary>
    /// Vyšší priorita má přednost při výběru průzkumníka pro daný kořen řešení.
    /// Výchozí souborový průzkumník používá prioritu 0.
    /// </summary>
    int Priority { get; }

    bool CanHandle(string rootPath);

    Task<IReadOnlyList<ExplorerNode>> GetRootsAsync(
        string rootPath,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExplorerNode>> GetChildrenAsync(
        ExplorerNode node,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Volitelné rozhraní pro průzkumníka, který umí sledovat změny pod kořenem řešení.
/// </summary>
public interface IExplorerChangeNotifier
{
    /// <summary>
    /// Spustí sledování změn pod <paramref name="rootPath"/>.
    /// Callback dostane cestu ke změněnému adresáři (nebo <c>null</c> pro plné obnovení).
    /// </summary>
    IDisposable? Watch(string rootPath, Action<string?> onChanged);
}
