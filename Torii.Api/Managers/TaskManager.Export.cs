using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Excel export (ClosedXML) of the time booked on a project's tasks between two days, both
/// included. Sheets: a summary, every entry, totals per user, totals per task.
/// </summary>
public partial class TaskManager
{
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>A generated workbook and its download name.</summary>
    public sealed record TimeExport(byte[] Content, string FileName);

    private const string DateFormat = "yyyy-mm-dd";
    private const string HoursFormat = "0.00";

    public async Task<TimeExport> ExportTimeAsync(
        string projectCode, DateOnly from, DateOnly to, long userId, CancellationToken ct = default)
    {
        if (from > to)
            throw new ValidationException(
                new Dictionary<string, string[]> { ["from"] = ["The start date must not be after the end date."] });

        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var projectName = await _dbContext.Projects
            .Where(p => p.Id == project.Id)
            .Select(p => p.Name)
            .FirstAsync(ct);
        var tree = await LoadTreeAsync(project.Id, ct);

        var entries = await _dbContext.TimeEntries
            .AsNoTracking()
            .Where(e => !e.IsDeleted && !e.ProjectTask.IsDeleted && e.ProjectTask.ProjectId == project.Id
                        && e.WorkDate >= from && e.WorkDate <= to)
            .OrderBy(e => e.WorkDate).ThenBy(e => e.User.DisplayName).ThenBy(e => e.Id)
            .Select(e => new
            {
                e.WorkDate,
                User = e.User.DisplayName,
                e.ProjectTaskId,
                TaskCode = e.ProjectTask.Code,
                TaskTitle = e.ProjectTask.Title,
                Category = e.ProjectTask.Category.Name,
                e.ProjectTask.Status,
                e.ProjectTask.EstimatedMinutes,
                e.Minutes,
                e.Comment,
            })
            .ToListAsync(ct);

        string PathOf(long taskId) => string.Join(" / ", tree.AncestorsOf(taskId).Select(a => a.Title));

        using var workbook = new XLWorkbook();

        // Summary
        var summary = workbook.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = "Time export";
        summary.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        var facts = new (string Label, XLCellValue Value)[]
        {
            ("Project", $"{projectCode} — {projectName}"),
            ("From", from.ToDateTime(TimeOnly.MinValue)),
            ("To", to.ToDateTime(TimeOnly.MinValue)),
            ("Entries", entries.Count),
            ("Total (h)", entries.Sum(e => e.Minutes) / 60.0),
            ("Exported at (UTC)", DateTime.UtcNow),
        };
        for (var i = 0; i < facts.Length; i++)
        {
            summary.Cell(i + 3, 1).Value = facts[i].Label;
            summary.Cell(i + 3, 1).Style.Font.SetBold();
            summary.Cell(i + 3, 2).Value = facts[i].Value;
        }
        summary.Cell(4, 2).Style.DateFormat.Format = DateFormat;
        summary.Cell(5, 2).Style.DateFormat.Format = DateFormat;
        summary.Cell(7, 2).Style.NumberFormat.Format = HoursFormat;
        summary.Cell(8, 2).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
        summary.Column(2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        summary.Columns().AdjustToContents();

        // Every entry
        var sheet = workbook.Worksheets.Add("Time entries");
        WriteHeader(sheet, "Date", "User", "Task", "Title", "Path", "Category", "Status", "Hours", "Minutes", "Comment");
        var row = 2;
        foreach (var e in entries)
        {
            sheet.Cell(row, 1).Value = e.WorkDate.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, 2).Value = e.User;
            sheet.Cell(row, 3).Value = e.TaskCode;
            sheet.Cell(row, 4).Value = e.TaskTitle;
            sheet.Cell(row, 5).Value = PathOf(e.ProjectTaskId);
            sheet.Cell(row, 6).Value = e.Category;
            sheet.Cell(row, 7).Value = e.Status.ToString();
            sheet.Cell(row, 8).Value = e.Minutes / 60.0;
            sheet.Cell(row, 9).Value = e.Minutes;
            sheet.Cell(row, 10).Value = e.Comment ?? "";
            row++;
        }
        sheet.Column(1).Style.DateFormat.Format = DateFormat;
        sheet.Column(8).Style.NumberFormat.Format = HoursFormat;
        WriteTotal(sheet, row, sumColumns: [8, 9]);
        FinishTable(sheet, row);

        // Per user
        var byUser = workbook.Worksheets.Add("By user");
        WriteHeader(byUser, "User", "Entries", "Hours", "Minutes");
        row = 2;
        foreach (var group in entries.GroupBy(e => e.User).OrderByDescending(g => g.Sum(e => e.Minutes)))
        {
            var minutes = group.Sum(e => e.Minutes);
            byUser.Cell(row, 1).Value = group.Key;
            byUser.Cell(row, 2).Value = group.Count();
            byUser.Cell(row, 3).Value = minutes / 60.0;
            byUser.Cell(row, 4).Value = minutes;
            row++;
        }
        byUser.Column(3).Style.NumberFormat.Format = HoursFormat;
        WriteTotal(byUser, row, sumColumns: [2, 3, 4]);
        FinishTable(byUser, row);

        // Per task (time booked on the task itself during the period)
        var byTask = workbook.Worksheets.Add("By task");
        WriteHeader(byTask, "Task", "Title", "Path", "Category", "Status", "Estimate (h)", "Hours", "Minutes");
        row = 2;
        foreach (var group in entries.GroupBy(e => e.ProjectTaskId).OrderBy(g => g.First().TaskCode))
        {
            var first = group.First();
            var minutes = group.Sum(e => e.Minutes);
            byTask.Cell(row, 1).Value = first.TaskCode;
            byTask.Cell(row, 2).Value = first.TaskTitle;
            byTask.Cell(row, 3).Value = PathOf(group.Key);
            byTask.Cell(row, 4).Value = first.Category;
            byTask.Cell(row, 5).Value = first.Status.ToString();
            if (first.EstimatedMinutes is { } estimate)
                byTask.Cell(row, 6).Value = estimate / 60.0;
            byTask.Cell(row, 7).Value = minutes / 60.0;
            byTask.Cell(row, 8).Value = minutes;
            row++;
        }
        byTask.Column(6).Style.NumberFormat.Format = HoursFormat;
        byTask.Column(7).Style.NumberFormat.Format = HoursFormat;
        WriteTotal(byTask, row, sumColumns: [7, 8]);
        FinishTable(byTask, row);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return new TimeExport(stream.ToArray(), $"{projectCode}_time_{from:yyyy-MM-dd}_{to:yyyy-MM-dd}.xlsx");
    }

    private static void WriteHeader(IXLWorksheet sheet, params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++)
            sheet.Cell(1, i + 1).Value = titles[i];
        var header = sheet.Row(1).Cells(1, titles.Length);
        header.Style.Font.SetBold();
        header.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#F0F0F0"));
        header.Style.Border.SetBottomBorder(XLBorderStyleValues.Thin);
    }

    /// <summary>"Total" row under the data, with SUM formulas (rows 2 to <paramref name="row"/> − 1).</summary>
    private static void WriteTotal(IXLWorksheet sheet, int row, int[] sumColumns)
    {
        sheet.Cell(row, 1).Value = "Total";
        foreach (var column in sumColumns)
        {
            var letter = XLHelper.GetColumnLetterFromNumber(column);
            sheet.Cell(row, column).FormulaA1 = row > 2 ? $"SUM({letter}2:{letter}{row - 1})" : "0";
        }
        var total = sheet.Row(row);
        total.Style.Font.SetBold();
        total.Style.Border.SetTopBorder(XLBorderStyleValues.Thin);
    }

    /// <summary>Frozen header, filters on the data rows, readable column widths.</summary>
    private static void FinishTable(IXLWorksheet sheet, int totalRow)
    {
        sheet.SheetView.FreezeRows(1);
        var lastColumn = sheet.LastColumnUsed()!.ColumnNumber();
        sheet.Range(1, 1, Math.Max(1, totalRow - 1), lastColumn).SetAutoFilter();
        sheet.Columns().AdjustToContents(1, totalRow, 8, 60);
    }
}
