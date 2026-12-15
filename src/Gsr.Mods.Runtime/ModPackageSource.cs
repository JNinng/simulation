using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;

namespace Gsr.Mods.Runtime;

/// <summary>
/// In-memory registered mod package source. Packages are fully validated before registration, stored as
/// immutable defensive copies, and returned only as exact-version lookups or deterministically sorted snapshots.
/// This source performs no disk/network IO, executes no content, and loads no assemblies or scripts.
/// </summary>
public sealed class ModPackageSource : IModPackageSource
{
    private readonly Lock _sync = new();
    private readonly ModSemanticVersion _hostApiVersion;
    private readonly ModHostCapabilityPolicy? _capabilityPolicy;
    private readonly Dictionary<PackageKey, ModPackage> _packages = new();

    public ModPackageSource(
        ModSemanticVersion hostApiVersion,
        ModHostCapabilityPolicy capabilityPolicy)
    {
        _hostApiVersion = hostApiVersion;
        _capabilityPolicy = capabilityPolicy;
    }

    public ModValidationResult Register(ModPackage package)
    {
        ModValidationResult validation = ModPackageValidator.ValidatePackage(
            package,
            _hostApiVersion,
            _capabilityPolicy);
        if (!validation.IsValid || package is null)
        {
            return validation;
        }

        Result<ModSemanticVersion> versionResult = ModSemanticVersion.Parse(package.Manifest.Version);
        if (!versionResult.IsSuccess)
        {
            return new ModValidationResult(
                new[]
                {
                    new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidVersion,
                        FormattableString.Invariant(
                            $"Mod '{package.Manifest.ModId}' has invalid version '{package.Manifest.Version}'."),
                        package.Manifest.ModId),
                },
                validation.CapabilityGrants);
        }

        ModPackage copy = CopyPackage(package);
        PackageKey key = new(copy.Manifest.ModId, versionResult.Value);
        lock (_sync)
        {
            if (_packages.ContainsKey(key))
            {
                return new ModValidationResult(
                    new[]
                    {
                        new ModValidationDiagnostic(
                            ModDiagnosticCodes.NamespaceConflict,
                            FormattableString.Invariant(
                                $"Mod namespace '{key.ModId}' version '{key.Version}' is already registered."),
                            key.ModId),
                    },
                    validation.CapabilityGrants);
            }

            _packages.Add(key, copy);
        }

        return new ModValidationResult(Array.Empty<ModValidationDiagnostic>(), validation.CapabilityGrants);
    }

    public Result<ModPackage> Load(string modId, string version)
    {
        if (string.IsNullOrWhiteSpace(modId))
        {
            return Result<ModPackage>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Mod identifier is empty."));
        }

        Result<ModSemanticVersion> versionResult = ModSemanticVersion.Parse(version);
        if (!versionResult.IsSuccess)
        {
            return Result<ModPackage>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Mod version is not a valid semantic version.",
                FormattableString.Invariant(
                    $"ModId: '{modId}'; Version: '{version ?? "<null>"}'.")));
        }

        PackageKey key = new(modId, versionResult.Value);
        ModPackage? stored;
        lock (_sync)
        {
            _packages.TryGetValue(key, out stored);
        }

        if (stored is null)
        {
            return Result<ModPackage>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Mod package was not found.",
                FormattableString.Invariant($"ModId: '{modId}'; Version: '{versionResult.Value}'.")));
        }

        return Result<ModPackage>.Success(CopyPackage(stored));
    }

    /// <summary>Returns available registered versions for one mod identifier in ascending semantic version order.</summary>
    public IReadOnlyList<string> GetAvailableVersions(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId))
        {
            return Array.AsReadOnly(Array.Empty<string>());
        }

        List<ModSemanticVersion> versions = new();
        lock (_sync)
        {
            foreach (KeyValuePair<PackageKey, ModPackage> entry in _packages)
            {
                if (string.Equals(entry.Key.ModId, modId, StringComparison.Ordinal))
                {
                    versions.Add(entry.Key.Version);
                }
            }
        }

        versions.Sort(static (left, right) =>
        {
            int comparison = left.CompareTo(right);
            return comparison != 0
                ? comparison
                : string.CompareOrdinal(left.ToString(), right.ToString());
        });

        string[] result = new string[versions.Count];
        for (int index = 0; index < versions.Count; index++)
        {
            result[index] = versions[index].ToString();
        }

        return Array.AsReadOnly(result);
    }

    /// <summary>
    /// Returns all registered packages ordered by ModId ordinal and ascending version precedence. Returned objects
    /// are defensive copies isolated from the source's stored payload buffers.
    /// </summary>
    public IReadOnlyList<ModPackage> GetPackages()
    {
        List<KeyValuePair<PackageKey, ModPackage>> entries;
        lock (_sync)
        {
            entries = new List<KeyValuePair<PackageKey, ModPackage>>(_packages);
        }

        entries.Sort(static (left, right) =>
        {
            int comparison = string.CompareOrdinal(left.Key.ModId, right.Key.ModId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Key.Version.CompareTo(right.Key.Version);
            return comparison != 0
                ? comparison
                : string.CompareOrdinal(left.Key.Version.ToString(), right.Key.Version.ToString());
        });

        ModPackage[] copies = new ModPackage[entries.Count];
        for (int index = 0; index < entries.Count; index++)
        {
            copies[index] = CopyPackage(entries[index].Value);
        }

        return Array.AsReadOnly(copies);
    }

    private static ModPackage CopyPackage(ModPackage package)
    {
        ModManifest manifest = package.Manifest;
        ModManifest manifestCopy = new(
            manifest.ModId,
            manifest.Version,
            manifest.ApiRange,
            manifest.TrustLevel,
            manifest.Dependencies,
            manifest.RequestedCapabilities,
            manifest.ContentHash,
            manifest.OwnedSchemas);

        List<ModContentRecord> contents = new(package.Contents.Count);
        for (int index = 0; index < package.Contents.Count; index++)
        {
            ModContentRecord content = package.Contents[index];
            contents.Add(new ModContentRecord(
                content.Kind,
                content.NamespacedContentId,
                content.Schema,
                content.SchemaVersion,
                content.Payload,
                content.RequiredForActivation));
        }

        return new ModPackage(manifestCopy, contents, package.RelativeFilePaths);
    }

    private readonly record struct PackageKey(string ModId, ModSemanticVersion Version);
}
