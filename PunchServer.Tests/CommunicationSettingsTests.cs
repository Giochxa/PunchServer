using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class CommunicationSettingsTests
{
    [Fact]
    public void TelegramSettingsAreUsable_RequiresTokenAndAtLeastOneChatId()
    {
        Assert.False(KioskTelegramSender.TelegramSettingsAreUsable(new AdministrationSettings
        {
            TelegramBotToken = "token"
        }));

        Assert.True(KioskTelegramSender.TelegramSettingsAreUsable(new AdministrationSettings
        {
            TelegramBotToken = "token",
            TelegramChatIds = "123"
        }));
    }

    [Fact]
    public void GetChatIds_TrimsSplitsAndDeduplicatesIds()
    {
        var settings = new AdministrationSettings
        {
            TelegramChatIds = " 123,456;123\r\n789\n "
        };

        var chatIds = KioskTelegramSender.GetChatIds(settings);

        Assert.Equal(["123", "456", "789"], chatIds);
    }

    [Fact]
    public void MailSettingsAreUsable_RequiresHostPortAndFromEmail()
    {
        Assert.False(KioskMailSender.MailSettingsAreUsable(new AdministrationSettings
        {
            SmtpHost = "smtp.gmail.com",
            SmtpPort = 587
        }));

        Assert.True(KioskMailSender.MailSettingsAreUsable(new AdministrationSettings
        {
            SmtpHost = "smtp.gmail.com",
            SmtpPort = 587,
            SmtpFromEmail = "clockit@example.com"
        }));
    }

    [Fact]
    public void GetDisplayName_UsesOverrideWhenPresent()
    {
        var device = new KioskDevice
        {
            DeviceName = "sdk_gphone64_x86_64",
            DisplayNameOverride = "Front door"
        };

        Assert.Equal("Front door", KioskMailSender.GetDisplayName(device));
    }
}

[Collection(LiteDbRepositoryTestCollection.Name)]
public class CommunicationRecipientRepositoryTests
{
    [Fact]
    public void GetRecipientEmails_ReturnsSelectedEmployeesWithEmailOnly()
    {
        using var repo = new PunchRepository();
        var withEmail = NewEmployee("recipient.with@example.com");
        var withoutEmail = NewEmployee(null);
        var notSelected = NewEmployee("recipient.notselected@example.com");
        repo.AddEmployee(withEmail);
        repo.AddEmployee(withoutEmail);
        repo.AddEmployee(notSelected);

        try
        {
            var settings = new AdministrationSettings
            {
                KioskOfflineNotificationRecipientEmployeeIds = $"{withEmail.Id},{withoutEmail.Id}"
            };

            var recipients = KioskMailSender.GetRecipientEmails(repo, settings);

            Assert.Equal(["recipient.with@example.com"], recipients);
        }
        finally
        {
            DeleteIfInserted(repo, withEmail);
            DeleteIfInserted(repo, withoutEmail);
            DeleteIfInserted(repo, notSelected);
        }
    }

    private static Employee NewEmployee(string? email)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        return new Employee
        {
            FullName = $"Recipient {suffix}",
            PersonalId = $"P{suffix}",
            UniqueId = $"U{suffix}",
            Email = email,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static void DeleteIfInserted(PunchRepository repo, Employee employee)
    {
        if (employee.Id > 0)
            repo.DeleteEmployee(employee.Id);
    }
}
