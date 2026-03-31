using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Memory;
using MyCrowSoft.Core.Security;
using MyCrowSoft.Core.Sessions;
using MyCrowSoft.Core.Channels;
using Xunit;

namespace MyCrowSoft.Tests;

public class MemoryTests
{
    [Fact]
    public async Task Store_and_recall_returns_relevant_entries()
    {
        var memory = new SqliteMemory("test.db");
        await memory.StoreAsync(new MemoryEntry { Key = "k1", Content = "The user likes coffee in the morning" });
        await memory.StoreAsync(new MemoryEntry { Key = "k2", Content = "The user has a meeting at 3pm" });
        await memory.StoreAsync(new MemoryEntry { Key = "k3", Content = "The user's favorite color is blue" });

        var results = await memory.RecallAsync("coffee morning");

        Assert.NotEmpty(results);
        Assert.Contains(results, r => r.Key == "k1");
    }

    [Fact]
    public async Task Clear_removes_all_entries()
    {
        var memory = new SqliteMemory("test.db");
        await memory.StoreAsync(new MemoryEntry { Key = "k1", Content = "hello" });
        await memory.ClearAsync();
        var results = await memory.ListAsync();

        Assert.Empty(results);
    }

    [Fact]
    public async Task Store_duplicate_key_overwrites()
    {
        var memory = new SqliteMemory("test.db");
        await memory.StoreAsync(new MemoryEntry { Key = "k1", Content = "version 1" });
        await memory.StoreAsync(new MemoryEntry { Key = "k1", Content = "version 2" });

        var results = await memory.ListAsync();
        Assert.Single(results);
        Assert.Equal("version 2", results[0].Content);
    }
}

public class SessionTests
{
    [Fact]
    public void AddMessage_and_GetHistory_works()
    {
        var session = new CrowSession("test", SessionType.Main, isMain: true);
        var msg = new CrowMessage
        {
            Id = "1",
            ConversationId = "conv1",
            SenderId = "user1",
            Channel = "telegram",
            Content = "Hello!",
        };

        session.AddMessage(msg);
        var history = session.GetHistory();

        Assert.Single(history);
        Assert.Equal("Hello!", history[0].Content);
    }

    [Fact]
    public void Reset_clears_history()
    {
        var session = new CrowSession("test", SessionType.Main, isMain: true);
        session.AddMessage(new CrowMessage
        {
            Id = "1", ConversationId = "c", SenderId = "u", Channel = "t", Content = "hi",
        });

        session.Reset();

        Assert.Empty(session.GetHistory());
    }

    [Fact]
    public void GetHistory_with_limit_returns_last_n()
    {
        var session = new CrowSession("test", SessionType.Main, isMain: true);
        for (int i = 0; i < 10; i++)
        {
            session.AddMessage(new CrowMessage
            {
                Id = i.ToString(), ConversationId = "c", SenderId = "u",
                Channel = "t", Content = $"Message {i}",
            });
        }

        var last3 = session.GetHistory(limit: 3);
        Assert.Equal(3, last3.Count);
        Assert.Equal("Message 7", last3[0].Content);
    }
}

public class SessionManagerTests
{
    [Fact]
    public void CreateSession_returns_new_session()
    {
        var mgr = new SessionManager();
        var session = mgr.CreateSession("telegram", "user123", SessionType.Main);

        Assert.NotNull(session);
        Assert.Equal("telegram:user123", session.SessionId);
        Assert.True(session.IsMain);
    }

    [Fact]
    public void CreateSession_returns_existing_for_same_key()
    {
        var mgr = new SessionManager();
        var s1 = mgr.CreateSession("telegram", "user123", SessionType.Main);
        var s2 = mgr.CreateSession("telegram", "user123", SessionType.Main);

        Assert.Same(s1, s2);
    }

    [Fact]
    public void ListSessions_returns_all()
    {
        var mgr = new SessionManager();
        mgr.CreateSession("telegram", "u1", SessionType.Main);
        mgr.CreateSession("discord", "u2", SessionType.Channel);

        Assert.Equal(2, mgr.ListSessions().Count);
    }
}

public class SecurityTests
{
    [Fact]
    public async Task Open_policy_always_authorizes()
    {
        var security = new CrowSecurity();
        var config = new ChannelConfig { DmPolicy = DmPolicy.Open };
        var msg = MakeMessage("random_user");

        var result = await security.AuthorizeAsync(msg, config);

        Assert.True(result.Authorized);
    }

    [Fact]
    public async Task Closed_policy_rejects_unknown_sender()
    {
        var security = new CrowSecurity();
        var config = new ChannelConfig { DmPolicy = DmPolicy.Closed, AllowFrom = ["allowed_user"] };
        var msg = MakeMessage("unknown_user");

        var result = await security.AuthorizeAsync(msg, config);

        Assert.False(result.Authorized);
    }

    [Fact]
    public async Task Pairing_policy_returns_code_for_unknown()
    {
        var security = new CrowSecurity();
        var config = new ChannelConfig { DmPolicy = DmPolicy.Pairing };
        var msg = MakeMessage("new_user");

        var result = await security.AuthorizeAsync(msg, config);

        Assert.False(result.Authorized);
        Assert.NotNull(result.PairingCode);
        Assert.Equal(6, result.PairingCode!.Length);
    }

    [Fact]
    public async Task Pairing_approve_adds_to_allowlist()
    {
        var security = new CrowSecurity();
        var config = new ChannelConfig { DmPolicy = DmPolicy.Pairing };
        var msg = MakeMessage("new_user");

        var result1 = await security.AuthorizeAsync(msg, config);
        Assert.False(result1.Authorized);

        var approved = await security.ApprovePairingAsync("telegram", result1.PairingCode!);
        Assert.True(approved);

        var result2 = await security.AuthorizeAsync(msg, config);
        Assert.True(result2.Authorized);
    }

    private static CrowMessage MakeMessage(string senderId) => new()
    {
        Id = "1",
        ConversationId = "conv",
        SenderId = senderId,
        Channel = "telegram",
        Content = "test",
    };
}
