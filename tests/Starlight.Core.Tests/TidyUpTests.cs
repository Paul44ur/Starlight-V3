using Microsoft.Extensions.AI;
using Starlight.Agent;
using Starlight.Memory;

namespace Starlight.Tests;

/// <summary>Fixes from the 28 Nov tidy-up review.</summary>
public class TidyUpTests
{
    [Fact]
    public void An_old_conversation_keeps_its_title_when_opened()
    {
        using var env = new TestEnv();
        var start = DateTimeOffset.Now.AddDays(-30);
        env.Db.SaveConversation("old", "Tax return", [new(ChatRole.User, "hi")], start);
        // More than the 200 the list shows.
        for (var i = 0; i < 205; i++)
        {
            env.Db.SaveConversation($"n{i}", $"Newer {i}", [new(ChatRole.User, "x")], DateTimeOffset.Now);
        }
        Assert.DoesNotContain(env.Db.ListConversations(), c => c.Id == "old");
        var c = new Conversations(env.Db).Get("old");
        Assert.Equal("Tax return", c.Title);
        Assert.Equal(start.ToUnixTimeSeconds(), c.Created.ToUnixTimeSeconds());
        Assert.Null(env.Db.GetConversation("never-saved"));
    }

    [Fact]
    public void Replacing_a_fact_without_a_conversation_keeps_its_conversation()
    {
        using var env = new TestEnv();
        var store = new MemoryStore(env.Db);
        store.Remember("The user's car is blue.", "car colour", "c1");
        store.Remember("The user's car is red.", "car colour", null);
        var fact = Assert.Single(store.All());
        Assert.Contains("red", fact.Text);
        Assert.Equal("c1", fact.Conversation);
    }
}

public class SettingsSaveTests
{
    [Fact]
    public void Save_takes_the_colour_scheme_with_the_other_sections()
    {
        var live = new Starlight.Settings.AppSettings();
        var edited = new Starlight.Settings.AppSettings();
        edited.Appearance.Scheme = Starlight.Settings.ColourScheme.Crimson;
        edited.General.UserName = "Sam";
        live.TakeEditedSections(edited);
        Assert.Equal(Starlight.Settings.ColourScheme.Crimson, live.Appearance.Scheme);
        Assert.Equal("Sam", live.General.UserName);
    }
}
