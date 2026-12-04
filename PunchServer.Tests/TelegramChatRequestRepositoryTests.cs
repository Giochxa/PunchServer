using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class TelegramChatRequestRepositoryTests
{
    [Fact]
    public void UpsertTelegramChatRequest_InsertsAndUpdatesSameChat()
    {
        using var repo = new PunchRepository();
        var chatId = UniqueChatId();
        var firstSeen = new DateTime(2026, 8, 7, 8, 0, 0, DateTimeKind.Utc);
        var lastSeen = new DateTime(2026, 8, 7, 9, 0, 0, DateTimeKind.Utc);

        repo.UpsertTelegramChatRequest(new TelegramChatRequest
        {
            ChatId = $" {chatId} ",
            ChatType = "private",
            Username = "old_user",
            FirstName = "Old",
            LastMessage = "/start",
            FirstSeenAtUtc = firstSeen,
            LastSeenAtUtc = firstSeen
        });
        repo.UpsertTelegramChatRequest(new TelegramChatRequest
        {
            ChatId = chatId,
            ChatType = "private",
            Username = "new_user",
            FirstName = "New",
            LastName = "Person",
            LastMessage = "/start again",
            LastSeenAtUtc = lastSeen
        });

        var stored = repo.GetTelegramChatRequestByChatId(chatId);
        var matchingRows = repo.GetTelegramChatRequests().Where(r => r.ChatId == chatId).ToList();

        Assert.NotNull(stored);
        Assert.Single(matchingRows);
        Assert.Equal("new_user", stored!.Username);
        Assert.Equal("New", stored.FirstName);
        Assert.Equal("Person", stored.LastName);
        Assert.Equal("/start again", stored.LastMessage);
        Assert.Equal(firstSeen.ToUniversalTime(), stored.FirstSeenAtUtc.ToUniversalTime());
        Assert.Equal(lastSeen.ToUniversalTime(), stored.LastSeenAtUtc.ToUniversalTime());
    }

    [Fact]
    public void UpsertTelegramChatRequest_PersistsApprovedStateAndAllowsRemovedChatToReappear()
    {
        using var repo = new PunchRepository();
        var chatId = UniqueChatId();
        var approvedAt = new DateTime(2026, 8, 7, 10, 0, 0, DateTimeKind.Utc);

        repo.UpsertTelegramChatRequest(new TelegramChatRequest { ChatId = chatId, ChatType = "private", LastMessage = "/start" });
        repo.UpsertTelegramChatRequest(new TelegramChatRequest { ChatId = chatId, ChatType = "private", IsApproved = true, ApprovedAtUtc = approvedAt });
        var approved = repo.GetTelegramChatRequestByChatId(chatId);

        repo.UpsertTelegramChatRequest(new TelegramChatRequest { ChatId = chatId, ChatType = "private", IsApproved = false, LastMessage = "/start" });
        var reappeared = repo.GetTelegramChatRequestByChatId(chatId);

        Assert.NotNull(approved);
        Assert.True(approved!.IsApproved);
        Assert.Equal(approvedAt, approved.ApprovedAtUtc?.ToUniversalTime());
        Assert.NotNull(reappeared);
        Assert.False(reappeared!.IsApproved);
        Assert.Null(reappeared.ApprovedAtUtc);
        Assert.Equal("/start", reappeared.LastMessage);
    }

    private static string UniqueChatId() => Random.Shared.Next(3_000_001, 4_000_000).ToString();
}
