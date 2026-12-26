using Pithyx.Daemon.Files.Search;

namespace Pithyx.Daemon.Tests.Files.Search;

/// <summary>Names written with combining marks equal the composed ones (#437), without ICU.</summary>
public sealed class CompositionTests
{
    [Theory]
    [InlineData("u\u0308bung", "\u00fcbung")]
    [InlineData("A\u0308RGER", "\u00e4rger")]
    [InlineData("cafe\u0301", "caf\u00e9")]
    [InlineData("vie\u0302\u0301t", "vi\u1ebft")]
    [InlineData("\u0438\u0306", "\u0439")]
    [InlineData("\u1112\u1161\u11ab\u1100\u1173\u11af", "\ud55c\uae00")]
    [InlineData("\u304b\u3099", "\u304c")]
    [InlineData("plain name.txt", "plain name.txt")]
    [InlineData("\u0308lone", "\u0308lone")]
    public void ADecomposedNameHasTheKeyOfTheComposedOne(string name, string key)
    {
        Assert.Equal(key, SearchStore.KeyOf(name));
        Assert.Equal(key, SearchStore.KeyOf(key));
    }
}
