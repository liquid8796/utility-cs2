using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using SteamDatabase.ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.ResourceTypes;

namespace CS2Utility.Core.Services.BunnyHop;

internal readonly record struct RuntimeMapIdentity(string MapName, IReadOnlyList<ulong> AddonIds);

internal interface IRuntimeMapIdentitySource
{
    bool TryGetCurrent(out RuntimeMapIdentity identity, out string diagnosticCode);
}

/// <summary>
/// Theo dõi console.log theo kiểu incremental và chỉ đọc. Dòng "Created physics for"
/// là mốc tốt hơn tên resource phụ vì nó được phát đúng lúc collision world mới active.
/// Addon id gần nhất giúp định vị outer Workshop VPK nhưng không quyết định tên map.
/// </summary>
internal sealed class ConsoleLogMapIdentitySource : IRuntimeMapIdentitySource
{
    private static readonly TimeSpan MinimumPollInterval = TimeSpan.FromMilliseconds(50);

    // Initial recovery walks backwards in small chunks. This reaches a map-load
    // marker buried behind a noisy tail without ever reading an unbounded log.
    private const int MaximumInitialScanBytes = 64 * 1024 * 1024;
    private const int HistoryScanChunkBytes = 256 * 1024;
    private const int MaximumIncrementBytes = 1024 * 1024;
    private const int MaximumLineBytes = 256 * 1024;
    private const int CheckpointBytes = 128;

    private static readonly Regex PhysicsMapRegex = new(
        @"\bCreated\s+physics\s+for\s+(?<map>[A-Za-z0-9_-]+)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex AddonsRegex = new(
        @"\baddons\s*(?::|\(|\[)\s*'?(?<ids>[0-9, ]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly object _gate = new();
    private readonly string _consoleLogPath;
    private readonly TimeProvider _timeProvider;
    private long _position = -1;
    private long _checkpointStart;
    private byte[] _checkpoint = [];
    private string _lineRemainder = string.Empty;
    private bool _discardUntilLineBreak;
    private RuntimeMapIdentity? _current;
    private IReadOnlyList<ulong> _latestAddonIds = [];
    private bool _hasPolled;
    private long _lastPollTimestamp;
    private bool _lastResultSucceeded;
    private string _lastDiagnosticCode = "map-name-unavailable";

    internal ConsoleLogMapIdentitySource(string consoleLogPath)
        : this(consoleLogPath, TimeProvider.System)
    {
    }

    internal ConsoleLogMapIdentitySource(string consoleLogPath, TimeProvider timeProvider)
    {
        _consoleLogPath = Path.GetFullPath(consoleLogPath);
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public bool TryGetCurrent(out RuntimeMapIdentity identity, out string diagnosticCode)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetTimestamp();
            if (_hasPolled && now >= _lastPollTimestamp &&
                _timeProvider.GetElapsedTime(_lastPollTimestamp, now) < MinimumPollInterval)
            {
                return ReturnLastResult(out identity, out diagnosticCode);
            }

            try
            {
                if (!File.Exists(_consoleLogPath))
                {
                    return CompletePoll(
                        succeeded: false,
                        "map-console-log-unavailable",
                        out identity,
                        out diagnosticCode);
                }

                using var stream = new FileStream(
                    _consoleLogPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var length = stream.Length;
                var reset = _position < 0 || _position > length || !CheckpointMatches(stream, length);
                if (!reset && length - _position > MaximumIncrementBytes)
                {
                    // Writer noise must not make a delayed consumer allocate without bound.
                    reset = true;
                }

                if (reset)
                {
                    RecoverInitialHistory(stream, length);
                }
                else if (_position < length)
                {
                    stream.Position = _position;
                    var byteCount = checked((int)(length - _position));
                    var bytes = new byte[byteCount];
                    var read = 0;
                    while (read < byteCount)
                    {
                        var count = stream.Read(bytes, read, byteCount - read);
                        if (count == 0)
                        {
                            break;
                        }

                        read += count;
                    }

                    if (read > 0)
                    {
                        ParseChunk(Encoding.UTF8.GetString(bytes, 0, read), startsMidLine: false);
                    }
                }

                _position = length;
                UpdateCheckpoint(stream, length);
                if (_current is RuntimeMapIdentity current)
                {
                    return CompletePoll(
                        succeeded: true,
                        "ok",
                        out identity,
                        out diagnosticCode);
                }

                return CompletePoll(
                    succeeded: false,
                    "map-name-unavailable",
                    out identity,
                    out diagnosticCode);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException or
                    System.Security.SecurityException or DecoderFallbackException)
            {
                return CompletePoll(
                    succeeded: false,
                    "map-console-read-failed",
                    out identity,
                    out diagnosticCode);
            }
        }
    }

    private bool CompletePoll(
        bool succeeded,
        string diagnosticCode,
        out RuntimeMapIdentity identity,
        out string returnedDiagnosticCode)
    {
        _hasPolled = true;
        _lastPollTimestamp = _timeProvider.GetTimestamp();
        _lastResultSucceeded = succeeded;
        _lastDiagnosticCode = diagnosticCode;
        return ReturnLastResult(out identity, out returnedDiagnosticCode);
    }

    private bool ReturnLastResult(out RuntimeMapIdentity identity, out string diagnosticCode)
    {
        diagnosticCode = _lastDiagnosticCode;
        if (_lastResultSucceeded && _current is RuntimeMapIdentity current)
        {
            identity = current;
            return true;
        }

        identity = default;
        return false;
    }

    private bool CheckpointMatches(FileStream stream, long length)
    {
        if (_position < 0 || _checkpoint.Length == 0)
        {
            return _position == 0 && length == 0;
        }

        if (_checkpointStart < 0 || _checkpointStart + _checkpoint.Length > length)
        {
            return false;
        }

        stream.Position = _checkpointStart;
        Span<byte> actual = stackalloc byte[CheckpointBytes];
        var expected = _checkpoint.AsSpan();
        var read = 0;
        while (read < expected.Length)
        {
            var count = stream.Read(actual[read..expected.Length]);
            if (count == 0)
            {
                return false;
            }

            read += count;
        }

        return actual[..read].SequenceEqual(expected);
    }

    private void UpdateCheckpoint(FileStream stream, long length)
    {
        var byteCount = (int)Math.Min(CheckpointBytes, length);
        if (byteCount == 0)
        {
            _checkpointStart = 0;
            _checkpoint = [];
            return;
        }

        _checkpointStart = length - byteCount;
        stream.Position = _checkpointStart;
        var checkpoint = new byte[byteCount];
        var read = 0;
        while (read < checkpoint.Length)
        {
            var count = stream.Read(checkpoint, read, checkpoint.Length - read);
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        _checkpoint = read == checkpoint.Length ? checkpoint : checkpoint[..read];
    }

    private void RecoverInitialHistory(FileStream stream, long length)
    {
        _lineRemainder = string.Empty;
        _discardUntilLineBreak = false;
        _latestAddonIds = [];
        _current = null;

        if (length == 0)
        {
            return;
        }

        var lowerBound = Math.Max(0L, length - MaximumInitialScanBytes);
        var cursor = length;
        var buffer = new byte[HistoryScanChunkBytes];
        var reverseLine = new List<byte>(512);
        var lineOversized = false;
        var trailingFragmentHandled = false;
        var mapFound = false;
        var associatedAddonsFound = false;
        var latestAddonsFound = false;
        string? mapName = null;
        IReadOnlyList<ulong> associatedAddons = [];
        IReadOnlyList<ulong> latestAddons = [];

        while (cursor > lowerBound && !(mapFound && associatedAddonsFound && latestAddonsFound))
        {
            var byteCount = (int)Math.Min(buffer.Length, cursor - lowerBound);
            var start = cursor - byteCount;
            stream.Position = start;
            var read = 0;
            while (read < byteCount)
            {
                var count = stream.Read(buffer, read, byteCount - read);
                if (count == 0)
                {
                    break;
                }

                read += count;
            }

            for (var index = read - 1; index >= 0; index--)
            {
                if (buffer[index] != (byte)'\n')
                {
                    if (reverseLine.Count < MaximumLineBytes)
                    {
                        reverseLine.Add(buffer[index]);
                    }
                    else
                    {
                        lineOversized = true;
                    }

                    continue;
                }

                if (!trailingFragmentHandled)
                {
                    if (!lineOversized)
                    {
                        _lineRemainder = DecodeReverseLine(reverseLine).TrimEnd('\r');
                    }
                    else
                    {
                        _discardUntilLineBreak = true;
                    }

                    trailingFragmentHandled = true;
                }
                else if (!lineOversized)
                {
                    ParseHistoricalLine(
                        DecodeReverseLine(reverseLine).TrimEnd('\r'),
                        ref mapFound,
                        ref mapName,
                        ref associatedAddonsFound,
                        ref associatedAddons,
                        ref latestAddonsFound,
                        ref latestAddons);
                }

                reverseLine.Clear();
                lineOversized = false;
            }

            cursor = start;
        }

        if (cursor == 0 && reverseLine.Count > 0)
        {
            if (!trailingFragmentHandled)
            {
                if (!lineOversized)
                {
                    _lineRemainder = DecodeReverseLine(reverseLine).TrimEnd('\r');
                }
                else
                {
                    _discardUntilLineBreak = true;
                }
            }
            else if (!lineOversized)
            {
                ParseHistoricalLine(
                    DecodeReverseLine(reverseLine).TrimEnd('\r'),
                    ref mapFound,
                    ref mapName,
                    ref associatedAddonsFound,
                    ref associatedAddons,
                    ref latestAddonsFound,
                    ref latestAddons);
            }
        }

        _latestAddonIds = latestAddonsFound ? latestAddons : associatedAddons;
        if (mapFound && mapName is not null)
        {
            _current = new RuntimeMapIdentity(mapName, associatedAddonsFound ? associatedAddons : []);
        }
    }

    private static string DecodeReverseLine(List<byte> reverseLine)
    {
        if (reverseLine.Count == 0)
        {
            return string.Empty;
        }

        var bytes = new byte[reverseLine.Count];
        for (var index = 0; index < reverseLine.Count; index++)
        {
            bytes[index] = reverseLine[^(index + 1)];
        }

        return Encoding.UTF8.GetString(bytes);
    }

    private static void ParseHistoricalLine(
        string line,
        ref bool mapFound,
        ref string? mapName,
        ref bool associatedAddonsFound,
        ref IReadOnlyList<ulong> associatedAddons,
        ref bool latestAddonsFound,
        ref IReadOnlyList<ulong> latestAddons)
    {
        var addonsMatch = AddonsRegex.Match(line);
        if (addonsMatch.Success && !latestAddonsFound)
        {
            latestAddons = ParseAddonIds(addonsMatch.Groups["ids"].Value);
            latestAddonsFound = true;
        }

        if (!mapFound)
        {
            var mapMatch = PhysicsMapRegex.Match(line);
            if (!mapMatch.Success)
            {
                return;
            }

            var candidate = mapMatch.Groups["map"].Value;
            if (!IsSafeMapName(candidate))
            {
                return;
            }

            mapName = candidate;
            mapFound = true;
            if (addonsMatch.Success)
            {
                associatedAddons = ParseAddonIds(addonsMatch.Groups["ids"].Value);
                associatedAddonsFound = true;
            }

            return;
        }

        if (!associatedAddonsFound && addonsMatch.Success)
        {
            associatedAddons = ParseAddonIds(addonsMatch.Groups["ids"].Value);
            associatedAddonsFound = true;
        }
    }

    private void ParseChunk(string chunk, bool startsMidLine)
    {
        if (_discardUntilLineBreak)
        {
            var lineBreak = chunk.IndexOf('\n');
            if (lineBreak < 0)
            {
                return;
            }

            chunk = chunk[(lineBreak + 1)..];
            _discardUntilLineBreak = false;
            _lineRemainder = string.Empty;
        }

        var text = string.Concat(_lineRemainder, chunk);
        var lines = text.Split('\n');
        var completeCount = lines.Length - 1;
        _lineRemainder = lines[^1].TrimEnd('\r');
        // A tail read may begin in the middle of an old line. Never interpret that
        // fragment as a complete map/addon event; all following lines are intact.
        var first = startsMidLine ? 1 : 0;

        for (var index = first; index < completeCount; index++)
        {
            ParseLine(lines[index].TrimEnd('\r'));
        }
    }

    private void ParseLine(string line)
    {
        var addonsMatch = AddonsRegex.Match(line);
        if (addonsMatch.Success)
        {
            _latestAddonIds = ParseAddonIds(addonsMatch.Groups["ids"].Value);
        }

        var mapMatch = PhysicsMapRegex.Match(line);
        if (!mapMatch.Success)
        {
            return;
        }

        var mapName = mapMatch.Groups["map"].Value;
        if (IsSafeMapName(mapName))
        {
            _current = new RuntimeMapIdentity(mapName, _latestAddonIds);
        }
    }

    private static IReadOnlyList<ulong> ParseAddonIds(string value)
    {
        var result = new List<ulong>();
        foreach (var token in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (ulong.TryParse(token, out var id) && id != 0 && !result.Contains(id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    internal static bool IsSafeMapName(string? mapName) =>
        !string.IsNullOrWhiteSpace(mapName) &&
        mapName.Length <= 128 &&
        mapName.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
}

internal readonly record struct MapSweepResult(
    bool IsValid,
    bool Hit,
    float Distance,
    Vector3 HitNormal)
{
    internal static MapSweepResult Invalid => new(false, false, 0f, Vector3.Zero);
}

internal interface IMapCollisionWorld
{
    string MapName { get; }

    MapSweepResult SweepAabb(Vector3 from, Vector3 to, Vector3 halfExtents);
}

internal sealed class RubikonMapCollisionWorld(string mapName, Rubikon rubikon) : IMapCollisionWorld
{
    private const string PlayerCollisionName = "player";

    public string MapName { get; } = mapName;

    public MapSweepResult SweepAabb(Vector3 from, Vector3 to, Vector3 halfExtents)
    {
        if (!IsFinite(from) || !IsFinite(to) || !IsFinite(halfExtents) ||
            halfExtents.X <= 0f || halfExtents.Y <= 0f || halfExtents.Z <= 0f)
        {
            return MapSweepResult.Invalid;
        }

        var length = Vector3.Distance(from, to);
        if (!float.IsFinite(length) || length < Rubikon.Epsilon)
        {
            return MapSweepResult.Invalid;
        }

        var trace = rubikon.TraceAABB(
            from,
            to,
            halfExtents,
            PlayerCollisionName,
            detectStartSolid: true,
            computeContactPoint: false);
        if (!trace.IsValid)
        {
            return MapSweepResult.Invalid;
        }

        return trace.Hit
            ? new MapSweepResult(true, true, Math.Clamp(trace.Distance, 0f, length), trace.HitNormal)
            : new MapSweepResult(true, false, length, Vector3.Zero);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

internal readonly record struct MapCollisionLoadResult(
    IMapCollisionWorld? World,
    string DiagnosticCode)
{
    internal bool Succeeded => World is not null;
}

internal interface ISource2MapCollisionLoader
{
    MapCollisionLoadResult Load(RuntimeMapIdentity identity, CancellationToken cancellationToken);
}

/// <summary>
/// Loads Source 2 world physics from Valve VPKs without extracting or changing game files.
/// Supports a normal maps/&lt;map&gt;.vpk and Workshop's split &lt;id&gt;_dir.vpk or
/// monolithic &lt;id&gt;.vpk whose maps/&lt;map&gt;.vpk entry is itself another VPK.
/// </summary>
internal sealed class Source2MapCollisionLoader(
    string gameRoot,
    string steamRoot) : ISource2MapCollisionLoader
{
    private const uint MaximumNestedMapPackageBytes = 1024u * 1024u * 1024u;
    private const uint MaximumPhysicsResourceBytes = 256u * 1024u * 1024u;

    private readonly string _gameRoot = Path.GetFullPath(gameRoot);
    private readonly string _steamRoot = Path.GetFullPath(steamRoot);

    public MapCollisionLoadResult Load(RuntimeMapIdentity identity, CancellationToken cancellationToken)
    {
        if (!ConsoleLogMapIdentitySource.IsSafeMapName(identity.MapName))
        {
            return new MapCollisionLoadResult(null, "map-name-invalid");
        }

        var foundPackage = false;
        foreach (var candidate in EnumerateCandidates(identity))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(candidate))
            {
                continue;
            }

            foundPackage = true;
            var result = TryLoadCandidate(candidate, identity.MapName, cancellationToken);
            if (result.Succeeded)
            {
                return result;
            }
        }

        return new MapCollisionLoadResult(
            null,
            foundPackage ? "map-world-physics-unavailable" : "map-package-unavailable");
    }

    private MapCollisionLoadResult TryLoadCandidate(
        string packagePath,
        string mapName,
        CancellationToken cancellationToken)
    {
        try
        {
            using var package = new Package();
            package.Read(packagePath);
            cancellationToken.ThrowIfCancellationRequested();

            var directPhysics = FindWorldPhysicsEntry(package, mapName);
            if (directPhysics is not null)
            {
                return LoadPhysics(package, directPhysics, mapName, cancellationToken);
            }

            var nestedEntry = FindEntry(package, $"maps/{mapName}.vpk");
            if (nestedEntry is null || nestedEntry.TotalLength == 0 ||
                nestedEntry.TotalLength > MaximumNestedMapPackageBytes)
            {
                return new MapCollisionLoadResult(null, "nested-map-package-unavailable");
            }

            package.ReadEntry(nestedEntry, out var nestedBytes, validateCrc: true);
            cancellationToken.ThrowIfCancellationRequested();
            using var nestedStream = new MemoryStream(nestedBytes, writable: false);
            using var nestedPackage = new Package();
            nestedPackage.SetFileName($"{mapName}.vpk");
            nestedPackage.Read(nestedStream);

            var nestedPhysics = FindWorldPhysicsEntry(nestedPackage, mapName);
            return nestedPhysics is null
                ? new MapCollisionLoadResult(null, "map-world-physics-unavailable")
                : LoadPhysics(nestedPackage, nestedPhysics, mapName, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new MapCollisionLoadResult(null, "map-package-read-failed");
        }
    }

    private static MapCollisionLoadResult LoadPhysics(
        Package package,
        PackageEntry physicsEntry,
        string mapName,
        CancellationToken cancellationToken)
    {
        if (physicsEntry.TotalLength == 0 || physicsEntry.TotalLength > MaximumPhysicsResourceBytes)
        {
            return new MapCollisionLoadResult(null, "map-world-physics-size-invalid");
        }

        package.ReadEntry(physicsEntry, out var physicsBytes, validateCrc: true);
        cancellationToken.ThrowIfCancellationRequested();
        using var resourceStream = new MemoryStream(physicsBytes, writable: false);
        using var resource = new Resource { FileName = physicsEntry.GetFullPath() };
        resource.Read(resourceStream);

        var physics = resource.GetBlockByType(BlockType.PHYS) as PhysAggregateData ??
                      resource.DataBlock as PhysAggregateData;
        if (physics is null || physics.Parts.Length == 0)
        {
            return new MapCollisionLoadResult(null, "map-world-physics-invalid");
        }

        var rubikon = new Rubikon(physics);
        if (rubikon.Meshes.Length == 0 && rubikon.Hulls.Length == 0)
        {
            return new MapCollisionLoadResult(null, "map-world-physics-empty");
        }

        return new MapCollisionLoadResult(
            new RubikonMapCollisionWorld(mapName, rubikon),
            "ok");
    }

    private IEnumerable<string> EnumerateCandidates(RuntimeMapIdentity identity)
    {
        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var csgoRoot = Path.Combine(_gameRoot, "game", "csgo");
        var direct = Path.Combine(csgoRoot, "maps", $"{identity.MapName}.vpk");
        if (yielded.Add(direct))
        {
            yield return direct;
        }

        var steamAppsRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gameCommon = Directory.GetParent(_gameRoot);
        if (gameCommon?.Parent is DirectoryInfo gameSteamApps)
        {
            steamAppsRoots.Add(gameSteamApps.FullName);
        }

        steamAppsRoots.Add(Path.Combine(_steamRoot, "steamapps"));
        foreach (var addonId in identity.AddonIds)
        {
            foreach (var steamApps in steamAppsRoots)
            {
                var addonName = addonId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var workshopDirectory = Path.Combine(
                    steamApps,
                    "workshop",
                    "content",
                    "730",
                    addonName);
                // Steam may install an addon as a split archive (<id>_dir.vpk plus
                // numbered chunks) or as one monolithic <id>.vpk. Both containers
                // can carry the same nested maps/<map>.vpk payload.
                foreach (var packageName in new[] { $"{addonName}_dir.vpk", $"{addonName}.vpk" })
                {
                    var workshop = Path.Combine(workshopDirectory, packageName);
                    if (yielded.Add(workshop))
                    {
                        yield return workshop;
                    }
                }
            }
        }
    }

    private static PackageEntry? FindWorldPhysicsEntry(Package package, string mapName)
    {
        var expectedDirectory = $"maps/{mapName}";
        return EnumerateEntries(package)
                   .Where(entry =>
                       entry.DirectoryName.Equals(expectedDirectory, StringComparison.OrdinalIgnoreCase) &&
                       entry.FileName.Equals("world_physics", StringComparison.OrdinalIgnoreCase) &&
                       entry.TypeName is "vmdl_c" or "vphys_c")
                   .OrderBy(entry => entry.TypeName.Equals("vmdl_c", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                   .FirstOrDefault() ??
               EnumerateEntries(package)
                   .Where(entry =>
                       entry.DirectoryName.StartsWith(expectedDirectory, StringComparison.OrdinalIgnoreCase) &&
                       entry.FileName.StartsWith("world_physics", StringComparison.OrdinalIgnoreCase) &&
                       entry.TypeName is "vmdl_c" or "vphys_c")
                   .OrderBy(entry => entry.TotalLength)
                   .FirstOrDefault();
    }

    private static PackageEntry? FindEntry(Package package, string fullPath) =>
        EnumerateEntries(package).FirstOrDefault(entry =>
            entry.GetFullPath().Equals(fullPath, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<PackageEntry> EnumerateEntries(Package package) =>
        package.Entries?.SelectMany(pair => pair.Value) ?? [];
}
