using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Persistence.Contracts;

namespace Gsr.Persistence.Json;

/// <summary>
/// Fault-injection points in the atomic snapshot write protocol.
/// </summary>
public enum SnapshotIoStage : byte
{
    WriteTemporaryFile = 0,
    FlushTemporaryFile = 1,
    VerifyTemporaryFile = 2,
    ReplaceLatestPointer = 3,
}

/// <summary>
/// Strongly typed request supplied to an <see cref="ISnapshotIoFaultInjector"/>.
/// </summary>
public sealed record SnapshotIoFaultRequest(
    SnapshotIoStage Stage,
    WorldId WorldId,
    long SnapshotGeneration,
    string Path);

/// <summary>
/// Optional deterministic IO fault-injection port for snapshot store tests. Implementations return a
/// <see cref="GsrError"/> to fail the matching stage, or null to allow it to proceed.
/// </summary>
public interface ISnapshotIoFaultInjector
{
    GsrError? GetFault(SnapshotIoFaultRequest request);
}

/// <summary>
/// File-system snapshot store implementing an atomic temporary-write, flush, verify, and pointer-replace
/// protocol. Each world owns an isolated directory named from its 128-bit identity; versioned snapshot files
/// are never overwritten, the latest pointer is replaced atomically after verification, and the previous
/// committed snapshot file is retained. Reads lock against in-process writers, verify envelope parsing,
/// world identity, chunk checksums, lengths, schema versions, and the aggregate checksum, and never return
/// a partially loaded manifest or modify a corrupt file.
/// </summary>
public sealed class AtomicSnapshotStore : ISnapshotStore
{
    private const string PointerFileName = "latest.pointer";
    private const string SnapshotFilePrefix = "snapshot.";
    private const string SnapshotFileExtension = ".json";
    private const int OrdinalDigits = 10;
    private const int TempFileBufferSize = 4096;
    private const int PointerFileBufferSize = 64;

    private static readonly ConcurrentDictionary<string, object> WorldLocks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly string _rootDirectory;
    private readonly ISnapshotIoFaultInjector? _faultInjector;

    public AtomicSnapshotStore(string rootDirectory)
        : this(rootDirectory, faultInjector: null)
    {
    }

    public AtomicSnapshotStore(string rootDirectory, ISnapshotIoFaultInjector? faultInjector)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("Snapshot root directory is empty.", nameof(rootDirectory));
        }

        _rootDirectory = Path.GetFullPath(rootDirectory);
        _faultInjector = faultInjector;
    }

    public Result<Unit> WriteAtomically(SnapshotManifest manifest)
    {
        Result<Unit> validation = SnapshotManifestValidator.ValidateManifest(manifest);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        byte[] bytes;
        try
        {
            bytes = SnapshotEnvelopeSerializer.SerializeManifest(manifest);
        }
        catch (Exception ex) when (
            ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Snapshot manifest serialization failed.",
                ex.GetType().Name + ": " + ex.Message));
        }

        string worldDirectory = GetWorldDirectoryPath(manifest.Header.WorldId);
        object syncRoot = GetWorldLock(worldDirectory);
        lock (syncRoot)
        {
            return WriteLocked(manifest, bytes, worldDirectory);
        }
    }

    public Result<SnapshotManifest> ReadLatest(WorldId worldId)
    {
        if (worldId.IsEmpty)
        {
            return Result<SnapshotManifest>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Snapshot world identifier is empty."));
        }

        string worldDirectory = GetWorldDirectoryPath(worldId);
        object syncRoot = GetWorldLock(worldDirectory);
        lock (syncRoot)
        {
            return ReadLatestLocked(worldId, worldDirectory);
        }
    }

    private Result<Unit> WriteLocked(SnapshotManifest manifest, byte[] bytes, string worldDirectory)
    {
        try
        {
            Directory.CreateDirectory(worldDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Failed to create the snapshot world directory.",
                ex.GetType().Name + ": " + ex.Message));
        }

        Result<int> ordinalResult = GetNextOrdinal(worldDirectory);
        if (!ordinalResult.IsSuccess)
        {
            return Result<Unit>.Failure(ordinalResult.Error);
        }

        string finalFileName = FormatSnapshotFileName(ordinalResult.Value);
        string finalPath = Path.Combine(worldDirectory, finalFileName);
        string pointerPath = Path.Combine(worldDirectory, PointerFileName);
        string tempPath = Path.Combine(worldDirectory, finalFileName + ".tmp-" + Guid.NewGuid().ToString("N"));
        string pointerTempPath = Path.Combine(worldDirectory, PointerFileName + ".tmp-" + Guid.NewGuid().ToString("N"));
        List<string> cleanupFailures = new();

        Result<Unit>? writeFault = CheckFault(
            SnapshotIoStage.WriteTemporaryFile,
            manifest,
            tempPath);
        if (writeFault.HasValue)
        {
            return Result<Unit>.Failure(writeFault.Value.Error);
        }

        Result<Unit>? flushFault = null;
        try
        {
            using FileStream stream = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                TempFileBufferSize,
                FileOptions.None);
            stream.Write(bytes, 0, bytes.Length);
            flushFault = CheckFault(SnapshotIoStage.FlushTemporaryFile, manifest, tempPath);
            if (!flushFault.HasValue)
            {
                stream.Flush(flushToDisk: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            TryDeleteFile(tempPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(
                new GsrError(
                    ErrorCode.IoFailure,
                    "Failed to write the snapshot temporary file.",
                    ex.GetType().Name + ": " + ex.Message),
                cleanupFailures));
        }

        if (flushFault.HasValue)
        {
            TryDeleteFile(tempPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(flushFault.Value.Error, cleanupFailures));
        }

        Result<Unit>? verifyFault = CheckFault(SnapshotIoStage.VerifyTemporaryFile, manifest, tempPath);
        if (verifyFault.HasValue)
        {
            TryDeleteFile(tempPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(verifyFault.Value.Error, cleanupFailures));
        }

        Result<Unit> verifyResult = VerifyTemporaryFile(tempPath, bytes, manifest.Header.WorldId);
        if (!verifyResult.IsSuccess)
        {
            TryDeleteFile(tempPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(verifyResult.Error, cleanupFailures));
        }

        try
        {
            File.Move(tempPath, finalPath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            TryDeleteFile(tempPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(
                new GsrError(
                    ErrorCode.IoFailure,
                    "Failed to commit the verified snapshot file.",
                    ex.GetType().Name + ": " + ex.Message),
                cleanupFailures));
        }

        byte[] pointerBytes = Encoding.ASCII.GetBytes(finalFileName);
        try
        {
            using FileStream pointerStream = new(
                pointerTempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                PointerFileBufferSize,
                FileOptions.None);
            pointerStream.Write(pointerBytes, 0, pointerBytes.Length);
            pointerStream.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            TryDeleteFile(pointerTempPath, cleanupFailures);
            TryDeleteFile(finalPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(
                new GsrError(
                    ErrorCode.IoFailure,
                    "Failed to write the snapshot latest pointer temporary file.",
                    ex.GetType().Name + ": " + ex.Message),
                cleanupFailures));
        }

        Result<Unit>? replaceFault = CheckFault(SnapshotIoStage.ReplaceLatestPointer, manifest, pointerPath);
        if (replaceFault.HasValue)
        {
            TryDeleteFile(pointerTempPath, cleanupFailures);
            TryDeleteFile(finalPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(replaceFault.Value.Error, cleanupFailures));
        }

        try
        {
            File.Move(pointerTempPath, pointerPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            TryDeleteFile(pointerTempPath, cleanupFailures);
            TryDeleteFile(finalPath, cleanupFailures);
            return Result<Unit>.Failure(AppendCleanup(
                new GsrError(
                    ErrorCode.IoFailure,
                    "Failed to atomically replace the snapshot latest pointer.",
                    ex.GetType().Name + ": " + ex.Message),
                cleanupFailures));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<SnapshotManifest> ReadLatestLocked(WorldId worldId, string worldDirectory)
    {
        if (!Directory.Exists(worldDirectory))
        {
            return Result<SnapshotManifest>.Failure(new GsrError(
                ErrorCode.NotFound,
                "No snapshot directory exists for the requested world.",
                "World=" + FormatWorldId(worldId) + "."));
        }

        string pointerPath = Path.Combine(worldDirectory, PointerFileName);
        Result<string> fileNameResult = ReadPointerFileName(pointerPath);
        if (!fileNameResult.IsSuccess)
        {
            return Result<SnapshotManifest>.Failure(fileNameResult.Error);
        }

        string snapshotPath = Path.Combine(worldDirectory, fileNameResult.Value);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(snapshotPath);
        }
        catch (FileNotFoundException)
        {
            return Result<SnapshotManifest>.Failure(new GsrError(
                ErrorCode.NotFound,
                "The latest snapshot file referenced by the pointer is missing.",
                "File='" + fileNameResult.Value + "'."));
        }
        catch (DirectoryNotFoundException)
        {
            return Result<SnapshotManifest>.Failure(new GsrError(
                ErrorCode.NotFound,
                "The latest snapshot directory is missing.",
                "File='" + fileNameResult.Value + "'."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result<SnapshotManifest>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Failed to read the latest snapshot file.",
                ex.GetType().Name + ": " + ex.Message));
        }

        Result<SnapshotManifest> parsed = SnapshotEnvelopeSerializer.DeserializeManifest(
            new ReadOnlyMemory<byte>(bytes));
        if (!parsed.IsSuccess)
        {
            return Result<SnapshotManifest>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Stored snapshot is corrupt: " + parsed.Error.Message,
                parsed.Error.Detail));
        }

        if (parsed.Value.Header.WorldId != worldId)
        {
            return Result<SnapshotManifest>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Stored snapshot header belongs to a different world.",
                "Requested=" + FormatWorldId(worldId) + ", Header=" + FormatWorldId(parsed.Value.Header.WorldId) + "."));
        }

        return parsed;
    }

    private static Result<string> ReadPointerFileName(string pointerPath)
    {
        byte[] pointerBytes;
        try
        {
            pointerBytes = File.ReadAllBytes(pointerPath);
        }
        catch (FileNotFoundException)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.NotFound,
                "No latest snapshot pointer exists for the requested world."));
        }
        catch (DirectoryNotFoundException)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.NotFound,
                "No latest snapshot pointer exists for the requested world."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Failed to read the snapshot latest pointer.",
                ex.GetType().Name + ": " + ex.Message));
        }

        string fileName;
        try
        {
            fileName = StrictUtf8.GetString(pointerBytes);
        }
        catch (DecoderFallbackException ex)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Snapshot latest pointer is not valid UTF-8.",
                ex.Message));
        }

        if (!TryParseSnapshotFileName(fileName, out _))
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Snapshot latest pointer content is invalid.",
                "ContentLength=" + pointerBytes.Length.ToString(CultureInfo.InvariantCulture) + "."));
        }

        return Result<string>.Success(fileName);
    }

    private static Result<Unit> VerifyTemporaryFile(
        string tempPath,
        byte[] expectedBytes,
        WorldId expectedWorldId)
    {
        byte[] readBack;
        try
        {
            readBack = File.ReadAllBytes(tempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Failed to re-read the snapshot temporary file for verification.",
                ex.GetType().Name + ": " + ex.Message));
        }

        if (!readBack.AsSpan().SequenceEqual(expectedBytes))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Snapshot temporary file verification failed: bytes read back differ from written bytes."));
        }

        Result<SnapshotManifest> parsed = SnapshotEnvelopeSerializer.DeserializeManifest(
            new ReadOnlyMemory<byte>(readBack));
        if (!parsed.IsSuccess)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Snapshot temporary file verification failed: " + parsed.Error.Message,
                parsed.Error.Detail));
        }

        if (parsed.Value.Header.WorldId != expectedWorldId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Snapshot temporary file verification failed: header world identifier changed."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit>? CheckFault(SnapshotIoStage stage, SnapshotManifest manifest, string path)
    {
        if (_faultInjector is null)
        {
            return null;
        }

        SnapshotIoFaultRequest request = new(
            stage,
            manifest.Header.WorldId,
            manifest.Header.SnapshotGeneration,
            path);
        GsrError? injected = _faultInjector.GetFault(request);
        if (injected is null)
        {
            return null;
        }

        GsrError error = injected.Value;
        if (error.Code == ErrorCode.None)
        {
            error = new GsrError(
                ErrorCode.IoFailure,
                string.IsNullOrWhiteSpace(error.Message) ? "Injected snapshot IO failure." : error.Message,
                error.Detail);
        }

        return Result<Unit>.Failure(error);
    }

    private static Result<int> GetNextOrdinal(string worldDirectory)
    {
        int maxOrdinal = 0;
        try
        {
            if (Directory.Exists(worldDirectory))
            {
                IEnumerable<string> files = Directory.EnumerateFiles(
                    worldDirectory,
                    SnapshotFilePrefix + "*" + SnapshotFileExtension,
                    SearchOption.TopDirectoryOnly);
                foreach (string file in files)
                {
                    string fileName = Path.GetFileName(file);
                    if (TryParseSnapshotFileName(fileName, out int ordinal) && ordinal > maxOrdinal)
                    {
                        maxOrdinal = ordinal;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        {
            return Result<int>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Failed to enumerate existing snapshot files.",
                ex.GetType().Name + ": " + ex.Message));
        }

        if (maxOrdinal == int.MaxValue)
        {
            return Result<int>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Snapshot ordinal space is exhausted."));
        }

        return Result<int>.Success(maxOrdinal + 1);
    }

    private static string FormatSnapshotFileName(int ordinal)
    {
        return SnapshotFilePrefix + ordinal.ToString("D" + OrdinalDigits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) + SnapshotFileExtension;
    }

    private static bool TryParseSnapshotFileName(string? fileName, out int ordinal)
    {
        ordinal = 0;
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        int expectedLength = SnapshotFilePrefix.Length + OrdinalDigits + SnapshotFileExtension.Length;
        if (fileName.Length != expectedLength)
        {
            return false;
        }

        if (!fileName.StartsWith(SnapshotFilePrefix, StringComparison.Ordinal) ||
            !fileName.EndsWith(SnapshotFileExtension, StringComparison.Ordinal))
        {
            return false;
        }

        int digitStart = SnapshotFilePrefix.Length;
        for (int index = 0; index < OrdinalDigits; index++)
        {
            char character = fileName[digitStart + index];
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        string digits = fileName.Substring(digitStart, OrdinalDigits);
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ordinal) && ordinal > 0;
    }

    private static void TryDeleteFile(string path, List<string> cleanupFailures)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            cleanupFailures.Add("Failed to delete temporary or uncommitted file '" + path + "': " + ex.Message);
        }
    }

    private static GsrError AppendCleanup(GsrError error, List<string> cleanupFailures)
    {
        if (cleanupFailures.Count == 0)
        {
            return error;
        }

        string cleanupDetail = string.Join(" | ", cleanupFailures);
        string? detail = string.IsNullOrEmpty(error.Detail)
            ? cleanupDetail
            : error.Detail + " | " + cleanupDetail;
        return error with { Detail = detail };
    }

    private string GetWorldDirectoryPath(WorldId worldId)
    {
        string directoryName = string.Create(
            CultureInfo.InvariantCulture,
            $"world-{worldId.High:x16}-{worldId.Low:x16}");
        return Path.Combine(_rootDirectory, directoryName);
    }

    private static object GetWorldLock(string worldDirectory)
    {
        return WorldLocks.GetOrAdd(worldDirectory, static _ => new object());
    }

    private static string FormatWorldId(WorldId worldId)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{worldId.High:x16}:{worldId.Low:x16}");
    }
}
