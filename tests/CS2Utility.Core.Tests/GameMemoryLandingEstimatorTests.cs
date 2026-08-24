using System.Buffers.Binary;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class GameMemoryLandingEstimatorTests
{
    private const int PeOffset = 0x80;
    private const int OptionalHeaderOffset = PeOffset + 24;
    private const int OptionalHeaderSize = 0xF0;
    private const int SectionHeaderOffset = OptionalHeaderOffset + OptionalHeaderSize;
    private const int TextRawOffset = 0x200;
    private const int TextRawSize = 0x1000;
    private const uint TextRva = 0x1000;
    private const uint ImageSize = 0x5000;
    private const uint PeTimeDateStamp = 0x12345678;
    private const int PredictionTextOffset = 0x20;
    private const int PawnTextOffset = 0x80;

    [Fact]
    public void Detector_FirstValidSampleWarmsUp()
    {
        var detector = new LandingFlagDetector();

        var observation = detector.Observe(isOnGround: true, timestamp: 101);

        AssertUnknown(observation, isValid: true, "warming-up");
        Assert.False(observation.HasReadWindow);
        Assert.Equal(0, observation.ReadStartTimestamp);
        Assert.Equal(0, observation.ReadEndTimestamp);
    }

    [Fact]
    public void Observation_ReadWindowRequiresCompleteOrderedStopwatchInterval()
    {
        Assert.Throws<ArgumentException>(() => VisualLandingObservation.Unknown(
            timestamp: 101,
            isSupported: true,
            isValid: true,
            readStartTimestamp: 100,
            readEndTimestamp: 0));
        Assert.Throws<ArgumentException>(() => VisualLandingObservation.Unknown(
            timestamp: 101,
            isSupported: true,
            isValid: true,
            readStartTimestamp: 102,
            readEndTimestamp: 101));
        Assert.Throws<ArgumentException>(() => VisualLandingObservation.Unknown(
            timestamp: 102,
            isSupported: true,
            isValid: true,
            readStartTimestamp: 100,
            readEndTimestamp: 101));
    }

    [Fact]
    public void Detector_TwoAirborneSamplesThenGround_ReportsContactOnce()
    {
        var detector = new LandingFlagDetector();

        AssertUnknown(detector.Observe(isOnGround: true, timestamp: 100), true, "warming-up");
        AssertUnknown(detector.Observe(isOnGround: false, timestamp: 101), true, "airborne-sampling");
        AssertUnknown(detector.Observe(isOnGround: false, timestamp: 102), true, "airborne-armed");

        var landing = detector.Observe(isOnGround: true, timestamp: 103);

        Assert.Equal(VisualLandingState.ContactLikely, landing.State);
        Assert.True(landing.IsContactLikely);
        Assert.True(landing.IsSupported);
        Assert.True(landing.IsValid);
        Assert.Equal(1, landing.Confidence);
        Assert.Equal(103, landing.Timestamp);
        Assert.Equal("contact-transition", landing.DiagnosticCode);

        AssertUnknown(detector.Observe(isOnGround: true, timestamp: 104), true, "grounded");
    }

    [Fact]
    public void Detector_ContactCarriesMovementTelemetryWithoutChangingLandingSemantics()
    {
        var detector = new LandingFlagDetector();
        var telemetry = new GameMovementTelemetry(320, -40, 15);

        AssertUnknown(detector.Observe(isOnGround: true, timestamp: 100), true, "warming-up");
        AssertUnknown(detector.Observe(isOnGround: false, timestamp: 101), true, "airborne-sampling");
        AssertUnknown(detector.Observe(isOnGround: false, timestamp: 102), true, "airborne-armed");

        var landing = detector.Observe(
            isOnGround: true,
            timestamp: 103,
            telemetry,
            readStartTimestamp: 102,
            readEndTimestamp: 103);

        Assert.True(landing.IsContactLikely);
        Assert.True(landing.HasMovementTelemetry);
        Assert.True(landing.HasReadWindow);
        Assert.Equal(102, landing.ReadStartTimestamp);
        Assert.Equal(103, landing.ReadEndTimestamp);
        Assert.Equal(landing.ReadEndTimestamp, landing.Timestamp);
        Assert.Equal(320, landing.VelocityX);
        Assert.Equal(-40, landing.VelocityY);
        Assert.Equal(15, landing.ViewYawDegrees);
        Assert.Equal(Math.Sqrt((320d * 320d) + (40d * 40d)), landing.HorizontalSpeed, precision: 10);
    }

    [Fact]
    public void Detector_OneAirborneSampleThenGround_DoesNotReportContact()
    {
        var detector = new LandingFlagDetector();

        AssertUnknown(detector.Observe(isOnGround: true, timestamp: 200), true, "warming-up");
        AssertUnknown(detector.Observe(isOnGround: false, timestamp: 201), true, "airborne-sampling");
        AssertUnknown(detector.Observe(isOnGround: true, timestamp: 202), true, "grounded");
    }

    [Fact]
    public void Detector_InvalidationAndReset_DiscardArmedTransition()
    {
        var detector = new LandingFlagDetector();

        Arm(detector, timestamp: 300);
        detector.Invalidate();
        AssertUnknown(detector.Observe(isOnGround: true, timestamp: 303), true, "warming-up");

        detector.Reset();
        Arm(detector, timestamp: 400);
        detector.Reset();
        AssertUnknown(detector.Observe(isOnGround: true, timestamp: 403), true, "warming-up");
    }

    [Fact]
    public void CoherentReader_StablePawn_ReadsFlagsBetweenTwoPointerReads()
    {
        var memory = new FakeMemoryAccessor(pointerValues: [0x20000000, 0x20000000], flags: 1);
        var profile = new GameMemoryProfile(0x3000, 0x3200, 0x3EC, ImageSize);

        var status = CoherentPawnStateReader.Read(memory, 0x10000000, profile, out var isOnGround);

        Assert.Equal(GameMemorySampleStatus.Success, status);
        Assert.True(isOnGround);
        Assert.Equal([0x10003200ul, 0x10003200ul], memory.PointerAddresses);
        Assert.Equal([0x200003ECul], memory.FlagsAddresses);
    }

    [Fact]
    public void CoherentReader_NullPawn_IsTransientUnavailableState()
    {
        var memory = new FakeMemoryAccessor(pointerValues: [0], flags: 1);
        var profile = new GameMemoryProfile(0x3000, 0x3200, 0x3EC, ImageSize);

        var status = CoherentPawnStateReader.Read(memory, 0x10000000, profile, out var isOnGround);

        Assert.Equal(GameMemorySampleStatus.PawnUnavailable, status);
        Assert.False(isOnGround);
        Assert.Empty(memory.FlagsAddresses);
    }

    [Fact]
    public void CoherentReader_PawnSwap_IsTransientAndRejectsSample()
    {
        var memory = new FakeMemoryAccessor(pointerValues: [0x20000000, 0x21000000], flags: 1);
        var profile = new GameMemoryProfile(0x3000, 0x3200, 0x3EC, ImageSize);

        var status = CoherentPawnStateReader.Read(memory, 0x10000000, profile, out var isOnGround);

        Assert.Equal(GameMemorySampleStatus.PawnChanged, status);
        Assert.False(isOnGround);
    }

    [Fact]
    public void CoherentReader_FailedFlagsRead_IsMemoryFailure()
    {
        var memory = new FakeMemoryAccessor(pointerValues: [0x20000000], flags: 1, flagsReadSucceeds: false);
        var profile = new GameMemoryProfile(0x3000, 0x3200, 0x3EC, ImageSize);

        var status = CoherentPawnStateReader.Read(memory, 0x10000000, profile, out _);

        Assert.Equal(GameMemorySampleStatus.MemoryReadFailed, status);
    }

    [Fact]
    public void CoherentReader_StablePawn_ReadsContiguousFlagsVelocityAndGlobalYaw()
    {
        const ulong clientBase = 0x10000000;
        const ulong pawn = 0x20000000;
        var memory = new FakeMemoryAccessor(
            pointerValues: [pawn, pawn],
            flags: 0,
            movementBlock: new PawnFlagsVelocityBlock
            {
                Flags = 1,
                VelocityX = 300,
                VelocityY = -400,
                VelocityZ = 125,
            },
            viewYaw: 725);
        var profile = new GameMemoryProfile(
            0x3000,
            0x3200,
            0x3EC,
            ImageSize,
            VelocityOffset: 0x3F0,
            ViewAnglesRva: 0x3600);

        var status = CoherentPawnStateReader.Read(
            memory,
            clientBase,
            profile,
            out var isOnGround,
            out var telemetry);

        Assert.Equal(GameMemorySampleStatus.Success, status);
        Assert.True(isOnGround);
        Assert.NotNull(telemetry);
        Assert.Equal(300, telemetry.Value.VelocityX);
        Assert.Equal(-400, telemetry.Value.VelocityY);
        Assert.Equal(5, telemetry.Value.ViewYawDegrees);
        Assert.Equal(500, telemetry.Value.HorizontalSpeed);
        Assert.Equal([pawn + 0x3ECul], memory.MovementAddresses);
        Assert.Empty(memory.FlagsAddresses);
        Assert.Equal([clientBase + 0x3600ul + sizeof(float)], memory.SingleAddresses);
        Assert.Equal([clientBase + 0x3200ul, clientBase + 0x3200ul], memory.PointerAddresses);
    }

    [Fact]
    public void CoherentReader_InvalidOptionalTelemetry_LeavesLandingSampleValid()
    {
        var memory = new FakeMemoryAccessor(
            pointerValues: [0x20000000, 0x20000000],
            flags: 0,
            movementBlock: new PawnFlagsVelocityBlock
            {
                Flags = 1,
                VelocityX = float.NaN,
                VelocityY = 20,
                VelocityZ = 0,
            },
            viewYaw: 10);
        var profile = new GameMemoryProfile(
            0x3000,
            0x3200,
            0x3EC,
            ImageSize,
            VelocityOffset: 0x3F0,
            ViewAnglesRva: 0x3600);

        var status = CoherentPawnStateReader.Read(
            memory,
            0x10000000,
            profile,
            out var isOnGround,
            out var telemetry);

        Assert.Equal(GameMemorySampleStatus.Success, status);
        Assert.True(isOnGround);
        Assert.Null(telemetry);
    }

    [Fact]
    public void CoherentReader_OptionalBlockFailure_FallsBackToFlagsOnly()
    {
        var memory = new FakeMemoryAccessor(
            pointerValues: [0x20000000, 0x20000000],
            flags: 1,
            movementBlock: new PawnFlagsVelocityBlock(),
            movementReadSucceeds: false);
        var profile = new GameMemoryProfile(
            0x3000,
            0x3200,
            0x3EC,
            ImageSize,
            VelocityOffset: 0x3F0,
            ViewAnglesRva: 0x3600);

        var status = CoherentPawnStateReader.Read(
            memory,
            0x10000000,
            profile,
            out var isOnGround,
            out var telemetry);

        Assert.Equal(GameMemorySampleStatus.Success, status);
        Assert.True(isOnGround);
        Assert.Null(telemetry);
        Assert.Single(memory.MovementAddresses);
        Assert.Single(memory.FlagsAddresses);
    }

    [Fact]
    public void CoherentReader_StableExtendedSnapshot_ProvidesIndependentCapabilities()
    {
        const ulong clientBase = 0x10000000;
        const ulong pawn = 0x20000000;
        const ulong movementServices = 0x30000000;
        var timing = ValidTiming(commandTick: 1234);
        var memory = new ExtendedMemoryAccessor(
            clientBase,
            pawn,
            movementServices,
            timingSamples: [timing, timing],
            terrain: new MovementTerrainStateBlock
            {
                FallVelocity = -275,
                GroundNormalX = 0,
                GroundNormalY = 3,
                GroundNormalZ = 3,
                SurfaceFriction = 1.25f,
            },
            stamina: new MovementStaminaStateBlock
            {
                Stamina = 42,
                MaxJumpHeightLastJump = 58,
                VelocityMultiplierAtJumpStart = 0.92f,
            },
            jumpHistory: new MovementJumpHistoryStateBlock
            {
                LastLandedTick = 1232,
                LastLandedFraction = 0.25f,
                LastJumpTick = 1233,
                LastJumpFraction = 0.75f,
                WasSurfing = 1,
            });

        var status = CoherentPawnStateReader.Read(
            memory,
            clientBase,
            ExtendedProfile(),
            out var isOnGround,
            out var telemetry);

        Assert.Equal(GameMemorySampleStatus.Success, status);
        Assert.False(isOnGround);
        Assert.NotNull(telemetry);
        Assert.True(telemetry.Value.HasEnvironmentTelemetry);
        var environment = telemetry.Value.Environment!.Value;
        Assert.True(environment.HasOldOrigin);
        Assert.Equal(128, environment.OldOriginX);
        Assert.Equal(-256, environment.OldOriginY);
        Assert.Equal(512, environment.OldOriginZ);
        Assert.True(environment.HasGroundSurface);
        Assert.Equal(45, environment.GroundSlopeDegrees, precision: 10);
        Assert.Equal(1.25, environment.SurfaceFriction, precision: 5);
        Assert.True(environment.HasStamina);
        Assert.Equal(42, environment.Stamina);
        Assert.True(environment.HasTickTelemetry);
        Assert.Equal(1234, environment.CommandTick);
        Assert.Equal(1232, environment.LastLandedTick);
        Assert.True(environment.WasSurfing);
        Assert.Equal(
            [movementServices + 0x300ul],
            memory.TerrainAddresses);
        Assert.Equal(
            [movementServices + 0x400ul],
            memory.StaminaAddresses);
        Assert.Equal(
            [movementServices + 0x500ul],
            memory.JumpHistoryAddresses);
    }

    [Fact]
    public void CoherentReader_TornExtendedTick_DropsOnlyEnvironmentTelemetry()
    {
        const ulong clientBase = 0x10000000;
        const ulong pawn = 0x20000000;
        var memory = new ExtendedMemoryAccessor(
            clientBase,
            pawn,
            movementServices: 0x30000000,
            timingSamples: [ValidTiming(commandTick: 100), ValidTiming(commandTick: 101)],
            terrain: new MovementTerrainStateBlock
            {
                GroundNormalZ = 1,
                SurfaceFriction = 1,
            },
            stamina: new MovementStaminaStateBlock { Stamina = 20 },
            jumpHistory: new MovementJumpHistoryStateBlock
            {
                LastLandedTick = 99,
                LastJumpTick = 100,
            });

        var status = CoherentPawnStateReader.Read(
            memory,
            clientBase,
            ExtendedProfile(),
            out var isOnGround,
            out var telemetry);

        Assert.Equal(GameMemorySampleStatus.Success, status);
        Assert.False(isOnGround);
        Assert.NotNull(telemetry);
        Assert.False(telemetry.Value.HasEnvironmentTelemetry);
        Assert.Equal(320, telemetry.Value.VelocityX);
        Assert.Equal(10, telemetry.Value.ViewYawDegrees);
    }

    [Fact]
    public void CoherentReader_PartialExtendedReads_PreserveAvailableTerrainCapability()
    {
        const ulong clientBase = 0x10000000;
        const ulong pawn = 0x20000000;
        var timing = ValidTiming(commandTick: 400);
        var memory = new ExtendedMemoryAccessor(
            clientBase,
            pawn,
            movementServices: 0x30000000,
            timingSamples: [timing, timing],
            terrain: new MovementTerrainStateBlock
            {
                FallVelocity = -100,
                GroundNormalX = 0,
                GroundNormalY = 0,
                GroundNormalZ = 2,
                SurfaceFriction = 0.8f,
            },
            stamina: null,
            jumpHistory: null);

        var status = CoherentPawnStateReader.Read(
            memory,
            clientBase,
            ExtendedProfile(),
            out _,
            out var telemetry);

        Assert.Equal(GameMemorySampleStatus.Success, status);
        Assert.NotNull(telemetry);
        var environment = telemetry.Value.Environment!.Value;
        Assert.True(environment.HasGroundSurface);
        Assert.Equal(0, environment.GroundSlopeDegrees, precision: 10);
        Assert.False(environment.HasStamina);
        Assert.False(environment.HasTickTelemetry);
        Assert.True(environment.HasOldOrigin);
    }

    [Fact]
    public void ExtendedReadBlocks_AreSmallAndNeverSpanSparseSchemaGaps()
    {
        Assert.Equal(20, System.Runtime.InteropServices.Marshal.SizeOf<MovementTerrainStateBlock>());
        Assert.Equal(24, System.Runtime.InteropServices.Marshal.SizeOf<MovementStaminaStateBlock>());
        Assert.Equal(45, System.Runtime.InteropServices.Marshal.SizeOf<MovementJumpHistoryStateBlock>());
    }

    [Fact]
    public void EnvironmentTelemetry_NormalizesGroundNormalBeforeComputingSlope()
    {
        var telemetry = new GameMovementEnvironmentTelemetry(
            fallVelocity: 0,
            groundNormalX: 0,
            groundNormalY: 3,
            groundNormalZ: 3,
            surfaceFriction: 1,
            stamina: 0,
            oldOriginZ: 0,
            commandTick: 0,
            lastLandedTick: 0,
            lastLandedFraction: 0,
            lastJumpTick: 0,
            lastJumpFraction: 0,
            maxJumpHeightLastJump: 0,
            velocityMultiplierAtJumpStart: 0,
            wasSurfing: false);

        Assert.Equal(45, telemetry.GroundSlopeDegrees, precision: 10);
    }

    [Fact]
    public void Resolver_ValidAmd64Pe_ResolvesRvasAndStrongFlagsWinner()
    {
        var image = CreateClientImage(dominantFlagsFrequency: 8, runnerUpFrequency: 3);

        var resolved = GameMemoryProfileResolver.TryResolve(image, out var profile, out var diagnosticCode);

        Assert.True(resolved);
        Assert.Equal("ok", diagnosticCode);
        Assert.Equal(0x3000u, profile.PredictionRva);
        Assert.Equal(0x3200u, profile.LocalPlayerPawnRva);
        Assert.Equal(0x3ECu, profile.FlagsOffset);
        Assert.Equal(ImageSize, profile.ImageSize);
        Assert.Equal(PeTimeDateStamp, profile.TimeDateStamp);
        Assert.False(profile.HasMovementProfile);
    }

    [Fact]
    public void Resolver_StrongOptionalSignatures_ResolveVelocityAndViewAngles()
    {
        var image = CreateClientImage(includeMovementSignatures: true);

        var resolved = GameMemoryProfileResolver.TryResolve(image, out var profile, out var diagnosticCode);

        Assert.True(resolved);
        Assert.Equal("ok", diagnosticCode);
        Assert.True(profile.HasMovementProfile);
        Assert.Equal(0x3F0u, profile.VelocityOffset);
        Assert.Equal(0x3688u, profile.ViewAnglesRva);
    }

    [Fact]
    public void Resolver_TimestampAndSizeAreInsufficientForKnownExtendedLayout()
    {
        var image = CreateClientImage(includeMovementSignatures: true);

        Assert.False(GameMemoryProfileResolver.HasExactExtendedLayoutFingerprint(image));
    }

    [Fact]
    public void MappedPeVerifier_ExtendedLayoutRequiresAllCodeSentinels()
    {
        const ulong moduleBase = 0x10000000;
        var layout = new GameMemoryExtendedLayout(
            0x100,
            0x200,
            0x300,
            0x400,
            0x500,
            new MappedCodeSentinel(0x1100, 0x11223344),
            new MappedCodeSentinel(0x1200, 0x55667788));
        var matchingMemory = new AddressMemoryAccessor(new Dictionary<ulong, uint>
        {
            [moduleBase + 0x1100] = 0x11223344,
            [moduleBase + 0x1200] = 0x55667788,
        });
        var mismatchingMemory = new AddressMemoryAccessor(new Dictionary<ulong, uint>
        {
            [moduleBase + 0x1100] = 0x11223344,
            [moduleBase + 0x1200] = 0x55667789,
        });

        Assert.True(MappedPeImageVerifier.MatchesExtendedLayout(matchingMemory, moduleBase, layout));
        Assert.False(MappedPeImageVerifier.MatchesExtendedLayout(mismatchingMemory, moduleBase, layout));
        Assert.False(MappedPeImageVerifier.MatchesExtendedLayout(
            matchingMemory,
            moduleBase,
            layout with { LocalPawnSentinel = default }));
    }

    [Fact]
    public void MappedPeVerifier_RequiresMatchingTimestampAndImageSize()
    {
        const ulong moduleBase = 0x10000000;
        var memory = new AddressMemoryAccessor(new Dictionary<ulong, uint>
        {
            [moduleBase] = 0x00005A4D,
            [moduleBase + 0x3C] = PeOffset,
            [moduleBase + PeOffset] = 0x00004550,
            [moduleBase + PeOffset + 4] = (1u << 16) | 0x8664,
            [moduleBase + PeOffset + 8] = PeTimeDateStamp,
            [moduleBase + PeOffset + 24] = 0x020B,
            [moduleBase + PeOffset + 80] = ImageSize,
        });
        var profile = new GameMemoryProfile(0x3000, 0x3200, 0x3EC, ImageSize, PeTimeDateStamp);

        Assert.True(MappedPeImageVerifier.Matches(memory, moduleBase, profile));
        Assert.False(MappedPeImageVerifier.Matches(
            memory,
            moduleBase,
            profile with { TimeDateStamp = PeTimeDateStamp + 1 }));
        Assert.False(MappedPeImageVerifier.Matches(
            memory,
            moduleBase,
            profile with { ImageSize = ImageSize + 0x1000 }));
    }

    [Fact]
    public void Resolver_MissingPredictionSignature_FailsClosed()
    {
        var image = CreateClientImage();
        image[TextRawOffset + PredictionTextOffset] = 0x90;

        AssertResolutionFailure(image, "prediction-signature-missing");
    }

    [Fact]
    public void Resolver_AmbiguousPredictionSignature_FailsClosed()
    {
        var image = CreateClientImage();
        WritePredictionSignature(image, textOffset: 0x300, targetRva: 0x3400);

        AssertResolutionFailure(image, "prediction-signature-ambiguous");
    }

    [Fact]
    public void Resolver_MissingPawnSignature_FailsClosed()
    {
        var image = CreateClientImage();
        image[TextRawOffset + PawnTextOffset] = 0x90;

        AssertResolutionFailure(image, "pawn-signature-missing");
    }

    [Fact]
    public void Resolver_AmbiguousPawnSignature_FailsClosed()
    {
        var image = CreateClientImage();
        WritePawnSignature(image, textOffset: 0x340, memberOffset: 0x240);

        AssertResolutionFailure(image, "pawn-signature-ambiguous");
    }

    [Fact]
    public void Resolver_FlagsCandidateBelowMinimumFrequency_FailsClosed()
    {
        var image = CreateClientImage(dominantFlagsFrequency: 5, runnerUpFrequency: 0);

        AssertResolutionFailure(image, "flags-offset-weak");
    }

    [Fact]
    public void Resolver_AmbiguousFlagsFrequencies_FailsClosed()
    {
        var image = CreateClientImage(dominantFlagsFrequency: 6, runnerUpFrequency: 4);

        AssertResolutionFailure(image, "flags-offset-ambiguous");
    }

    [Fact]
    public void Resolver_NoDirectFlagsTests_FailsClosed()
    {
        var image = CreateClientImage(dominantFlagsFrequency: 0, runnerUpFrequency: 0);

        AssertResolutionFailure(image, "flags-offset-missing");
    }

    [Fact]
    public void PeParser_TruncatedImage_DoesNotThrowAndFailsClosed()
    {
        var image = new byte[] { 0x4D, 0x5A };

        var parsed = PeTextImage.TryParse(image, out _, out var diagnosticCode);

        Assert.False(parsed);
        Assert.Equal("pe-image-invalid", diagnosticCode);
    }

    [Fact]
    public void PeParser_NonAmd64Image_FailsClosed()
    {
        var image = CreateClientImage();
        WriteUInt16(image, PeOffset + 4, 0x014C);

        Assert.False(PeTextImage.TryParse(image, out _, out _));
    }

    [Fact]
    public void PeParser_TextRawBoundsOutsideFile_FailsClosed()
    {
        var image = CreateClientImage();
        WriteUInt32(image, SectionHeaderOffset + 16, uint.MaxValue);

        Assert.False(PeTextImage.TryParse(image, out _, out _));
    }

    [Fact]
    public void Estimator_DisposeIsIdempotentAndAnalyzeAfterDisposeIsUnknown()
    {
        var estimator = new WindowsGameMemoryLandingEstimator();

        estimator.Reset();
        estimator.Dispose();
        estimator.Dispose();
        var observation = estimator.Analyze();

        AssertUnknown(observation, isValid: false, "disposed");
    }

    [Fact]
    public void Estimator_StaleSessionGenerationFailsBeforeAttaching()
    {
        using var estimator = new WindowsGameMemoryLandingEstimator();
        estimator.Reset(sessionGeneration: 10);

        var observation = estimator.Analyze(sessionGeneration: 9);

        AssertUnknown(observation, isValid: false, "stale-session-generation");
    }

    private static GameMemoryProfile ExtendedProfile() =>
        new(
            PredictionRva: 0x3000,
            LocalPlayerPawnRva: 0x3200,
            FlagsOffset: 0x3EC,
            ImageSize,
            VelocityOffset: 0x3F0,
            ViewAnglesRva: 0x3600,
            ExtendedLayout: new GameMemoryExtendedLayout(
                MovementServicesPointerOffset: 0x100,
                PawnTimingStateOffset: 0x200,
                TerrainStateOffset: 0x300,
                StaminaStateOffset: 0x400,
                JumpHistoryStateOffset: 0x500));

    private static PawnTimingStateBlock ValidTiming(int commandTick) =>
        new()
        {
            OldOriginX = 128,
            OldOriginY = -256,
            OldOriginZ = 512,
            OldSimulationTime = 20.25f,
            LastExecutedCommandNumber = commandTick + 10,
            LastExecutedCommandTick = commandTick,
        };

    private static void Arm(LandingFlagDetector detector, long timestamp)
    {
        AssertUnknown(detector.Observe(isOnGround: true, timestamp), true, "warming-up");
        AssertUnknown(detector.Observe(isOnGround: false, timestamp + 1), true, "airborne-sampling");
        AssertUnknown(detector.Observe(isOnGround: false, timestamp + 2), true, "airborne-armed");
    }

    private static void AssertUnknown(
        VisualLandingObservation observation,
        bool isValid,
        string diagnosticCode)
    {
        Assert.Equal(VisualLandingState.Unknown, observation.State);
        Assert.False(observation.IsContactLikely);
        Assert.Equal(0, observation.Confidence);
        Assert.True(observation.IsSupported);
        Assert.Equal(isValid, observation.IsValid);
        Assert.Equal(diagnosticCode, observation.DiagnosticCode);
    }

    private static void AssertResolutionFailure(byte[] image, string diagnosticCode)
    {
        var resolved = GameMemoryProfileResolver.TryResolve(image, out var profile, out var actualDiagnosticCode);

        Assert.False(resolved);
        Assert.Equal(default, profile);
        Assert.Equal(diagnosticCode, actualDiagnosticCode);
    }

    private static byte[] CreateClientImage(
        int dominantFlagsFrequency = 8,
        int runnerUpFrequency = 3,
        bool includeMovementSignatures = false)
    {
        var image = new byte[TextRawOffset + TextRawSize];
        Array.Fill(image, (byte)0x90, TextRawOffset, TextRawSize);

        WriteUInt16(image, 0, 0x5A4D);
        WriteInt32(image, 0x3C, PeOffset);
        WriteUInt32(image, PeOffset, 0x00004550);
        WriteUInt16(image, PeOffset + 4, 0x8664);
        WriteUInt16(image, PeOffset + 6, 1);
        WriteUInt32(image, PeOffset + 8, PeTimeDateStamp);
        WriteUInt16(image, PeOffset + 20, OptionalHeaderSize);
        WriteUInt16(image, OptionalHeaderOffset, 0x020B);
        WriteUInt32(image, OptionalHeaderOffset + 56, ImageSize);
        WriteUInt32(image, OptionalHeaderOffset + 60, TextRawOffset);

        ".text\0\0\0"u8.CopyTo(image.AsSpan(SectionHeaderOffset, 8));
        WriteUInt32(image, SectionHeaderOffset + 8, TextRawSize);
        WriteUInt32(image, SectionHeaderOffset + 12, TextRva);
        WriteUInt32(image, SectionHeaderOffset + 16, TextRawSize);
        WriteUInt32(image, SectionHeaderOffset + 20, TextRawOffset);
        WriteUInt32(image, SectionHeaderOffset + 36, 0x60000020);

        WritePredictionSignature(image, PredictionTextOffset, targetRva: 0x3000);
        WritePawnSignature(image, PawnTextOffset, memberOffset: 0x200);

        var flagsTextOffset = 0x100;
        WriteDirectFlagsTests(image, ref flagsTextOffset, offset: 0x3EC, dominantFlagsFrequency);
        WriteDirectFlagsTests(image, ref flagsTextOffset, offset: 0x400, runnerUpFrequency);

        if (includeMovementSignatures)
        {
            var velocityTextOffset = 0x200;
            WriteVelocityVectorLoads(image, ref velocityTextOffset, offset: 0x3F0, count: 4);
            WriteCsgoInputSignature(image, textOffset: 0x300, targetRva: 0x3000);
            WriteViewAnglesMemberSignature(image, textOffset: 0x320, memberOffset: 0x688);
        }

        return image;
    }

    private static void WritePredictionSignature(byte[] image, int textOffset, uint targetRva)
    {
        var destination = image.AsSpan(TextRawOffset + textOffset);
        byte[] signature =
        [
            0x48, 0x8D, 0x05, 0, 0, 0, 0, 0xC3,
            0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC,
            0x40, 0x53, 0x56, 0x41, 0x54,
        ];
        signature.CopyTo(destination);

        var instructionEndRva = checked((int)TextRva + textOffset + 7);
        var displacement = checked((int)targetRva - instructionEndRva);
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(3, sizeof(int)), displacement);
    }

    private static void WritePawnSignature(byte[] image, int textOffset, uint memberOffset)
    {
        var destination = image.AsSpan(TextRawOffset + textOffset);
        byte[] signature = [0x4C, 0x39, 0xB6, 0, 0, 0, 0, 0x74, 0x18, 0x44, 0x88, 0xBE];
        signature.CopyTo(destination);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(3, sizeof(uint)), memberOffset);
    }

    private static void WriteDirectFlagsTests(byte[] image, ref int textOffset, int offset, int count)
    {
        for (var index = 0; index < count; index++)
        {
            var destination = image.AsSpan(TextRawOffset + textOffset);
            destination[0] = 0xF6;
            destination[1] = (byte)(0x80 + (index % 4));
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(2, sizeof(int)), offset);
            destination[6] = 0x01;
            textOffset += 10;
        }
    }

    private static void WriteVelocityVectorLoads(byte[] image, ref int textOffset, int offset, int count)
    {
        for (var index = 0; index < count; index++)
        {
            var destination = image.AsSpan(TextRawOffset + textOffset);
            destination[0] = 0xF2;
            destination[1] = 0x0F;
            destination[2] = 0x10;
            destination[3] = (byte)(0x80 + (index % 4));
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(4, sizeof(int)), offset);
            destination[8] = 0x8B;
            destination[9] = (byte)(0x80 + (index % 4));
            BinaryPrimitives.WriteInt32LittleEndian(
                destination.Slice(10, sizeof(int)),
                offset + (2 * sizeof(float)));
            textOffset += 18;
        }
    }

    private static void WriteCsgoInputSignature(byte[] image, int textOffset, uint targetRva)
    {
        var destination = image.AsSpan(TextRawOffset + textOffset);
        byte[] signature = [0x48, 0x89, 0x05, 0, 0, 0, 0, 0x0F, 0x57, 0xC0, 0x0F, 0x11, 0x05];
        signature.CopyTo(destination);

        var instructionEndRva = checked((int)TextRva + textOffset + 7);
        var displacement = checked((int)targetRva - instructionEndRva);
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(3, sizeof(int)), displacement);
    }

    private static void WriteViewAnglesMemberSignature(byte[] image, int textOffset, uint memberOffset)
    {
        var destination = image.AsSpan(TextRawOffset + textOffset);
        byte[] signature = [0xF2, 0x42, 0x0F, 0x10, 0x84, 0x28, 0, 0, 0, 0];
        signature.CopyTo(destination);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(6, sizeof(uint)), memberOffset);
    }

    private static void WriteUInt16(byte[] bytes, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset, sizeof(ushort)), value);

    private static void WriteUInt32(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset, sizeof(uint)), value);

    private static void WriteInt32(byte[] bytes, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, sizeof(int)), value);

    private sealed class FakeMemoryAccessor(
        IEnumerable<ulong> pointerValues,
        uint flags,
        bool flagsReadSucceeds = true,
        PawnFlagsVelocityBlock? movementBlock = null,
        bool movementReadSucceeds = true,
        float viewYaw = 0,
        bool viewYawReadSucceeds = true) : IGameMemoryAccessor
    {
        private readonly Queue<ulong> _pointerValues = new(pointerValues);

        internal List<ulong> PointerAddresses { get; } = [];

        internal List<ulong> FlagsAddresses { get; } = [];

        internal List<ulong> MovementAddresses { get; } = [];

        internal List<ulong> SingleAddresses { get; } = [];

        public bool TryReadUInt64(ulong address, out ulong value)
        {
            PointerAddresses.Add(address);
            if (_pointerValues.Count == 0)
            {
                value = 0;
                return false;
            }

            value = _pointerValues.Dequeue();
            return true;
        }

        public bool TryReadUInt32(ulong address, out uint value)
        {
            FlagsAddresses.Add(address);
            value = flags;
            return flagsReadSucceeds;
        }

        public bool TryReadFlagsAndVelocity(ulong address, out PawnFlagsVelocityBlock value)
        {
            MovementAddresses.Add(address);
            value = movementBlock ?? default;
            return movementReadSucceeds && movementBlock.HasValue;
        }

        public bool TryReadSingle(ulong address, out float value)
        {
            SingleAddresses.Add(address);
            value = viewYaw;
            return viewYawReadSucceeds;
        }

        public bool TryReadPawnTimingState(ulong address, out PawnTimingStateBlock value)
        {
            value = default;
            return false;
        }

        public bool TryReadMovementTerrainState(ulong address, out MovementTerrainStateBlock value)
        {
            value = default;
            return false;
        }

        public bool TryReadMovementStaminaState(ulong address, out MovementStaminaStateBlock value)
        {
            value = default;
            return false;
        }

        public bool TryReadMovementJumpHistoryState(ulong address, out MovementJumpHistoryStateBlock value)
        {
            value = default;
            return false;
        }
    }

    private sealed class AddressMemoryAccessor(IReadOnlyDictionary<ulong, uint> values) : IGameMemoryAccessor
    {
        public bool TryReadUInt64(ulong address, out ulong value)
        {
            value = 0;
            return false;
        }

        public bool TryReadUInt32(ulong address, out uint value) => values.TryGetValue(address, out value);

        public bool TryReadFlagsAndVelocity(ulong address, out PawnFlagsVelocityBlock value)
        {
            value = default;
            return false;
        }

        public bool TryReadSingle(ulong address, out float value)
        {
            value = 0;
            return false;
        }

        public bool TryReadPawnTimingState(ulong address, out PawnTimingStateBlock value)
        {
            value = default;
            return false;
        }

        public bool TryReadMovementTerrainState(ulong address, out MovementTerrainStateBlock value)
        {
            value = default;
            return false;
        }

        public bool TryReadMovementStaminaState(ulong address, out MovementStaminaStateBlock value)
        {
            value = default;
            return false;
        }

        public bool TryReadMovementJumpHistoryState(ulong address, out MovementJumpHistoryStateBlock value)
        {
            value = default;
            return false;
        }
    }

    private sealed class ExtendedMemoryAccessor : IGameMemoryAccessor
    {
        private readonly ulong _clientBase;
        private readonly ulong _pawn;
        private readonly ulong _movementServices;
        private readonly Queue<PawnTimingStateBlock> _timingSamples;
        private readonly MovementTerrainStateBlock? _terrain;
        private readonly MovementStaminaStateBlock? _stamina;
        private readonly MovementJumpHistoryStateBlock? _jumpHistory;

        internal ExtendedMemoryAccessor(
            ulong clientBase,
            ulong pawn,
            ulong movementServices,
            IEnumerable<PawnTimingStateBlock> timingSamples,
            MovementTerrainStateBlock? terrain,
            MovementStaminaStateBlock? stamina,
            MovementJumpHistoryStateBlock? jumpHistory)
        {
            _clientBase = clientBase;
            _pawn = pawn;
            _movementServices = movementServices;
            _timingSamples = new Queue<PawnTimingStateBlock>(timingSamples);
            _terrain = terrain;
            _stamina = stamina;
            _jumpHistory = jumpHistory;
        }

        internal List<ulong> TerrainAddresses { get; } = [];

        internal List<ulong> StaminaAddresses { get; } = [];

        internal List<ulong> JumpHistoryAddresses { get; } = [];

        public bool TryReadUInt64(ulong address, out ulong value)
        {
            if (address == _clientBase + 0x3200)
            {
                value = _pawn;
                return true;
            }

            if (address == _pawn + 0x100)
            {
                value = _movementServices;
                return true;
            }

            value = 0;
            return false;
        }

        public bool TryReadUInt32(ulong address, out uint value)
        {
            value = 0;
            return false;
        }

        public bool TryReadFlagsAndVelocity(ulong address, out PawnFlagsVelocityBlock value)
        {
            value = new PawnFlagsVelocityBlock
            {
                Flags = 0,
                VelocityX = 320,
                VelocityY = 15,
                VelocityZ = -80,
            };
            return address == _pawn + 0x3EC;
        }

        public bool TryReadSingle(ulong address, out float value)
        {
            value = 10;
            return address == _clientBase + 0x3600 + sizeof(float);
        }

        public bool TryReadPawnTimingState(ulong address, out PawnTimingStateBlock value)
        {
            if (address != _pawn + 0x200 || _timingSamples.Count == 0)
            {
                value = default;
                return false;
            }

            value = _timingSamples.Dequeue();
            return true;
        }

        public bool TryReadMovementTerrainState(ulong address, out MovementTerrainStateBlock value)
        {
            TerrainAddresses.Add(address);
            value = _terrain ?? default;
            return _terrain.HasValue;
        }

        public bool TryReadMovementStaminaState(ulong address, out MovementStaminaStateBlock value)
        {
            StaminaAddresses.Add(address);
            value = _stamina ?? default;
            return _stamina.HasValue;
        }

        public bool TryReadMovementJumpHistoryState(ulong address, out MovementJumpHistoryStateBlock value)
        {
            JumpHistoryAddresses.Add(address);
            value = _jumpHistory ?? default;
            return _jumpHistory.HasValue;
        }
    }
}
