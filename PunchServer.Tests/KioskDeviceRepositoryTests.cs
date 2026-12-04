using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class KioskDeviceRepositoryTests
{
    [Fact]
    public void UpsertKioskDevice_InsertsThenUpdatesSameDeviceWithoutDuplicating()
    {
        using var repo = new PunchRepository();
        var deviceId = UniqueId("kiosk");
        var firstSeen = new DateTime(2026, 8, 7, 8, 0, 0, DateTimeKind.Utc);
        var updatedSeen = new DateTime(2026, 8, 7, 8, 5, 0, DateTimeKind.Utc);
        var device = new KioskDevice
        {
            DeviceId = $" {deviceId} ",
            DeviceName = "Old name",
            LastSeenAtUtc = firstSeen,
            LastIpAddress = "192.168.1.10",
            CurrentPage = "Idle",
            AppVersion = "1.0.0",
            LastError = "Old error",
            IsActive = true,
            CreatedAtUtc = firstSeen
        };

        repo.UpsertKioskDevice(device);
        var insertedId = device.Id;
        repo.UpsertKioskDevice(new KioskDevice
        {
            DeviceId = deviceId,
            DeviceName = "Front desk",
            LastSeenAtUtc = updatedSeen,
            LastIpAddress = "192.168.1.11",
            CurrentPage = "Punch",
            AppVersion = "1.0.1",
            LastError = string.Empty,
            IsActive = true
        });

        var stored = repo.GetKioskDeviceByDeviceId(deviceId);
        var matchingRows = repo.GetKioskDevices().Where(d => d.DeviceId == deviceId).ToList();

        Assert.NotNull(stored);
        Assert.Single(matchingRows);
        Assert.Equal(insertedId, stored!.Id);
        Assert.Equal("Front desk", stored.DeviceName);
        Assert.Equal("192.168.1.11", stored.LastIpAddress);
        Assert.Equal("Punch", stored.CurrentPage);
        Assert.Equal("1.0.1", stored.AppVersion);
        Assert.True(string.IsNullOrEmpty(stored.LastError));
        Assert.Equal(firstSeen.ToUniversalTime(), stored.CreatedAtUtc.ToUniversalTime());
        Assert.NotNull(stored.UpdatedAtUtc);
    }

    [Fact]
    public void KioskStatus_ExcludesInactiveDeviceFromOnlineCounts()
    {
        var now = new DateTime(2026, 8, 7, 12, 0, 0, DateTimeKind.Utc);
        var settings = new AdministrationSettings { KioskOfflineThresholdMinutes = 5 };
        var devices = new[]
        {
            new KioskDevice { IsActive = true, LastSeenAtUtc = now.AddMinutes(-1) },
            new KioskDevice { IsActive = true, LastSeenAtUtc = now.AddMinutes(-4) },
            new KioskDevice { IsActive = true, LastSeenAtUtc = now.AddMinutes(-6) },
            new KioskDevice { IsActive = false, LastSeenAtUtc = now }
        };

        var counts = devices
            .Select(d => NotificationDecisionService.GetKioskConnectionStatus(d, settings, now))
            .GroupBy(s => s)
            .ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(1, counts[KioskConnectionStatus.Online]);
        Assert.Equal(1, counts[KioskConnectionStatus.Delayed]);
        Assert.Equal(1, counts[KioskConnectionStatus.Offline]);
        Assert.Equal(1, counts[KioskConnectionStatus.Inactive]);
    }

    private static string UniqueId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}
