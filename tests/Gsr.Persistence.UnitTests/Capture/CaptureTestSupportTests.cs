using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;

namespace Gsr.Persistence.UnitTests.Capture;

internal sealed record TestSnapshotDto(string Name, int Count, string[] Tags);

internal sealed record LargeSnapshotDto(string Id, int Length, byte[] Data);

internal sealed record OtherSnapshotDto(int Value);

[JsonSourceGenerationOptions(
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TestSnapshotDto))]
[JsonSerializable(typeof(LargeSnapshotDto))]
[JsonSerializable(typeof(OtherSnapshotDto))]
internal sealed partial class CaptureTestJsonContext : JsonSerializerContext
{
}

internal sealed class DelegateSnapshotParticipant : ISnapshotParticipant
{
    private readonly Func<SnapshotContext, IReadOnlyList<SnapshotChunk>> _capture;

    public DelegateSnapshotParticipant(
        string participantId,
        int captureOrder,
        Func<SnapshotContext, IReadOnlyList<SnapshotChunk>> capture)
    {
        ParticipantId = participantId;
        CaptureOrder = captureOrder;
        _capture = capture;
    }

    public string ParticipantId { get; }

    public int CaptureOrder { get; }

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        return _capture(context);
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class RecordingSnapshotParticipant
{
    private readonly List<string> _callOrder;
    private readonly Func<SnapshotContext, IReadOnlyList<SnapshotChunk>> _capture;

    public RecordingSnapshotParticipant(
        string participantId,
        int captureOrder,
        List<string> callOrder,
        Func<SnapshotContext, IReadOnlyList<SnapshotChunk>> capture)
    {
        ParticipantId = participantId;
        CaptureOrder = captureOrder;
        _callOrder = callOrder;
        _capture = capture;
    }

    public string ParticipantId { get; }

    public int CaptureOrder { get; }

    public ISnapshotParticipant AsParticipant()
    {
        return new DelegateSnapshotParticipant(ParticipantId, CaptureOrder, CaptureAndRecord);
    }

    private IReadOnlyList<SnapshotChunk> CaptureAndRecord(SnapshotContext context)
    {
        _callOrder.Add(ParticipantId);
        return _capture(context);
    }
}

internal static class CaptureTestSupport
{
    public const string RuntimeVersion = "0.1.0";
    public const string ContentSetHash = "sha256:content-set";
    public const string DeterminismProfile = "gsr.local-deterministic.v1";

    public static readonly WorldId World = new(0x1111, 0x2222);
    public static readonly WorldId OtherWorld = new(0x3333, 0x4444);

    public static SnapshotContext Context(
        WorldId? world = null,
        long tick = 42,
        long generation = 7,
        string runtimeVersion = RuntimeVersion,
        string contentSetHash = ContentSetHash)
    {
        return new SnapshotContext(world ?? World, tick, generation, runtimeVersion, contentSetHash);
    }

    public static byte[] Payload(params byte[] bytes)
    {
        return bytes;
    }

    public static byte[] LargePayload(int length)
    {
        byte[] data = new byte[length];
        for (int index = 0; index < length; index++)
        {
            data[index] = (byte)((index * 31 + 7) % 251);
        }

        return data;
    }

    public static string ChunkChecksum(byte[] payload)
    {
        return SnapshotChecksum.ComputeChunkChecksum(payload);
    }

    public static string BareChunkChecksum(byte[] payload)
    {
        return Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
    }

    public static SnapshotChunk Chunk(
        string ownerModuleId,
        string chunkId,
        string schema,
        int schemaVersion,
        byte[] payload,
        bool required = true,
        string? checksum = null)
    {
        return new SnapshotChunk(
            new SnapshotChunkId(chunkId),
            new SchemaId(schema),
            schemaVersion,
            ownerModuleId,
            required,
            new ReadOnlyMemory<byte>(payload),
            checksum ?? ChunkChecksum(payload));
    }

    public static SnapshotHeader Header(
        WorldId? world = null,
        long tick = 42,
        long generation = 7,
        string runtimeVersion = RuntimeVersion,
        string contentSetHash = ContentSetHash,
        string determinismProfile = DeterminismProfile,
        int formatVersion = SnapshotFormat.CurrentFormatVersion)
    {
        return new SnapshotHeader(
            formatVersion,
            world ?? World,
            tick,
            generation,
            runtimeVersion,
            contentSetHash,
            determinismProfile);
    }

    public static SnapshotManifest Manifest(
        WorldId? world = null,
        long tick = 42,
        long generation = 7,
        params SnapshotChunk[] chunks)
    {
        SnapshotHeader header = Header(world ?? World, tick, generation);
        SnapshotChunk[] sorted = chunks
            .OrderBy(chunk => chunk.Schema.Value, StringComparer.Ordinal)
            .ThenBy(chunk => chunk.OwnerModuleId, StringComparer.Ordinal)
            .ThenBy(chunk => chunk.ChunkId.Value, StringComparer.Ordinal)
            .ToArray();
        string aggregate = SnapshotChecksum.ComputeAggregateChecksum(header, sorted);
        return new SnapshotManifest(header, Array.AsReadOnly(sorted), aggregate);
    }

    public static SnapshotManifest SingleChunkManifest(
        WorldId? world = null,
        long tick = 42,
        long generation = 7,
        string schema = "gsr.test.schema",
        byte[]? payload = null)
    {
        byte[] data = payload ?? Payload(1, 2, 3, 4);
        SnapshotChunk chunk = Chunk("gsr.test.owner", "chunk.a", schema, 1, data);
        return Manifest(world, tick, generation, chunk);
    }

    public static DelegateSnapshotParticipant Participant(
        string participantId,
        int captureOrder,
        params SnapshotChunk[] chunks)
    {
        return new DelegateSnapshotParticipant(participantId, captureOrder, _ => chunks);
    }

    public static SnapshotManifest MutateAggregate(SnapshotManifest manifest, string aggregateChecksum)
    {
        return manifest with { AggregateChecksum = aggregateChecksum };
    }

    public static SnapshotManifest MutateChunk(SnapshotManifest manifest, int index, SnapshotChunk chunk)
    {
        SnapshotChunk[] chunks = manifest.Chunks.ToArray();
        chunks[index] = chunk;
        return manifest with { Chunks = Array.AsReadOnly(chunks) };
    }

    public static byte[] SerializeManifest(SnapshotManifest manifest)
    {
        return SnapshotEnvelopeSerializer.SerializeManifest(manifest);
    }

    public static string TempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "gsr-persistence-capture-" + Guid.NewGuid().ToString("N"));
    }

    public static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    public static string[] SnapshotFiles(string root)
    {
        if (!Directory.Exists(root))
        {
            return Array.Empty<string>();
        }

        return Directory.GetFiles(root, "snapshot.*.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }

    public static string[] TemporaryFiles(string root)
    {
        if (!Directory.Exists(root))
        {
            return Array.Empty<string>();
        }

        return Directory.GetFiles(root, "*.tmp-*", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }

    public static string FindPointerFile(string root)
    {
        return Assert.Single(Directory.GetFiles(root, "latest.pointer", SearchOption.AllDirectories));
    }

    public static string DecodePointerFileName(string pointerPath)
    {
        return Encoding.UTF8.GetString(File.ReadAllBytes(pointerPath));
    }

    public static byte[] Utf8(string value)
    {
        return Encoding.UTF8.GetBytes(value);
    }

    public static string AsUtf8(byte[] bytes)
    {
        return Encoding.UTF8.GetString(bytes);
    }
}
