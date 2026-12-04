using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace PunchServerMVC.Services
{
    public class ClientNetworkInfoService
    {
        private static readonly TimeSpan DnsLookupTimeout = TimeSpan.FromMilliseconds(700);

        public string? FormatIpAddress(string? ipAddress)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                return ipAddress;

            if (!IPAddress.TryParse(ipAddress, out var parsedIpAddress))
                return ipAddress;

            if (parsedIpAddress.IsIPv4MappedToIPv6)
                parsedIpAddress = parsedIpAddress.MapToIPv4();

            var normalizedIpAddress = parsedIpAddress.ToString();
            return normalizedIpAddress == "::1" || normalizedIpAddress == "127.0.0.1"
                ? "localhost"
                : normalizedIpAddress;
        }

        public async Task<string?> ResolveHostNameAsync(HttpContext? httpContext)
        {
            var remoteIpAddress = httpContext?.Connection.RemoteIpAddress;
            if (remoteIpAddress == null)
                return null;

            if (remoteIpAddress.IsIPv4MappedToIPv6)
                remoteIpAddress = remoteIpAddress.MapToIPv4();

            if (IPAddress.IsLoopback(remoteIpAddress))
                return "localhost";

            try
            {
                var lookupTask = Dns.GetHostEntryAsync(remoteIpAddress);
                var completedTask = await Task.WhenAny(lookupTask, Task.Delay(DnsLookupTimeout));
                if (completedTask != lookupTask)
                    return null;

                var hostEntry = await lookupTask;
                return string.IsNullOrWhiteSpace(hostEntry.HostName)
                    ? null
                    : hostEntry.HostName;
            }
            catch
            {
                return null;
            }
        }
    }
}
