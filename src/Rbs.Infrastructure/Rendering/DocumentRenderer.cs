using System.Globalization;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Rbs.Application.Abstractions;
using Rbs.Application.Features.Bills;
using Rbs.Application.Features.Kitchen;
using Rbs.Application.Features.Reports;

namespace Rbs.Infrastructure.Rendering;

/// <summary>Invoices (PDF, ESC/POS), KOTs (ESC/POS) and report exports (PDF, Excel) — FR-BIL-03, 06, 08 and FR-RPT-05.</summary>
public sealed class DocumentRenderer : IDocumentRenderer
{
    private static readonly CultureInfo Num = CultureInfo.GetCultureInfo("en-IN");

    static DocumentRenderer() => QuestPDF.Settings.License = LicenseType.Community;

    private static string M(decimal v) => v.ToString("#,##0.00", Num);
    private static string Q(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    public RenderedFile InvoicePdf(InvoiceDto inv)
    {
        var pdf = Document.Create(doc => doc.Page(page =>
        {
            page.ContinuousSize(80, Unit.Millimetre);
            page.Margin(4, Unit.Millimetre);
            page.DefaultTextStyle(t => t.FontSize(8));
            page.Content().Column(col =>
            {
                col.Spacing(2);
                if (inv.IsCopy) col.Item().AlignCenter().Text($"COPY ({inv.PrintCount})").Bold();
                if (inv.Status == Domain.Enums.BillStatus.Void) col.Item().AlignCenter().Text("VOID").Bold().FontColor(Colors.Red.Darken2);
                col.Item().AlignCenter().Text(inv.OutletName).Bold().FontSize(11);
                if (!string.IsNullOrWhiteSpace(inv.OutletAddress)) col.Item().AlignCenter().Text(inv.OutletAddress);
                if (!string.IsNullOrWhiteSpace(inv.OutletPhone)) col.Item().AlignCenter().Text($"Phone: {inv.OutletPhone}");
                col.Item().AlignCenter().Text($"PAN/VAT No: {inv.OutletPan}");
                if (!string.IsNullOrWhiteSpace(inv.Header)) col.Item().AlignCenter().Text(inv.Header);
                col.Item().AlignCenter().Text("TAX INVOICE").Bold();
                col.Item().LineHorizontal(0.5f);
                col.Item().Text($"Invoice No: {inv.InvoiceNo}    FY: {inv.FiscalYear}");
                col.Item().Text($"Date: {inv.BillDateBs} BS / {inv.BillDateAd} AD");
                col.Item().Text($"Buyer: {inv.BuyerName ?? "-"}    PAN: {inv.BuyerPan ?? "-"}");
                col.Item().Text($"Order: {inv.OrderNo}{(inv.TableNo is null ? "" : "    Table: " + inv.TableNo)}");
                col.Item().LineHorizontal(0.5f);
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(c => { c.RelativeColumn(4); c.RelativeColumn(1); c.RelativeColumn(2); c.RelativeColumn(2); });
                    t.Header(h =>
                    {
                        h.Cell().Text("Item").Bold();
                        h.Cell().AlignRight().Text("Qty").Bold();
                        h.Cell().AlignRight().Text("Rate").Bold();
                        h.Cell().AlignRight().Text("Amount").Bold();
                    });
                    foreach (var l in inv.Lines)
                    {
                        t.Cell().Text(l.Name);
                        t.Cell().AlignRight().Text(Q(l.Quantity));
                        t.Cell().AlignRight().Text(M(l.Rate));
                        t.Cell().AlignRight().Text(M(l.Amount));
                    }
                });
                col.Item().LineHorizontal(0.5f);
                void Row(string label, decimal value, bool bold = false) => col.Item().Row(r =>
                {
                    var left = r.RelativeItem().Text(label);
                    var right = r.ConstantItem(70).AlignRight().Text(M(value));
                    if (bold) { left.Bold(); right.Bold(); }
                });
                Row("Subtotal", inv.SubTotal);
                if (inv.Discount != 0) Row("Discount", -inv.Discount);
                Row($"Service charge {inv.ServiceChargeRate:0.##}%", inv.ServiceCharge);
                Row("Taxable amount", inv.TaxableAmount);
                if (inv.ExemptAmount != 0) Row("Non-taxable amount", inv.ExemptAmount);
                Row($"VAT {inv.VatRate:0.##}%", inv.VatAmount);
                Row("Round-off", inv.RoundOff);
                Row($"Grand total ({inv.CurrencyCode})", inv.GrandTotal, bold: true);
                if (inv.Payments.Count > 0)
                {
                    col.Item().LineHorizontal(0.5f);
                    foreach (var p in inv.Payments)
                    {
                        Row($"Paid by {p.Method}", p.Amount);
                        if (p.Tendered.HasValue) Row("  Cash tendered", p.Tendered.Value);
                        if (p.Change is > 0) Row("  Change", p.Change.Value);
                    }
                }
                col.Item().LineHorizontal(0.5f);
                col.Item().Text($"Cashier: {inv.CashierName}");
                if (!string.IsNullOrWhiteSpace(inv.Footer)) col.Item().AlignCenter().Text(inv.Footer);
            });
        })).GeneratePdf();
        return new RenderedFile(pdf, "application/pdf", $"invoice-{inv.InvoiceNo}.pdf");
    }

    public RenderedFile InvoiceEscPos(InvoiceDto inv)
    {
        var p = new EscPos().Init().Center();
        if (inv.IsCopy) p.Bold(true).Line($"*** COPY ({inv.PrintCount}) ***").Bold(false);
        if (inv.Status == Domain.Enums.BillStatus.Void) p.Bold(true).Line("*** VOID ***").Bold(false);
        p.Large(true).Line(inv.OutletName).Large(false);
        if (!string.IsNullOrWhiteSpace(inv.OutletAddress)) p.Line(inv.OutletAddress);
        p.Line($"PAN/VAT No: {inv.OutletPan}");
        if (!string.IsNullOrWhiteSpace(inv.Header)) p.Line(inv.Header);
        p.Bold(true).Line("TAX INVOICE").Bold(false).Left().Rule();
        p.Line($"Invoice: {inv.InvoiceNo}  FY: {inv.FiscalYear}");
        p.Line($"Date: {inv.BillDateBs} BS / {inv.BillDateAd}");
        p.Line($"Buyer: {inv.BuyerName ?? "-"}  PAN: {inv.BuyerPan ?? "-"}");
        p.Line($"Order: {inv.OrderNo}{(inv.TableNo is null ? "" : "  Table: " + inv.TableNo)}").Rule();
        foreach (var l in inv.Lines) p.Pair($"{l.Name} x{Q(l.Quantity)} @{M(l.Rate)}", M(l.Amount));
        p.Rule().Pair("Subtotal", M(inv.SubTotal));
        if (inv.Discount != 0) p.Pair("Discount", M(-inv.Discount));
        p.Pair($"Service charge {inv.ServiceChargeRate:0.##}%", M(inv.ServiceCharge))
            .Pair("Taxable amount", M(inv.TaxableAmount));
        if (inv.ExemptAmount != 0) p.Pair("Non-taxable", M(inv.ExemptAmount));
        p.Pair($"VAT {inv.VatRate:0.##}%", M(inv.VatAmount)).Pair("Round-off", M(inv.RoundOff))
            .Bold(true).Pair("GRAND TOTAL", M(inv.GrandTotal)).Bold(false);
        foreach (var pay in inv.Payments)
        {
            p.Pair($"Paid by {pay.Method}", M(pay.Amount));
            if (pay.Change is > 0) p.Pair("  Change", M(pay.Change.Value));
        }
        p.Rule().Line($"Cashier: {inv.CashierName}");
        if (!string.IsNullOrWhiteSpace(inv.Footer)) p.Center().Line(inv.Footer);
        return new RenderedFile(p.Cut().ToArray(), "application/octet-stream", $"invoice-{inv.InvoiceNo}.bin");
    }

    /// <summary>KOT ticket in large type; cancellation KOTs print VOID (FR-ORD-06).</summary>
    public static byte[] KotEscPos(KotDto kot, DateTime localTime, int columns)
    {
        var p = new EscPos(columns).Init().Center().Bold(true);
        if (kot.IsCancellation) p.Large(true).Line("*** VOID ***").Large(false);
        p.Line(kot.StationName.ToUpperInvariant()).Bold(false).Large(true).Line($"KOT {kot.KotNo}").Large(false).Left();
        p.Line(kot.TableNo is null ? $"{kot.OrderType} - order {kot.OrderNo}" : $"Table {kot.TableNo} - order {kot.OrderNo}");
        p.Line($"Waiter: {kot.WaiterName ?? "-"}   {localTime:HH:mm}").Rule();
        p.Large(true);
        foreach (var i in kot.Items)
        {
            p.Line($"{Q(i.Quantity)} x {i.Name}");
            if (!string.IsNullOrWhiteSpace(i.SpecialInstructions)) p.Large(false).Line($"   * {i.SpecialInstructions}").Large(true);
        }
        return p.Large(false).Rule().Cut().ToArray();
    }

    public RenderedFile ReportPdf(ReportResult report)
    {
        var pdf = Document.Create(doc => doc.Page(page =>
        {
            page.Size(report.Columns.Count > 7 ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(12, Unit.Millimetre);
            page.DefaultTextStyle(t => t.FontSize(8));
            page.Header().Column(c =>
            {
                c.Item().Text(report.OutletName).Bold().FontSize(12);
                c.Item().Text(report.Title).FontSize(11);
                c.Item().Text(report.PeriodLabel).FontColor(Colors.Grey.Darken1);
            });
            page.Content().PaddingTop(8).Table(t =>
            {
                t.ColumnsDefinition(c => { foreach (var _ in report.Columns) c.RelativeColumn(); });
                t.Header(h =>
                {
                    foreach (var col in report.Columns)
                    {
                        var cell = h.Cell().BorderBottom(1).PaddingVertical(3);
                        (IsNumeric(col) ? cell.AlignRight() : cell).Text(col.Label).Bold();
                    }
                });
                foreach (var row in report.Rows.Append(report.Totals).Where(r => r is not null))
                    foreach (var col in report.Columns)
                    {
                        var cell = t.Cell().BorderBottom(0.25f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(2);
                        var text = (IsNumeric(col) ? cell.AlignRight() : cell).Text(Format(col, row!.GetValueOrDefault(col.Key)));
                        if (ReferenceEquals(row, report.Totals)) text.Bold();
                    }
            });
            page.Footer().AlignRight().Text(x => { x.Span("Page "); x.CurrentPageNumber(); x.Span(" of "); x.TotalPages(); });
        })).GeneratePdf();
        return new RenderedFile(pdf, "application/pdf", $"{report.Key}.pdf");
    }

    public RenderedFile ReportExcel(ReportResult report)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(report.Title.Length > 31 ? report.Title[..31] : report.Title);
        ws.Cell(1, 1).Value = report.OutletName;
        ws.Cell(2, 1).Value = report.Title;
        ws.Cell(3, 1).Value = report.PeriodLabel;
        ws.Range(1, 1, 2, 1).Style.Font.Bold = true;
        for (var c = 0; c < report.Columns.Count; c++)
        {
            ws.Cell(5, c + 1).Value = report.Columns[c].Label;
            ws.Cell(5, c + 1).Style.Font.Bold = true;
        }
        var r = 6;
        foreach (var row in report.Rows.Append(report.Totals).Where(x => x is not null))
        {
            for (var c = 0; c < report.Columns.Count; c++)
            {
                var col = report.Columns[c];
                var cell = ws.Cell(r, c + 1);
                var v = row!.GetValueOrDefault(col.Key);
                switch (v)
                {
                    case decimal d: cell.Value = d; cell.Style.NumberFormat.Format = col.Type == "money" ? "#,##0.00" : "#,##0.###"; break;
                    case int i: cell.Value = i; break;
                    case null: break;
                    default: cell.Value = v.ToString(); break;
                }
                if (ReferenceEquals(row, report.Totals)) cell.Style.Font.Bold = true;
            }
            r++;
        }
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return new RenderedFile(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{report.Key}.xlsx");
    }

    private static bool IsNumeric(ReportColumn c) => c.Type is "money" or "number";

    private static string Format(ReportColumn col, object? v) => v switch
    {
        null => "",
        decimal d when col.Type == "money" => M(d),
        decimal d => d.ToString("#,##0.###", Num),
        int i => i.ToString("N0", Num),
        _ => v.ToString() ?? "",
    };
}
