using D365Assistant.Core.Services.Tools;

namespace D365SupportAssistant.Tests;

public class UsageHistoryTests
{
    private static UsageEntry E(string target, bool fav = false, string env = "https://a") =>
        new(UsageEntry.Record, env, target, target, DateTime.Now, fav);

    [Fact]
    public void Touch_MovesToTopAndKeepsFavorite()
    {
        var list = new List<UsageEntry> { E("x"), E("y", fav: true) };
        UsageHistory.Touch(list, E("y"));
        Assert.Equal(["y", "x"], list.Select(x => x.Target));
        Assert.True(list[0].Favorite);
    }

    [Fact]
    public void Touch_SameTargetOtherEnvIsAnotherEntry()
    {
        var list = new List<UsageEntry> { E("x") };
        UsageHistory.Touch(list, E("x", env: "https://b"));
        Assert.Equal(2, list.Count);
    }

    [Fact]
    public void Touch_TrimsRecentButNeverFavorites()
    {
        var list = new List<UsageEntry> { E("fav", fav: true), E("a"), E("b") };
        UsageHistory.Touch(list, E("c"), max: 2);
        Assert.Equal(["c", "fav", "a"], list.Select(x => x.Target));
    }

    [Fact]
    public void SetFavoriteStyleTouch_KeepsPosition()
    {
        var list = new List<UsageEntry> { E("a"), E("b") };
        UsageHistory.Touch(list, E("b") with { Favorite = true }, keepTime: true);
        Assert.Equal(["a", "b"], list.Select(x => x.Target));
        Assert.True(list[1].Favorite);
    }
}
