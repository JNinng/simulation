using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;

namespace Gsr.Persistence.Json;

/// <summary>
/// Source-generation based JSON snapshot codec. Domain DTOs must be registered explicitly with a
/// source-generated <see cref="JsonTypeInfo{T}"/> or a <see cref="JsonSerializerContext"/>; the codec never
/// falls back to runtime reflection-based object graph scanning.
/// </summary>
public sealed class JsonSnapshotCodec : ISnapshotCodec
{
    private readonly object _sync = new();
    private readonly Dictionary<RegistrationKey, Registration> _registrations = new();
    private readonly JsonSerializerOptions _options;

    public JsonSnapshotCodec()
    {
        _options = CreateOptions(resolver: null);
    }

    public JsonSnapshotCodec(JsonSerializerOptions options)
    {
        _options = CreateOptions(options);
    }

    public JsonSnapshotCodec(params JsonSerializerContext[] contexts)
    {
        _options = CreateOptions(contexts);
    }

    /// <summary>
    /// Registers an explicit source-generated type-info binding for the given schema identity and version.
    /// </summary>
    public void Register<TDto>(SchemaId schema, int version, JsonTypeInfo<TDto> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ValidateRegistrationArguments(schema, version);

        if (typeInfo.Type != typeof(TDto))
        {
            throw new InvalidOperationException(
                "The supplied JSON type info does not match DTO type '" + typeof(TDto).FullName + "'.");
        }

        AddRegistration(new Registration(schema, version, typeof(TDto), typeInfo));
    }

    /// <summary>
    /// Registers a DTO whose source-generated type info is provided by the given serializer context.
    /// </summary>
    public void Register<TDto>(SchemaId schema, int version, JsonSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ValidateRegistrationArguments(schema, version);

        JsonTypeInfo<TDto> typeInfo = ResolveTypeInfo<TDto>(context, schema, version);
        AddRegistration(new Registration(schema, version, typeof(TDto), typeInfo));
    }

    /// <summary>
    /// Registers a DTO by resolving its source-generated type info from the configured type-info resolver or
    /// serializer context. Throws InvalidOperationException when no source-generated metadata is available.
    /// </summary>
    public void Register<TDto>(SchemaId schema, int version)
    {
        ValidateRegistrationArguments(schema, version);

        if (_options.TypeInfoResolver is null)
        {
            throw new InvalidOperationException(
                "No source-generated JsonTypeInfo is available for DTO type '" + typeof(TDto).FullName +
                "'. Pass a JsonSerializerContext/JsonTypeInfo or configure a JsonTypeInfoResolver.");
        }

        JsonTypeInfo<TDto> typeInfo = ResolveTypeInfo<TDto>(_options.TypeInfoResolver, schema, version);
        AddRegistration(new Registration(schema, version, typeof(TDto), typeInfo));
    }

    public bool IsRegistered(SchemaId schema, int version)
    {
        lock (_sync)
        {
            return _registrations.ContainsKey(new RegistrationKey(schema, version));
        }
    }

    public byte[] Encode<TDto>(SchemaId schema, int version, TDto dto)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            throw new ArgumentException("Snapshot schema identifier is empty.", nameof(schema));
        }

        if (version <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Snapshot schema version must be positive.");
        }

        if (dto is null)
        {
            throw new ArgumentNullException(nameof(dto));
        }

        Registration registration = GetRegistrationOrThrow(schema, version, typeof(TDto));
        if (registration.TypeInfo is not JsonTypeInfo<TDto> typeInfo)
        {
            throw new InvalidOperationException(
                "Snapshot schema '" + schema.Value + "' version " +
                version.ToString(CultureInfo.InvariantCulture) + " is registered for DTO type '" +
                registration.DtoType.FullName + "', not '" + typeof(TDto).FullName + "'.");
        }

        return JsonSerializer.SerializeToUtf8Bytes(dto, typeInfo);
    }

    public Result<TDto> Decode<TDto>(SchemaId schema, int version, ReadOnlyMemory<byte> payload)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Failure<TDto>(ErrorCode.InvalidArgument, "Snapshot schema identifier is empty.");
        }

        if (version <= 0)
        {
            return Failure<TDto>(
                ErrorCode.InvalidArgument,
                "Snapshot schema version must be positive.",
                string.Create(CultureInfo.InvariantCulture, $"Version={version}."));
        }

        if (payload.IsEmpty)
        {
            return Failure<TDto>(
                ErrorCode.CorruptData,
                "Snapshot payload is empty.",
                "Schema='" + schema.Value + "'.");
        }

        Registration? registration;
        lock (_sync)
        {
            _registrations.TryGetValue(new RegistrationKey(schema, version), out registration);
        }

        if (registration is null)
        {
            return Failure<TDto>(
                ErrorCode.NotFound,
                "Snapshot schema version is not registered for decoding.",
                "Schema='" + schema.Value + "', Version=" + version.ToString(CultureInfo.InvariantCulture) + ".");
        }

        if (registration.DtoType != typeof(TDto) || registration.TypeInfo is not JsonTypeInfo<TDto> typeInfo)
        {
            return Failure<TDto>(
                ErrorCode.SchemaMismatch,
                "Snapshot schema version is registered for a different DTO type.",
                "Schema='" + schema.Value + "', Version=" + version.ToString(CultureInfo.InvariantCulture) +
                ", RegisteredType='" + registration.DtoType.FullName + "', RequestedType='" + typeof(TDto).FullName + "'.");
        }

        TDto? decoded;
        try
        {
            decoded = JsonSerializer.Deserialize(payload.Span, typeInfo);
        }
        catch (JsonException ex)
        {
            return Failure<TDto>(
                ErrorCode.CorruptData,
                "Snapshot payload is not valid JSON for the registered DTO.",
                ex.Message);
        }
        catch (NotSupportedException ex)
        {
            return Failure<TDto>(
                ErrorCode.CorruptData,
                "Snapshot payload cannot be decoded for the registered DTO.",
                ex.Message);
        }

        if (decoded is null)
        {
            return Failure<TDto>(
                ErrorCode.CorruptData,
                "Snapshot payload deserialized to null.",
                "Schema='" + schema.Value + "', Version=" + version.ToString(CultureInfo.InvariantCulture) + ".");
        }

        return Result<TDto>.Success(decoded);
    }

    private static JsonSerializerOptions CreateOptions(IJsonTypeInfoResolver? resolver)
    {
        return CreateOptions(resolver, source: null);
    }

    private static JsonSerializerOptions CreateOptions(
        IJsonTypeInfoResolver? resolver,
        JsonSerializerOptions? source)
    {
        JsonSerializerOptions options = new()
        {
            TypeInfoResolver = resolver,
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PropertyNameCaseInsensitive = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        if (source is not null)
        {
            foreach (JsonConverter converter in source.Converters)
            {
                options.Converters.Add(converter);
            }
        }

        if (resolver is not null)
        {
            options.MakeReadOnly();
        }

        return options;
    }

    private static JsonSerializerOptions CreateOptions(JsonSerializerOptions source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return CreateOptions(source.TypeInfoResolver, source);
    }

    private static JsonSerializerOptions CreateOptions(JsonSerializerContext[] contexts)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        if (contexts.Length == 0)
        {
            return CreateOptions(resolver: null);
        }

        IJsonTypeInfoResolver[] resolvers = new IJsonTypeInfoResolver[contexts.Length];
        for (int index = 0; index < contexts.Length; index++)
        {
            JsonSerializerContext? context = contexts[index];
            if (context is null)
            {
                throw new ArgumentException("Serializer context list contains a null context.", nameof(contexts));
            }

            resolvers[index] = context;
        }

        return CreateOptions(JsonTypeInfoResolver.Combine(resolvers));
    }

    private static JsonTypeInfo<TDto> ResolveTypeInfo<TDto>(
        IJsonTypeInfoResolver resolver,
        SchemaId schema,
        int version)
    {
        JsonSerializerOptions options = CreateOptions(resolver);
        JsonTypeInfo? typeInfo;
        try
        {
            typeInfo = options.GetTypeInfo(typeof(TDto));
        }
        catch (NotSupportedException ex)
        {
            throw new InvalidOperationException(
                "DTO type '" + typeof(TDto).FullName + "' does not have source-generated JSON metadata.",
                ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                "DTO type '" + typeof(TDto).FullName + "' does not have source-generated JSON metadata.",
                ex);
        }

        if (typeInfo is not JsonTypeInfo<TDto> typed)
        {
            throw new InvalidOperationException(
                "DTO type '" + typeof(TDto).FullName + "' resolved to incompatible JSON metadata for schema '" +
                schema.Value + "' version " + version.ToString(CultureInfo.InvariantCulture) + ".");
        }

        return typed;
    }

    private void ValidateRegistrationArguments(SchemaId schema, int version)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            throw new ArgumentException("Snapshot schema identifier is empty.", nameof(schema));
        }

        if (version <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Snapshot schema version must be positive.");
        }
    }

    private void AddRegistration(Registration registration)
    {
        RegistrationKey key = new(registration.Schema, registration.Version);
        lock (_sync)
        {
            if (_registrations.ContainsKey(key))
            {
                throw new InvalidOperationException(
                    "Snapshot schema '" + registration.Schema.Value + "' version " +
                    registration.Version.ToString(CultureInfo.InvariantCulture) + " is already registered.");
            }

            _registrations.Add(key, registration);
        }
    }

    private Registration GetRegistrationOrThrow(SchemaId schema, int version, Type dtoType)
    {
        Registration? registration;
        lock (_sync)
        {
            _registrations.TryGetValue(new RegistrationKey(schema, version), out registration);
        }

        if (registration is null)
        {
            throw new InvalidOperationException(
                "Snapshot schema '" + schema.Value + "' version " +
                version.ToString(CultureInfo.InvariantCulture) + " is not registered.");
        }

        if (registration.DtoType != dtoType)
        {
            throw new InvalidOperationException(
                "Snapshot schema '" + schema.Value + "' version " +
                version.ToString(CultureInfo.InvariantCulture) + " is registered for DTO type '" +
                registration.DtoType.FullName + "', not '" + dtoType.FullName + "'.");
        }

        return registration;
    }

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
    {
        return Result<T>.Failure(new GsrError(code, message, detail));
    }

    private readonly record struct RegistrationKey(SchemaId Schema, int Version);

    private sealed class Registration
    {
        public Registration(SchemaId schema, int version, Type dtoType, JsonTypeInfo typeInfo)
        {
            Schema = schema;
            Version = version;
            DtoType = dtoType;
            TypeInfo = typeInfo;
        }

        public SchemaId Schema { get; }

        public int Version { get; }

        public Type DtoType { get; }

        public JsonTypeInfo TypeInfo { get; }
    }
}
