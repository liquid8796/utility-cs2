using System.Numerics;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class ConsoleLogMapIdentitySourceTests
{
    [Fact]
    public void TryGetCurrent_ParsesPartialIncrementAndMultipleAddonFormats()
    {
        var path = TemporaryLogPath();
        var time = new ManualTimeProvider();
        try
        {
            File.WriteAllText(
                path,
                "[Client] Received S2C_CONNECTION [addons:'111,222']\n" +
                "[Client] Created physics for ze_partial");
            var source = new ConsoleLogMapIdentitySource(path, time);

            Assert.False(source.TryGetCurrent(out _, out var waitingDiagnostic));
            Assert.Equal("map-name-unavailable", waitingDiagnostic);

            File.AppendAllText(path, "_map\n");
            time.Advance(TimeSpan.FromMilliseconds(51));
            Assert.True(source.TryGetCurrent(out var first, out var firstDiagnostic));
            Assert.Equal("ok", firstDiagnostic);
            Assert.Equal("ze_partial_map", first.MapName);
            Assert.Equal(new ulong[] { 111, 222 }, first.AddonIds);

            File.AppendAllText(
                path,
                "[Client] switching to game loopmode with addons (333, 444)\n" +
                "[Client] Created physics for ze_next_map\n");
            time.Advance(TimeSpan.FromMilliseconds(51));
            Assert.True(source.TryGetCurrent(out var second, out _));
            Assert.Equal("ze_next_map", second.MapName);
            Assert.Equal(new ulong[] { 333, 444 }, second.AddonIds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryGetCurrent_LogTruncationResetsOldMapAndAddonIdentity()
    {
        var path = TemporaryLogPath();
        var time = new ManualTimeProvider();
        try
        {
            File.WriteAllText(
                path,
                new string('x', 512) + "\n" +
                "[Client] switching with addons: 1001,1002\n" +
                "[Client] Created physics for ze_old_map\n");
            var source = new ConsoleLogMapIdentitySource(path, time);
            Assert.True(source.TryGetCurrent(out var oldIdentity, out _));
            Assert.Equal("ze_old_map", oldIdentity.MapName);

            File.WriteAllText(
                path,
                "[Client] switching with addons [2001]\n" +
                "[Client] Created physics for de_new_map\n");

            time.Advance(TimeSpan.FromMilliseconds(51));
            Assert.True(source.TryGetCurrent(out var newIdentity, out var diagnostic));
            Assert.Equal("ok", diagnostic);
            Assert.Equal("de_new_map", newIdentity.MapName);
            Assert.Equal(new ulong[] { 2001 }, newIdentity.AddonIds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryGetCurrent_CachesPollBrieflyThenDetectsSameLengthReplacement()
    {
        var path = TemporaryLogPath();
        var time = new ManualTimeProvider();
        const string oldLog =
            "[Client] switching with addons: 1001\n" +
            "[Client] Created physics for ze_old_map\n";
        const string newLog =
            "[Client] switching with addons: 2002\n" +
            "[Client] Created physics for de_new_map\n";
        Assert.Equal(oldLog.Length, newLog.Length);

        try
        {
            File.WriteAllText(path, oldLog);
            var source = new ConsoleLogMapIdentitySource(path, time);
            Assert.True(source.TryGetCurrent(out var oldIdentity, out _));
            Assert.Equal("ze_old_map", oldIdentity.MapName);

            File.WriteAllText(path, newLog);

            // Calls on the 4 ms telemetry cadence reuse the prior result instead
            // of reopening console.log on every tick.
            Assert.True(source.TryGetCurrent(out var cachedIdentity, out _));
            Assert.Equal("ze_old_map", cachedIdentity.MapName);
            time.Advance(TimeSpan.FromMilliseconds(49));
            Assert.True(source.TryGetCurrent(out cachedIdentity, out _));
            Assert.Equal("ze_old_map", cachedIdentity.MapName);

            time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.True(source.TryGetCurrent(out var replacementIdentity, out var diagnostic));
            Assert.Equal("ok", diagnostic);
            Assert.Equal("de_new_map", replacementIdentity.MapName);
            Assert.Equal(new ulong[] { 2002 }, replacementIdentity.AddonIds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryGetCurrent_RecoversMarkerOlderThanFourMiBAndPreservesAddonAssociation()
    {
        var path = TemporaryLogPath();
        var time = new ManualTimeProvider();
        try
        {
            File.WriteAllText(
                path,
                "[Client] switching with addons: 111,222\n" +
                "[Client] Created physics for ze_buried_map\n" +
                new string('x', (5 * 1024 * 1024) + 17) + "\n" +
                "[Client] switching with addons: 999\n");

            var source = new ConsoleLogMapIdentitySource(path, time);

            Assert.True(source.TryGetCurrent(out var recovered, out var diagnostic));
            Assert.Equal("ok", diagnostic);
            Assert.Equal("ze_buried_map", recovered.MapName);
            Assert.Equal(new ulong[] { 111, 222 }, recovered.AddonIds);

            // The newer addon marker belongs to the next map, not the recovered
            // one. Incremental parsing must nevertheless retain it for that map.
            File.AppendAllText(path, "[Client] Created physics for ze_followup_map\n");
            time.Advance(TimeSpan.FromMilliseconds(51));
            Assert.True(source.TryGetCurrent(out var followup, out _));
            Assert.Equal("ze_followup_map", followup.MapName);
            Assert.Equal(new ulong[] { 999 }, followup.AddonIds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string TemporaryLogPath() =>
        Path.Combine(Path.GetTempPath(), $"cs2utility-console-{Guid.NewGuid():N}.log");

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        internal void Advance(TimeSpan interval) => _timestamp += interval.Ticks;
    }
}

public sealed class Source2MapCollisionLoaderTests
{
    [Fact]
    public void Load_MissingPackageFailsOpenWithoutCreatingGameFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cs2utility-vpk-{Guid.NewGuid():N}");
        var gameRoot = Path.Combine(root, "game-install");
        var steamRoot = Path.Combine(root, "steam-install");
        Directory.CreateDirectory(gameRoot);
        Directory.CreateDirectory(steamRoot);
        try
        {
            var loader = new Source2MapCollisionLoader(gameRoot, steamRoot);

            var result = loader.Load(
                new RuntimeMapIdentity("de_missing", Array.Empty<ulong>()),
                CancellationToken.None);

            Assert.False(result.Succeeded);
            Assert.Null(result.World);
            Assert.Equal("map-package-unavailable", result.DiagnosticCode);
            Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_MonolithicWorkshopPackageIsTriedAsAReadOnlyCandidate()
    {
        const ulong addonId = 3_234_516_240;
        var root = Path.Combine(Path.GetTempPath(), $"cs2utility-vpk-{Guid.NewGuid():N}");
        var gameRoot = Path.Combine(root, "steamapps", "common", "Counter-Strike Global Offensive");
        var steamRoot = root;
        var workshopDirectory = Path.Combine(
            root,
            "steamapps",
            "workshop",
            "content",
            "730",
            addonId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var monolithicPackage = Path.Combine(workshopDirectory, $"{addonId}.vpk");
        Directory.CreateDirectory(gameRoot);
        Directory.CreateDirectory(workshopDirectory);
        File.WriteAllBytes(monolithicPackage, [0x00]);
        try
        {
            var loader = new Source2MapCollisionLoader(gameRoot, steamRoot);

            var result = loader.Load(
                new RuntimeMapIdentity("ze_atix_panic_2017_p", [addonId]),
                CancellationToken.None);

            Assert.False(result.Succeeded);
            Assert.Null(result.World);
            // A present-but-invalid package reaches the parser. If <id>.vpk were not
            // enumerated, the result would instead be map-package-unavailable.
            Assert.Equal("map-world-physics-unavailable", result.DiagnosticCode);
            Assert.Equal(new byte[] { 0x00 }, File.ReadAllBytes(monolithicPackage));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class MapObstacleGeometryAnalyzerTests
{
    [Fact]
    public void TryAnalyze_MeasuresLeftRightAndForwardWithStandingHull()
    {
        var world = new BoxCollisionWorld(
            new ObstacleBox(new Vector3(-50f, 50f, 0f), new Vector3(50f, 60f, 110f)),
            new ObstacleBox(new Vector3(100f, -10f, 0f), new Vector3(110f, 10f, 110f)));

        var analyzed = MapObstacleGeometryAnalyzer.TryAnalyze(
            world,
            Telemetry(speed: 300d),
            Vector3.Zero,
            out var clearances);

        Assert.True(analyzed);
        Assert.InRange(clearances.Left, 34.24d, 34.26d);
        Assert.InRange(clearances.Right, 71.99d, 72.01d);
        Assert.InRange(clearances.Forward, 84.24d, 84.26d);
    }

    [Fact]
    public void TryAnalyze_GroundedWalkableStepsDoNotMasqueradeAsForwardWall()
    {
        var world = new BoxCollisionWorld(
            new ObstacleBox(new Vector3(-300f, -300f, -24f), new Vector3(300f, 300f, 0f)),
            new ObstacleBox(new Vector3(32f, -80f, 0f), new Vector3(64f, 80f, 8f)),
            new ObstacleBox(new Vector3(64f, -80f, 0f), new Vector3(96f, 80f, 16f)));

        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            world,
            Telemetry(speed: 300d),
            Vector3.Zero,
            out var clearances));

        Assert.Equal(165d, clearances.Forward, precision: 3);
        Assert.Equal(165d, clearances.ForwardLeft, precision: 3);
        Assert.Equal(165d, clearances.ForwardRight, precision: 3);
    }

    [Fact]
    public void TryAnalyze_RaisedOnlyHeaderIsOverheadButOrdinaryWallIsNot()
    {
        var headerWorld = new BoxCollisionWorld(
            new ObstacleBox(new Vector3(80f, -60f, 90f), new Vector3(90f, 60f, 150f)));
        var wallWorld = new BoxCollisionWorld(
            new ObstacleBox(new Vector3(80f, -60f, 0f), new Vector3(90f, 60f, 160f)));

        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            headerWorld,
            Telemetry(speed: 300d),
            Vector3.Zero,
            out var header));
        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            wallWorld,
            Telemetry(speed: 300d),
            Vector3.Zero,
            out var wall));

        Assert.Equal(165d, header.Forward, precision: 3);
        Assert.InRange(header.Overhead, 60d, 70d);
        Assert.InRange(wall.Forward, 64.24d, 64.26d);
        Assert.Equal(165d, wall.Overhead, precision: 3);
    }

    [Fact]
    public void TryAnalyze_OverheadLanesExposeOpenRightSideOfDoorHeader()
    {
        var world = new BoxCollisionWorld(
            new ObstacleBox(new Vector3(80f, 14f, 90f), new Vector3(90f, 60f, 150f)));

        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            world,
            Telemetry(speed: 300d),
            Vector3.Zero,
            out var clearances));

        Assert.InRange(clearances.Overhead, 60d, 70d);
        Assert.InRange(clearances.LeftOverhead, 60d, 70d);
        Assert.Equal(165d, clearances.RightOverhead, precision: 3);
    }

    [Fact]
    public void TryAnalyze_ThirtySecondPredictionStillDetectsQuarterUnitDoorLintel()
    {
        var world = new BoxCollisionWorld(
            new ObstacleBox(
                new Vector3(80f, -60f, 100f),
                new Vector3(80.25f, 60f, 100.25f)));

        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            world,
            AirborneTelemetry(speed: 300d),
            Vector3.Zero,
            out var clearances));

        Assert.Equal(165d, clearances.Forward, precision: 3);
        Assert.InRange(clearances.Overhead, 60d, 70d);
    }

    [Fact]
    public void TryAnalyze_ClearAirbornePredictionUsesBoundedSweepCount()
    {
        var world = new CountingGeometryWorld(new BoxCollisionWorld());

        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            world,
            AirborneTelemetry(speed: 300d),
            Vector3.Zero,
            out var clearances));

        Assert.Equal(165d, clearances.Forward, precision: 3);
        Assert.InRange(world.SweepCount, 1, 96);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryAnalyze_CurvedBodyLaneSeesOnlyObstacleOnItsForwardSide(bool obstacleOnLeft)
    {
        var minimumY = obstacleOnLeft ? 20f : -40f;
        var maximumY = obstacleOnLeft ? 40f : -20f;
        var world = new BoxCollisionWorld(
            new ObstacleBox(
                new Vector3(80f, minimumY, 0f),
                new Vector3(90f, maximumY, 110f)));

        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            world,
            Telemetry(speed: 300d),
            Vector3.Zero,
            out var clearances));

        Assert.Equal(165d, clearances.Forward, precision: 3);
        Assert.Equal(72d, clearances.Left, precision: 3);
        Assert.Equal(72d, clearances.Right, precision: 3);
        if (obstacleOnLeft)
        {
            Assert.InRange(clearances.ForwardLeft, 60d, 70d);
            Assert.Equal(165d, clearances.ForwardRight, precision: 3);
        }
        else
        {
            Assert.Equal(165d, clearances.ForwardLeft, precision: 3);
            Assert.InRange(clearances.ForwardRight, 60d, 70d);
        }
    }

    [Fact]
    public void TryAnalyze_ClearHighSpeedMapKeepsControllerClear()
    {
        var telemetry = Telemetry(speed: 600d);
        Assert.True(MapObstacleGeometryAnalyzer.TryAnalyze(
            new BoxCollisionWorld(),
            telemetry,
            Vector3.Zero,
            out var clearances));
        var geometry = new FilteredMapObstacleObservation
        {
            IsReady = true,
            IsNewSample = true,
            IsSupported = true,
            Status = MapObstacleFilterStatus.Ready,
            CurrentMapName = "de_clear",
            SampleTimestamp = 1,
            LeftClearance = clearances.Left,
            RightClearance = clearances.Right,
            ForwardClearance = clearances.Forward,
            ForwardLeftClearance = clearances.ForwardLeft,
            ForwardRightClearance = clearances.ForwardRight,
            OverheadClearance = clearances.Overhead,
            LeftOverheadClearance = clearances.LeftOverhead,
            RightOverheadClearance = clearances.RightOverhead,
        };
        var planned = new MomentumStrafeStep(
            MovementKeys.Left,
            MouseDeltaX: -4,
            StraightComboPhase.LeftArc,
            OffsetX: -4,
            CompletesCycle: true,
            PredictedSpeed: 600d,
            PredictedExtremumDegrees: 4d,
            GainScale: 1d);

        var decision = new MapObstacleAvoidanceController().Decide(
            planned,
            geometry,
            horizontalSpeed: 600d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: true);

        Assert.Equal(112d, clearances.Left, precision: 3);
        Assert.Equal(112d, clearances.Right, precision: 3);
        Assert.Equal(256d, clearances.Forward, precision: 3);
        Assert.Equal(SideObstacleAvoidanceState.Clear, decision.SideState);
        Assert.Equal(LowHeadroomAvoidanceState.Clear, decision.LowHeadroomState);
        Assert.Equal(planned, decision.AdjustedStep);
    }

    private static GameMovementTelemetry Telemetry(double speed) =>
        new(
            velocityX: speed,
            velocityY: 0d,
            velocityZ: 0d,
            viewYawDegrees: 0d,
            isOnGround: true);

    private static GameMovementTelemetry AirborneTelemetry(double speed) =>
        new(
            velocityX: speed,
            velocityY: 0d,
            velocityZ: 301.993d,
            viewYawDegrees: 0d,
            isOnGround: false);

    private sealed class CountingGeometryWorld(IMapCollisionWorld inner) : IMapCollisionWorld
    {
        private int _sweepCount;

        public string MapName => inner.MapName;

        internal int SweepCount => Volatile.Read(ref _sweepCount);

        public MapSweepResult SweepAabb(Vector3 from, Vector3 to, Vector3 halfExtents)
        {
            Interlocked.Increment(ref _sweepCount);
            return inner.SweepAabb(from, to, halfExtents);
        }
    }
}

public sealed class WindowsMapObstacleEstimatorTests
{
    [Fact]
    public void Analyze_LoadedGeometryWithoutOldOriginFailsOpen()
    {
        const long generation = 17;
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(new BoxCollisionWorld()));
        estimator.Reset(generation);
        var telemetry = new GameMovementTelemetry(300d, 0d, 0d);
        var observation = estimator.Analyze(telemetry, generation);

        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                observation = estimator.Analyze(telemetry, generation);
                return observation.DiagnosticCode != "map-geometry-loading";
            },
            TimeSpan.FromSeconds(2)));

        Assert.True(observation.IsSupported);
        Assert.False(observation.IsValid);
        Assert.Equal("de_test", observation.CurrentMapName);
        Assert.Equal("map-origin-unavailable", observation.DiagnosticCode);
    }

    [Fact]
    public void Analyze_SameTickYawAndOriginChangeProducesDistinctSnapshotIdentity()
    {
        const long generation = 23;
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(new BoxCollisionWorld()));
        estimator.Reset(generation);
        var firstTelemetry = TelemetryWithEnvironment(
            commandTick: 1_234,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 10d);
        var first = AnalyzeUntilReady(estimator, firstTelemetry, generation);
        var changedTelemetry = TelemetryWithEnvironment(
            commandTick: 1_234,
            oldOriginX: 101d,
            oldOriginY: 200d,
            viewYawDegrees: 20d);

        var changed = estimator.Analyze(changedTelemetry, generation);

        Assert.True(changed.IsValid);
        Assert.Equal(1_234, first.SourceCommandTick);
        Assert.Equal(1_234, changed.SourceCommandTick);
        Assert.NotNull(first.SourceSnapshotIdentity);
        Assert.NotNull(changed.SourceSnapshotIdentity);
        Assert.NotEqual(first.SourceSnapshotIdentity, changed.SourceSnapshotIdentity);
        Assert.Equal(100d, first.SourceOriginX);
        Assert.Equal(200d, first.SourceOriginY);
        Assert.NotNull(first.ProbeForwardX);
        Assert.NotNull(first.ProbeForwardY);
        Assert.Equal(101d, changed.SourceOriginX);

        var filter = new MapObstacleObservationFilter(TimeSpan.FromMilliseconds(50));
        var firstFiltered = filter.Observe(first, first.Timestamp);
        var changedFiltered = filter.Observe(changed, changed.Timestamp);
        Assert.True(firstFiltered.IsNewSample);
        Assert.True(changedFiltered.IsReady);
        Assert.False(changedFiltered.IsNewSample);
    }

    [Fact]
    public void Analyze_IdenticalSnapshotReusesGeometrySweepsWithFreshObservation()
    {
        const long generation = 25;
        var world = new CountingCollisionWorld(new BoxCollisionWorld());
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(world));
        estimator.Reset(generation);
        var telemetry = TelemetryWithEnvironment(
            commandTick: 2_000,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 15d);
        var first = AnalyzeUntilReady(estimator, telemetry, generation);
        var sweepCount = world.SweepCount;

        var duplicate = estimator.Analyze(telemetry, generation);

        Assert.True(duplicate.IsValid);
        Assert.True(sweepCount > 0);
        Assert.Equal(sweepCount, world.SweepCount);
        Assert.Equal(first.SourceSnapshotIdentity, duplicate.SourceSnapshotIdentity);
        Assert.Equal(first.SourceCommandTick, duplicate.SourceCommandTick);
        Assert.True(duplicate.Timestamp >= first.Timestamp);

        var filter = new MapObstacleObservationFilter(TimeSpan.FromMilliseconds(50));
        Assert.True(filter.Observe(first, first.Timestamp).IsNewSample);
        Assert.False(filter.Observe(duplicate, duplicate.Timestamp).IsNewSample);
    }

    [Fact]
    public void Analyze_NewCommandTickReusesSameGeometryButCarriesCurrentTick()
    {
        const long generation = 27;
        var world = new CountingCollisionWorld(new BoxCollisionWorld());
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(world));
        estimator.Reset(generation);
        var firstTelemetry = TelemetryWithEnvironment(
            commandTick: 2_100,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 15d);
        var first = AnalyzeUntilReady(estimator, firstTelemetry, generation);
        var sweepCount = world.SweepCount;
        var nextTelemetry = TelemetryWithEnvironment(
            commandTick: 2_101,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 15d);

        var next = estimator.Analyze(nextTelemetry, generation);

        Assert.True(next.IsValid);
        Assert.Equal(sweepCount, world.SweepCount);
        Assert.Equal(first.SourceSnapshotIdentity, next.SourceSnapshotIdentity);
        Assert.Equal(2_101, next.SourceCommandTick);

        var filter = new MapObstacleObservationFilter(TimeSpan.FromMilliseconds(50));
        Assert.True(filter.Observe(first, first.Timestamp).IsNewSample);
        Assert.True(filter.Observe(next, next.Timestamp).IsNewSample);
    }

    [Fact]
    public void Analyze_HighSpeedYawOnlyChangeReusesVelocityAlignedGeometry()
    {
        const long generation = 271;
        var world = new CountingCollisionWorld(new BoxCollisionWorld());
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(world));
        estimator.Reset(generation);
        var firstTelemetry = TelemetryWithEnvironment(
            commandTick: 2_150,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 10d,
            velocityX: 300d);
        var first = AnalyzeUntilReady(estimator, firstTelemetry, generation);
        var sweepCount = world.SweepCount;
        var yawChangedTelemetry = TelemetryWithEnvironment(
            commandTick: 2_150,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 75d,
            velocityX: 300d);

        var yawChanged = estimator.Analyze(yawChangedTelemetry, generation);

        Assert.True(yawChanged.IsValid);
        Assert.Equal(sweepCount, world.SweepCount);
        Assert.NotEqual(first.SourceSnapshotIdentity, yawChanged.SourceSnapshotIdentity);
        Assert.Equal(first.ProbeForwardX, yawChanged.ProbeForwardX);
        Assert.Equal(first.ProbeForwardY, yawChanged.ProbeForwardY);

        var filter = new MapObstacleObservationFilter(TimeSpan.FromMilliseconds(50));
        Assert.True(filter.Observe(first, first.Timestamp).IsNewSample);
        var refreshed = filter.Observe(yawChanged, yawChanged.Timestamp);
        Assert.True(refreshed.IsReady);
        Assert.False(refreshed.IsNewSample);
    }

    [Fact]
    public void Analyze_LowSpeedYawChangeRunsFreshYawAlignedSweeps()
    {
        const long generation = 272;
        var world = new CountingCollisionWorld(new BoxCollisionWorld());
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(world));
        estimator.Reset(generation);
        var firstTelemetry = TelemetryWithEnvironment(
            commandTick: 2_175,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 10d,
            velocityX: 10d);
        var first = AnalyzeUntilReady(estimator, firstTelemetry, generation);
        var sweepCount = world.SweepCount;
        var yawChangedTelemetry = TelemetryWithEnvironment(
            commandTick: 2_175,
            oldOriginX: 100d,
            oldOriginY: 200d,
            viewYawDegrees: 75d,
            velocityX: 10d);

        var yawChanged = estimator.Analyze(yawChangedTelemetry, generation);

        Assert.True(yawChanged.IsValid);
        Assert.True(world.SweepCount > sweepCount);
        Assert.NotEqual(first.SourceSnapshotIdentity, yawChanged.SourceSnapshotIdentity);
        Assert.NotEqual(first.ProbeForwardX, yawChanged.ProbeForwardX);
        Assert.NotEqual(first.ProbeForwardY, yawChanged.ProbeForwardY);
    }

    [Fact]
    public void Analyze_ChangedOriginYawOrVelocityHashRunsFreshSweeps()
    {
        const long generation = 28;
        var world = new CountingCollisionWorld(new BoxCollisionWorld());
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(world));
        estimator.Reset(generation);
        var baseline = AnalyzeUntilReady(
            estimator,
            TelemetryWithEnvironment(2_200, 100d, 200d, 15d),
            generation);
        var countAfterBaseline = world.SweepCount;

        var changedOrigin = estimator.Analyze(
            TelemetryWithEnvironment(2_200, 101d, 200d, 15d),
            generation);
        var countAfterOrigin = world.SweepCount;
        var changedYaw = estimator.Analyze(
            TelemetryWithEnvironment(2_200, 101d, 200d, 20d),
            generation);
        var countAfterYaw = world.SweepCount;
        var changedVelocity = estimator.Analyze(
            TelemetryWithEnvironment(
                2_200,
                101d,
                200d,
                20d,
                velocityX: 120d,
                velocityY: 10d),
            generation);

        Assert.True(changedOrigin.IsValid);
        Assert.True(changedYaw.IsValid);
        Assert.True(changedVelocity.IsValid);
        Assert.True(countAfterOrigin > countAfterBaseline);
        Assert.True(countAfterYaw > countAfterOrigin);
        Assert.True(world.SweepCount > countAfterYaw);
        Assert.NotEqual(baseline.SourceSnapshotIdentity, changedOrigin.SourceSnapshotIdentity);
        Assert.NotEqual(changedOrigin.SourceSnapshotIdentity, changedYaw.SourceSnapshotIdentity);
        Assert.NotEqual(changedYaw.SourceSnapshotIdentity, changedVelocity.SourceSnapshotIdentity);
    }

    [Fact]
    public void Analyze_WithoutTickStillProducesSnapshotIdentity()
    {
        const long generation = 29;
        using var estimator = new WindowsMapObstacleEstimator(
            new FixedIdentitySource(new RuntimeMapIdentity("de_test", Array.Empty<ulong>())),
            new FixedLoader(new BoxCollisionWorld()));
        estimator.Reset(generation);
        var telemetry = TelemetryWithEnvironment(
            commandTick: -1,
            oldOriginX: 10d,
            oldOriginY: 20d,
            viewYawDegrees: 30d,
            hasTickTelemetry: false);

        var observation = AnalyzeUntilReady(estimator, telemetry, generation);

        Assert.Null(observation.SourceCommandTick);
        Assert.NotNull(observation.SourceSnapshotIdentity);
    }

    private static MapObstacleObservation AnalyzeUntilReady(
        WindowsMapObstacleEstimator estimator,
        GameMovementTelemetry telemetry,
        long generation)
    {
        var observation = estimator.Analyze(telemetry, generation);
        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                observation = estimator.Analyze(telemetry, generation);
                return observation.IsValid || observation.DiagnosticCode != "map-geometry-loading";
            },
            TimeSpan.FromSeconds(2)));
        Assert.True(observation.IsValid, observation.DiagnosticCode);
        return observation;
    }

    private static GameMovementTelemetry TelemetryWithEnvironment(
        int commandTick,
        double oldOriginX,
        double oldOriginY,
        double viewYawDegrees,
        bool hasTickTelemetry = true,
        double velocityX = 0d,
        double velocityY = 0d,
        double velocityZ = 0d)
    {
        var environment = new GameMovementEnvironmentTelemetry(
            fallVelocity: 0d,
            groundNormalX: 0d,
            groundNormalY: 0d,
            groundNormalZ: 1d,
            surfaceFriction: 1d,
            stamina: 0d,
            oldOriginZ: 64d,
            commandTick: commandTick,
            lastLandedTick: hasTickTelemetry ? commandTick - 10 : -1,
            lastLandedFraction: 0d,
            lastJumpTick: hasTickTelemetry ? commandTick - 5 : -1,
            lastJumpFraction: 0d,
            maxJumpHeightLastJump: 58d,
            velocityMultiplierAtJumpStart: 1d,
            wasSurfing: false,
            hasTickTelemetry: hasTickTelemetry,
            hasOldOrigin: true,
            oldOriginX: oldOriginX,
            oldOriginY: oldOriginY);
        return new GameMovementTelemetry(
            velocityX,
            velocityY,
            velocityZ,
            viewYawDegrees: viewYawDegrees,
            isOnGround: true,
            environment: environment);
    }

    private sealed class FixedIdentitySource(RuntimeMapIdentity identity) : IRuntimeMapIdentitySource
    {
        public bool TryGetCurrent(out RuntimeMapIdentity current, out string diagnosticCode)
        {
            current = identity;
            diagnosticCode = "ok";
            return true;
        }
    }

    private sealed class FixedLoader(IMapCollisionWorld world) : ISource2MapCollisionLoader
    {
        public MapCollisionLoadResult Load(
            RuntimeMapIdentity identity,
            CancellationToken cancellationToken) =>
            new(world, "ok");
    }

    private sealed class CountingCollisionWorld(IMapCollisionWorld inner) : IMapCollisionWorld
    {
        private int _sweepCount;

        public string MapName => inner.MapName;

        internal int SweepCount => Volatile.Read(ref _sweepCount);

        public MapSweepResult SweepAabb(Vector3 from, Vector3 to, Vector3 halfExtents)
        {
            Interlocked.Increment(ref _sweepCount);
            return inner.SweepAabb(from, to, halfExtents);
        }
    }
}

internal readonly record struct ObstacleBox(Vector3 Minimum, Vector3 Maximum);

internal sealed class BoxCollisionWorld(params ObstacleBox[] obstacles) : IMapCollisionWorld
{
    private const float Epsilon = 1e-6f;

    public string MapName => "test_map";

    public MapSweepResult SweepAabb(Vector3 from, Vector3 to, Vector3 halfExtents)
    {
        var delta = to - from;
        var length = delta.Length();
        if (!IsFinite(from) || !IsFinite(to) || !IsFinite(halfExtents) || length <= Epsilon)
        {
            return MapSweepResult.Invalid;
        }

        var earliestFraction = float.PositiveInfinity;
        var earliestNormal = Vector3.Zero;
        foreach (var obstacle in obstacles)
        {
            if (TryIntersectExpanded(
                    from,
                    delta,
                    obstacle.Minimum - halfExtents,
                    obstacle.Maximum + halfExtents,
                    out var fraction,
                    out var normal) &&
                fraction < earliestFraction)
            {
                earliestFraction = fraction;
                earliestNormal = normal;
            }
        }

        return float.IsPositiveInfinity(earliestFraction)
            ? new MapSweepResult(true, false, length, Vector3.Zero)
            : new MapSweepResult(true, true, length * earliestFraction, earliestNormal);
    }

    private static bool TryIntersectExpanded(
        Vector3 origin,
        Vector3 delta,
        Vector3 minimum,
        Vector3 maximum,
        out float fraction,
        out Vector3 normal)
    {
        var enter = 0f;
        var exit = 1f;
        normal = Vector3.Zero;
        if (!ClipAxis(origin.X, delta.X, minimum.X, maximum.X, -Vector3.UnitX, Vector3.UnitX, ref enter, ref exit, ref normal) ||
            !ClipAxis(origin.Y, delta.Y, minimum.Y, maximum.Y, -Vector3.UnitY, Vector3.UnitY, ref enter, ref exit, ref normal) ||
            !ClipAxis(origin.Z, delta.Z, minimum.Z, maximum.Z, -Vector3.UnitZ, Vector3.UnitZ, ref enter, ref exit, ref normal) ||
            exit < 0f || enter > 1f)
        {
            fraction = 0f;
            return false;
        }

        fraction = Math.Clamp(enter, 0f, 1f);
        return true;
    }

    private static bool ClipAxis(
        float origin,
        float delta,
        float minimum,
        float maximum,
        Vector3 minimumNormal,
        Vector3 maximumNormal,
        ref float enter,
        ref float exit,
        ref Vector3 normal)
    {
        if (MathF.Abs(delta) <= Epsilon)
        {
            return origin >= minimum && origin <= maximum;
        }

        float near;
        float far;
        Vector3 nearNormal;
        if (delta > 0f)
        {
            near = (minimum - origin) / delta;
            far = (maximum - origin) / delta;
            nearNormal = minimumNormal;
        }
        else
        {
            near = (maximum - origin) / delta;
            far = (minimum - origin) / delta;
            nearNormal = maximumNormal;
        }

        if (near > enter)
        {
            enter = near;
            normal = nearNormal;
        }

        exit = Math.Min(exit, far);
        return enter <= exit;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
