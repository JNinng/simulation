using System.Globalization;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryEnumerationTests
{
    [Fact]
    public void Enumerate_OutOfOrderRegistrations_ReturnsOrdinalSortedByNamespaceNameVersion()
    {
        using DefinitionRegistry registry = new();
        Define(registry, "gsr.combat", "weapon", 2, 0, 0, "sha256:weapon2");
        Define(registry, "gsr.skill", "fire", 1, 0, 0, "sha256:fire");
        Define(registry, "gsr.combat", "weapon", 1, 0, 0, "sha256:weapon1");
        Define(registry, "gsr.combat", "armor", 1, 0, 0, "sha256:armor");
        Define(registry, "gsr.alpha", "zeta", 1, 0, 0, "sha256:zeta");

        IReadOnlyList<DefinitionRef> results = registry.Enumerate("gsr");

        DefinitionRef[] expected =
        [
            Reference("gsr.alpha", "zeta", 1, 0, 0, "sha256:zeta"),
            Reference("gsr.combat", "armor", 1, 0, 0, "sha256:armor"),
            Reference("gsr.combat", "weapon", 1, 0, 0, "sha256:weapon1"),
            Reference("gsr.combat", "weapon", 2, 0, 0, "sha256:weapon2"),
            Reference("gsr.skill", "fire", 1, 0, 0, "sha256:fire"),
        ];
        Assert.Equal(expected, results.ToArray());
    }

    [Fact]
    public void Enumerate_Prefix_ReturnsOnlyMatchingDefinitions()
    {
        using DefinitionRegistry registry = new();
        Define(registry, "gsr.combat", "weapon", 1, 0, 0, "sha256:weapon");
        Define(registry, "gsr.combat", "armor", 1, 0, 0, "sha256:armor");
        Define(registry, "gsr.skill", "fire", 1, 0, 0, "sha256:fire");
        Define(registry, "mod.other", "thing", 1, 0, 0, "sha256:thing");

        IReadOnlyList<DefinitionRef> results = registry.Enumerate("gsr.combat");

        DefinitionRef[] expected =
        [
            Reference("gsr.combat", "armor", 1, 0, 0, "sha256:armor"),
            Reference("gsr.combat", "weapon", 1, 0, 0, "sha256:weapon"),
        ];
        Assert.Equal(expected, results.ToArray());
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    [InlineData("zh-CN")]
    public void Enumerate_UnderCulture_ReturnsOrdinalOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            using DefinitionRegistry registry = new();
            Define(registry, "gsr.culture", "ab", 1, 0, 0, "sha256:ab");
            Define(registry, "gsr.culture", "a-b", 1, 0, 0, "sha256:a-b");

            IReadOnlyList<DefinitionRef> results = registry.Enumerate("gsr.culture");

            DefinitionRef[] expected =
            [
                Reference("gsr.culture", "a-b", 1, 0, 0, "sha256:a-b"),
                Reference("gsr.culture", "ab", 1, 0, 0, "sha256:ab"),
            ];
            Assert.Equal(expected, results.ToArray());
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    public void Enumerate_UppercasePrefixUnderCulture_MatchesCanonicalLowercase(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            using DefinitionRegistry registry = new();
            Define(registry, "gsr.i", "item", 1, 0, 0, "sha256:item");

            IReadOnlyList<DefinitionRef> results = registry.Enumerate("GSR.I");

            Assert.Equal(
                new[] { Reference("gsr.i", "item", 1, 0, 0, "sha256:item") },
                results.ToArray());
        });
    }

    [Fact]
    public void Enumerate_MultipleVersions_ReturnsAscendingVersions()
    {
        using DefinitionRegistry registry = new();
        Define(registry, "gsr.combat", "weapon", 2, 0, 0, "sha256:v2");
        Define(registry, "gsr.combat", "weapon", 1, 10, 0, "sha256:v1.10");
        Define(registry, "gsr.combat", "weapon", 1, 2, 0, "sha256:v1.2");

        IReadOnlyList<DefinitionRef> results = registry.Enumerate("gsr.combat");

        DefinitionVersion[] expected =
        [
            new DefinitionVersion(1, 2, 0),
            new DefinitionVersion(1, 10, 0),
            new DefinitionVersion(2, 0, 0),
        ];
        Assert.Equal(expected, results.Select(static result => result.Version).ToArray());
    }

    [Fact]
    public void Enumerate_ExcludesRetiredDefinitions()
    {
        using DefinitionRegistry registry = new();
        DefinitionRef kept = Define(registry, "gsr.combat", "weapon", 1, 0, 0, "sha256:weapon");
        DefinitionRef retired = Define(registry, "gsr.combat", "armor", 1, 0, 0, "sha256:armor");
        registry.Retire(retired);

        IReadOnlyList<DefinitionRef> results = registry.Enumerate("gsr.combat");

        Assert.Equal(new[] { kept }, results.ToArray());
    }

    [Fact]
    public void Enumerate_UnknownPrefix_ReturnsEmpty()
    {
        using DefinitionRegistry registry = new();
        Define(registry, "gsr.combat", "weapon", 1, 0, 0, "sha256:weapon");

        IReadOnlyList<DefinitionRef> results = registry.Enumerate("mod.unknown");

        Assert.Empty(results);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Enumerate_EmptyOrWhitespacePrefix_ReturnsEmpty(string? prefix)
    {
        using DefinitionRegistry registry = new();
        Define(registry, "gsr.combat", "weapon", 1, 0, 0, "sha256:weapon");

        IReadOnlyList<DefinitionRef> results = registry.Enumerate(prefix!);

        Assert.Empty(results);
    }

    [Theory]
    [InlineData("gsr/*")]
    [InlineData("gsr combat")]
    [InlineData("gsr:combat")]
    [InlineData("gsr/")]
    public void Enumerate_InvalidPrefixCharacters_ReturnsEmpty(string prefix)
    {
        using DefinitionRegistry registry = new();
        Define(registry, "gsr.combat", "weapon", 1, 0, 0, "sha256:weapon");

        IReadOnlyList<DefinitionRef> results = registry.Enumerate(prefix);

        Assert.Empty(results);
    }

    [Fact]
    public void Enumerate_ThenLaterMutations_ReturnedSnapshotIsUnchanged()
    {
        using DefinitionRegistry registry = new();
        DefinitionRef first = Define(registry, "gsr.combat", "weapon", 1, 0, 0, "sha256:weapon");
        IReadOnlyList<DefinitionRef> snapshot = registry.Enumerate("gsr.combat");
        Define(registry, "gsr.combat", "armor", 1, 0, 0, "sha256:armor");

        Assert.Equal(new[] { first }, snapshot.ToArray());
    }

    private static void RunWithCulture(string cultureName, Action action)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo culture = new(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private static DefinitionRef Define(
        DefinitionRegistry registry,
        string ns,
        string name,
        int major,
        int minor,
        int patch,
        string contentHash)
    {
        DefinitionId id = DefinitionId.Create(ns, name).Value;
        DefinitionRef reference = new(id, new DefinitionVersion(major, minor, patch), contentHash);
        DefinitionRecord definition = new(
            reference,
            new SchemaId("gsr.schema.test"),
            1,
            "gsr.test.module",
            false,
            new ReadOnlyMemory<byte>([1, 2, 3]));
        Result<Unit> result = registry.Register(definition);
        Assert.True(result.IsSuccess);
        return reference;
    }

    private static DefinitionRef Reference(
        string ns,
        string name,
        int major,
        int minor,
        int patch,
        string contentHash)
    {
        DefinitionId id = DefinitionId.Create(ns, name).Value;
        return new DefinitionRef(id, new DefinitionVersion(major, minor, patch), contentHash);
    }
}
