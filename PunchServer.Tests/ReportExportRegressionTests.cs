using System.Runtime.CompilerServices;

namespace PunchServer.Tests;

public class ReportExportRegressionTests
{
    [Fact]
    public void SalaryExportView_IncludesActualPunchColumnsAtTheEnd()
    {
        var view = File.ReadAllText(ProjectFile(["Views", "Reports", "MonthlyPunchReport.cshtml"]));

        var activeIndex = view.IndexOf("<td>@row.Active</td>", StringComparison.Ordinal);
        var releaseIndex = view.IndexOf("<td>@row.Release</td>", StringComparison.Ordinal);
        var actualInIndex = view.IndexOf("row.ActualPunchIn?.ToString(\"dd.MM.yyyy HH:mm:ss\")", StringComparison.Ordinal);
        var actualOutIndex = view.IndexOf("row.ActualPunchOut?.ToString(\"dd.MM.yyyy HH:mm:ss\")", StringComparison.Ordinal);

        Assert.True(activeIndex > 0);
        Assert.True(releaseIndex > activeIndex);
        Assert.True(actualInIndex > releaseIndex);
        Assert.True(actualOutIndex > actualInIndex);
        Assert.Contains("row.ActualPunchIn?.ToString(\"dd.MM.yyyy HH:mm:ss\")", view);
        Assert.Contains("row.ActualPunchOut?.ToString(\"dd.MM.yyyy HH:mm:ss\")", view);
    }

    [Fact]
    public void SalaryExportView_WiresExportButtonToSalaryTable()
    {
        var view = File.ReadAllText(ProjectFile(["Views", "Reports", "MonthlyPunchReport.cshtml"]));

        Assert.Contains("id=\"salaryExportBtn\"", view);
        Assert.Contains("id=\"salaryExportTable\"", view);
        Assert.Contains("XLSX.utils.table_to_sheet(table", view);
        Assert.Contains("XLSX.writeFile(workbook", view);
    }

    [Fact]
    public void SalaryExportNightShiftEndRow_DoesNotCopyActualPunchColumns()
    {
        var controller = File.ReadAllText(ProjectFile(["Controllers", "ReportsController.cs"]));

        Assert.Contains("row.ActualPunchIn = actualPunches.In;", controller);
        Assert.Contains("row.ActualPunchOut = actualPunches.Out;", controller);

        var endRowBlockStart = controller.IndexOf("var endRow = CreateSalaryBaseRow", StringComparison.Ordinal);
        Assert.True(endRowBlockStart > 0);

        var endRowBlockEnd = controller.IndexOf("employeeRows.Add(endRow);", endRowBlockStart, StringComparison.Ordinal);
        Assert.True(endRowBlockEnd > endRowBlockStart);

        var endRowBlock = controller.Substring(endRowBlockStart, endRowBlockEnd - endRowBlockStart);
        Assert.DoesNotContain("ActualPunchIn", endRowBlock);
        Assert.DoesNotContain("ActualPunchOut", endRowBlock);
    }

    private static string ProjectFile(string[] parts, [CallerFilePath] string sourceFile = "")
    {
        var directory = FindProjectDirectory(new FileInfo(sourceFile).Directory) ??
                        FindProjectDirectory(new DirectoryInfo(Directory.GetCurrentDirectory())) ??
                        FindProjectDirectory(new DirectoryInfo(AppContext.BaseDirectory));

        Assert.NotNull(directory);
        return Path.Combine(new[] { directory!.FullName }.Concat(parts).ToArray());
    }

    private static DirectoryInfo? FindProjectDirectory(DirectoryInfo? directory)
    {
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "PunchServer.csproj")))
            directory = directory.Parent;

        return directory;
    }
}
