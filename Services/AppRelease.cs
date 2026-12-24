using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services;

public static class AppRelease
{
    private static readonly Assembly App = typeof(AppRelease).Assembly;
    public static readonly DateTime BuiltUtc = DateTime.ParseExact(
        App.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "BuildUtc").Value!,
        "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    public static readonly string Version =
        $"{App.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]}+{App.ManifestModule.ModuleVersionId.ToString("N")[..8]}";

    public static List<AppStartupLog> History(IEnumerable<AppStartupLog> starts)
    {
        var releases = new List<AppStartupLog>();
        foreach (var start in starts.OrderBy(s => s.StartedAt).ThenBy(s => s.Id))
        {
            if (!string.IsNullOrEmpty(start.AppVersion) && start.AppVersion != releases.LastOrDefault()?.AppVersion)
                releases.Add(start);
        }
        releases.Reverse();
        return releases;
    }
}
