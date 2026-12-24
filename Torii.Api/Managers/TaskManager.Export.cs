using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Exceptions;

namespace Torii.Api.Managers;

/// <summary>
/// Excel export (ClosedXML) of the time booked on a project between two days, both included:
/// one sheet with a line per root task and per day it has time on (its subtasks' time rolled
/// up), with its estimate (on its first line only) and the time really spent that day, in hours
/// and in days.
/// </summary>
public partial class TaskManager
{
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Length of a work day, to convert hours to days.</summary>
    public const double HoursPerDay = 7;

    /// <summary>A generated workbook and its download name.</summary>
    public sealed record TimeExport(byte[] Content, string FileName);

    private const string NumberFormat = "0.00";
    private const string DateFormat = "dd/mm/yyyy";

    public async Task<TimeExport> ExportTimeAsync(
        string projectCode, DateOnly from, DateOnly to, long userId, CancellationToken ct = default)
    {
        if (from > to)
            throw new ValidationException(
                new Dictionary<string, string[]> { ["from"] = ["The start date must not be after the end date."] });

        var project = await projects.GetScopeAsync(projectCode, ct);
        var projectName = await _dbContext.Projects
            .Where(p => p.Id == project.Id)
            .Select(p => p.Name)
            .FirstAsync(ct);
        var tree = await LoadTreeAsync(project.Id, ct);

        // Time of the period per task and day, rolled up to the root task of each entry.
        var booked = await _dbContext.TimeEntries
            .Where(e => !e.IsDeleted && !e.ProjectTask.IsDeleted && e.ProjectTask.ProjectId == project.Id
                        && e.WorkDate >= from && e.WorkDate <= to)
            .GroupBy(e => new { e.ProjectTaskId, e.WorkDate })
            .Select(g => new { g.Key.ProjectTaskId, g.Key.WorkDate, Minutes = g.Sum(e => e.Minutes) })
            .ToListAsync(ct);
        var bookedByRootAndDay = new Dictionary<(long RootId, DateOnly Day), int>();
        foreach (var entry in booked)
        {
            var rootId = tree.AncestorsOf(entry.ProjectTaskId).FirstOrDefault()?.Id ?? entry.ProjectTaskId;
            var key = (rootId, entry.WorkDate);
            bookedByRootAndDay[key] = bookedByRootAndDay.GetValueOrDefault(key) + entry.Minutes;
        }

        var rootIds = bookedByRootAndDay.Keys.Select(k => k.RootId).Distinct().ToList();
        var roots = await LiveOf(project.Id)
            .AsNoTracking()
            .Where(t => t.ParentId == null && rootIds.Contains(t.Id))
            .Select(t => new
            {
                t.Id,
                t.Code,
                TicketNumber = t.Ticket == null
                    ? null
                    : t.Ticket.TenantTickets.Where(tt => tt.TenantId == t.TenantId).Select(tt => tt.Number).FirstOrDefault(),
                t.Title,
                t.FolderId,
                t.Position,
                Category = t.Category.Name,
                t.Status,
                t.EstimatedMinutes,
            })
            .ToDictionaryAsync(t => t.Id, ct);

        // Same day: tasks in the list view order (folders depth-first, then the tasks without folder).
        var folders = await _dbContext.TaskFolders
            .AsNoTracking()
            .Where(f => f.ProjectId == project.Id && !f.IsDeleted)
            .Select(f => new { f.Id, f.ParentId, f.Position })
            .ToListAsync(ct);
        var folderRank = new Dictionary<long, int>();
        void Walk(long? parentId)
        {
            foreach (var folder in folders.Where(f => f.ParentId == parentId).OrderBy(f => f.Position).ThenBy(f => f.Id))
            {
                folderRank[folder.Id] = folderRank.Count;
                Walk(folder.Id);
            }
        }
        Walk(null);
        int RankOf(long? folderId) => folderId is { } id && folderRank.TryGetValue(id, out var rank) ? rank : int.MaxValue;

        var lines = bookedByRootAndDay
            .Where(b => roots.ContainsKey(b.Key.RootId))
            .Select(b => (Task: roots[b.Key.RootId], b.Key.Day, Minutes: b.Value))
            .OrderBy(l => l.Day)
            .ThenBy(l => RankOf(l.Task.FolderId))
            .ThenBy(l => l.Task.Position)
            .ThenBy(l => l.Task.Id)
            .ToList();

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Tasks");

        sheet.Cell(1, 1).Value = $"{projectCode} — {projectName}";
        sheet.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        sheet.Cell(2, 1).Value =
            $"Time booked from {from:dd/MM/yyyy} to {to:dd/MM/yyyy} · 1 day = {HoursPerDay} h · "
            + "the estimate is shown on the first line of each task";
        sheet.Cell(2, 1).Style.Font.SetFontColor(XLColor.Gray);

        const int headerRow = 4;
        string[] titles =
        [
            "Date", "Task", "Ticket", "Title", "Category", "Status",
            "Estimate (h)", "Estimate (d)", "Real (h)", "Real (d)",
        ];
        // First of the four number columns (estimate h / d, real h / d).
        const int firstNumberColumn = 7;
        for (var i = 0; i < titles.Length; i++)
            sheet.Cell(headerRow, i + 1).Value = titles[i];
        var header = sheet.Row(headerRow).Cells(1, titles.Length);
        header.Style.Font.SetBold();
        header.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#F0F0F0"));
        header.Style.Border.SetBottomBorder(XLBorderStyleValues.Thin);

        var row = headerRow + 1;
        // Time already listed per task, to show the estimate once and flag the overtime.
        var cumulated = new Dictionary<long, int>();
        foreach (var (task, day, minutes) in lines)
        {
            var isFirstLine = !cumulated.ContainsKey(task.Id);
            cumulated[task.Id] = cumulated.GetValueOrDefault(task.Id) + minutes;

            var realHours = minutes / 60.0;
            sheet.Cell(row, 1).Value = day.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, 2).Value = task.Code;
            sheet.Cell(row, 3).Value = task.TicketNumber ?? "";
            sheet.Cell(row, 4).Value = task.Title;
            sheet.Cell(row, 5).Value = task.Category;
            sheet.Cell(row, 6).Value = task.Status.ToString();
            if (isFirstLine && task.EstimatedMinutes is { } estimate)
            {
                sheet.Cell(row, firstNumberColumn).Value = estimate / 60.0;
                sheet.Cell(row, firstNumberColumn + 1).Value = estimate / 60.0 / HoursPerDay;
            }
            sheet.Cell(row, firstNumberColumn + 2).Value = realHours;
            sheet.Cell(row, firstNumberColumn + 3).Value = realHours / HoursPerDay;
            // The task's time so far exceeds its estimate: highlighted.
            if (task.EstimatedMinutes is { } budget && cumulated[task.Id] > budget)
                sheet.Range(row, firstNumberColumn + 2, row, firstNumberColumn + 3)
                    .Style.Font.SetFontColor(XLColor.FromHtml("#D93025"));
            row++;
        }

        sheet.Cell(row, 1).Value = "Total";
        for (var column = firstNumberColumn; column < firstNumberColumn + 4; column++)
        {
            var letter = XLHelper.GetColumnLetterFromNumber(column);
            sheet.Cell(row, column).FormulaA1 = row > headerRow + 1 ? $"SUM({letter}{headerRow + 1}:{letter}{row - 1})" : "0";
        }
        var total = sheet.Row(row);
        total.Style.Font.SetBold();
        total.Style.Border.SetTopBorder(XLBorderStyleValues.Thin);

        sheet.Range(headerRow + 1, 1, Math.Max(headerRow + 1, row - 1), 1).Style.DateFormat.Format = DateFormat;
        sheet.Range(headerRow + 1, firstNumberColumn, row, firstNumberColumn + 3).Style.NumberFormat.Format = NumberFormat;
        sheet.Range(headerRow, 1, Math.Max(headerRow, row - 1), titles.Length).SetAutoFilter();
        sheet.SheetView.FreezeRows(headerRow);
        sheet.Columns(1, titles.Length).AdjustToContents(headerRow, row, 8, 60);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return new TimeExport(stream.ToArray(), $"{projectCode}_time_{from:yyyy-MM-dd}_{to:yyyy-MM-dd}.xlsx");
    }
}
