using System.Globalization;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryConcurrencyTests
{
    [Fact]
    public void Register_ConcurrentDistinctDefinitions_AllSucceedAndEnumerateDeterministically()
    {
        using DefinitionRegistry registry = new();
        const int DefinitionCount = 64;

        Parallel.For(0, DefinitionCount, index =>
        {
            string name = "def" + index.ToString(CultureInfo.InvariantCulture);
            DefinitionId id = DefinitionId.Create("gsr.concurrent", name).Value;
            DefinitionRef reference = new(id, new DefinitionVersion(1, 0, 0), "sha256:" + name);
            DefinitionRecord definition = new(
                reference,
                new SchemaId("gsr.schema.test"),
                1,
                "gsr.test.module",
                false,
                new ReadOnlyMemory<byte>([1, 2, 3]));
            Result<Unit> result = registry.Register(definition);
            Assert.True(result.IsSuccess);
        });

        string[] expected = Enumerable.Range(0, DefinitionCount)
            .Select(index => "def" + index.ToString(CultureInfo.InvariantCulture))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        string[] actual = registry.Enumerate("gsr.concurrent")
            .Select(static reference => reference.Id.Name)
            .ToArray();
        Assert.Equal(expected, actual);
    }
}
