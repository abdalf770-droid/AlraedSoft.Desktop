using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AlraedSoft.Desktop.Models;
using ClosedXML.Excel;

namespace AlraedSoft.Desktop.Services;

public enum ReceiptPaperFormat
{
    Thermal80mm,
    Thermal58mm,
    A4
}

public static class PrintAndExportService
{
    private static readonly StringFormat RtlFormat = new(StringFormatFlags.DirectionRightToLeft)
    {
        Alignment = StringAlignment.Near,
        LineAlignment = StringAlignment.Center
    };

    private static readonly StringFormat CenterFormat = new()
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center
    };

    private static readonly string[] Code128BPatterns =
    {
        "212222","222122","222221","121223","121322","131222","122213","122312","132212","221213",
        "221312","231212","112232","122132","122231","113222","123122","123221","223211","221132",
        "221231","213212","223112","312131","311222","321122","321221","312212","322112","322211",
        "212123","212321","232121","111323","131123","131321","112313","132113","132311","211313",
        "231113","231311","112133","112331","132131","113123","113321","133121","313121","211331",
        "231131","213113","213311","213131","311123","311321","331121","312113","312311","332111",
        "314111","221411","431111","111224","111422","121124","121421","141122","141221","112214",
        "112412","122114","122411","142112","142211","241211","221114","413111","241112","134111",
        "111242","121142","121241","114212","124112","124211","411212","421112","421211","212141",
        "214121","412121","111143","111341","131141","114113","114311","411113","411311","113141",
        "114131","311141","411131","211412","211214","211232","2331112"
    };

    // ==================== Excel / CSV / JSON ====================

    public static void ExportDataTableToExcel(DataTable table, string sheetName, string filePath)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        var ws = wb.Worksheets.Add(string.IsNullOrWhiteSpace(sheetName) ? "تقرير" : sheetName[..Math.Min(30, sheetName.Length)]);
        ws.RightToLeft = true;
        var inserted = ws.Cell(1, 1).InsertTable(table);
        inserted.Theme = XLTableTheme.TableStyleMedium2;
        ws.Columns().AdjustToContents();
        wb.SaveAs(filePath);
    }

    public static void ExportMultiSheetBackupExcel(Dictionary<string, DataTable> sheets, string filePath)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;
        foreach (var kv in sheets)
        {
            if (kv.Value.Columns.Count == 0) continue;
            var name = kv.Key[..Math.Min(30, kv.Key.Length)];
            var ws = wb.Worksheets.Add(name);
            ws.RightToLeft = true;
            ws.Cell(1, 1).InsertTable(kv.Value).Theme = XLTableTheme.TableStyleMedium2;
            ws.Columns().AdjustToContents();
        }
        wb.SaveAs(filePath);
    }

    public static void ExportDataTableToCsv(DataTable table, string filePath)
    {
        var sb = new StringBuilder();
        var cols = table.Columns.Cast<DataColumn>().Select(c => EscapeCsv(c.ColumnName));
        sb.AppendLine(string.Join(",", cols));
        foreach (DataRow row in table.Rows)
        {
            var vals = table.Columns.Cast<DataColumn>().Select(c => EscapeCsv(Convert.ToString(row[c]) ?? ""));
            sb.AppendLine(string.Join(",", vals));
        }
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string EscapeCsv(string val)
    {
        if (val.Contains('"') || val.Contains(',') || val.Contains('\n') || val.Contains('\r'))
            return $"\"{val.Replace("\"", "\"\"")}\"";
        return val;
    }

    public static DataTable DataGridViewToDataTable(DataGridView grid)
    {
        var dt = new DataTable();
        foreach (DataGridViewColumn col in grid.Columns)
        {
            if (col.Visible && col is not DataGridViewButtonColumn)
                dt.Columns.Add(col.HeaderText);
        }
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.IsNewRow) continue;
            var values = new List<object?>();
            foreach (DataGridViewColumn col in grid.Columns)
            {
                if (col.Visible && col is not DataGridViewButtonColumn)
                    values.Add(row.Cells[col.Index].Value);
            }
            dt.Rows.Add(values.ToArray());
        }
        return dt;
    }

    // ==================== Standalone Pure-C# PDF Exporter ====================

    public static void ExportBitmapsToPdf(List<Bitmap> pageBitmaps, string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        var offsets = new List<long>();
        void WriteAscii(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            fs.Write(bytes, 0, bytes.Length);
        }

        WriteAscii("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
        int pageCount = pageBitmaps.Count;

        // Object numbering:
        // 1 = Catalog, 2 = Pages, per page i: (3 + i*3)=Page, (4 + i*3)=Image, (5 + i*3)=Content
        offsets.Add(fs.Position); // 1
        WriteAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        offsets.Add(fs.Position); // 2
        var kids = string.Join(" ", Enumerable.Range(0, pageCount).Select(i => $"{3 + i * 3} 0 R"));
        WriteAscii($"2 0 obj\n<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>\nendobj\n");

        for (int i = 0; i < pageCount; i++)
        {
            var bmp = pageBitmaps[i];
            using var jpgMs = new MemoryStream();
            bmp.Save(jpgMs, ImageFormat.Jpeg);
            var jpgBytes = jpgMs.ToArray();

            double ptW = Math.Round(bmp.Width * 72.0 / 150.0, 2);
            double ptH = Math.Round(bmp.Height * 72.0 / 150.0, 2);
            string ptWStr = ptW.ToString("0.##", CultureInfo.InvariantCulture);
            string ptHStr = ptH.ToString("0.##", CultureInfo.InvariantCulture);

            int pageObj = 3 + i * 3;
            int imgObj = pageObj + 1;
            int cntObj = pageObj + 2;

            offsets.Add(fs.Position);
            WriteAscii($"{pageObj} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {ptWStr} {ptHStr}] /Resources << /XObject << /Im0 {imgObj} 0 R >> >> /Contents {cntObj} 0 R >>\nendobj\n");

            offsets.Add(fs.Position);
            WriteAscii($"{imgObj} 0 obj\n<< /Type /XObject /Subtype /Image /Width {bmp.Width} /Height {bmp.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpgBytes.Length} >>\nstream\n");
            fs.Write(jpgBytes, 0, jpgBytes.Length);
            WriteAscii("\nendstream\nendobj\n");

            string contentStream = $"q\n{ptWStr} 0 0 {ptHStr} 0 0 cm\n/Im0 Do\nQ\n";
            offsets.Add(fs.Position);
            WriteAscii($"{cntObj} 0 obj\n<< /Length {contentStream.Length} >>\nstream\n{contentStream}endstream\nendobj\n");
        }

        long xrefPos = fs.Position;
        WriteAscii($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets)
            WriteAscii($"{off:D10} 00000 n \n");

        WriteAscii($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF");
    }

    // ==================== ZATCA TLV & QR V4-L Matrix ====================

    public static string EncodeZatcaTlvBase64(string storeName, string taxNumber, string isoDate, double totalVal, double taxVal)
    {
        byte[] TlvTag(byte tag, byte[] val)
        {
            var res = new byte[2 + val.Length];
            res[0] = tag;
            res[1] = (byte)val.Length;
            Buffer.BlockCopy(val, 0, res, 2, val.Length);
            return res;
        }

        var p2 = TlvTag(2, Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(taxNumber) ? "000000000000000" : taxNumber.Trim()));
        var p3 = TlvTag(3, Encoding.UTF8.GetBytes(isoDate ?? ""));
        var p4 = TlvTag(4, Encoding.UTF8.GetBytes(totalVal.ToString("0.00", CultureInfo.InvariantCulture)));
        var p5 = TlvTag(5, Encoding.UTF8.GetBytes(taxVal.ToString("0.00", CultureInfo.InvariantCulture)));

        int fixedLen = p2.Length + p3.Length + p4.Length + p5.Length;
        int maxStoreBytes = Math.Max(4, 57 - 2 - fixedLen);

        string name = storeName ?? "";
        var nameBytes = Encoding.UTF8.GetBytes(name);
        while (nameBytes.Length > maxStoreBytes && name.Length > 1)
        {
            name = name[..^1];
            nameBytes = Encoding.UTF8.GetBytes(name);
        }

        var p1 = TlvTag(1, nameBytes);
        using var ms = new MemoryStream();
        ms.Write(p1); ms.Write(p2); ms.Write(p3); ms.Write(p4); ms.Write(p5);
        return Convert.ToBase64String(ms.ToArray());
    }

    public static void DrawZatcaQr(Graphics g, Rectangle dest, string payload)
    {
        var matrix = BuildQrVersion4L(payload);
        int size = 33;
        g.FillRectangle(Brushes.White, dest);
        using var borderPen = new Pen(Color.FromArgb(203, 213, 225), 1f);
        g.DrawRectangle(borderPen, dest);

        int inner = Math.Min(dest.Width, dest.Height) - 8;
        float modSize = inner / (float)size;
        float ox = dest.X + (dest.Width - modSize * size) / 2f;
        float oy = dest.Y + (dest.Height - modSize * size) / 2f;
        using var darkBrush = new SolidBrush(Color.FromArgb(15, 23, 42));

        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (matrix[r, c] == 1)
                    g.FillRectangle(darkBrush, ox + c * modSize, oy + r * modSize, modSize + 0.3f, modSize + 0.3f);
            }
        }
    }

    private static int[,] BuildQrVersion4L(string payload)
    {
        var bytes = Encoding.ASCII.GetBytes(payload.Length > 76 ? payload[..76] : payload);
        var exp = new int[512];
        var log = new int[256];
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            exp[i] = x;
            log[x] = i;
            x <<= 1;
            if ((x & 256) != 0) x ^= 0x11d;
        }
        for (int i = 255; i < 512; i++) exp[i] = exp[i - 255];

        int GfMul(int a, int b) => (a == 0 || b == 0) ? 0 : exp[log[a] + log[b]];

        var gen = new int[] { 1 };
        for (int r = 0; r < 20; r++)
        {
            var nextGen = new int[gen.Length + 1];
            for (int j = 0; j < gen.Length; j++)
            {
                nextGen[j] ^= gen[j];
                nextGen[j + 1] ^= GfMul(gen[j], exp[r]);
            }
            gen = nextGen;
        }

        var bits = new List<int>();
        void PushBits(int val, int len)
        {
            for (int b = len - 1; b >= 0; b--) bits.Add((val >> b) & 1);
        }
        PushBits(4, 4);
        PushBits(bytes.Length, 8);
        foreach (var b in bytes) PushBits(b, 8);
        for (int t = 0; t < 4 && bits.Count < 640; t++) bits.Add(0);
        while (bits.Count % 8 != 0) bits.Add(0);

        var dataCw = new List<int>();
        for (int k = 0; k < bits.Count; k += 8)
        {
            int cw = 0;
            for (int b = 0; b < 8; b++) cw = (cw << 1) | bits[k + b];
            dataCw.Add(cw);
        }
        int padIdx = 0;
        while (dataCw.Count < 80)
        {
            dataCw.Add(padIdx % 2 == 0 ? 0xec : 0x11);
            padIdx++;
        }

        var ec = new int[100];
        for (int i = 0; i < 80; i++) ec[i] = dataCw[i];
        for (int p = 0; p < 80; p++)
        {
            int factor = ec[p];
            if (factor != 0)
            {
                for (int q = 0; q < gen.Length; q++)
                    ec[p + q] ^= GfMul(gen[q], factor);
            }
        }
        var finalCw = new int[100];
        for (int i = 0; i < 80; i++) finalCw[i] = dataCw[i];
        for (int i = 80; i < 100; i++) finalCw[i] = ec[i];

        var stream = new List<int>(800);
        foreach (var c in finalCw)
            for (int b = 7; b >= 0; b--) stream.Add((c >> b) & 1);

        const int size = 33;
        var mod = new int[size, size];
        var res = new bool[size, size];

        void SetFn(int r, int c, bool v)
        {
            if (r >= 0 && r < size && c >= 0 && c < size)
            {
                mod[r, c] = v ? 1 : 0;
                res[r, c] = true;
            }
        }
        void DrawFinder(int r0, int c0)
        {
            for (int dr = -1; dr <= 7; dr++)
                for (int dc = -1; dc <= 7; dc++)
                {
                    int rr = r0 + dr, cc = c0 + dc;
                    if (rr < 0 || rr >= size || cc < 0 || cc >= size) continue;
                    bool inBox = dr is >= 0 and <= 6 && dc is >= 0 and <= 6;
                    bool dark = inBox && (dr == 0 || dr == 6 || dc == 0 || dc == 6 || (dr is >= 2 and <= 4 && dc is >= 2 and <= 4));
                    SetFn(rr, cc, dark);
                }
        }

        DrawFinder(0, 0);
        DrawFinder(0, size - 7);
        DrawFinder(size - 7, 0);

        for (int dr = -2; dr <= 2; dr++)
            for (int dc = -2; dc <= 2; dc++)
                SetFn(26 + dr, 26 + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);

        for (int i = 8; i < size - 8; i++)
        {
            SetFn(6, i, i % 2 == 0);
            SetFn(i, 6, i % 2 == 0);
        }
        SetFn(size - 8, 8, true);

        for (int i = 0; i < 9; i++) { res[8, i] = true; res[i, 8] = true; }
        for (int i = 0; i < 8; i++) { res[8, size - 1 - i] = true; res[size - 1 - i, 8] = true; }

        int bitIdx = 0, dir = -1;
        for (int col = size - 1; col >= 1; col -= 2)
        {
            if (col == 6) col--;
            for (int step = 0; step < size; step++)
            {
                int row = dir == -1 ? size - 1 - step : step;
                for (int sub = 0; sub < 2; sub++)
                {
                    int c = col - sub;
                    if (!res[row, c])
                    {
                        int bit = bitIdx < stream.Count ? stream[bitIdx++] : 0;
                        if ((row + c) % 2 == 0) bit ^= 1;
                        mod[row, c] = bit;
                    }
                }
            }
            dir *= -1;
        }

        const int fmt = 0x77c4;
        for (int i = 0; i < 15; i++)
        {
            int bit = (fmt >> (14 - i)) & 1;
            if (i < 6) mod[i, 8] = bit;
            else if (i < 8) mod[i + 1, 8] = bit;
            else mod[size - 15 + i, 8] = bit;

            if (i < 8) mod[8, size - 1 - i] = bit;
            else if (i < 9) mod[8, 7] = bit;
            else mod[8, 14 - i] = bit;
        }

        return mod;
    }

    // ==================== Code128B Painter ====================

    public static void DrawCode128Barcode(Graphics g, RectangleF area, string rawText)
    {
        var sb = new StringBuilder();
        foreach (char ch in rawText ?? "0001")
        {
            if (ch is >= ' ' and <= '~') sb.Append(ch);
            if (sb.Length >= 24) break;
        }
        string clean = sb.Length > 0 ? sb.ToString() : "0001";

        var codes = new List<int> { 104 }; // Start B
        int checksum = 104;
        for (int i = 0; i < clean.Length; i++)
        {
            int val = clean[i] - 32;
            codes.Add(val);
            checksum += val * (i + 1);
        }
        codes.Add(checksum % 103);
        codes.Add(106); // Stop

        var pattern = string.Concat(codes.Select(c => Code128BPatterns[c]));
        int totalUnits = pattern.Sum(c => c - '0');
        float unitW = area.Width / Math.Max(1, totalUnits);
        float x = area.X;

        using var barBrush = new SolidBrush(Color.FromArgb(15, 23, 42));
        for (int i = 0; i < pattern.Length; i++)
        {
            float w = (pattern[i] - '0') * unitW;
            if (i % 2 == 0)
                g.FillRectangle(barBrush, x, area.Y, Math.Max(0.7f, w), area.Height);
            x += w;
        }
    }

    // ==================== Receipt Print / Preview / PDF ====================

    public static void PreviewOrPrintReceipt(ReceiptDocumentData doc, StoreSettings store, ReceiptPaperFormat fmt, string? savePdfPath = null)
    {
        if (savePdfPath is not null)
        {
            int wPx = fmt == ReceiptPaperFormat.A4 ? 1240 : fmt == ReceiptPaperFormat.Thermal58mm ? 340 : 480;
            int hPx = fmt == ReceiptPaperFormat.A4 ? 1754 : Math.Max(820, 620 + doc.Items.Count * 58);
            using var bmp = new Bitmap(wPx, hPx);
            bmp.SetResolution(150, 150);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.White);
                RenderReceiptGraphics(g, new Rectangle(0, 0, wPx, hPx), doc, store, fmt, scaleFont: fmt == ReceiptPaperFormat.A4 ? 1.35f : 1.05f);
            }
            ExportBitmapsToPdf(new List<Bitmap> { bmp }, savePdfPath);
            return;
        }

        using var pd = new PrintDocument();
        pd.DocumentName = $"فاتورة {doc.ReceiptNumber}";
        if (fmt == ReceiptPaperFormat.Thermal80mm)
            pd.DefaultPageSettings.PaperSize = new PaperSize("Thermal80mm", 315, Math.Max(550, 420 + doc.Items.Count * 36));
        else if (fmt == ReceiptPaperFormat.Thermal58mm)
            pd.DefaultPageSettings.PaperSize = new PaperSize("Thermal58mm", 228, Math.Max(520, 400 + doc.Items.Count * 34));
        else
            pd.DefaultPageSettings.PaperSize = new PaperSize("A4", 827, 1169);

        pd.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RenderReceiptGraphics(e.Graphics, e.MarginBounds.IsEmpty ? e.PageBounds : e.PageBounds, doc, store, fmt, 1.0f);
            e.HasMorePages = false;
        };

        using var preview = new PrintPreviewDialog { Document = pd, WindowState = FormWindowState.Maximized, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true };
        preview.ShowDialog();
    }

    private static void RenderReceiptGraphics(Graphics g, Rectangle bounds, ReceiptDocumentData doc, StoreSettings store, ReceiptPaperFormat fmt, float scaleFont)
    {
        float pad = fmt == ReceiptPaperFormat.A4 ? 42 : 12;
        float x0 = bounds.Left + pad;
        float w = bounds.Width - pad * 2;
        float y = bounds.Top + pad;

        using var titleF = new Font("Tahoma", (fmt == ReceiptPaperFormat.A4 ? 18 : 11) * scaleFont, FontStyle.Bold);
        using var subF = new Font("Tahoma", (fmt == ReceiptPaperFormat.A4 ? 10 : 7.8f) * scaleFont, FontStyle.Regular);
        using var boldF = new Font("Tahoma", (fmt == ReceiptPaperFormat.A4 ? 10.5f : 8.2f) * scaleFont, FontStyle.Bold);
        using var navyB = new SolidBrush(Color.FromArgb(27, 54, 93));
        using var slateB = new SolidBrush(Color.FromArgb(71, 85, 105));
        using var darkB = new SolidBrush(Color.FromArgb(15, 23, 42));
        using var dashPen = new Pen(Color.FromArgb(148, 163, 184), 1f) { DashStyle = DashStyle.Dash };

        g.DrawString(store.StoreName, titleF, navyB, new RectangleF(x0, y, w, 28 * scaleFont), CenterFormat);
        y += 30 * scaleFont;
        if (!string.IsNullOrWhiteSpace(store.StoreAddress) || !string.IsNullOrWhiteSpace(store.StorePhone))
        {
            g.DrawString($"{store.StoreAddress} | {store.StorePhone}".Trim(' ', '|'), subF, slateB, new RectangleF(x0, y, w, 18 * scaleFont), CenterFormat);
            y += 18 * scaleFont;
        }
        if (!string.IsNullOrWhiteSpace(store.TaxNumber))
        {
            g.DrawString($"الرقم الضريبي: {store.TaxNumber}", subF, slateB, new RectangleF(x0, y, w, 18 * scaleFont), CenterFormat);
            y += 18 * scaleFont;
        }

        y += 4;
        g.DrawLine(dashPen, x0, y, x0 + w, y);
        y += 8;

        string payLabel = doc.PaymentType switch
        {
            "credit" => "آجل (ذمم)",
            "wallet" => $"محفظة ({doc.WalletName})",
            "employee_advance" => "سحب موظف",
            _ => "نقدي"
        };
        g.DrawString($"رقم الفاتورة: {doc.ReceiptNumber}   |   الدفع: {payLabel}", boldF, darkB, new RectangleF(x0, y, w, 20 * scaleFont), RtlFormat);
        y += 20 * scaleFont;
        g.DrawString($"التاريخ: {doc.SaleDate}   |   البائع: {doc.SellerUsername}", subF, slateB, new RectangleF(x0, y, w, 18 * scaleFont), RtlFormat);
        y += 18 * scaleFont;
        if (!string.IsNullOrWhiteSpace(doc.CustomerName))
        {
            g.DrawString($"العميل: {doc.CustomerName} {doc.CustomerPhone}", subF, darkB, new RectangleF(x0, y, w, 18 * scaleFont), RtlFormat);
            y += 18 * scaleFont;
        }

        y += 6;
        using var hdrBrush = new SolidBrush(Color.FromArgb(241, 245, 249));
        g.FillRectangle(hdrBrush, x0, y, w, 22 * scaleFont);
        g.DrawString("الصنف", boldF, navyB, new RectangleF(x0 + w * 0.45f, y, w * 0.55f, 22 * scaleFont), RtlFormat);
        g.DrawString("ك × سعر", boldF, navyB, new RectangleF(x0 + w * 0.22f, y, w * 0.23f, 22 * scaleFont), CenterFormat);
        g.DrawString("الإجمالي", boldF, navyB, new RectangleF(x0, y, w * 0.22f, 22 * scaleFont), CenterFormat);
        y += 24 * scaleFont;

        foreach (var it in doc.Items)
        {
            g.DrawString(it.ItemName, subF, darkB, new RectangleF(x0 + w * 0.45f, y, w * 0.55f, 20 * scaleFont), RtlFormat);
            g.DrawString($"{it.QuantitySold:0.##}×{it.SellingPrice:N0}", subF, slateB, new RectangleF(x0 + w * 0.22f, y, w * 0.23f, 20 * scaleFont), CenterFormat);
            g.DrawString($"{it.Total:N2}", boldF, darkB, new RectangleF(x0, y, w * 0.22f, 20 * scaleFont), CenterFormat);
            y += 19 * scaleFont;

            var metaParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(it.SerialNumber)) metaParts.Add($"S/N:{it.SerialNumber}");
            if (!string.IsNullOrWhiteSpace(it.Model)) metaParts.Add(it.Model);
            if (it.WarrantyMonths > 0) metaParts.Add($"ضمان {it.WarrantyMonths}ش");
            if (!string.IsNullOrWhiteSpace(it.Size)) metaParts.Add($"مقاس:{it.Size}");
            if (!string.IsNullOrWhiteSpace(it.Color)) metaParts.Add($"لون:{it.Color}");
            if (metaParts.Count > 0)
            {
                g.DrawString(string.Join(" | ", metaParts), subF, slateB, new RectangleF(x0, y, w, 15 * scaleFont), RtlFormat);
                y += 15 * scaleFont;
            }
        }

        y += 6;
        g.DrawLine(dashPen, x0, y, x0 + w, y);
        y += 8;

        void DrawTotalLine(string label, string val, bool emphasize = false)
        {
            var f = emphasize ? titleF : subF;
            var b = emphasize ? navyB : darkB;
            g.DrawString(label, f, b, new RectangleF(x0 + w * 0.45f, y, w * 0.55f, (emphasize ? 24 : 18) * scaleFont), RtlFormat);
            g.DrawString(val, f, b, new RectangleF(x0, y, w * 0.45f, (emphasize ? 24 : 18) * scaleFont), CenterFormat);
            y += (emphasize ? 26 : 18) * scaleFont;
        }

        DrawTotalLine("المجموع الفرعي:", $"{doc.GrossTotal:N2} {store.Currency}");
        if (doc.DiscountTotal > 0.005)
            DrawTotalLine("الخصم:", $"-{doc.DiscountTotal:N2} {store.Currency}");
        if (doc.TaxTotal > 0.005)
            DrawTotalLine($"الضريبة ({store.TaxRate:0.##}%):", $"{doc.TaxTotal:N2} {store.Currency}");
        DrawTotalLine("الصافي النهائي:", $"{doc.GrandTotal:N2} {store.Currency}", emphasize: true);

        if (!string.IsNullOrWhiteSpace(store.SecondaryCurrency) && store.ExchangeRate > 0 && Math.Abs(store.ExchangeRate - 1.0) > 0.0001)
            DrawTotalLine($"المعادل ({store.SecondaryCurrency}):", $"{doc.GrandTotal / store.ExchangeRate:N2} {store.SecondaryCurrency}");

        if (doc.LoyaltyPointsEarned > 0 || doc.LoyaltyPointsRedeemed > 0)
        {
            DrawTotalLine("نقاط الولاء:", $"+{doc.LoyaltyPointsEarned:N1} / -{doc.LoyaltyPointsRedeemed:N1} (رصيد: {doc.CustomerLoyaltyBalance:N1})");
        }

        y += 10;
        int qrSize = (int)(92 * scaleFont);
        string tlv = EncodeZatcaTlvBase64(store.StoreName, store.TaxNumber, doc.SaleDate, doc.GrandTotal, doc.TaxTotal);
        DrawZatcaQr(g, new Rectangle((int)(x0 + (w - qrSize) / 2f), (int)y, qrSize, qrSize), tlv);
        y += qrSize + 8;
        g.DrawString("شكراً لزيارتكم — نظام الرائد سوفت المحاسبي", subF, slateB, new RectangleF(x0, y, w, 18 * scaleFont), CenterFormat);
    }

    // ==================== Voucher Print / Preview ====================

    public static void PreviewVoucher(VoucherPrintData v, StoreSettings store)
    {
        using var pd = new PrintDocument();
        pd.DocumentName = $"سند {v.VoucherNumber}";
        pd.DefaultPageSettings.PaperSize = new PaperSize("A4", 827, 1169);
        pd.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x0 = 50, w = 727, y = 50;
            using var h1 = new Font("Tahoma", 20, FontStyle.Bold);
            using var h2 = new Font("Tahoma", 14, FontStyle.Bold);
            using var body = new Font("Tahoma", 11);
            using var navy = new SolidBrush(Color.FromArgb(27, 54, 93));
            using var pen = new Pen(Color.FromArgb(203, 213, 225), 1.5f);

            g.DrawRectangle(pen, x0, y, w, 460);
            g.DrawString(store.StoreName, h1, navy, new RectangleF(x0, y + 18, w, 34), CenterFormat);
            string kindTitle = v.VoucherType == "receipt" ? "سند قبض مالي رسمي" : "سند صرف مالي رسمي";
            g.DrawString($"{kindTitle}  —  رقم: {v.VoucherNumber}", h2, Brushes.DarkSlateGray, new RectangleF(x0, y + 60, w, 28), CenterFormat);
            g.DrawLine(pen, x0 + 20, y + 100, x0 + w - 20, y + 100);

            float rowY = y + 120;
            void Row(string lbl, string val)
            {
                g.DrawString(lbl, h2, navy, new RectangleF(x0 + w - 220, rowY, 190, 28), RtlFormat);
                g.DrawString(val, body, Brushes.Black, new RectangleF(x0 + 30, rowY, w - 260, 28), RtlFormat);
                rowY += 38;
            }
            Row("التاريخ:", v.VoucherDate);
            Row(v.VoucherType == "receipt" ? "استلمنا من:" : "صرفنا إلى:", v.PartyName);
            Row("المبلغ:", $"{v.Amount:N2} {store.Currency}");
            Row("طريقة الدفع:", $"{v.PaymentMethod} {(string.IsNullOrEmpty(v.WalletName) ? "" : $"({v.WalletName})")} {v.TransferRef}");
            Row("البيان:", string.IsNullOrWhiteSpace(v.Notes) ? "-" : v.Notes);
            Row("المحرر:", v.Username);

            g.DrawLine(pen, x0 + 40, y + 400, x0 + 260, y + 400);
            g.DrawLine(pen, x0 + w - 260, y + 400, x0 + w - 40, y + 400);
            g.DrawString("توقيع المستلم", body, Brushes.Gray, new RectangleF(x0 + 40, y + 408, 220, 24), CenterFormat);
            g.DrawString("توقيع المحاسب / الإدارة", body, Brushes.Gray, new RectangleF(x0 + w - 260, y + 408, 220, 24), CenterFormat);
            e.HasMorePages = false;
        };
        using var preview = new PrintPreviewDialog { Document = pd, WindowState = FormWindowState.Maximized, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true };
        preview.ShowDialog();
    }

    // ==================== Barcode Label Print ====================

    public static void PreviewBarcodeLabels(ItemRecord item, StoreSettings store, int copies, bool thermalRoll)
    {
        string code = !string.IsNullOrWhiteSpace(item.SerialNumber) ? item.SerialNumber
            : !string.IsNullOrWhiteSpace(item.PartNumber) ? item.PartNumber
            : $"ERP-{item.Id:D5}";
        copies = Math.Clamp(copies, 1, 120);

        using var pd = new PrintDocument();
        pd.DocumentName = $"ملصقات باركود - {item.Name}";
        if (thermalRoll)
            pd.DefaultPageSettings.PaperSize = new PaperSize("Barcode50x25", 197, 98);
        else
            pd.DefaultPageSettings.PaperSize = new PaperSize("A4", 827, 1169);

        int printedIdx = 0;
        pd.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            var g = e.Graphics;
            using var nameF = new Font("Tahoma", thermalRoll ? 7.5f : 9f, FontStyle.Bold);
            using var priceF = new Font("Tahoma", thermalRoll ? 7f : 8.5f, FontStyle.Bold);
            using var codeF = new Font("Consolas", thermalRoll ? 6.5f : 8f);
            using var boxPen = new Pen(Color.FromArgb(203, 213, 225), 1f);

            if (thermalRoll)
            {
                DrawSingleLabel(g, new RectangleF(4, 4, 188, 90), store.StoreName, item.Name, code, $"{item.CurrentPrice:N2} {store.Currency}", nameF, priceF, codeF, boxPen);
                printedIdx++;
                e.HasMorePages = printedIdx < copies;
            }
            else
            {
                const int cols = 3;
                const int rows = 8;
                float cellW = 240, cellH = 128, startX = 40, startY = 40, gap = 14;
                for (int r = 0; r < rows && printedIdx < copies; r++)
                {
                    for (int c = 0; c < cols && printedIdx < copies; c++)
                    {
                        var rect = new RectangleF(startX + c * (cellW + gap), startY + r * (cellH + gap), cellW, cellH);
                        DrawSingleLabel(g, rect, store.StoreName, item.Name, code, $"{item.CurrentPrice:N2} {store.Currency}", nameF, priceF, codeF, boxPen);
                        printedIdx++;
                    }
                }
                e.HasMorePages = printedIdx < copies;
            }
        };

        using var preview = new PrintPreviewDialog { Document = pd, WindowState = FormWindowState.Maximized, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true };
        preview.ShowDialog();
    }

    private static void DrawSingleLabel(Graphics g, RectangleF r, string storeName, string itemName, string code, string price, Font nameF, Font priceF, Font codeF, Pen boxPen)
    {
        g.FillRectangle(Brushes.White, r);
        g.DrawRectangle(boxPen, r.X, r.Y, r.Width, r.Height);
        g.DrawString($"{storeName} — {itemName}", nameF, Brushes.Black, new RectangleF(r.X + 4, r.Y + 4, r.Width - 8, r.Height * 0.24f), CenterFormat);
        DrawCode128Barcode(g, new RectangleF(r.X + 10, r.Y + r.Height * 0.28f, r.Width - 20, r.Height * 0.36f), code);
        g.DrawString(code, codeF, Brushes.DimGray, new RectangleF(r.X + 4, r.Y + r.Height * 0.65f, r.Width - 8, r.Height * 0.16f), CenterFormat);
        g.DrawString(price, priceF, Brushes.DarkBlue, new RectangleF(r.X + 4, r.Y + r.Height * 0.81f, r.Width - 8, r.Height * 0.17f), CenterFormat);
    }

    // ==================== Tabular Report Print & PDF ====================

    public static void PreviewDataTable(string title, string subtitle, DataTable table, string? savePdfPath = null)
    {
        if (savePdfPath is not null)
        {
            var pages = RenderDataTablePagesToBitmaps(title, subtitle, table);
            try { ExportBitmapsToPdf(pages, savePdfPath); }
            finally { foreach (var b in pages) b.Dispose(); }
            return;
        }

        int rowIndex = 0;
        using var pd = new PrintDocument();
        pd.DocumentName = title;
        pd.DefaultPageSettings.Landscape = table.Columns.Count > 5;
        pd.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            rowIndex = RenderTablePage(e.Graphics, e.MarginBounds, title, subtitle, table, rowIndex, 1.0f);
            e.HasMorePages = rowIndex < table.Rows.Count;
        };
        using var preview = new PrintPreviewDialog { Document = pd, WindowState = FormWindowState.Maximized, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true };
        preview.ShowDialog();
    }

    private static List<Bitmap> RenderDataTablePagesToBitmaps(string title, string subtitle, DataTable table)
    {
        var list = new List<Bitmap>();
        int idx = 0;
        do
        {
            var bmp = new Bitmap(1654, 1169);
            bmp.SetResolution(150, 150);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            idx = RenderTablePage(g, new Rectangle(50, 50, 1554, 1069), title, subtitle, table, idx, 1.35f);
            list.Add(bmp);
        } while (idx < table.Rows.Count);
        return list;
    }

    private static int RenderTablePage(Graphics g, Rectangle bounds, string title, string subtitle, DataTable table, int startRow, float scale)
    {
        float y = bounds.Top;
        using var tFont = new Font("Tahoma", 14 * scale, FontStyle.Bold);
        using var sFont = new Font("Tahoma", 9.5f * scale);
        using var hdrFont = new Font("Tahoma", 9f * scale, FontStyle.Bold);
        using var cellFont = new Font("Tahoma", 8.5f * scale);
        using var navyBrush = new SolidBrush(Color.FromArgb(27, 54, 93));
        using var borderPen = new Pen(Color.FromArgb(203, 213, 225), 1f);

        g.DrawString(title, tFont, navyBrush, new RectangleF(bounds.Left, y, bounds.Width, 28 * scale), RtlFormat);
        y += 28 * scale;
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            g.DrawString(subtitle, sFont, Brushes.DimGray, new RectangleF(bounds.Left, y, bounds.Width, 20 * scale), RtlFormat);
            y += 22 * scale;
        }
        y += 6 * scale;

        int colCount = Math.Max(1, table.Columns.Count);
        float colW = bounds.Width / (float)colCount;
        float rowH = 24 * scale;

        g.FillRectangle(navyBrush, bounds.Left, y, bounds.Width, rowH);
        for (int c = 0; c < colCount; c++)
        {
            // RTL visual order: first column on the right
            float cx = bounds.Right - (c + 1) * colW;
            g.DrawString(table.Columns[c].ColumnName, hdrFont, Brushes.White, new RectangleF(cx + 3, y, colW - 6, rowH), RtlFormat);
        }
        y += rowH;

        int r = startRow;
        while (r < table.Rows.Count && y + rowH <= bounds.Bottom - 20)
        {
            if (r % 2 == 1)
            {
                using var alt = new SolidBrush(Color.FromArgb(248, 250, 252));
                g.FillRectangle(alt, bounds.Left, y, bounds.Width, rowH);
            }
            for (int c = 0; c < colCount; c++)
            {
                float cx = bounds.Right - (c + 1) * colW;
                g.DrawRectangle(borderPen, cx, y, colW, rowH);
                g.DrawString(Convert.ToString(table.Rows[r][c]) ?? "", cellFont, Brushes.Black, new RectangleF(cx + 3, y, colW - 6, rowH), RtlFormat);
            }
            y += rowH;
            r++;
        }
        return r;
    }
}
