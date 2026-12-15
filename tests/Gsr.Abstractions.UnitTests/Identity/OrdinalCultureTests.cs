using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Serialization;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class OrdinalCultureTests
{
    [Fact]
    public void ObjectKindId_Create_UnderTurkishCulture_UsesInvariantLowercase()
    {
        RunWithCulture("tr-TR", () =>
        {
            ObjectKindId kind = ObjectKindId.Create("I.KIND").Value;

            Assert.Equal("i.kind", kind.Value);
        });
    }

    [Fact]
    public void DefinitionId_Create_UnderTurkishCulture_UsesInvariantLowercase()
    {
        RunWithCulture("tr-TR", () =>
        {
            DefinitionId id = DefinitionId.Create("I", "I").Value;

            Assert.Equal("i", id.Namespace);
            Assert.Equal("i", id.Name);
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void ObjectKindId_CompareTo_AcrossCultures_MatchesOrdinal(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            ObjectKindId left = ObjectKindId.Create("a-b").Value;
            ObjectKindId right = ObjectKindId.Create("ab").Value;

            Assert.Equal(
                Math.Sign(string.CompareOrdinal(left.Value, right.Value)),
                Math.Sign(left.CompareTo(right)));
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("zh-CN")]
    public void SchemaId_CompareTo_AcrossCultures_UsesOrdinalCaseOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            SchemaId left = new("a");
            SchemaId right = new("B");

            Assert.Equal(1, Math.Sign(left.CompareTo(right)));
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void EventTypeId_CompareTo_AcrossCultures_UsesOrdinalCaseOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            EventTypeId i = new("i");
            EventTypeId upperI = new("I");

            Assert.Equal(1, Math.Sign(i.CompareTo(upperI)));
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void TimeDomainId_CompareTo_AcrossCultures_UsesOrdinalCaseOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            TimeDomainId i = new("i");
            TimeDomainId upperI = new("I");

            Assert.Equal(1, Math.Sign(i.CompareTo(upperI)));
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void DefinitionId_CompareTo_AcrossCultures_UsesOrdinalOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            DefinitionId left = DefinitionId.Create("ns", "a-b").Value;
            DefinitionId right = DefinitionId.Create("ns", "ab").Value;

            Assert.Equal(
                Math.Sign(string.CompareOrdinal("a-b", "ab")),
                Math.Sign(left.CompareTo(right)));
        });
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
}
