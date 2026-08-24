using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Reads the foreground CS2 process with the minimum Windows read/query rights and
/// reports the landing transition plus optional movement telemetry. Base offsets are
/// derived from client.dll signatures. Schema-only enrichment is separately gated by
/// an exact file fingerprint and mapped code sentinels, then disabled on any mismatch.
/// </summary>
public sealed class WindowsGameMemoryLandingEstimator : IVisualLandingEstimator, IDisposable
{
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private readonly object _analysisGate = new();
    private readonly LandingFlagDetector _detector = new();

    private GameMemorySession? _session;
    private ResolvedProfileCache? _resolvedProfileCache;
    private UnsupportedImageCache? _unsupportedImageCache;
    private long _acceptedSessionGeneration;
    private long _generation;
    private int _disposed;

    public VisualLandingObservation Analyze() => AnalyzeCore(expectedSessionGeneration: null);

    public VisualLandingObservation Analyze(long sessionGeneration) => AnalyzeCore(sessionGeneration);

    private VisualLandingObservation AnalyzeCore(long? expectedSessionGeneration)
    {
        var timestamp = Stopwatch.GetTimestamp();
        var readStartTimestamp = 0L;
        var readEndTimestamp = 0L;
        if (!OperatingSystem.IsWindows())
        {
            return Unknown(timestamp, isSupported: false, "platform-unsupported");
        }

        if (IntPtr.Size != sizeof(long) || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            return Unknown(timestamp, isSupported: false, "architecture-unsupported");
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return Unknown(timestamp, isSupported: true, "disposed");
        }

        // The engine normally has at most one request in flight. Failing closed is
        // preferable to queueing another module scan or memory read if a caller races it.
        if (!Monitor.TryEnter(_analysisGate))
        {
            return Unknown(timestamp, isSupported: true, "analysis-busy");
        }

        try
        {
            var generation = Volatile.Read(ref _generation);
            if (expectedSessionGeneration is long expected &&
                (expected != Volatile.Read(ref _acceptedSessionGeneration) ||
                 generation != Volatile.Read(ref _generation)))
            {
                return Unknown(timestamp, isSupported: true, "stale-session-generation");
            }

            if (Volatile.Read(ref _disposed) != 0)
            {
                return Unknown(timestamp, isSupported: true, "disposed");
            }

            if (!TryGetForegroundProcessId(out var processId))
            {
                ClearSession();
                _detector.Invalidate();
                return Unknown(timestamp, isSupported: true, "cs2-not-foreground");
            }

            var session = Volatile.Read(ref _session);
            if (session is not null && session.ProcessId != processId)
            {
                RemoveSession(session);
                session = null;
                _detector.Invalidate();
            }

            if (session is null)
            {
                if (!TryAttach(processId, out var attached, out var diagnosticCode))
                {
                    _detector.Invalidate();
                    return Unknown(timestamp, isSupported: true, diagnosticCode);
                }

                if (generation != Volatile.Read(ref _generation) || Volatile.Read(ref _disposed) != 0)
                {
                    attached.Dispose();
                    return Unknown(timestamp, isSupported: true, "reset-during-analysis");
                }

                var existing = Interlocked.CompareExchange(ref _session, attached, null);
                if (existing is null)
                {
                    session = attached;
                }
                else
                {
                    attached.Dispose();
                    session = existing;
                }
            }

            if (generation != Volatile.Read(ref _generation))
            {
                // Reset may have run after the pre-publication generation check but
                // before this Analyze call stored its newly opened session. Do not
                // leave that late handle attached after option-off/focus loss/dispose.
                RemoveSession(session);
                _detector.Invalidate();
                return Unknown(timestamp, isSupported: true, "reset-during-analysis");
            }

            // This interval bounds the complete coherent movement snapshot: local-pawn
            // pointer, flags/velocity/yaw, optional environment state, and final pointer
            // revalidation. Callers can therefore reject a sample whose first RPM began
            // before a physical-steering handoff completed.
            readStartTimestamp = Stopwatch.GetTimestamp();
            var sampleStatus = session.TryReadOnGround(out var isOnGround, out var movementTelemetry);
            readEndTimestamp = Stopwatch.GetTimestamp();
            if (sampleStatus != GameMemorySampleStatus.Success)
            {
                // A null/swapped pawn is normal while loading, respawning, or switching
                // spectator targets. Keep the resolved profile and process handle; only
                // an actual RPM/handle failure requires a new attachment.
                if (sampleStatus == GameMemorySampleStatus.MemoryReadFailed)
                {
                    RemoveSession(session);
                }

                _detector.Invalidate();
                if (generation != Volatile.Read(ref _generation))
                {
                    return Unknown(
                        readEndTimestamp,
                        isSupported: true,
                        "reset-during-analysis",
                        readStartTimestamp,
                        readEndTimestamp);
                }

                var readDiagnosticCode = sampleStatus switch
                {
                    GameMemorySampleStatus.PawnUnavailable => "local-pawn-unavailable",
                    GameMemorySampleStatus.PawnChanged => "local-pawn-changed",
                    _ => "memory-read-failed",
                };
                return Unknown(
                    readEndTimestamp,
                    isSupported: true,
                    readDiagnosticCode,
                    readStartTimestamp,
                    readEndTimestamp);
            }

            if (generation != Volatile.Read(ref _generation))
            {
                _detector.Invalidate();
                return Unknown(
                    readEndTimestamp,
                    isSupported: true,
                    "reset-during-analysis",
                    readStartTimestamp,
                    readEndTimestamp);
            }

            // Timestamp ở thời điểm RPM hoàn tất mới phản ánh đúng độ tươi của
            // velocity/yaw. Dùng timestamp trước attach/read khiến một lần scan
            // hơi chậm bị filter coi là stale ngay khi kết quả vừa nhận được.
            var sampleTimestamp = readEndTimestamp;
            var observation = _detector.Observe(
                isOnGround,
                sampleTimestamp,
                movementTelemetry,
                readStartTimestamp,
                readEndTimestamp);
            if (generation == Volatile.Read(ref _generation))
            {
                return observation;
            }

            // Reset is deliberately nonblocking. If it raced the tiny detector step,
            // erase any state written by this now-stale analysis before returning.
            _detector.Invalidate();
            return Unknown(
                sampleTimestamp,
                isSupported: true,
                "reset-during-analysis",
                readStartTimestamp,
                readEndTimestamp);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ClearSession();
            _detector.Invalidate();
            if (readStartTimestamp > 0 && readEndTimestamp == 0)
            {
                readEndTimestamp = Stopwatch.GetTimestamp();
            }

            return readEndTimestamp > 0
                ? Unknown(
                    readEndTimestamp,
                    isSupported: true,
                    "memory-reader-exception",
                    readStartTimestamp,
                    readEndTimestamp)
                : Unknown(timestamp, isSupported: true, "memory-reader-exception");
        }
        finally
        {
            Monitor.Exit(_analysisGate);
        }
    }

    public void Reset()
    {
        Interlocked.Increment(ref _acceptedSessionGeneration);
        ResetCore();
    }

    public void Reset(long sessionGeneration)
    {
        Volatile.Write(ref _acceptedSessionGeneration, sessionGeneration);
        ResetCore();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Reset();
        Interlocked.Exchange(ref _resolvedProfileCache, null);
        Interlocked.Exchange(ref _unsupportedImageCache, null);
    }

    private void ResetCore()
    {
        try
        {
            Interlocked.Increment(ref _generation);
            ClearSession();
            _detector.Reset();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Reset is used on focus loss and shutdown and must never make either path fail.
        }
    }

    private static VisualLandingObservation Unknown(
        long timestamp,
        bool isSupported,
        string diagnosticCode,
        long readStartTimestamp = 0,
        long readEndTimestamp = 0) =>
        VisualLandingObservation.Unknown(
            timestamp,
            isSupported,
            isValid: false,
            diagnosticCode,
            movementTelemetry: null,
            readStartTimestamp,
            readEndTimestamp);

    private static bool TryGetForegroundProcessId(out int processId)
    {
        processId = 0;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var nativeProcessId) == 0 ||
            nativeProcessId == 0 || nativeProcessId > int.MaxValue)
        {
            return false;
        }

        processId = (int)nativeProcessId;
        return true;
    }

    private bool TryAttach(
        int processId,
        out GameMemorySession session,
        out string diagnosticCode)
    {
        session = null!;
        diagnosticCode = "process-unavailable";

        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited || !process.ProcessName.Equals("cs2", StringComparison.OrdinalIgnoreCase))
            {
                diagnosticCode = "cs2-not-foreground";
                return false;
            }

            ProcessModule? clientModule = null;
            foreach (ProcessModule module in process.Modules)
            {
                if (module.ModuleName.Equals("client.dll", StringComparison.OrdinalIgnoreCase))
                {
                    clientModule = module;
                    break;
                }
            }

            if (clientModule is null)
            {
                diagnosticCode = "client-module-unavailable";
                return false;
            }

            var moduleBaseValue = clientModule.BaseAddress.ToInt64();
            var moduleSize = clientModule.ModuleMemorySize;
            var modulePath = clientModule.FileName;
            if (moduleBaseValue <= 0 || moduleSize <= 0 || string.IsNullOrWhiteSpace(modulePath))
            {
                diagnosticCode = "client-module-invalid";
                return false;
            }

            if (!TryGetImageIdentity(modulePath, out var imageIdentity))
            {
                diagnosticCode = "client-image-unavailable";
                return false;
            }

            if (!TryGetOrResolveProfile(imageIdentity, out var profile, out diagnosticCode))
            {
                return false;
            }

            if (profile.ImageSize != (uint)moduleSize)
            {
                diagnosticCode = "client-image-mismatch";
                return false;
            }

            if (!TryGetForegroundProcessId(out var currentForegroundProcessId) ||
                currentForegroundProcessId != processId)
            {
                diagnosticCode = "cs2-not-foreground";
                return false;
            }

            var handle = OpenProcess(ProcessVmRead | ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                diagnosticCode = "process-open-failed";
                return false;
            }

            var mappedImage = new SafeHandleMemoryAccessor(handle);
            if (!MappedPeImageVerifier.Matches(mappedImage, (ulong)moduleBaseValue, profile))
            {
                handle.Dispose();
                diagnosticCode = "client-image-mismatch";
                return false;
            }

            // The schema-derived enrichment profile is intentionally stricter than
            // the signature-resolved base profile. If representative mapped code no
            // longer matches the exact on-disk build, keep landing/velocity/yaw but
            // fail closed for terrain, stamina and tick history.
            if (profile.ExtendedLayout is GameMemoryExtendedLayout extendedLayout &&
                !MappedPeImageVerifier.MatchesExtendedLayout(
                    mappedImage,
                    (ulong)moduleBaseValue,
                    extendedLayout))
            {
                profile = profile with { ExtendedLayout = null };
            }

            if (!TryGetForegroundProcessId(out currentForegroundProcessId) || currentForegroundProcessId != processId)
            {
                handle.Dispose();
                diagnosticCode = "cs2-not-foreground";
                return false;
            }

            session = new GameMemorySession(processId, (ulong)moduleBaseValue, profile, handle);
            diagnosticCode = "ok";
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or
                NotSupportedException)
        {
            diagnosticCode = "process-unavailable";
            return false;
        }
    }

    private bool TryGetOrResolveProfile(
        ClientImageIdentity imageIdentity,
        out GameMemoryProfile profile,
        out string diagnosticCode)
    {
        var resolvedCache = Volatile.Read(ref _resolvedProfileCache);
        if (resolvedCache is not null && resolvedCache.Identity.Matches(imageIdentity))
        {
            profile = resolvedCache.Profile;
            diagnosticCode = "ok";
            return true;
        }

        if (resolvedCache is not null)
        {
            Interlocked.CompareExchange(ref _resolvedProfileCache, null, resolvedCache);
        }

        var unsupportedCache = Volatile.Read(ref _unsupportedImageCache);
        if (unsupportedCache is not null && unsupportedCache.Identity.Matches(imageIdentity))
        {
            profile = default;
            diagnosticCode = unsupportedCache.DiagnosticCode;
            return false;
        }

        if (unsupportedCache is not null)
        {
            Interlocked.CompareExchange(ref _unsupportedImageCache, null, unsupportedCache);
        }

        byte[] image;
        try
        {
            image = File.ReadAllBytes(imageIdentity.CanonicalPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            profile = default;
            diagnosticCode = "client-image-unavailable";
            return false;
        }

        // Do not publish offsets if Steam replaced client.dll while it was being read.
        if (image.LongLength != imageIdentity.Length ||
            !TryGetImageIdentity(imageIdentity.CanonicalPath, out var identityAfterRead) ||
            !imageIdentity.Matches(identityAfterRead))
        {
            profile = default;
            diagnosticCode = "client-image-changed";
            return false;
        }

        if (!GameMemoryProfileResolver.TryResolve(image, out profile, out _))
        {
            diagnosticCode = "memory-profile-unsupported";
            Volatile.Write(
                ref _unsupportedImageCache,
                new UnsupportedImageCache(imageIdentity, diagnosticCode));
            return false;
        }

        Volatile.Write(ref _resolvedProfileCache, new ResolvedProfileCache(imageIdentity, profile));
        Interlocked.Exchange(ref _unsupportedImageCache, null);
        diagnosticCode = "ok";
        return true;
    }

    private static bool TryGetImageIdentity(string modulePath, out ClientImageIdentity identity)
    {
        identity = null!;
        try
        {
            var canonicalPath = Path.GetFullPath(modulePath);
            var file = new FileInfo(canonicalPath);
            file.Refresh();
            if (!file.Exists || file.Length <= 0)
            {
                return false;
            }

            identity = new ClientImageIdentity(canonicalPath, file.Length, file.LastWriteTimeUtc.Ticks);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or
                System.Security.SecurityException)
        {
            return false;
        }
    }

    private void RemoveSession(GameMemorySession session)
    {
        if (Interlocked.CompareExchange(ref _session, null, session) == session)
        {
            session.Dispose();
        }
    }

    private void ClearSession()
    {
        var session = Interlocked.Exchange(ref _session, null);
        session?.Dispose();
    }

    private sealed record ClientImageIdentity(string CanonicalPath, long Length, long LastWriteUtcTicks)
    {
        internal bool Matches(ClientImageIdentity other) =>
            Length == other.Length && LastWriteUtcTicks == other.LastWriteUtcTicks &&
            string.Equals(CanonicalPath, other.CanonicalPath, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ResolvedProfileCache(ClientImageIdentity Identity, GameMemoryProfile Profile);

    private sealed record UnsupportedImageCache(ClientImageIdentity Identity, string DiagnosticCode);

    private sealed class GameMemorySession : IDisposable
    {
        private readonly ulong _clientBase;
        private readonly GameMemoryProfile _profile;
        private readonly SafeHandleMemoryAccessor _memory;
        private SafeProcessHandle? _handle;

        internal GameMemorySession(
            int processId,
            ulong clientBase,
            GameMemoryProfile profile,
            SafeProcessHandle handle)
        {
            ProcessId = processId;
            _clientBase = clientBase;
            _profile = profile;
            _memory = new SafeHandleMemoryAccessor(handle);
            _handle = handle;
        }

        internal int ProcessId { get; }

        internal GameMemorySampleStatus TryReadOnGround(
            out bool isOnGround,
            out GameMovementTelemetry? movementTelemetry)
        {
            isOnGround = false;
            movementTelemetry = null;

            var handle = Volatile.Read(ref _handle);
            if (handle is null || handle.IsClosed || handle.IsInvalid)
            {
                return GameMemorySampleStatus.MemoryReadFailed;
            }

            return CoherentPawnStateReader.Read(
                _memory,
                _clientBase,
                _profile,
                out isOnGround,
                out movementTelemetry);
        }

        public void Dispose()
        {
            try
            {
                Interlocked.Exchange(ref _handle, null)?.Dispose();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // SafeHandle disposal is expected to be nonthrowing; retain that contract.
            }
        }

    }

    private sealed class SafeHandleMemoryAccessor(SafeProcessHandle handle) : IGameMemoryAccessor
    {
        public bool TryReadUInt64(ulong address, out ulong value)
        {
            value = 0;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                return ReadProcessMemoryUInt64(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           sizeof(ulong),
                           out var bytesRead) &&
                       bytesRead == sizeof(ulong);
            }
            catch (ObjectDisposedException)
            {
                value = 0;
                return false;
            }
        }

        public bool TryReadUInt32(ulong address, out uint value)
        {
            value = 0;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                return ReadProcessMemoryUInt32(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           sizeof(uint),
                           out var bytesRead) &&
                       bytesRead == sizeof(uint);
            }
            catch (ObjectDisposedException)
            {
                value = 0;
                return false;
            }
        }

        public bool TryReadFlagsAndVelocity(ulong address, out PawnFlagsVelocityBlock value)
        {
            value = default;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                return ReadProcessMemoryPawnFlagsVelocity(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           (nuint)Marshal.SizeOf<PawnFlagsVelocityBlock>(),
                           out var bytesRead) &&
                       bytesRead == (nuint)Marshal.SizeOf<PawnFlagsVelocityBlock>();
            }
            catch (ObjectDisposedException)
            {
                value = default;
                return false;
            }
        }

        public bool TryReadSingle(ulong address, out float value)
        {
            value = 0;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                return ReadProcessMemorySingle(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           sizeof(float),
                           out var bytesRead) &&
                       bytesRead == sizeof(float);
            }
            catch (ObjectDisposedException)
            {
                value = 0;
                return false;
            }
        }

        public bool TryReadPawnTimingState(ulong address, out PawnTimingStateBlock value)
        {
            value = default;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                var size = (nuint)Marshal.SizeOf<PawnTimingStateBlock>();
                return ReadProcessMemoryPawnTimingState(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           size,
                           out var bytesRead) &&
                       bytesRead == size;
            }
            catch (ObjectDisposedException)
            {
                value = default;
                return false;
            }
        }

        public bool TryReadMovementTerrainState(ulong address, out MovementTerrainStateBlock value)
        {
            value = default;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                var size = (nuint)Marshal.SizeOf<MovementTerrainStateBlock>();
                return ReadProcessMemoryMovementTerrainState(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           size,
                           out var bytesRead) &&
                       bytesRead == size;
            }
            catch (ObjectDisposedException)
            {
                value = default;
                return false;
            }
        }

        public bool TryReadMovementStaminaState(ulong address, out MovementStaminaStateBlock value)
        {
            value = default;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                var size = (nuint)Marshal.SizeOf<MovementStaminaStateBlock>();
                return ReadProcessMemoryMovementStaminaState(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           size,
                           out var bytesRead) &&
                       bytesRead == size;
            }
            catch (ObjectDisposedException)
            {
                value = default;
                return false;
            }
        }

        public bool TryReadMovementJumpHistoryState(ulong address, out MovementJumpHistoryStateBlock value)
        {
            value = default;
            if (address > long.MaxValue)
            {
                return false;
            }

            try
            {
                var size = (nuint)Marshal.SizeOf<MovementJumpHistoryStateBlock>();
                return ReadProcessMemoryMovementJumpHistoryState(
                           handle,
                           new IntPtr((long)address),
                           out value,
                           size,
                           out var bytesRead) &&
                       bytesRead == size;
            }
            catch (ObjectDisposedException)
            {
                value = default;
                return false;
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemoryUInt64(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out ulong buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemoryUInt32(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out uint buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemoryPawnFlagsVelocity(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out PawnFlagsVelocityBlock buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemorySingle(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out float buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemoryPawnTimingState(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out PawnTimingStateBlock buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemoryMovementTerrainState(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out MovementTerrainStateBlock buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemoryMovementStaminaState(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out MovementStaminaStateBlock buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemoryMovementJumpHistoryState(
        SafeProcessHandle process,
        IntPtr baseAddress,
        out MovementJumpHistoryStateBlock buffer,
        nuint size,
        out nuint bytesRead);
}

internal enum GameMemorySampleStatus
{
    Success,
    MemoryReadFailed,
    PawnUnavailable,
    PawnChanged,
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct PawnFlagsVelocityBlock
{
    internal uint Flags;

    internal float VelocityX;

    internal float VelocityY;

    internal float VelocityZ;
}

/// <summary>
/// Build-gated contiguous pawn block beginning at m_vOldOrigin. Keeping origin and
/// command tick in one RPM call avoids mixing two predicted command snapshots.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct PawnTimingStateBlock
{
    internal float OldOriginX;

    internal float OldOriginY;

    internal float OldOriginZ;

    internal float OldSimulationTime;

    internal int LastExecutedCommandNumber;

    internal int LastExecutedCommandTick;
}

/// <summary>
/// Small contiguous view beginning at CPlayer_MovementServices_Humanoid.m_flFallVelocity.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct MovementTerrainStateBlock
{
    internal float FallVelocity;
    internal float GroundNormalX;
    internal float GroundNormalY;
    internal float GroundNormalZ;
    internal float SurfaceFriction;
}

/// <summary>Small contiguous stamina/jump-gain view beginning at m_flStamina.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct MovementStaminaStateBlock
{
    internal float Stamina;
    internal float HeightAtJumpStart;
    internal float MaxJumpHeightThisJump;
    internal float MaxJumpHeightLastJump;
    internal float StaminaAtJumpStart;
    internal float VelocityMultiplierAtJumpStart;
}

/// <summary>
/// Bounded jump/landing history view. The only gap retained is the four bytes between
/// the last-landed velocity and m_nLastJumpTick, keeping the RPM under 48 bytes.
/// </summary>
[StructLayout(LayoutKind.Explicit, Pack = 1, Size = 0x2D)]
internal struct MovementJumpHistoryStateBlock
{
    [FieldOffset(0x00)] internal int LastLandedTick;
    [FieldOffset(0x04)] internal float LastLandedFraction;
    [FieldOffset(0x08)] internal float LastLandedVelocityX;
    [FieldOffset(0x0C)] internal float LastLandedVelocityY;
    [FieldOffset(0x10)] internal float LastLandedVelocityZ;
    [FieldOffset(0x18)] internal int LastJumpTick;
    [FieldOffset(0x1C)] internal float LastJumpFraction;
    [FieldOffset(0x20)] internal float LastJumpVelocityZ;
    [FieldOffset(0x24)] internal byte JumpApexPending;
    [FieldOffset(0x28)] internal float TicksSinceLastSurfingDetected;
    [FieldOffset(0x2C)] internal byte WasSurfing;
}

internal interface IGameMemoryAccessor
{
    bool TryReadUInt64(ulong address, out ulong value);

    bool TryReadUInt32(ulong address, out uint value);

    bool TryReadFlagsAndVelocity(ulong address, out PawnFlagsVelocityBlock value);

    bool TryReadSingle(ulong address, out float value);

    bool TryReadPawnTimingState(ulong address, out PawnTimingStateBlock value);

    bool TryReadMovementTerrainState(ulong address, out MovementTerrainStateBlock value);

    bool TryReadMovementStaminaState(ulong address, out MovementStaminaStateBlock value);

    bool TryReadMovementJumpHistoryState(ulong address, out MovementJumpHistoryStateBlock value);
}

/// <summary>
/// Reads pointer, one contiguous flags/velocity block, view yaw, then pointer again.
/// The sample is rejected if the pawn slot changed; optional movement failures still
/// preserve a coherent flags-only landing sample.
/// </summary>
internal static class CoherentPawnStateReader
{
    private const float MaximumAbsoluteVelocity = 20_000f;
    private const float MaximumAbsoluteViewYaw = 3_600f;
    private const float MaximumAbsoluteWorldCoordinate = 16_777_216f;
    private const float MaximumAbsoluteEnvironmentVelocity = 100_000f;
    private const float MaximumAbsoluteStamina = 100_000f;
    private const float MaximumSurfaceFriction = 64f;
    private const float MaximumNormalComponent = 4f;
    private const float MinimumNormalLengthSquared = 0.0625f;
    // Component ceiling is 4 on each axis; keep the vector-length guard
    // consistent with that broad corruption ceiling, then normalize for slope.
    private const float MaximumNormalLengthSquared = 48f;
    private const int MaximumPlausibleTick = 1_000_000_000;

    internal static GameMemorySampleStatus Read(
        IGameMemoryAccessor memory,
        ulong clientBase,
        GameMemoryProfile profile,
        out bool isOnGround)
    {
        return Read(memory, clientBase, profile, out isOnGround, out _);
    }

    internal static GameMemorySampleStatus Read(
        IGameMemoryAccessor memory,
        ulong clientBase,
        GameMemoryProfile profile,
        out bool isOnGround,
        out GameMovementTelemetry? movementTelemetry)
    {
        ArgumentNullException.ThrowIfNull(memory);
        isOnGround = false;
        movementTelemetry = null;

        if (!TryAddAddress(clientBase, profile.LocalPlayerPawnRva, out var pawnSlotAddress) ||
            !memory.TryReadUInt64(pawnSlotAddress, out var pawnBefore))
        {
            return GameMemorySampleStatus.MemoryReadFailed;
        }

        if (pawnBefore == 0)
        {
            return GameMemorySampleStatus.PawnUnavailable;
        }

        PawnTimingStateBlock timingAnchor = default;
        var hasTimingAnchor =
            profile.HasMovementProfile &&
            profile.ExtendedLayout is GameMemoryExtendedLayout snapshotLayout &&
            TryAddAddress(pawnBefore, snapshotLayout.PawnTimingStateOffset, out var timingAnchorAddress) &&
            memory.TryReadPawnTimingState(timingAnchorAddress, out timingAnchor);

        if (!TryAddAddress(pawnBefore, profile.FlagsOffset, out var flagsAddress))
        {
            return GameMemorySampleStatus.MemoryReadFailed;
        }

        uint flags;
        PawnFlagsVelocityBlock movementBlock = default;
        var hasMovementBlock = profile.HasMovementProfile &&
                               memory.TryReadFlagsAndVelocity(flagsAddress, out movementBlock);
        if (hasMovementBlock)
        {
            flags = movementBlock.Flags;
        }
        else if (!memory.TryReadUInt32(flagsAddress, out flags))
        {
            return GameMemorySampleStatus.MemoryReadFailed;
        }

        var hasViewYaw = false;
        var viewYaw = 0f;
        if (hasMovementBlock &&
            TryAddAddress(clientBase, profile.ViewAnglesRva!.Value, out var viewAnglesAddress) &&
            TryAddAddress(viewAnglesAddress, sizeof(float), out var viewYawAddress))
        {
            hasViewYaw = memory.TryReadSingle(viewYawAddress, out viewYaw);
        }

        GameMovementEnvironmentTelemetry? environmentTelemetry = null;
        if (hasMovementBlock &&
            profile.ExtendedLayout is GameMemoryExtendedLayout extendedLayout &&
            hasTimingAnchor &&
            TryReadEnvironmentTelemetry(
                memory,
                pawnBefore,
                extendedLayout,
                timingAnchor,
                out var extendedTelemetry))
        {
            environmentTelemetry = extendedTelemetry;
        }

        if (!memory.TryReadUInt64(pawnSlotAddress, out var pawnAfter))
        {
            return GameMemorySampleStatus.MemoryReadFailed;
        }

        if (pawnAfter == 0 || pawnAfter != pawnBefore)
        {
            return GameMemorySampleStatus.PawnChanged;
        }

        isOnGround = (flags & 1u) != 0;
        if (hasViewYaw && TryCreateMovementTelemetry(
                movementBlock,
                viewYaw,
                isOnGround,
                environmentTelemetry,
                out var telemetry))
        {
            movementTelemetry = telemetry;
        }

        return GameMemorySampleStatus.Success;
    }

    private static bool TryCreateMovementTelemetry(
        PawnFlagsVelocityBlock block,
        float viewYaw,
        bool isOnGround,
        GameMovementEnvironmentTelemetry? environment,
        out GameMovementTelemetry telemetry)
    {
        telemetry = default;
        if (!float.IsFinite(block.VelocityX) ||
            !float.IsFinite(block.VelocityY) ||
            !float.IsFinite(block.VelocityZ) ||
            !float.IsFinite(viewYaw) ||
            MathF.Abs(block.VelocityX) > MaximumAbsoluteVelocity ||
            MathF.Abs(block.VelocityY) > MaximumAbsoluteVelocity ||
            MathF.Abs(block.VelocityZ) > MaximumAbsoluteVelocity ||
            MathF.Abs(viewYaw) > MaximumAbsoluteViewYaw)
        {
            return false;
        }

        telemetry = new GameMovementTelemetry(
            block.VelocityX,
            block.VelocityY,
            block.VelocityZ,
            NormalizeYaw(viewYaw),
            isOnGround,
            environment);
        return true;
    }

    private static bool TryReadEnvironmentTelemetry(
        IGameMemoryAccessor memory,
        ulong pawn,
        GameMemoryExtendedLayout layout,
        in PawnTimingStateBlock pawnTimingBefore,
        out GameMovementEnvironmentTelemetry telemetry)
    {
        telemetry = default;
        if (!TryAddAddress(pawn, layout.PawnTimingStateOffset, out var pawnTimingAddress) ||
            !TryAddAddress(pawn, layout.MovementServicesPointerOffset, out var movementServicesSlot) ||
            !memory.TryReadUInt64(movementServicesSlot, out var movementServicesBefore) ||
            movementServicesBefore == 0)
        {
            return false;
        }

        MovementTerrainStateBlock terrain = default;
        MovementStaminaStateBlock stamina = default;
        MovementJumpHistoryStateBlock jumpHistory = default;
        var hasTerrain =
            TryAddAddress(movementServicesBefore, layout.TerrainStateOffset, out var terrainAddress) &&
            memory.TryReadMovementTerrainState(terrainAddress, out terrain);
        var hasStamina =
            TryAddAddress(movementServicesBefore, layout.StaminaStateOffset, out var staminaAddress) &&
            memory.TryReadMovementStaminaState(staminaAddress, out stamina);
        var hasJumpHistory =
            TryAddAddress(movementServicesBefore, layout.JumpHistoryStateOffset, out var jumpHistoryAddress) &&
            memory.TryReadMovementJumpHistoryState(jumpHistoryAddress, out jumpHistory);

        if (!memory.TryReadPawnTimingState(pawnTimingAddress, out var pawnTimingAfter) ||
            !memory.TryReadUInt64(movementServicesSlot, out var movementServicesAfter) ||
            movementServicesAfter == 0 ||
            movementServicesAfter != movementServicesBefore ||
            !IsSameSimulationSnapshot(pawnTimingBefore, pawnTimingAfter))
        {
            return false;
        }

        return TryCreateEnvironmentTelemetry(
            pawnTimingBefore,
            hasTerrain,
            terrain,
            hasStamina,
            stamina,
            hasJumpHistory,
            jumpHistory,
            out telemetry);
    }

    private static bool TryCreateEnvironmentTelemetry(
        PawnTimingStateBlock pawn,
        bool terrainRead,
        MovementTerrainStateBlock terrain,
        bool staminaRead,
        MovementStaminaStateBlock stamina,
        bool jumpHistoryRead,
        MovementJumpHistoryStateBlock jumpHistory,
        out GameMovementEnvironmentTelemetry telemetry)
    {
        telemetry = default;
        var hasOldOrigin =
            IsFiniteWithin(pawn.OldOriginX, MaximumAbsoluteWorldCoordinate) &&
            IsFiniteWithin(pawn.OldOriginY, MaximumAbsoluteWorldCoordinate) &&
            IsFiniteWithin(pawn.OldOriginZ, MaximumAbsoluteWorldCoordinate);
        var hasValidStamina =
            staminaRead &&
            IsFiniteWithin(stamina.Stamina, MaximumAbsoluteStamina);
        var normalLengthSquared =
            (terrain.GroundNormalX * terrain.GroundNormalX) +
            (terrain.GroundNormalY * terrain.GroundNormalY) +
            (terrain.GroundNormalZ * terrain.GroundNormalZ);
        var hasGroundSurface =
            terrainRead &&
            IsFiniteWithin(terrain.GroundNormalX, MaximumNormalComponent) &&
            IsFiniteWithin(terrain.GroundNormalY, MaximumNormalComponent) &&
            IsFiniteWithin(terrain.GroundNormalZ, MaximumNormalComponent) &&
            float.IsFinite(normalLengthSquared) &&
            normalLengthSquared is >= MinimumNormalLengthSquared and <= MaximumNormalLengthSquared &&
            float.IsFinite(terrain.SurfaceFriction) &&
            terrain.SurfaceFriction is >= 0f and <= MaximumSurfaceFriction;
        var hasTickTelemetry =
            jumpHistoryRead &&
            IsPlausibleTick(pawn.LastExecutedCommandTick) &&
            IsPlausibleTick(jumpHistory.LastLandedTick) &&
            IsPlausibleTick(jumpHistory.LastJumpTick) &&
            float.IsFinite(jumpHistory.LastLandedFraction) &&
            float.IsFinite(jumpHistory.LastJumpFraction) &&
            jumpHistory.LastLandedFraction is >= -0.25f and <= 1.25f &&
            jumpHistory.LastJumpFraction is >= -0.25f and <= 1.25f;

        if (!hasOldOrigin && !hasValidStamina && !hasGroundSurface && !hasTickTelemetry)
        {
            return false;
        }

        telemetry = new GameMovementEnvironmentTelemetry(
            fallVelocity: terrainRead && IsFiniteWithin(terrain.FallVelocity, MaximumAbsoluteEnvironmentVelocity)
                ? terrain.FallVelocity
                : 0d,
            groundNormalX: hasGroundSurface ? terrain.GroundNormalX : 0d,
            groundNormalY: hasGroundSurface ? terrain.GroundNormalY : 0d,
            groundNormalZ: hasGroundSurface ? terrain.GroundNormalZ : 0d,
            surfaceFriction: hasGroundSurface ? terrain.SurfaceFriction : 0d,
            stamina: hasValidStamina ? stamina.Stamina : 0d,
            oldOriginZ: hasOldOrigin ? pawn.OldOriginZ : 0d,
            commandTick: hasTickTelemetry ? pawn.LastExecutedCommandTick : -1,
            lastLandedTick: hasTickTelemetry ? jumpHistory.LastLandedTick : -1,
            lastLandedFraction: hasTickTelemetry ? jumpHistory.LastLandedFraction : 0d,
            lastJumpTick: hasTickTelemetry ? jumpHistory.LastJumpTick : -1,
            lastJumpFraction: hasTickTelemetry ? jumpHistory.LastJumpFraction : 0d,
            maxJumpHeightLastJump: staminaRead &&
                                     IsFiniteWithin(stamina.MaxJumpHeightLastJump, MaximumAbsoluteWorldCoordinate)
                ? stamina.MaxJumpHeightLastJump
                : 0d,
            velocityMultiplierAtJumpStart: staminaRead &&
                                           IsFiniteWithin(stamina.VelocityMultiplierAtJumpStart, 100f)
                ? stamina.VelocityMultiplierAtJumpStart
                : 0d,
            wasSurfing: jumpHistoryRead && jumpHistory.WasSurfing == 1,
            hasGroundSurface: hasGroundSurface,
            hasStamina: hasValidStamina,
            hasTickTelemetry: hasTickTelemetry,
            hasOldOrigin: hasOldOrigin,
            oldOriginX: hasOldOrigin ? pawn.OldOriginX : 0d,
            oldOriginY: hasOldOrigin ? pawn.OldOriginY : 0d);
        return true;
    }

    private static bool IsSameSimulationSnapshot(
        PawnTimingStateBlock before,
        PawnTimingStateBlock after) =>
        before.LastExecutedCommandNumber == after.LastExecutedCommandNumber &&
        before.LastExecutedCommandTick == after.LastExecutedCommandTick &&
        BitConverter.SingleToInt32Bits(before.OldSimulationTime) ==
        BitConverter.SingleToInt32Bits(after.OldSimulationTime) &&
        BitConverter.SingleToInt32Bits(before.OldOriginX) == BitConverter.SingleToInt32Bits(after.OldOriginX) &&
        BitConverter.SingleToInt32Bits(before.OldOriginY) == BitConverter.SingleToInt32Bits(after.OldOriginY) &&
        BitConverter.SingleToInt32Bits(before.OldOriginZ) == BitConverter.SingleToInt32Bits(after.OldOriginZ) &&
        IsFiniteWithin(before.OldSimulationTime, MaximumPlausibleTick) &&
        IsPlausibleTick(before.LastExecutedCommandNumber) &&
        IsPlausibleTick(before.LastExecutedCommandTick);

    private static bool IsFiniteWithin(float value, float maximumAbsoluteValue) =>
        float.IsFinite(value) && MathF.Abs(value) <= maximumAbsoluteValue;

    private static bool IsPlausibleTick(int value) => value is >= -1 and <= MaximumPlausibleTick;

    private static double NormalizeYaw(double yaw)
    {
        var normalized = Math.IEEERemainder(yaw, 360d);
        return normalized == -180d ? 180d : normalized;
    }

    private static bool TryAddAddress(ulong address, uint offset, out ulong result)
    {
        result = address + offset;
        return result >= address && result <= long.MaxValue;
    }
}

internal readonly record struct GameMemoryProfile(
    uint PredictionRva,
    uint LocalPlayerPawnRva,
    uint FlagsOffset,
    uint ImageSize,
    uint TimeDateStamp = 0,
    uint? VelocityOffset = null,
    uint? ViewAnglesRva = null,
    GameMemoryExtendedLayout? ExtendedLayout = null)
{
    internal bool HasMovementProfile =>
        VelocityOffset.HasValue &&
        ViewAnglesRva.HasValue &&
        VelocityOffset.Value == FlagsOffset + sizeof(uint);

    internal bool HasExtendedMovementProfile => HasMovementProfile && ExtendedLayout.HasValue;
}

/// <summary>
/// Optional schema layout whose use is gated by an exact on-disk SHA-256 plus mapped
/// code sentinels. Basic globals/flags/velocity remain signature-resolved; a game update
/// therefore disables only stamina/terrain/tick enrichment until re-verified.
/// </summary>
internal readonly record struct GameMemoryExtendedLayout(
    uint MovementServicesPointerOffset,
    uint PawnTimingStateOffset,
    uint TerrainStateOffset,
    uint StaminaStateOffset,
    uint JumpHistoryStateOffset,
    MappedCodeSentinel PredictionSentinel = default,
    MappedCodeSentinel LocalPawnSentinel = default);

internal readonly record struct MappedCodeSentinel(uint Rva, uint Value)
{
    internal bool IsConfigured => Rva != 0;
}

/// <summary>Confirms that the mapped module is the same PE build scanned on disk.</summary>
internal static class MappedPeImageVerifier
{
    private const uint DosSignature = 0x5A4D;
    private const uint PeSignature = 0x00004550;
    private const uint Amd64Machine = 0x8664;
    private const uint Pe32PlusMagic = 0x020B;
    private const uint MaximumPeHeaderOffset = 0x100000;

    internal static bool Matches(IGameMemoryAccessor memory, ulong moduleBase, GameMemoryProfile profile)
    {
        ArgumentNullException.ThrowIfNull(memory);
        if (!memory.TryReadUInt32(moduleBase, out var dosHeader) ||
            (dosHeader & 0xFFFF) != DosSignature ||
            !TryAddAddress(moduleBase, 0x3C, out var peOffsetAddress) ||
            !memory.TryReadUInt32(peOffsetAddress, out var peOffset) ||
            peOffset is < 0x40 or > MaximumPeHeaderOffset ||
            !TryAddAddress(moduleBase, peOffset, out var peHeader) ||
            !memory.TryReadUInt32(peHeader, out var signature) || signature != PeSignature ||
            !TryAddAddress(peHeader, 4, out var coffHeader) ||
            !memory.TryReadUInt32(coffHeader, out var machineAndSectionCount) ||
            (machineAndSectionCount & 0xFFFF) != Amd64Machine ||
            (machineAndSectionCount >> 16) == 0 ||
            !TryAddAddress(peHeader, 8, out var timestampAddress) ||
            !memory.TryReadUInt32(timestampAddress, out var timestamp) ||
            timestamp != profile.TimeDateStamp ||
            !TryAddAddress(peHeader, 24, out var optionalHeader) ||
            !memory.TryReadUInt32(optionalHeader, out var optionalMagic) ||
            (optionalMagic & 0xFFFF) != Pe32PlusMagic ||
            !TryAddAddress(peHeader, 80, out var imageSizeAddress) ||
            !memory.TryReadUInt32(imageSizeAddress, out var imageSize) ||
            imageSize != profile.ImageSize)
        {
            return false;
        }

        return true;
    }

    internal static bool MatchesExtendedLayout(
        IGameMemoryAccessor memory,
        ulong moduleBase,
        GameMemoryExtendedLayout layout)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return MatchesSentinel(memory, moduleBase, layout.PredictionSentinel) &&
               MatchesSentinel(memory, moduleBase, layout.LocalPawnSentinel);
    }

    private static bool MatchesSentinel(
        IGameMemoryAccessor memory,
        ulong moduleBase,
        MappedCodeSentinel sentinel)
    {
        if (!sentinel.IsConfigured ||
            !TryAddAddress(moduleBase, sentinel.Rva, out var address) ||
            !memory.TryReadUInt32(address, out var mappedValue))
        {
            return false;
        }

        return mappedValue == sentinel.Value;
    }

    private static bool TryAddAddress(ulong address, uint offset, out ulong result)
    {
        result = address + offset;
        return result >= address && result <= long.MaxValue;
    }
}

/// <summary>
/// Resolves cs2-dumper globals plus the flags/velocity fields solely from the executable
/// bytes of client.dll's .text section. Movement signatures are optional so an update
/// can disable closed-loop telemetry without breaking the landing reader.
/// </summary>
internal static class GameMemoryProfileResolver
{
    private const int MinimumFlagsOffset = 0x300;
    private const int MaximumFlagsOffset = 0x600;
    private const int MinimumStrongFrequency = 6;

    // Verified against the locally installed 2026-08-20 client.dll and the matching
    // generated cs2-dumper schema. This is enrichment only: unknown builds retain the
    // dynamically resolved on-ground + velocity + view-yaw path and omit these fields.
    private const uint ExtendedLayout20260820ImageSize = 0x027B9000;
    private const uint ExtendedLayout20260820TimeDateStamp = 0x6A862DDE;
    private const uint ExtendedLayout20260820FlagsOffset = 0x3F4;
    private static readonly byte[] ExtendedLayout20260820Sha256 =
        Convert.FromHexString("F5A6CA45E4A0E326010EE519C4611F0307C382BE616C1E32E9B752C72157C664");

    // cs2-dumper dwPrediction: RIP-relative LEA followed by the small return thunk.
    private static readonly int[] PredictionPattern =
    [
        0x48, 0x8D, 0x05, -1, -1, -1, -1, 0xC3,
        0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC,
        0x40, 0x53, 0x56, 0x41, 0x54,
    ];

    // cs2-dumper local pawn: unsigned member displacement relative to dwPrediction.
    private static readonly int[] LocalPawnPattern =
    [
        0x4C, 0x39, 0xB6, -1, -1, -1, -1, 0x74, -1, 0x44, 0x88, 0xBE,
    ];

    // cs2-dumper dwCSGOInput: the RIP-relative store that anchors the input object.
    private static readonly int[] CsgoInputPattern =
    [
        0x48, 0x89, 0x05, -1, -1, -1, -1, 0x0F, 0x57, 0xC0, 0x0F, 0x11, 0x05,
    ];

    // cs2-dumper callback: the unsigned member displacement added to dwCSGOInput
    // to obtain the global QAngle used as dwViewAngles.
    private static readonly int[] ViewAnglesMemberPattern =
    [
        0xF2, 0x42, 0x0F, 0x10, 0x84, 0x28, -1, -1, -1, -1,
    ];

    internal static bool TryResolve(byte[] image, out GameMemoryProfile profile, out string diagnosticCode)
    {
        ArgumentNullException.ThrowIfNull(image);
        profile = default;

        if (!PeTextImage.TryParse(image, out var peImage, out diagnosticCode))
        {
            return false;
        }

        var text = peImage.Text;
        var predictionMatches = FindMatches(text, PredictionPattern);
        if (predictionMatches.Count == 0)
        {
            diagnosticCode = "prediction-signature-missing";
            return false;
        }

        if (predictionMatches.Count != 1)
        {
            diagnosticCode = "prediction-signature-ambiguous";
            return false;
        }

        var predictionMatch = predictionMatches[0];
        var predictionDisplacement = BinaryPrimitives.ReadInt32LittleEndian(text.Slice(predictionMatch + 3, sizeof(int)));
        var predictionRvaValue = (long)peImage.TextRva + predictionMatch + 7L + predictionDisplacement;
        if (!IsReadableImageRva(predictionRvaValue, sizeof(ulong), peImage.ImageSize))
        {
            diagnosticCode = "prediction-target-invalid";
            return false;
        }

        var pawnMatches = FindMatches(text, LocalPawnPattern);
        if (pawnMatches.Count == 0)
        {
            diagnosticCode = "pawn-signature-missing";
            return false;
        }

        if (pawnMatches.Count != 1)
        {
            diagnosticCode = "pawn-signature-ambiguous";
            return false;
        }

        var pawnMemberOffset = BinaryPrimitives.ReadUInt32LittleEndian(text.Slice(pawnMatches[0] + 3, sizeof(uint)));
        var localPawnRvaValue = predictionRvaValue + pawnMemberOffset;
        if (!IsReadableImageRva(localPawnRvaValue, sizeof(ulong), peImage.ImageSize))
        {
            diagnosticCode = "pawn-target-invalid";
            return false;
        }

        if (!TryResolveFlagsOffset(text, out var flagsOffset, out diagnosticCode))
        {
            return false;
        }

        uint? velocityOffset = null;
        uint? viewAnglesRva = null;
        GameMemoryExtendedLayout? extendedLayout = null;
        if (TryResolveVelocityOffset(text, flagsOffset, out var resolvedVelocityOffset) &&
            TryResolveViewAnglesRva(peImage, out var resolvedViewAnglesRva))
        {
            velocityOffset = resolvedVelocityOffset;
            viewAnglesRva = resolvedViewAnglesRva;
            extendedLayout = TryResolveKnownExtendedLayout(
                image,
                peImage,
                flagsOffset,
                resolvedVelocityOffset,
                predictionMatch,
                pawnMatches[0]);
        }

        profile = new GameMemoryProfile(
            (uint)predictionRvaValue,
            (uint)localPawnRvaValue,
            flagsOffset,
            peImage.ImageSize,
            peImage.TimeDateStamp,
            velocityOffset,
            viewAnglesRva,
            extendedLayout);
        diagnosticCode = "ok";
        return true;
    }

    private static GameMemoryExtendedLayout? TryResolveKnownExtendedLayout(
        byte[] imageBytes,
        PeTextImage image,
        uint flagsOffset,
        uint velocityOffset,
        int predictionMatch,
        int pawnMatch)
    {
        if (image.ImageSize != ExtendedLayout20260820ImageSize ||
            image.TimeDateStamp != ExtendedLayout20260820TimeDateStamp ||
            flagsOffset != ExtendedLayout20260820FlagsOffset ||
            velocityOffset != flagsOffset + sizeof(uint) ||
            !HasExactExtendedLayoutFingerprint(imageBytes))
        {
            return null;
        }

        var predictionSentinel = new MappedCodeSentinel(
            checked(image.TextRva + (uint)predictionMatch),
            BinaryPrimitives.ReadUInt32LittleEndian(image.Text.Slice(predictionMatch, sizeof(uint))));
        var pawnSentinel = new MappedCodeSentinel(
            checked(image.TextRva + (uint)pawnMatch),
            BinaryPrimitives.ReadUInt32LittleEndian(image.Text.Slice(pawnMatch, sizeof(uint))));

        return new GameMemoryExtendedLayout(
            MovementServicesPointerOffset: 0x1248,
            PawnTimingStateOffset: 0x13B8,
            TerrainStateOffset: 0x25C,
            StaminaStateOffset: 0x694,
            JumpHistoryStateOffset: 0x6E8,
            predictionSentinel,
            pawnSentinel);
    }

    internal static bool HasExactExtendedLayoutFingerprint(ReadOnlySpan<byte> image)
    {
        Span<byte> actualHash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(image, actualHash);
        return CryptographicOperations.FixedTimeEquals(actualHash, ExtendedLayout20260820Sha256);
    }

    private static bool TryResolveVelocityOffset(
        ReadOnlySpan<byte> text,
        uint flagsOffset,
        out uint velocityOffset)
    {
        const int minimumFrequency = 2;
        var frequencies = new Dictionary<uint, int>();

        // Paired load used for Vector: MOVSD reads X/Y, then MOV reads Z at +8.
        // Requiring the same base register makes arbitrary immediates very unlikely
        // to be mistaken for a field displacement.
        for (var index = 0; index + 14 <= text.Length; index++)
        {
            if (text[index] != 0xF2 ||
                text[index + 1] != 0x0F ||
                text[index + 2] != 0x10 ||
                text[index + 8] != 0x8B)
            {
                continue;
            }

            var vectorModRm = text[index + 3];
            var zModRm = text[index + 9];
            if (vectorModRm is < 0x80 or > 0xBF ||
                zModRm is < 0x80 or > 0xBF ||
                (vectorModRm & 0x07) == 0x04 ||
                (zModRm & 0x07) == 0x04 ||
                (vectorModRm & 0x07) != (zModRm & 0x07))
            {
                continue;
            }

            var candidate = BinaryPrimitives.ReadInt32LittleEndian(text.Slice(index + 4, sizeof(int)));
            var zOffset = BinaryPrimitives.ReadInt32LittleEndian(text.Slice(index + 10, sizeof(int)));
            if (candidate is < MinimumFlagsOffset or > MaximumFlagsOffset ||
                (candidate & 3) != 0 ||
                zOffset != candidate + (2 * sizeof(float)))
            {
                continue;
            }

            var unsignedCandidate = (uint)candidate;
            frequencies.TryGetValue(unsignedCandidate, out var frequency);
            frequencies[unsignedCandidate] = frequency + 1;
        }

        if (frequencies.Count == 0)
        {
            velocityOffset = 0;
            return false;
        }

        var ordered = frequencies.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
        var winner = ordered[0];
        var runnerUpFrequency = ordered.Length > 1 ? ordered[1].Value : 0;
        if (winner.Value < minimumFrequency ||
            winner.Value == runnerUpFrequency ||
            winner.Key != flagsOffset + sizeof(uint))
        {
            velocityOffset = 0;
            return false;
        }

        velocityOffset = winner.Key;
        return true;
    }

    private static bool TryResolveViewAnglesRva(PeTextImage peImage, out uint viewAnglesRva)
    {
        var text = peImage.Text;
        var inputMatches = FindMatches(text, CsgoInputPattern);
        var memberMatches = FindMatches(text, ViewAnglesMemberPattern);
        if (inputMatches.Count != 1 || memberMatches.Count != 1)
        {
            viewAnglesRva = 0;
            return false;
        }

        var inputMatch = inputMatches[0];
        var inputDisplacement = BinaryPrimitives.ReadInt32LittleEndian(
            text.Slice(inputMatch + 3, sizeof(int)));
        var inputRva = (long)peImage.TextRva + inputMatch + 7L + inputDisplacement;
        if (!IsReadableImageRva(inputRva, sizeof(ulong), peImage.ImageSize))
        {
            viewAnglesRva = 0;
            return false;
        }

        var memberOffset = BinaryPrimitives.ReadUInt32LittleEndian(
            text.Slice(memberMatches[0] + 6, sizeof(uint)));
        var viewRva = inputRva + memberOffset;
        if ((memberOffset & 3) != 0 ||
            !IsReadableImageRva(viewRva, 3 * sizeof(float), peImage.ImageSize))
        {
            viewAnglesRva = 0;
            return false;
        }

        viewAnglesRva = (uint)viewRva;
        return true;
    }

    private static bool TryResolveFlagsOffset(
        ReadOnlySpan<byte> text,
        out uint flagsOffset,
        out string diagnosticCode)
    {
        var frequencies = new Dictionary<uint, int>();
        for (var index = 0; index < text.Length; index++)
        {
            if (!TryReadDirectByteTest(text, index, out var candidate))
            {
                continue;
            }

            frequencies.TryGetValue(candidate, out var frequency);
            frequencies[candidate] = frequency + 1;
        }

        if (frequencies.Count == 0)
        {
            flagsOffset = 0;
            diagnosticCode = "flags-offset-missing";
            return false;
        }

        var ordered = frequencies.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
        var winner = ordered[0];
        if (winner.Value < MinimumStrongFrequency)
        {
            flagsOffset = 0;
            diagnosticCode = "flags-offset-weak";
            return false;
        }

        var runnerUpFrequency = ordered.Length > 1 ? ordered[1].Value : 0;
        if (runnerUpFrequency > 0 && winner.Value < 2 * runnerUpFrequency)
        {
            flagsOffset = 0;
            diagnosticCode = "flags-offset-ambiguous";
            return false;
        }

        flagsOffset = winner.Key;
        diagnosticCode = "ok";
        return true;
    }

    private static bool TryReadDirectByteTest(ReadOnlySpan<byte> text, int index, out uint candidate)
    {
        candidate = 0;
        if (index + 7 > text.Length || text[index] != 0xF6)
        {
            return false;
        }

        var modRm = text[index + 1];
        if (modRm is < 0x80 or > 0x87)
        {
            return false;
        }

        var displacementIndex = index + 2;
        if ((modRm & 0x07) == 0x04)
        {
            // SIB is still a direct base+disp32 only when it has no index register.
            if (index + 8 > text.Length || (text[index + 2] & 0x38) != 0x20)
            {
                return false;
            }

            displacementIndex++;
        }

        var immediateIndex = displacementIndex + sizeof(int);
        if (immediateIndex >= text.Length || text[immediateIndex] != 0x01)
        {
            return false;
        }

        var displacement = BinaryPrimitives.ReadInt32LittleEndian(text.Slice(displacementIndex, sizeof(int)));
        if (displacement is < MinimumFlagsOffset or > MaximumFlagsOffset || (displacement & 3) != 0)
        {
            return false;
        }

        candidate = (uint)displacement;
        return true;
    }

    private static List<int> FindMatches(ReadOnlySpan<byte> bytes, int[] pattern)
    {
        var matches = new List<int>();
        if (pattern.Length == 0 || bytes.Length < pattern.Length)
        {
            return matches;
        }

        for (var start = 0; start <= bytes.Length - pattern.Length; start++)
        {
            var matched = true;
            for (var patternIndex = 0; patternIndex < pattern.Length; patternIndex++)
            {
                var expected = pattern[patternIndex];
                if (expected >= 0 && bytes[start + patternIndex] != expected)
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                matches.Add(start);
            }
        }

        return matches;
    }

    private static bool IsReadableImageRva(long rva, int byteCount, uint imageSize) =>
        rva >= 0 && rva <= (long)imageSize - byteCount;
}

/// <summary>Minimal, bounds-checked PE32+ view for an AMD64 .text section.</summary>
internal readonly struct PeTextImage
{
    private const ushort DosSignature = 0x5A4D;
    private const uint PeSignature = 0x00004550;
    private const ushort Amd64Machine = 0x8664;
    private const ushort Pe32PlusMagic = 0x020B;
    private const int CoffHeaderSize = 20;
    private const int SectionHeaderSize = 40;
    private const uint SectionContainsCode = 0x00000020;
    private const uint SectionExecute = 0x20000000;

    private readonly byte[] _image;
    private readonly int _textRawOffset;
    private readonly int _textLength;

    private PeTextImage(
        byte[] image,
        int textRawOffset,
        int textLength,
        uint textRva,
        uint imageSize,
        uint timeDateStamp)
    {
        _image = image;
        _textRawOffset = textRawOffset;
        _textLength = textLength;
        TextRva = textRva;
        ImageSize = imageSize;
        TimeDateStamp = timeDateStamp;
    }

    internal ReadOnlySpan<byte> Text => _image.AsSpan(_textRawOffset, _textLength);

    internal uint TextRva { get; }

    internal uint ImageSize { get; }

    internal uint TimeDateStamp { get; }

    internal static bool TryParse(byte[] image, out PeTextImage result, out string diagnosticCode)
    {
        result = default;
        diagnosticCode = "pe-image-invalid";
        if (image.Length < 0x40 || !TryReadUInt16(image, 0, out var dosSignature) || dosSignature != DosSignature ||
            !TryReadInt32(image, 0x3C, out var peOffset) || peOffset < 0x40)
        {
            return false;
        }

        var coffOffsetValue = (long)peOffset + sizeof(uint);
        if (coffOffsetValue < 0 || coffOffsetValue + CoffHeaderSize > image.Length)
        {
            return false;
        }

        var coffOffset = (int)coffOffsetValue;
        if (!TryReadUInt32(image, peOffset, out var peSignature) || peSignature != PeSignature ||
            !TryReadUInt16(image, coffOffset, out var machine) || machine != Amd64Machine ||
            !TryReadUInt16(image, coffOffset + 2, out var sectionCount) || sectionCount == 0 || sectionCount > 96 ||
            !TryReadUInt32(image, coffOffset + 4, out var timeDateStamp) ||
            !TryReadUInt16(image, coffOffset + 16, out var optionalHeaderSize))
        {
            return false;
        }

        var optionalHeaderOffset = coffOffset + CoffHeaderSize;
        if (optionalHeaderSize < 60 || (long)optionalHeaderOffset + optionalHeaderSize > image.Length ||
            !TryReadUInt16(image, optionalHeaderOffset, out var optionalMagic) || optionalMagic != Pe32PlusMagic ||
            !TryReadUInt32(image, optionalHeaderOffset + 56, out var imageSize) || imageSize == 0)
        {
            return false;
        }

        var sectionTableOffset = optionalHeaderOffset + optionalHeaderSize;
        if ((long)sectionTableOffset + ((long)sectionCount * SectionHeaderSize) > image.Length)
        {
            return false;
        }

        var foundText = false;
        for (var sectionIndex = 0; sectionIndex < sectionCount; sectionIndex++)
        {
            var sectionOffset = sectionTableOffset + (sectionIndex * SectionHeaderSize);
            if (!IsTextName(image.AsSpan(sectionOffset, 8)))
            {
                continue;
            }

            if (foundText ||
                !TryReadUInt32(image, sectionOffset + 8, out var virtualSize) || virtualSize == 0 ||
                !TryReadUInt32(image, sectionOffset + 12, out var virtualAddress) ||
                !TryReadUInt32(image, sectionOffset + 16, out var rawSize) || rawSize == 0 ||
                !TryReadUInt32(image, sectionOffset + 20, out var rawOffset) ||
                !TryReadUInt32(image, sectionOffset + 36, out var characteristics) ||
                (characteristics & (SectionContainsCode | SectionExecute)) != (SectionContainsCode | SectionExecute))
            {
                return false;
            }

            var virtualEnd = (ulong)virtualAddress + Math.Max(virtualSize, rawSize);
            var rawEnd = (ulong)rawOffset + rawSize;
            if (virtualEnd > imageSize || rawEnd > (ulong)image.Length || rawOffset > int.MaxValue)
            {
                return false;
            }

            var textLength = Math.Min(virtualSize, rawSize);
            if (textLength == 0 || textLength > int.MaxValue)
            {
                return false;
            }

            result = new PeTextImage(
                image,
                (int)rawOffset,
                (int)textLength,
                virtualAddress,
                imageSize,
                timeDateStamp);
            foundText = true;
        }

        if (!foundText)
        {
            diagnosticCode = "pe-text-missing";
            return false;
        }

        diagnosticCode = "ok";
        return true;
    }

    private static bool IsTextName(ReadOnlySpan<byte> name) =>
        name.Length == 8 && name[0] == (byte)'.' && name[1] == (byte)'t' && name[2] == (byte)'e' &&
        name[3] == (byte)'x' && name[4] == (byte)'t' && name[5] == 0 && name[6] == 0 && name[7] == 0;

    private static bool TryReadUInt16(byte[] bytes, int offset, out ushort value)
    {
        if (offset < 0 || offset > bytes.Length - sizeof(ushort))
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, sizeof(ushort)));
        return true;
    }

    private static bool TryReadUInt32(byte[] bytes, int offset, out uint value)
    {
        if (offset < 0 || offset > bytes.Length - sizeof(uint))
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, sizeof(uint)));
        return true;
    }

    private static bool TryReadInt32(byte[] bytes, int offset, out int value)
    {
        if (offset < 0 || offset > bytes.Length - sizeof(int))
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, sizeof(int)));
        return true;
    }
}

/// <summary>Pure airborne-to-ground edge detector used after a coherent memory sample.</summary>
internal sealed class LandingFlagDetector
{
    private const int RequiredAirborneSamples = 2;
    private readonly object _gate = new();

    private bool _hasSample;
    private bool _wasOnGround;
    private int _airborneSamples;

    internal VisualLandingObservation Observe(
        bool isOnGround,
        long timestamp,
        GameMovementTelemetry? movementTelemetry = null,
        long readStartTimestamp = 0,
        long readEndTimestamp = 0)
    {
        lock (_gate)
        {
            if (!_hasSample)
            {
                _hasSample = true;
                _wasOnGround = isOnGround;
                _airborneSamples = isOnGround ? 0 : 1;
                return VisualLandingObservation.Unknown(
                    timestamp,
                    isSupported: true,
                    isValid: true,
                    "warming-up",
                    movementTelemetry,
                    readStartTimestamp,
                    readEndTimestamp);
            }

            if (isOnGround)
            {
                var isLandingEdge = !_wasOnGround && _airborneSamples >= RequiredAirborneSamples;
                _wasOnGround = true;
                _airborneSamples = 0;

                if (isLandingEdge)
                {
                    return new VisualLandingObservation(
                        VisualLandingState.ContactLikely,
                        confidence: 1,
                        timestamp,
                        isSupported: true,
                        isValid: true,
                        "contact-transition",
                        movementTelemetry,
                        readStartTimestamp,
                        readEndTimestamp);
                }

                return VisualLandingObservation.Unknown(
                    timestamp,
                    isSupported: true,
                    isValid: true,
                    "grounded",
                    movementTelemetry,
                    readStartTimestamp,
                    readEndTimestamp);
            }

            _airborneSamples = _wasOnGround ? 1 : Math.Min(_airborneSamples + 1, RequiredAirborneSamples);
            _wasOnGround = false;
            return VisualLandingObservation.Unknown(
                timestamp,
                isSupported: true,
                isValid: true,
                _airborneSamples >= RequiredAirborneSamples ? "airborne-armed" : "airborne-sampling",
                movementTelemetry,
                readStartTimestamp,
                readEndTimestamp);
        }
    }

    internal void Invalidate() => Reset();

    internal void Reset()
    {
        lock (_gate)
        {
            _hasSample = false;
            _wasOnGround = false;
            _airborneSamples = 0;
        }
    }
}
