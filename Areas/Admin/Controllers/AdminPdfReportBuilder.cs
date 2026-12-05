using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CNPM_EnglishLearning.Areas.Admin.Controllers
{
    internal static class AdminPdfReportBuilder
    {
        public const string PdfContentType = "application/pdf";

        private static readonly CultureInfo ViCulture = new("vi-VN");
        private static readonly string[] DigitWords =
        [
            "không", "một", "hai", "ba", "bốn", "năm", "sáu", "bảy", "tám", "chín"
        ];

        public sealed record PdfYearColumn(
            int Year,
            decimal TotalRevenue,
            decimal TotalExpense,
            decimal NetBalance);

        public sealed record PdfCourseQuarterRow(
            string SpCode,
            string CourseTitle,
            string SubjectName,
            decimal Q1,
            decimal Q2,
            decimal Q3,
            decimal Q4,
            decimal Total);

        public sealed record PdfTeacherQuarterRow(
            string TeacherName,
            string Qualification,
            int ClassCount,
            decimal Q1,
            decimal Q2,
            decimal Q3,
            decimal Q4,
            decimal Total);

        public sealed record PdfStudentQuarterRow(
            string StudentName,
            string StudentEmail,
            int ClassCount,
            decimal Q1,
            decimal Q2,
            decimal Q3,
            decimal Q4,
            decimal Total);

        public sealed record FinancialReportPdfModel(
            string PeriodLabel,
            string CourseMatrixYearLabel,
            DateTime GeneratedAtVn,
            IReadOnlyList<PdfYearColumn> YearlyOverview,
            decimal TotalAllYearsRevenue,
            decimal TotalAllYearsExpense,
            decimal TotalAllYearsNet,
            IReadOnlyList<PdfCourseQuarterRow> CoursesByQuarter,
            decimal CourseSumQ1,
            decimal CourseSumQ2,
            decimal CourseSumQ3,
            decimal CourseSumQ4,
            decimal CourseSumTotal,
            IReadOnlyList<PdfTeacherQuarterRow> ByTeacher,
            IReadOnlyList<PdfStudentQuarterRow> TopStudents);

        public static byte[] BuildFinancialReportPdf(FinancialReportPdfModel model)
        {
            var borderLight = Color.FromHex("#CBD5E1");
            var headerBg = Color.FromHex("#EFF6FF");
            var zebraBg = Color.FromHex("#F8FAFC");
            var brandDark = Color.FromHex("#1E3A8A");
            var textPrimary = Color.FromHex("#0F172A");
            var textSecondary = Color.FromHex("#475569");
            var greenText = Color.FromHex("#047857");
            var redText = Color.FromHex("#B91C1C");

            var doc = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(28);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(9f).FontColor(textPrimary));

                    page.Header().ShowOnce().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text("TRUNG TÂM ANH NGỮ ENGLISHLEARNING").FontSize(10f).Bold().FontColor(brandDark);
                                left.Item().Text("Phòng Kế hoạch - Tài chính & Đào tạo").FontSize(8.5f).FontColor(textSecondary);
                            });
                            row.RelativeItem().AlignRight().Column(right =>
                            {
                                right.Item().AlignRight().Text("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM").FontSize(9f).Bold();
                                right.Item().AlignRight().Text("Độc lập - Tự do - Hạnh phúc").FontSize(8.5f).Italic();
                            });
                        });

                        col.Item().PaddingTop(8).LineHorizontal(1f).LineColor(brandDark);

                        col.Item().PaddingTop(10).PaddingBottom(6).Column(titleCol =>
                        {
                            titleCol.Item().AlignCenter().Text("BÁO CÁO THỐNG KÊ TÀI CHÍNH & DOANH THU")
                                .FontSize(14.5f).Bold().FontColor(brandDark);
                            titleCol.Item().PaddingTop(3).AlignCenter()
                                .Text($"Kỳ báo cáo: {model.PeriodLabel}   •   Ngày xuất: {model.GeneratedAtVn:dd/MM/yyyy HH:mm}")
                                .FontSize(9f).FontColor(textSecondary);
                        });
                    });

                    page.Content().PaddingTop(6).Column(col =>
                    {
                        col.Spacing(12);

                        // ==================== BẢNG 1: TỔNG THU - TỔNG CHI - CHÊNH LỆCH ====================
                        col.Item().Column(sec1 =>
                        {
                            sec1.Spacing(4);
                            sec1.Item().Text("I. ĐỐI CHIẾU TỔNG THU – TỔNG CHI – CHÊNH LỆCH THEO CÁC NĂM (ĐVT: VNĐ)")
                                .FontSize(10f).Bold().FontColor(brandDark);

                            var yearCount = model.YearlyOverview.Count;
                            sec1.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.RelativeColumn(1.5f);
                                    for (var i = 0; i < yearCount; i++)
                                    {
                                        cols.RelativeColumn(1f);
                                    }
                                    cols.RelativeColumn(1.15f);
                                });

                                table.Header(header =>
                                {
                                    HeaderCell(header.Cell(), "Chỉ tiêu", AlignMode.Left);
                                    foreach (var y in model.YearlyOverview)
                                    {
                                        HeaderCell(header.Cell(), $"Năm {y.Year}", AlignMode.Right);
                                    }
                                    HeaderCell(header.Cell(), "Tổng cộng", AlignMode.Right);
                                });

                                // Hàng Tổng thu
                                BodyCell(table.Cell(), "Tổng thu học phí", AlignMode.Left, bold: true);
                                foreach (var y in model.YearlyOverview)
                                {
                                    BodyCell(table.Cell(), FormatMoney(y.TotalRevenue), AlignMode.Right);
                                }
                                BodyCell(table.Cell(), FormatMoney(model.TotalAllYearsRevenue), AlignMode.Right, bold: true, bg: zebraBg);

                                // Hàng Tổng chi
                                BodyCell(table.Cell(), "Tổng chi vận hành & GV", AlignMode.Left, bold: true);
                                foreach (var y in model.YearlyOverview)
                                {
                                    BodyCell(table.Cell(), FormatMoney(y.TotalExpense), AlignMode.Right);
                                }
                                BodyCell(table.Cell(), FormatMoney(model.TotalAllYearsExpense), AlignMode.Right, bold: true, bg: zebraBg);

                                // Hàng Chênh lệch
                                BodyCell(table.Cell(), "Chênh lệch (Thu - Chi)", AlignMode.Left, bold: true, bg: zebraBg);
                                foreach (var y in model.YearlyOverview)
                                {
                                    BodyCell(
                                        table.Cell(),
                                        FormatMoney(y.NetBalance),
                                        AlignMode.Right,
                                        bold: true,
                                        bg: zebraBg,
                                        color: y.NetBalance >= 0 ? greenText : redText);
                                }
                                BodyCell(
                                    table.Cell(),
                                    FormatMoney(model.TotalAllYearsNet),
                                    AlignMode.Right,
                                    bold: true,
                                    bg: headerBg,
                                    color: model.TotalAllYearsNet >= 0 ? greenText : redText);
                            });
                        });

                        // ==================== BẢNG 2: DOANH THU MÔN HỌC THEO QUÝ ====================
                        col.Item().Column(sec2 =>
                        {
                            sec2.Spacing(4);
                            sec2.Item().Text($"II. DOANH THU MÔN HỌC THEO QUÝ ({model.CourseMatrixYearLabel.ToUpperInvariant()} — ĐVT: VNĐ)")
                                .FontSize(10f).Bold().FontColor(brandDark);

                            sec2.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.ConstantColumn(34);
                                    cols.RelativeColumn(2.1f);
                                    cols.RelativeColumn(1.05f);
                                    cols.RelativeColumn(1.05f);
                                    cols.RelativeColumn(1.05f);
                                    cols.RelativeColumn(1.05f);
                                    cols.RelativeColumn(1.2f);
                                });

                                table.Header(header =>
                                {
                                    HeaderCell(header.Cell(), "Mã", AlignMode.Center);
                                    HeaderCell(header.Cell(), "Môn học / Khóa học", AlignMode.Left);
                                    HeaderCell(header.Cell(), "Quý 1", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 2", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 3", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 4", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Tổng TC", AlignMode.Right);
                                });

                                if (model.CoursesByQuarter.Count == 0)
                                {
                                    table.Cell().ColumnSpan(7).Border(0.5f).BorderColor(borderLight).Padding(6)
                                        .AlignCenter().Text("Chưa có dữ liệu môn học.").FontColor(textSecondary);
                                }
                                else
                                {
                                    foreach (var c in model.CoursesByQuarter)
                                    {
                                        BodyCell(table.Cell(), c.SpCode, AlignMode.Center);
                                        BodyCell(table.Cell(), $"{c.CourseTitle} ({c.SubjectName})", AlignMode.Left);
                                        BodyCell(table.Cell(), FormatMoney(c.Q1), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(c.Q2), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(c.Q3), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(c.Q4), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(c.Total), AlignMode.Right, bold: true);
                                    }

                                    table.Cell().ColumnSpan(2).Background(zebraBg).Border(0.5f).BorderColor(borderLight).Padding(5)
                                        .Text("TỔNG CỘNG DOANH THU MÔN HỌC").FontSize(8.5f).Bold();
                                    BodyCell(table.Cell(), FormatMoney(model.CourseSumQ1), AlignMode.Right, bold: true, bg: zebraBg);
                                    BodyCell(table.Cell(), FormatMoney(model.CourseSumQ2), AlignMode.Right, bold: true, bg: zebraBg);
                                    BodyCell(table.Cell(), FormatMoney(model.CourseSumQ3), AlignMode.Right, bold: true, bg: zebraBg);
                                    BodyCell(table.Cell(), FormatMoney(model.CourseSumQ4), AlignMode.Right, bold: true, bg: zebraBg);
                                    BodyCell(table.Cell(), FormatMoney(model.CourseSumTotal), AlignMode.Right, bold: true, bg: headerBg, color: brandDark);
                                }
                            });
                        });

                        // ==================== BẢNG 3A: THEO GIẢNG VIÊN PHỤ TRÁCH ====================
                        col.Item().Column(sec3a =>
                        {
                            sec3a.Spacing(4);
                            sec3a.Item().Text("III. THỐNG KÊ HỌC PHÍ THEO GIẢNG VIÊN PHỤ TRÁCH LỚP (ĐVT: VNĐ)")
                                .FontSize(10f).Bold().FontColor(brandDark);

                            sec3a.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.ConstantColumn(28);
                                    cols.RelativeColumn(2.0f);
                                    cols.ConstantColumn(42);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1.15f);
                                });

                                table.Header(header =>
                                {
                                    HeaderCell(header.Cell(), "STT", AlignMode.Center);
                                    HeaderCell(header.Cell(), "Giảng viên", AlignMode.Left);
                                    HeaderCell(header.Cell(), "Số lớp", AlignMode.Center);
                                    HeaderCell(header.Cell(), "Quý 1", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 2", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 3", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 4", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Tổng cộng", AlignMode.Right);
                                });

                                if (model.ByTeacher.Count == 0)
                                {
                                    table.Cell().ColumnSpan(8).Border(0.5f).BorderColor(borderLight).Padding(6)
                                        .AlignCenter().Text("Chưa có dữ liệu giảng viên.").FontColor(textSecondary);
                                }
                                else
                                {
                                    for (var i = 0; i < model.ByTeacher.Count; i++)
                                    {
                                        var t = model.ByTeacher[i];
                                        BodyCell(table.Cell(), (i + 1).ToString(), AlignMode.Center);
                                        BodyCell(table.Cell(), string.IsNullOrWhiteSpace(t.Qualification) ? t.TeacherName : $"{t.TeacherName} ({t.Qualification})", AlignMode.Left);
                                        BodyCell(table.Cell(), t.ClassCount.ToString(), AlignMode.Center);
                                        BodyCell(table.Cell(), FormatMoney(t.Q1), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(t.Q2), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(t.Q3), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(t.Q4), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(t.Total), AlignMode.Right, bold: true);
                                    }
                                }
                            });
                        });

                        // ==================== BẢNG 3B: TOP HỌC VIÊN ĐÓNG HỌC PHÍ ====================
                        col.Item().Column(sec3b =>
                        {
                            sec3b.Spacing(4);
                            sec3b.Item().Text("IV. THỐNG KÊ TOP HỌC VIÊN ĐÓNG HỌC PHÍ TIÊU BIỂU (ĐVT: VNĐ)")
                                .FontSize(10f).Bold().FontColor(brandDark);

                            sec3b.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.ConstantColumn(28);
                                    cols.RelativeColumn(2.1f);
                                    cols.ConstantColumn(42);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1f);
                                    cols.RelativeColumn(1.15f);
                                });

                                table.Header(header =>
                                {
                                    HeaderCell(header.Cell(), "STT", AlignMode.Center);
                                    HeaderCell(header.Cell(), "Học viên & Email", AlignMode.Left);
                                    HeaderCell(header.Cell(), "Số lớp", AlignMode.Center);
                                    HeaderCell(header.Cell(), "Quý 1", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 2", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 3", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Quý 4", AlignMode.Right);
                                    HeaderCell(header.Cell(), "Tổng cộng", AlignMode.Right);
                                });

                                if (model.TopStudents.Count == 0)
                                {
                                    table.Cell().ColumnSpan(8).Border(0.5f).BorderColor(borderLight).Padding(6)
                                        .AlignCenter().Text("Chưa có dữ liệu học viên đóng học phí trong kỳ.").FontColor(textSecondary);
                                }
                                else
                                {
                                    for (var i = 0; i < model.TopStudents.Count; i++)
                                    {
                                        var s = model.TopStudents[i];
                                        BodyCell(table.Cell(), (i + 1).ToString(), AlignMode.Center);
                                        BodyCell(table.Cell(), $"{s.StudentName} ({s.StudentEmail})", AlignMode.Left);
                                        BodyCell(table.Cell(), s.ClassCount.ToString(), AlignMode.Center);
                                        BodyCell(table.Cell(), FormatMoney(s.Q1), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(s.Q2), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(s.Q3), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(s.Q4), AlignMode.Right);
                                        BodyCell(table.Cell(), FormatMoney(s.Total), AlignMode.Right, bold: true);
                                    }
                                }
                            });
                        });

                        // ==================== KHU VỰC KÝ TÊN 2 CỘT ====================
                        col.Item().EnsureSpace(95).PaddingTop(12).Row(sigRow =>
                        {
                            sigRow.RelativeItem().Column(left =>
                            {
                                left.Item().AlignCenter().Text(" ").FontSize(8.5f);
                                left.Item().AlignCenter().Text("NGƯỜI LẬP BIỂU").FontSize(9.5f).Bold();
                                left.Item().AlignCenter().Text("(Ký và ghi rõ họ tên)").FontSize(8.5f).Italic().FontColor(textSecondary);
                                left.Item().Height(48);
                            });

                            sigRow.RelativeItem().Column(right =>
                            {
                                right.Item().AlignCenter()
                                    .Text($"Ngày {model.GeneratedAtVn:dd} tháng {model.GeneratedAtVn:MM} năm {model.GeneratedAtVn:yyyy}")
                                    .FontSize(8.5f).Italic().FontColor(textSecondary);
                                right.Item().AlignCenter().Text("GIÁM ĐỐC TRUNG TÂM").FontSize(9.5f).Bold();
                                right.Item().AlignCenter().Text("(Ký tên và đóng dấu)").FontSize(8.5f).Italic().FontColor(textSecondary);
                                right.Item().Height(48);
                            });
                        });
                    });

                    page.Footer().PaddingTop(6).Column(fCol =>
                    {
                        fCol.Item().LineHorizontal(0.5f).LineColor(borderLight);
                        fCol.Item().PaddingTop(4).Row(row =>
                        {
                            row.RelativeItem().Text("Hệ thống Quản trị Trung tâm Anh ngữ EnglishLearning")
                                .FontSize(8f).FontColor(textSecondary);
                            row.RelativeItem().AlignRight().Text(txt =>
                            {
                                txt.DefaultTextStyle(s => s.FontSize(8f).FontColor(textSecondary));
                                txt.Span("Trang ");
                                txt.CurrentPageNumber();
                                txt.Span(" / ");
                                txt.TotalPages();
                            });
                        });
                    });

                    void HeaderCell(IContainer cell, string text, AlignMode align)
                    {
                        var box = cell.Background(headerBg).Border(0.5f).BorderColor(borderLight).PaddingVertical(5).PaddingHorizontal(4);
                        ApplyAlign(box, align).Text(text).FontSize(8.2f).Bold().FontColor(brandDark);
                    }

                    void BodyCell(IContainer cell, string text, AlignMode align, bool bold = false, Color? bg = null, Color? color = null)
                    {
                        var box = cell;
                        if (bg.HasValue) box = box.Background(bg.Value);
                        box = box.Border(0.5f).BorderColor(borderLight).PaddingVertical(4).PaddingHorizontal(4);
                        var t = ApplyAlign(box, align).Text(text).FontSize(8.2f);
                        if (bold) t.Bold();
                        if (color.HasValue) t.FontColor(color.Value);
                    }
                });
            });

            return doc.GeneratePdf();
        }

        public static byte[] BuildInvoicePdf(EnrollmentsController.InvoiceMainVm invoice)
        {
            var borderLight = Color.FromHex("#CBD5E1");
            var headerBg = Color.FromHex("#EFF6FF");
            var cardBg = Color.FromHex("#F8FAFC");
            var brandDark = Color.FromHex("#1E3A8A");
            var textPrimary = Color.FromHex("#0F172A");
            var textSecondary = Color.FromHex("#475569");

            var createdVn = invoice.CreatedAt.Kind == DateTimeKind.Local
                ? invoice.CreatedAt.ToUniversalTime().AddHours(7)
                : invoice.CreatedAt.AddHours(7);
            var generatedVn = DateTime.UtcNow.AddHours(7);

            var activeItems = invoice.Items
                .Where(i => !string.Equals(i.EnrollmentStatus, "cancelled", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(i.PaymentStatus, "refunded", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var hasActiveLines = activeItems.Count > 0;
            var displayItems = invoice.Items;
            var moneyInWords = ReadMoneyInVietnamese(invoice.TotalAmount);

            var doc = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(32);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(9.5f).FontColor(textPrimary));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text("TRUNG TÂM ANH NGỮ ENGLISHLEARNING").FontSize(11f).Bold().FontColor(brandDark);
                                left.Item().Text("Bộ phận Tuyển sinh & Kế toán Học vụ").FontSize(8.5f).FontColor(textSecondary);
                            });

                            row.ConstantItem(195).AlignRight().Column(right =>
                            {
                                right.Item().AlignRight().Text($"Mã hóa đơn: {invoice.InvoiceCode}").FontSize(9.5f).Bold().FontColor(brandDark);
                                right.Item().AlignRight().Text($"Ngày lập: {createdVn:dd/MM/yyyy HH:mm}").FontSize(8.5f).FontColor(textSecondary);
                            });
                        });

                        col.Item().PaddingTop(8).LineHorizontal(1f).LineColor(brandDark);

                        col.Item().PaddingTop(12).PaddingBottom(6).Column(tCol =>
                        {
                            tCol.Item().AlignCenter().Text("HÓA ĐƠN THU HỌC PHÍ")
                                .FontSize(16f).Bold().FontColor(brandDark);
                            tCol.Item().PaddingTop(3).AlignCenter()
                                .Text($"Trạng thái: {FormatInvoiceStatusVi(invoice.Status)}   •   Phương thức thanh toán: {FormatPaymentMethodVi(invoice.PaymentMethod)}")
                                .FontSize(9f).FontColor(textSecondary);
                        });
                    });

                    page.Content().PaddingTop(8).Column(col =>
                    {
                        col.Spacing(12);

                        // Khối thông tin Học viên
                        col.Item().Background(cardBg).Border(0.75f).BorderColor(borderLight).Padding(10).Column(info =>
                        {
                            info.Spacing(4);
                            info.Item().Text("THÔNG TIN HỌC VIÊN").FontSize(9f).Bold().FontColor(brandDark);
                            info.Item().Row(r =>
                            {
                                r.RelativeItem().Text(txt =>
                                {
                                    txt.Span("Họ và tên: ").FontColor(textSecondary);
                                    txt.Span(invoice.StudentName).Bold();
                                    txt.Span($"  (Mã HV: #{invoice.StudentId})").FontColor(textSecondary);
                                });
                            });
                            info.Item().Row(r =>
                            {
                                r.RelativeItem().Text(txt =>
                                {
                                    txt.Span("Email: ").FontColor(textSecondary);
                                    txt.Span(string.IsNullOrWhiteSpace(invoice.StudentEmail) ? "--" : invoice.StudentEmail);
                                });
                                r.RelativeItem().Text(txt =>
                                {
                                    txt.Span("Số điện thoại: ").FontColor(textSecondary);
                                    txt.Span(string.IsNullOrWhiteSpace(invoice.StudentPhone) ? "Chưa cập nhật" : invoice.StudentPhone);
                                });
                            });
                            if (!string.IsNullOrWhiteSpace(invoice.Note))
                            {
                                info.Item().Text(txt =>
                                {
                                    txt.Span("Ghi chú hóa đơn: ").FontColor(textSecondary);
                                    txt.Span(invoice.Note);
                                });
                            }
                        });

                        // Bảng chi tiết các lớp học
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                cols.ConstantColumn(30);
                                cols.ConstantColumn(76);
                                cols.RelativeColumn(2.4f);
                                cols.ConstantColumn(82);
                                cols.ConstantColumn(36);
                                cols.ConstantColumn(90);
                            });

                            table.Header(header =>
                            {
                                InvHeaderCell(header.Cell(), "STT", AlignMode.Center);
                                InvHeaderCell(header.Cell(), "Mã lớp", AlignMode.Left);
                                InvHeaderCell(header.Cell(), "Tên lớp & Môn học", AlignMode.Left);
                                InvHeaderCell(header.Cell(), "Đơn giá", AlignMode.Right);
                                InvHeaderCell(header.Cell(), "SL", AlignMode.Center);
                                InvHeaderCell(header.Cell(), "Thành tiền", AlignMode.Right);
                            });

                            for (var i = 0; i < displayItems.Count; i++)
                            {
                                var item = displayItems[i];
                                var isCancelled = string.Equals(item.EnrollmentStatus, "cancelled", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(item.PaymentStatus, "refunded", StringComparison.OrdinalIgnoreCase);
                                var titleText = $"{item.ClassName} — {item.CourseTitle}{(isCancelled ? " (Đã hủy/Hoàn tiền)" : "")}";
                                var effectiveLineTotal = (isCancelled && hasActiveLines) ? 0m : item.LineTotal;

                                InvBodyCell(table.Cell(), (i + 1).ToString(), AlignMode.Center);
                                InvBodyCell(table.Cell(), item.ClassCode, AlignMode.Left, bold: true);
                                InvBodyCell(table.Cell(), titleText, AlignMode.Left);
                                InvBodyCell(table.Cell(), $"{FormatMoney(item.UnitPrice)} ₫", AlignMode.Right);
                                InvBodyCell(table.Cell(), item.Quantity.ToString(), AlignMode.Center);
                                InvBodyCell(table.Cell(), $"{FormatMoney(effectiveLineTotal)} ₫", AlignMode.Right, bold: true);
                            }

                            if (invoice.CourseDiscountTotal > 0m || invoice.VoucherDiscountTotal > 0m)
                            {
                                table.Cell().ColumnSpan(5).Border(0.5f).BorderColor(borderLight).Padding(5)
                                    .AlignRight().Text("Tạm tính (giá gốc):").FontSize(8.8f).FontColor(textSecondary);
                                table.Cell().Border(0.5f).BorderColor(borderLight).Padding(5)
                                    .AlignRight().Text($"{FormatMoney(invoice.OriginalTotal)} ₫").FontSize(8.8f);

                                if (invoice.CourseDiscountTotal > 0m)
                                {
                                    table.Cell().ColumnSpan(5).Border(0.5f).BorderColor(borderLight).Padding(5)
                                        .AlignRight().Text("Giảm theo khuyến mãi môn học:").FontSize(8.8f).FontColor(textSecondary);
                                    table.Cell().Border(0.5f).BorderColor(borderLight).Padding(5)
                                        .AlignRight().Text($"-{FormatMoney(invoice.CourseDiscountTotal)} ₫").FontSize(8.8f);
                                }

                                if (invoice.VoucherDiscountTotal > 0m)
                                {
                                    var vLabel = !string.IsNullOrWhiteSpace(invoice.AppliedVoucherCode)
                                        ? $"Giảm voucher ({invoice.AppliedVoucherCode}):"
                                        : "Giảm voucher:";
                                    table.Cell().ColumnSpan(5).Border(0.5f).BorderColor(borderLight).Padding(5)
                                        .AlignRight().Text(vLabel).FontSize(8.8f).FontColor(textSecondary);
                                    table.Cell().Border(0.5f).BorderColor(borderLight).Padding(5)
                                        .AlignRight().Text($"-{FormatMoney(invoice.VoucherDiscountTotal)} ₫").FontSize(8.8f);
                                }
                            }

                            table.Cell().ColumnSpan(4).Background(headerBg).Border(0.5f).BorderColor(borderLight).Padding(6)
                                .AlignRight().Text("TỔNG CỘNG THANH TOÁN:").FontSize(9.5f).Bold().FontColor(brandDark);
                            table.Cell().Background(headerBg).Border(0.5f).BorderColor(borderLight).Padding(6)
                                .AlignCenter().Text(invoice.TotalQuantity.ToString()).FontSize(9.5f).Bold().FontColor(brandDark);
                            table.Cell().Background(headerBg).Border(0.5f).BorderColor(borderLight).Padding(6)
                                .AlignRight().Text($"{FormatMoney(invoice.TotalAmount)} ₫").FontSize(10f).Bold().FontColor(brandDark);
                        });

                        // Số tiền bằng chữ
                        col.Item().PaddingTop(2).Text(txt =>
                        {
                            txt.Span("Số tiền viết bằng chữ: ").FontColor(textSecondary);
                            txt.Span(moneyInWords).Bold().Italic().FontColor(brandDark);
                        });

                        // Khu vực ký tên
                        col.Item().EnsureSpace(105).PaddingTop(18).Row(sigRow =>
                        {
                            sigRow.RelativeItem().Column(left =>
                            {
                                left.Item().AlignCenter().Text(" ").FontSize(8.5f);
                                left.Item().AlignCenter().Text("NGƯỜI NỘP TIỀN").FontSize(9.5f).Bold();
                                left.Item().AlignCenter().Text("(Ký và ghi rõ họ tên)").FontSize(8.5f).Italic().FontColor(textSecondary);
                                left.Item().Height(46);
                                left.Item().AlignCenter().Text(invoice.StudentName).FontSize(9f).SemiBold();
                            });

                            sigRow.RelativeItem().Column(right =>
                            {
                                right.Item().AlignCenter()
                                    .Text($"Ngày {generatedVn:dd} tháng {generatedVn:MM} năm {generatedVn:yyyy}")
                                    .FontSize(8.5f).Italic().FontColor(textSecondary);
                                right.Item().AlignCenter().Text("NGƯỜI THU TIỀN / KẾ TOÁN").FontSize(9.5f).Bold();
                                right.Item().AlignCenter().Text("(Ký và ghi rõ họ tên)").FontSize(8.5f).Italic().FontColor(textSecondary);
                                right.Item().Height(46);
                            });
                        });
                    });

                    page.Footer().PaddingTop(6).Column(fCol =>
                    {
                        fCol.Item().LineHorizontal(0.5f).LineColor(borderLight);
                        fCol.Item().PaddingTop(4).Row(row =>
                        {
                            row.RelativeItem().Text($"Chứng từ xuất từ Hệ thống EnglishLearning • Ngày in: {generatedVn:dd/MM/yyyy HH:mm}")
                                .FontSize(8f).FontColor(textSecondary);
                            row.RelativeItem().AlignRight().Text(txt =>
                            {
                                txt.DefaultTextStyle(s => s.FontSize(8f).FontColor(textSecondary));
                                txt.Span("Trang ");
                                txt.CurrentPageNumber();
                                txt.Span(" / ");
                                txt.TotalPages();
                            });
                        });
                    });

                    void InvHeaderCell(IContainer cell, string text, AlignMode align)
                    {
                        var box = cell.Background(headerBg).Border(0.5f).BorderColor(borderLight).PaddingVertical(6).PaddingHorizontal(5);
                        ApplyAlign(box, align).Text(text).FontSize(8.8f).Bold().FontColor(brandDark);
                    }

                    void InvBodyCell(IContainer cell, string text, AlignMode align, bool bold = false)
                    {
                        var box = cell.Border(0.5f).BorderColor(borderLight).PaddingVertical(5).PaddingHorizontal(5);
                        var t = ApplyAlign(box, align).Text(text).FontSize(8.8f);
                        if (bold) t.Bold();
                    }
                });
            });

            return doc.GeneratePdf();
        }

        public static string ReadMoneyInVietnamese(decimal amount)
        {
            var rounded = (long)Math.Round(Math.Abs(amount), 0, MidpointRounding.AwayFromZero);
            if (rounded == 0)
            {
                return "Không đồng chẵn.";
            }

            var prefix = amount < 0 ? "Âm " : string.Empty;
            var words = ReadLargeIntegerVi(rounded).Trim();
            if (words.Length == 0)
            {
                return "Không đồng chẵn.";
            }

            var full = prefix + words + " đồng chẵn.";
            return char.ToUpper(full[0], ViCulture) + full[1..];
        }

        private static string ReadLargeIntegerVi(long number)
        {
            if (number == 0) return "không";

            string[] unitNames = ["", "nghìn", "triệu", "tỷ"];
            var groups = new List<int>();
            var temp = number;
            while (temp > 0)
            {
                groups.Add((int)(temp % 1000));
                temp /= 1000;
            }

            var parts = new List<string>();
            for (var i = groups.Count - 1; i >= 0; i--)
            {
                var grp = groups[i];
                var hasHigherNonZero = i < groups.Count - 1;

                if (grp == 0)
                {
                    if (i > 0 && i % 3 == 0 && parts.Count > 0 && !parts[^1].EndsWith("tỷ", StringComparison.Ordinal))
                    {
                        parts.Add("tỷ");
                    }
                    continue;
                }

                var grpWords = ReadThreeDigitsVi(grp, hasHigherNonZero);
                var unit = i == 0 ? "" : (i % 3 == 0 ? "tỷ" : unitNames[i % 3]);
                parts.Add(string.IsNullOrEmpty(unit) ? grpWords : $"{grpWords} {unit}");
            }

            return string.Join(" ", parts);
        }

        private static string ReadThreeDigitsVi(int n, bool readZeroHundred)
        {
            var hundreds = n / 100;
            var tens = (n % 100) / 10;
            var ones = n % 10;
            var tokens = new List<string>();

            if (hundreds > 0 || readZeroHundred)
            {
                tokens.Add($"{DigitWords[hundreds]} trăm");
            }

            if (tens == 0)
            {
                if (ones > 0)
                {
                    if (hundreds > 0 || readZeroHundred)
                    {
                        tokens.Add("lẻ");
                    }
                    tokens.Add(DigitWords[ones]);
                }
            }
            else if (tens == 1)
            {
                tokens.Add("mười");
                if (ones == 5) tokens.Add("lăm");
                else if (ones > 0) tokens.Add(DigitWords[ones]);
            }
            else
            {
                tokens.Add($"{DigitWords[tens]} mươi");
                if (ones == 1) tokens.Add("mốt");
                else if (ones == 4) tokens.Add("tư");
                else if (ones == 5) tokens.Add("lăm");
                else if (ones > 0) tokens.Add(DigitWords[ones]);
            }

            return string.Join(" ", tokens);
        }

        private static string FormatMoney(decimal value) =>
            value.ToString("#,##0", ViCulture);

        private static string FormatInvoiceStatusVi(string? status) =>
            (status ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "completed" => "Đã thanh toán",
                "pending" => "Chờ thanh toán",
                "refunded" => "Đã hủy / Hoàn tiền",
                _ => status ?? "--"
            };

        private static string FormatPaymentMethodVi(string? method) =>
            (method ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "cash" => "Tiền mặt tại quầy",
                "bank_transfer" => "Chuyển khoản ngân hàng",
                "vnpay" => "Ví điện tử VNPay",
                "momo" => "Ví điện tử MoMo",
                _ => method ?? "Chuyển khoản"
            };

        private enum AlignMode
        {
            Left,
            Center,
            Right
        }

        private static IContainer ApplyAlign(IContainer container, AlignMode mode) => mode switch
        {
            AlignMode.Center => container.AlignCenter(),
            AlignMode.Right => container.AlignRight(),
            _ => container.AlignLeft()
        };
    }
}
