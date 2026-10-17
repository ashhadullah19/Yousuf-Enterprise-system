using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Yousuf_Enterprise_system.Models;

namespace Yousuf_Enterprise_system.Services;

// A report reduced to headers + typed cells, so the same data can be written as CSV, Excel or PDF.
// Cell values may be string, DateTime, decimal or null.
public class TabularReport
{
    public string Title { get; set; } = string.Empty;
    public string FileStem { get; set; } = "report";
    public List<string> Subtitles { get; set; } = new();
    public List<string> Headers { get; set; } = new();
    public List<object?[]> Rows { get; set; } = new();

    // Optional trailing row (e.g. totals), same width as Headers.
    public object?[]? Totals { get; set; }
}

public static class TabularReportExporter
{
    public const string CsvType = "text/csv";
    public const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string PdfType = "application/pdf";

    private static bool IsNumeric(object? v) => v is decimal;

    private static string Display(object? v) => v switch
    {
        null => "",
        DateTime d => d.ToString("dd-MMM-yyyy"),
        decimal m => m.ToString("N0"),
        _ => v.ToString() ?? ""
    };

    private static string CsvCell(object? v)
    {
        var text = v switch
        {
            null => "",
            DateTime d => d.ToString("yyyy-MM-dd"),
            decimal m => m.ToString("0.##", CultureInfo.InvariantCulture),
            _ => v.ToString() ?? ""
        };

        // Quote anything with a delimiter/quote/newline, and neutralise spreadsheet formulas
        // (a text cell starting = + - @ would otherwise run when the CSV is opened in Excel).
        if (v is string && text.Length > 0 && "=+-@".Contains(text[0]))
        {
            text = "'" + text;
        }

        return text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }

    public static byte[] ToCsv(TabularReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", report.Headers.Select(h => CsvCell(h))));
        foreach (var row in report.Rows)
        {
            sb.AppendLine(string.Join(",", row.Select(CsvCell)));
        }

        if (report.Totals is not null)
        {
            sb.AppendLine(string.Join(",", report.Totals.Select(CsvCell)));
        }

        // BOM so Excel opens non-ASCII names correctly.
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    public static byte[] ToXlsx(TabularReport report)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(report.Title.Length > 31 ? report.Title[..31] : report.Title);

        var rowNo = 1;
        sheet.Cell(rowNo, 1).Value = report.Title;
        sheet.Cell(rowNo, 1).Style.Font.Bold = true;
        sheet.Cell(rowNo, 1).Style.Font.FontSize = 14;
        rowNo++;
        foreach (var subtitle in report.Subtitles)
        {
            sheet.Cell(rowNo++, 1).Value = subtitle;
        }

        rowNo++;
        var headerRow = rowNo;
        for (var c = 0; c < report.Headers.Count; c++)
        {
            var cell = sheet.Cell(headerRow, c + 1);
            cell.Value = report.Headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#2F6F5E");
        }

        rowNo++;
        void WriteRow(object?[] values, bool bold)
        {
            for (var c = 0; c < values.Length; c++)
            {
                var cell = sheet.Cell(rowNo, c + 1);
                switch (values[c])
                {
                    case null:
                        break;
                    case DateTime d:
                        cell.Value = d;
                        cell.Style.DateFormat.Format = "dd-mmm-yyyy";
                        break;
                    case decimal m:
                        cell.Value = m;
                        cell.Style.NumberFormat.Format = "#,##0.##";
                        break;
                    default:
                        // Always stored as text, so a value like "=SUM(...)" can't become a formula.
                        cell.SetValue(values[c]!.ToString() ?? "");
                        break;
                }

                if (bold) cell.Style.Font.Bold = true;
            }

            rowNo++;
        }

        foreach (var row in report.Rows) WriteRow(row, false);
        if (report.Totals is not null) WriteRow(report.Totals, true);

        sheet.Columns().AdjustToContents();
        sheet.SheetView.FreezeRows(headerRow);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static byte[] ToPdf(TabularReport report, SystemSetting settings)
    {
        QuestPDF.Settings.License = LicenseType.Community;

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(30);
                page.DefaultTextStyle(x => x.FontSize(9));

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text(settings.CompanyName.ToUpperInvariant()).FontSize(20).Bold();
                    if (!string.IsNullOrWhiteSpace(settings.Address))
                    {
                        col.Item().AlignCenter().PaddingTop(1).Text(settings.Address).FontSize(9).FontColor(Colors.Grey.Darken1);
                    }

                    col.Item().AlignCenter().PaddingTop(8).Text(report.Title.ToUpperInvariant()).FontSize(12).Bold().Underline();
                    foreach (var subtitle in report.Subtitles)
                    {
                        col.Item().AlignCenter().PaddingTop(2).Text(subtitle).FontSize(9).FontColor(Colors.Grey.Darken2);
                    }
                });

                page.Content().PaddingTop(14).Table(table =>
                {
                    var rightAligned = report.Headers.Select((_, i) =>
                        report.Rows.Any(r => IsNumeric(r[i])) || (report.Totals is not null && IsNumeric(report.Totals[i]))).ToArray();

                    table.ColumnsDefinition(c =>
                    {
                        foreach (var _ in report.Headers) c.RelativeColumn();
                    });

                    table.Header(h =>
                    {
                        for (var i = 0; i < report.Headers.Count; i++)
                        {
                            var cell = h.Cell().Border(1).BorderColor(Colors.Black).Background(Colors.Grey.Darken3).Padding(4);
                            (rightAligned[i] ? cell.AlignRight() : cell).Text(report.Headers[i]).Bold().FontSize(8).FontColor(Colors.White);
                        }
                    });

                    void WriteCells(object?[] values, string background, bool bold)
                    {
                        for (var i = 0; i < values.Length; i++)
                        {
                            var cell = table.Cell().Border(1).BorderColor(Colors.Grey.Lighten2).Background(background).Padding(4);
                            var text = (rightAligned[i] ? cell.AlignRight() : cell).Text(Display(values[i])).FontSize(8);
                            if (bold) text.Bold();
                        }
                    }

                    if (report.Rows.Count == 0)
                    {
                        table.Cell().ColumnSpan((uint)report.Headers.Count).Border(1).BorderColor(Colors.Grey.Lighten2)
                            .Padding(8).AlignCenter().Text("No records match these filters.").FontSize(8);
                        return;
                    }

                    for (var r = 0; r < report.Rows.Count; r++)
                    {
                        WriteCells(report.Rows[r], r % 2 == 1 ? Colors.Grey.Lighten4 : Colors.White, false);
                    }

                    if (report.Totals is not null)
                    {
                        WriteCells(report.Totals, Colors.Grey.Lighten3, true);
                    }
                });

                page.Footer().PaddingTop(10).Row(row =>
                {
                    row.RelativeItem().Text(text =>
                    {
                        text.Span("Page ").FontSize(8).FontColor(Colors.Grey.Darken1);
                        text.CurrentPageNumber().FontSize(8).FontColor(Colors.Grey.Darken1);
                        text.Span(" of ").FontSize(8).FontColor(Colors.Grey.Darken1);
                        text.TotalPages().FontSize(8).FontColor(Colors.Grey.Darken1);
                    });
                    row.RelativeItem().AlignRight().Text($"{report.Rows.Count} record{(report.Rows.Count == 1 ? "" : "s")} · Generated {DateTime.Now:dd-MMM-yyyy hh:mm tt}")
                        .FontSize(8).FontColor(Colors.Grey.Darken1);
                });
            });
        }).GeneratePdf();
    }
}
