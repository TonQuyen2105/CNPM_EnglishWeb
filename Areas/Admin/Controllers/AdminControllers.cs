using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using CNPM_EnglishLearning.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CNPM_EnglishLearning.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "admin")]
    public class ReportsController : Controller
    {
        private static readonly SemaphoreSlim _expenseFileLock = new(1, 1);
        private static readonly Regex _invCodeRegex = new(@"\[INV:([^\]]+)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex _vnThousandDotRegex = new(@"^[+-]?\d{1,3}(\.\d{3})+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static DateTime ToVnTime(DateTime dt) => dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime().AddHours(7) : dt.AddHours(7);
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly ApplicationDbContext _context;
        private readonly IMemoryCache _cache;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<ReportsController> _logger;

        public ReportsController(
            ApplicationDbContext context,
            IMemoryCache cache,
            IWebHostEnvironment env,
            ILogger<ReportsController> logger)
        {
            _context = context;
            _cache = cache;
            _env = env;
            _logger = logger;
        }

        // GET: /Admin/Reports
        public IActionResult Index() => View("~/Areas/Admin/Views/reports.html");

        [HttpGet("/Admin/api/Reports/Summary")]
        public async Task<IActionResult> Summary(
            int? year,
            int? month,
            int? quarter,
            int? topMonths,
            string? topScope,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (refresh)
                {
                    await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken, force: true);
                }

                var normScope = NormalizeTopScope(topScope);
                var cacheKey = AdminReadCache.BuildKey("reports:summary:v2", year, quarter, month, topMonths, normScope);
                if (!refresh && _cache.TryGetValue(cacheKey, out CachedJsonResponse? cached) && cached != null)
                {
                    return File(cached.Body, cached.ContentType);
                }

                var report = await BuildReportDataAsync(year, quarter, month, topMonths, normScope, cancellationToken);
                var payload = new
                {
                    success = true,
                    selectedYear = report.SelectedYear,
                    selectedQuarter = report.SelectedQuarter,
                    selectedMonth = report.SelectedMonth,
                    selectedTopMonths = report.SelectedTopMonths,
                    selectedTopScope = report.SelectedTopScope,
                    availableYears = report.AvailableYears,
                    overviewYears = report.OverviewYears,
                    kpi = report.Kpi,
                    yearlyOverview = report.YearlyOverview,
                    yearlyTotals = report.YearlyTotals,
                    quarterlyByCourse = report.QuarterlyByCourse,
                    top10Courses = report.Top10Courses,
                    byTeacher = report.ByTeacher,
                    byStudent = report.ByStudent,
                    monthlyTrend = report.MonthlyTrend,
                    courseBreakdown = report.CourseBreakdown,
                    subjectBreakdown = report.SubjectBreakdown,
                    teacherBreakdown = report.TeacherBreakdown
                };

                var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, _jsonOptions);
                _cache.Set(cacheKey, new CachedJsonResponse(jsonBytes, "application/json; charset=utf-8"), AdminReadCache.DefaultTtl);
                return File(jsonBytes, "application/json; charset=utf-8");
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải báo cáo vận hành.");
                return this.ApiServerError("Không thể tải báo cáo vận hành.");
            }
        }

        [HttpGet("/Admin/api/Reports/Expenses")]
        public async Task<IActionResult> GetExpenses(int? year, CancellationToken cancellationToken = default)
        {
            try
            {
                var allExpenses = await LoadAllExpensesWithTeacherSalariesAsync(cancellationToken);
                var filtered = (year.HasValue && year.Value > 0
                        ? allExpenses.Where(e => ParseExpenseDate(e.ExpenseDate).Year == year.Value)
                        : allExpenses)
                    .OrderByDescending(e => ParseExpenseDate(e.ExpenseDate))
                    .ThenByDescending(e => e.Id)
                    .Select(MapExpenseDto)
                    .ToList();

                return Ok(new
                {
                    success = true,
                    items = filtered,
                    totalAmount = filtered.Sum(x => x.amount)
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải danh sách khoản chi.");
                return this.ApiServerError("Không thể tải danh sách khoản chi.");
            }
        }

        [HttpGet("/Admin/api/Reports/LookupExpenseRefs")]
        public async Task<IActionResult> LookupExpenseRefs(string? search, CancellationToken cancellationToken = default)
        {
            try
            {
                var term = (search ?? string.Empty).Trim();
                var pattern = term.Length > 0 ? AdminCoreHelpers.BuildContainsLikePattern(term) : null;

                var teachersQuery =
                    from t in _context.Teachers.AsNoTracking()
                    join u in _context.Users.AsNoTracking() on t.UserId equals u.Id
                    select new
                    {
                        id = t.Id,
                        fullName = u.FullName,
                        email = u.Email,
                        qualification = t.Qualification ?? "Giảng viên",
                        salary = t.Salary,
                        isVerified = t.IsVerified
                    };

                if (pattern != null)
                {
                    teachersQuery = teachersQuery.Where(x =>
                        EF.Functions.ILike(x.fullName, pattern, "\\")
                        || EF.Functions.ILike(x.email, pattern, "\\")
                        || EF.Functions.ILike(x.qualification, pattern, "\\"));
                }

                var teachers = await teachersQuery
                    .OrderBy(x => x.fullName)
                    .Take(100)
                    .ToListAsync(cancellationToken);

                var classroomsQuery = _context.Classrooms.AsNoTracking()
                    .Select(r => new
                    {
                        id = r.Id,
                        name = r.Name,
                        location = r.Location ?? string.Empty,
                        capacity = r.Capacity,
                        isActive = r.IsActive
                    });

                if (pattern != null)
                {
                    classroomsQuery = classroomsQuery.Where(r =>
                        EF.Functions.ILike(r.name, pattern, "\\")
                        || EF.Functions.ILike(r.location, pattern, "\\"));
                }

                var classrooms = await classroomsQuery
                    .OrderBy(r => r.name)
                    .Take(100)
                    .ToListAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    teachers,
                    classrooms
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tra cứu danh mục Giảng viên & Phòng học.");
                return this.ApiServerError("Không thể tải danh sách tra cứu.");
            }
        }

        [HttpPost("/Admin/api/Reports/Expenses/Create")]
        public async Task<IActionResult> CreateExpense(
            [FromBody] CreateExpenseRequest? request,
            CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                return this.ApiBadRequest("Dữ liệu khoản chi không hợp lệ.");
            }

            var title = (request.Title ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                return this.ApiBadRequest("Vui lòng nhập nội dung khoản chi.");
            }
            if (title.Length > 200)
            {
                return this.ApiBadRequest("Nội dung khoản chi không được vượt quá 200 ký tự.");
            }
            if (request.Amount <= 0 || request.Amount > 9_999_999_999m)
            {
                return this.ApiBadRequest("Số tiền chi phải lớn hơn 0 và không vượt quá 9.999.999.999 ₫.");
            }

            var category = NormalizeExpenseCategory(request.Category);
            DateTime parsedDate;
            if (string.IsNullOrWhiteSpace(request.ExpenseDate))
            {
                parsedDate = AdminCoreHelpers.GetTodayVnDate();
            }
            else if (!DateTime.TryParseExact(
                         request.ExpenseDate.Trim(),
                         "yyyy-MM-dd",
                         CultureInfo.InvariantCulture,
                         DateTimeStyles.None,
                         out parsedDate)
                     && !DateTime.TryParse(request.ExpenseDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate))
            {
                return this.ApiBadRequest("Ngày chi không hợp lệ (định dạng yyyy-MM-dd).");
            }

            if (parsedDate.Year < 2000 || parsedDate.Year > 2100)
            {
                return this.ApiBadRequest("Năm của ngày chi phải nằm trong khoảng 2000 - 2100.");
            }

            var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            if (note != null && note.Length > 500)
            {
                return this.ApiBadRequest("Ghi chú không được vượt quá 500 ký tự.");
            }

            try
            {
                int? validTeacherId = null;
                string? validTeacherName = null;
                if (request.TeacherId.HasValue && request.TeacherId.Value > 0)
                {
                    var teacherInfo = await (
                        from t in _context.Teachers.AsNoTracking()
                        join u in _context.Users.AsNoTracking() on t.UserId equals u.Id
                        where t.Id == request.TeacherId.Value
                        select new { t.Id, u.FullName }
                    ).FirstOrDefaultAsync(cancellationToken);

                    if (teacherInfo == null)
                    {
                        return this.ApiBadRequest("Giảng viên được chọn không tồn tại trong hệ thống.");
                    }

                    validTeacherId = teacherInfo.Id;
                    validTeacherName = teacherInfo.FullName;
                }

                int? validClassroomId = null;
                string? validClassroomName = null;
                if (request.ClassroomId.HasValue && request.ClassroomId.Value > 0)
                {
                    var classroomInfo = await _context.Classrooms
                        .AsNoTracking()
                        .Where(r => r.Id == request.ClassroomId.Value)
                        .Select(r => new { r.Id, r.Name })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (classroomInfo == null)
                    {
                        return this.ApiBadRequest("Phòng học được chọn không tồn tại trong hệ thống.");
                    }

                    validClassroomId = classroomInfo.Id;
                    validClassroomName = classroomInfo.Name;
                }

                await EnsureAndLoadExpensesAsync(cancellationToken);

                ExpenseRecord created;
                await _expenseFileLock.WaitAsync(cancellationToken);
                try
                {
                    var list = await ReadExpensesUnsafeAsync(cancellationToken);
                    var nextId = (list.Count > 0 ? list.Max(x => x.Id) : 0) + 1;
                    created = new ExpenseRecord
                    {
                        Id = nextId,
                        ExpenseCode = $"PC-{parsedDate:yyyyMMdd}-{nextId:D3}",
                        Category = category,
                        TeacherId = validTeacherId,
                        TeacherName = validTeacherName,
                        ClassroomId = validClassroomId,
                        ClassroomName = validClassroomName,
                        Title = title,
                        Amount = Math.Round(request.Amount, 0),
                        ExpenseDate = parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        Note = note
                    };
                    list.Add(created);
                    await WriteExpensesUnsafeAsync(list, cancellationToken);
                }
                finally
                {
                    _expenseFileLock.Release();
                }

                AdminReadCache.BumpVersion();
                return Ok(new
                {
                    success = true,
                    message = $"Đã ghi nhận khoản chi {created.ExpenseCode} thành công.",
                    item = MapExpenseDto(created)
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tạo khoản chi mới.");
                return this.ApiServerError("Không thể lưu khoản chi mới.");
            }
        }

        [HttpPost("/Admin/api/Reports/Expenses/Delete/{id:int}")]
        public async Task<IActionResult> DeleteExpense(int id, CancellationToken cancellationToken = default)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã khoản chi không hợp lệ.");
            }

            try
            {
                await EnsureAndLoadExpensesAsync(cancellationToken);

                ExpenseRecord? removed;
                await _expenseFileLock.WaitAsync(cancellationToken);
                try
                {
                    var list = await ReadExpensesUnsafeAsync(cancellationToken);
                    removed = list.FirstOrDefault(x => x.Id == id);
                    if (removed == null)
                    {
                        return this.ApiNotFound("Không tìm thấy khoản chi cần xóa.");
                    }

                    list.RemoveAll(x => x.Id == id);
                    await WriteExpensesUnsafeAsync(list, cancellationToken);
                }
                finally
                {
                    _expenseFileLock.Release();
                }

                AdminReadCache.BumpVersion();
                return Ok(new
                {
                    success = true,
                    message = $"Đã xóa khoản chi {removed.ExpenseCode}."
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể xóa khoản chi #{Id}.", id);
                return this.ApiServerError("Không thể xóa khoản chi.");
            }
        }

        [HttpGet("/Admin/api/Reports/Expenses/TemplateExcel")]
        public IActionResult DownloadExpenseTemplateExcel()
        {
            var headers = new[]
            {
                "Hạng mục (teacher_salary/facility/equipment/other)",
                "Tiêu đề khoản chi",
                "Số tiền (VND)",
                "Ngày chi (YYYY-MM-DD)",
                "Ghi chú"
            };

            var sampleRows = new List<IReadOnlyList<object?>>
            {
                new object?[]
                {
                    "teacher_salary",
                    "Thanh toán hợp đồng giảng dạy Quý 4/2026",
                    8500000m,
                    "2026-11-30",
                    "Chuyển khoản theo biên bản nghiệm thu số tiết"
                },
                new object?[]
                {
                    "facility",
                    "Chi phí điện nước & internet phòng học tháng 11/2026",
                    3200000m,
                    "2026-11-28",
                    "Thanh toán hóa đơn vận hành định kỳ"
                }
            };

            var bytes = AdminCoreHelpers.BuildXlsxWorkbook(
                new AdminCoreHelpers.ExcelSheetSpec(
                    "Mau Khoan Chi",
                    "MẪU NHẬP KHOẢN CHI TRUNG TÂM",
                    headers,
                    sampleRows));

            return File(bytes, AdminCoreHelpers.ExcelContentType, "mau-nhap-khoan-chi.xlsx");
        }

        [HttpPost("/Admin/api/Reports/Expenses/ImportExcel")]
        public async Task<IActionResult> ImportExpensesExcel(IFormFile? file, CancellationToken cancellationToken = default)
        {
            if (file == null || file.Length == 0)
            {
                return this.ApiBadRequest("Vui lòng chọn tệp Excel (.xlsx) cần nhập.");
            }
            if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                return this.ApiBadRequest("Chỉ hỗ trợ định dạng tệp Excel chuẩn OpenXML (.xlsx).");
            }
            if (file.Length > 10 * 1024 * 1024)
            {
                return this.ApiBadRequest("Dung lượng tệp không được vượt quá 10 MB.");
            }

            List<List<string>> rows;
            try
            {
                await using var stream = file.OpenReadStream();
                rows = AdminCoreHelpers.ReadXlsxRows(stream);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể đọc tệp Excel nhập khoản chi.");
                return this.ApiBadRequest("Tệp Excel không hợp lệ hoặc bị hỏng cấu trúc .xlsx.");
            }

            if (rows.Count == 0)
            {
                return this.ApiBadRequest("Tệp Excel không có dữ liệu.");
            }

            var validCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "teacher_salary", "facility", "equipment", "other"
            };

            var startRow = 0;
            if (rows.Count > 0)
            {
                var c0 = (rows[0].ElementAtOrDefault(0) ?? string.Empty).Trim().ToLowerInvariant();
                var c1 = (rows[0].ElementAtOrDefault(1) ?? string.Empty).Trim().ToLowerInvariant();
                if (c0.Contains("hạng mục") || c0.Contains("category") || c1.Contains("tiêu đề"))
                {
                    startRow = 1;
                }
            }

            var errors = new List<string>();
            var skippedCount = 0;
            var validRows = new List<(string Category, string Title, decimal Amount, DateTime Date, string? Note)>();

            for (var r = startRow; r < rows.Count; r++)
            {
                var row = rows[r];
                var rawCategory = (row.ElementAtOrDefault(0) ?? string.Empty).Trim();
                var rawTitle = (row.ElementAtOrDefault(1) ?? string.Empty).Trim();
                var rawAmount = (row.ElementAtOrDefault(2) ?? string.Empty).Trim();
                var rawDate = (row.ElementAtOrDefault(3) ?? string.Empty).Trim();
                var rawNote = (row.ElementAtOrDefault(4) ?? string.Empty).Trim();

                if (string.IsNullOrWhiteSpace(rawCategory)
                    && string.IsNullOrWhiteSpace(rawTitle)
                    && string.IsNullOrWhiteSpace(rawAmount)
                    && string.IsNullOrWhiteSpace(rawDate))
                {
                    continue;
                }

                var excelLine = r + 1;
                if (!validCategories.Contains(rawCategory))
                {
                    skippedCount++;
                    errors.Add($"Dòng {excelLine}: Hạng mục '{rawCategory}' không hợp lệ (chỉ nhận teacher_salary, facility, equipment, other).");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(rawTitle) || rawTitle.Length > 200)
                {
                    skippedCount++;
                    errors.Add($"Dòng {excelLine}: Tiêu đề khoản chi trống hoặc vượt quá 200 ký tự.");
                    continue;
                }

                if (!TryParseExcelAmount(rawAmount, out var parsedAmount) || parsedAmount <= 0 || parsedAmount > 9_999_999_999m)
                {
                    skippedCount++;
                    errors.Add($"Dòng {excelLine}: Số tiền '{rawAmount}' không hợp lệ (phải > 0).");
                    continue;
                }

                if (!TryParseExcelExpenseDate(rawDate, out var parsedDate) || parsedDate.Year < 2000 || parsedDate.Year > 2100)
                {
                    skippedCount++;
                    errors.Add($"Dòng {excelLine}: Ngày chi '{rawDate}' không hợp lệ (định dạng YYYY-MM-DD).");
                    continue;
                }

                var cleanNote = string.IsNullOrWhiteSpace(rawNote)
                    ? null
                    : (rawNote.Length > 500 ? rawNote[..500] : rawNote);

                validRows.Add((rawCategory.ToLowerInvariant(), rawTitle, Math.Round(parsedAmount, 0), parsedDate, cleanNote));
            }

            try
            {
                await EnsureAndLoadExpensesAsync(cancellationToken);

                if (validRows.Count > 0)
                {
                    await _expenseFileLock.WaitAsync(cancellationToken);
                    try
                    {
                        var list = await ReadExpensesUnsafeAsync(cancellationToken);
                        var nextId = (list.Count > 0 ? list.Max(x => x.Id) : 0) + 1;
                        foreach (var item in validRows)
                        {
                            list.Add(new ExpenseRecord
                            {
                                Id = nextId,
                                ExpenseCode = $"PC-{item.Date:yyyyMMdd}-{nextId:D3}",
                                Category = item.Category,
                                Title = item.Title,
                                Amount = item.Amount,
                                ExpenseDate = item.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                Note = item.Note
                            });
                            nextId++;
                        }
                        await WriteExpensesUnsafeAsync(list, cancellationToken);
                    }
                    finally
                    {
                        _expenseFileLock.Release();
                    }

                    AdminReadCache.BumpVersion();
                }

                var importedCount = validRows.Count;
                return Ok(new
                {
                    success = true,
                    importedCount,
                    skippedCount,
                    errors,
                    message = importedCount > 0
                        ? $"Đã nhập {importedCount} khoản chi từ Excel{(skippedCount > 0 ? $" (bỏ qua {skippedCount} dòng lỗi)" : "")}."
                        : $"Không nhập được dòng nào (đã bỏ qua {skippedCount} dòng không hợp lệ)."
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể nhập khoản chi từ Excel.");
                return this.ApiServerError("Không thể lưu dữ liệu khoản chi từ tệp Excel.");
            }
        }

        [HttpGet("/Admin/api/Reports/ExportPdf")]
        public async Task<IActionResult> ExportPdf(
            int? year,
            int? quarter,
            int? month,
            int? topMonths,
            string? topScope,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var report = await BuildReportDataAsync(year, quarter, month, topMonths, NormalizeTopScope(topScope), cancellationToken);
                var yearText = report.SelectedYear == 0 ? "Tất cả các năm" : $"Năm {report.SelectedYear}";
                var periodDisplay = report.SelectedMonth > 0
                    ? $"Tháng {report.SelectedMonth} — {yearText}"
                    : (report.SelectedQuarter > 0
                        ? $"Quý {report.SelectedQuarter} — {yearText}"
                        : yearText);
                var fileSlug = report.SelectedYear == 0
                    ? (report.SelectedMonth > 0
                        ? $"Thang-{report.SelectedMonth}-Tat-Ca-Nam"
                        : (report.SelectedQuarter > 0 ? $"Quy-{report.SelectedQuarter}-Tat-Ca-Nam" : "Tat-Ca-Nam"))
                    : (report.SelectedMonth > 0
                        ? $"Thang-{report.SelectedMonth}-Nam-{report.SelectedYear}"
                        : (report.SelectedQuarter > 0 ? $"Quy-{report.SelectedQuarter}-Nam-{report.SelectedYear}" : $"Nam-{report.SelectedYear}"));

                var pdfModel = new AdminPdfReportBuilder.FinancialReportPdfModel(
                    periodDisplay,
                    yearText,
                    DateTime.UtcNow.AddHours(7),
                    report.YearlyOverview.Select(y => new AdminPdfReportBuilder.PdfYearColumn(
                        y.year,
                        y.totalRevenue,
                        y.totalExpense,
                        y.netBalance)).ToList(),
                    report.YearlyTotals.totalRevenue,
                    report.YearlyTotals.totalExpense,
                    report.YearlyTotals.netBalance,
                    report.QuarterlyByCourse.items.Select((c, i) => new AdminPdfReportBuilder.PdfCourseQuarterRow(
                        $"SP{i + 1}",
                        c.courseTitle,
                        c.subjectName,
                        c.q1,
                        c.q2,
                        c.q3,
                        c.q4,
                        c.total)).ToList(),
                    report.QuarterlyByCourse.totals.q1,
                    report.QuarterlyByCourse.totals.q2,
                    report.QuarterlyByCourse.totals.q3,
                    report.QuarterlyByCourse.totals.q4,
                    report.QuarterlyByCourse.totals.total,
                    report.ByTeacher.Select(t => new AdminPdfReportBuilder.PdfTeacherQuarterRow(
                        t.teacherName,
                        t.qualification ?? string.Empty,
                        t.classCount,
                        t.q1,
                        t.q2,
                        t.q3,
                        t.q4,
                        t.total)).ToList(),
                    report.ByStudent.Take(15).Select(s => new AdminPdfReportBuilder.PdfStudentQuarterRow(
                        s.studentName,
                        s.studentEmail,
                        s.classCount,
                        s.q1,
                        s.q2,
                        s.q3,
                        s.q4,
                        s.total)).ToList());

                var pdfBytes = AdminPdfReportBuilder.BuildFinancialReportPdf(pdfModel);
                return File(pdfBytes, AdminPdfReportBuilder.PdfContentType, $"bao-cao-tai-chinh-{fileSlug}.pdf");
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể xuất báo cáo PDF.");
                return this.ApiServerError("Không thể xuất tệp PDF báo cáo.");
            }
        }

        [HttpGet("/Admin/api/Reports/ExportCsv")]
        public async Task<IActionResult> ExportCsv(
            int? year,
            int? quarter,
            int? month,
            int? topMonths,
            string? topScope,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var report = await BuildReportDataAsync(year, quarter, month, topMonths, NormalizeTopScope(topScope), cancellationToken);
                var yearLabel = report.SelectedYear == 0 ? "Tat-Ca-Nam" : $"Nam-{report.SelectedYear}";
                var periodLabel = report.SelectedMonth > 0
                    ? $"Thang-{report.SelectedMonth}-{yearLabel}"
                    : (report.SelectedQuarter > 0
                        ? $"Quy-{report.SelectedQuarter}-{yearLabel}"
                        : yearLabel);

                // Sheet 1: Thu - Chi Nam
                var overviewHeaders = new List<string> { "Chỉ tiêu" };
                overviewHeaders.AddRange(report.OverviewYears.Select(y => $"Năm {y} (VND)"));
                overviewHeaders.Add("Tổng cộng (VND)");

                var revRow = new List<object?> { "Tổng thu" };
                revRow.AddRange(report.YearlyOverview.Select(y => (object?)y.totalRevenue));
                revRow.Add(report.YearlyTotals.totalRevenue);

                var expRow = new List<object?> { "Tổng chi" };
                expRow.AddRange(report.YearlyOverview.Select(y => (object?)y.totalExpense));
                expRow.Add(report.YearlyTotals.totalExpense);

                var netRow = new List<object?> { "Thu - chi" };
                netRow.AddRange(report.YearlyOverview.Select(y => (object?)y.netBalance));
                netRow.Add(report.YearlyTotals.netBalance);

                var overviewRows = new List<IReadOnlyList<object?>> { revRow, expRow, netRow };

                // Sheet 2: Mon Hoc Theo Quy
                var qCourseHeaders = new[]
                {
                    "STT", "Mã SP", "Môn học", "Khóa học",
                    "Quý 1 (VND)", "Quý 2 (VND)", "Quý 3 (VND)", "Quý 4 (VND)", "Tổng cộng TC (VND)"
                };
                var qCourseRows = report.QuarterlyByCourse.items.Select((row, i) => (IReadOnlyList<object?>)
                [
                    i + 1,
                    $"SP{i + 1}",
                    row.courseTitle,
                    row.subjectName,
                    row.q1,
                    row.q2,
                    row.q3,
                    row.q4,
                    row.total
                ]).ToList();
                qCourseRows.Add(
                [
                    "",
                    "",
                    "TỔNG CỘNG",
                    "",
                    report.QuarterlyByCourse.totals.q1,
                    report.QuarterlyByCourse.totals.q2,
                    report.QuarterlyByCourse.totals.q3,
                    report.QuarterlyByCourse.totals.q4,
                    report.QuarterlyByCourse.totals.total
                ]);

                // Sheet 3: Theo Giảng viên
                var byTeacherHeaders = new[]
                {
                    "STT", "Giảng viên", "Trình độ", "Số lớp phụ trách",
                    "Quý 1 (VND)", "Quý 2 (VND)", "Quý 3 (VND)", "Quý 4 (VND)", "Tổng cộng (VND)"
                };
                var byTeacherRows = report.ByTeacher.Select((t, i) => (IReadOnlyList<object?>)
                [
                    i + 1,
                    t.teacherName,
                    t.qualification ?? "--",
                    t.classCount,
                    t.q1,
                    t.q2,
                    t.q3,
                    t.q4,
                    t.total
                ]).ToList();

                // Sheet 4: Theo Học viên
                var byStudentHeaders = new[]
                {
                    "STT", "Học viên", "Email", "Số lớp đăng ký",
                    "Quý 1 (VND)", "Quý 2 (VND)", "Quý 3 (VND)", "Quý 4 (VND)", "Tổng cộng (VND)"
                };
                var byStudentRows = report.ByStudent.Select((s, i) => (IReadOnlyList<object?>)
                [
                    i + 1,
                    s.studentName,
                    s.studentEmail,
                    s.classCount,
                    s.q1,
                    s.q2,
                    s.q3,
                    s.q4,
                    s.total
                ]).ToList();

                // Sheet 5: Chi tiết Khoản chi
                var allExpenses = await LoadAllExpensesWithTeacherSalariesAsync(cancellationToken);
                var exportExpenses = (report.SelectedYear > 0
                        ? allExpenses.Where(e => ParseExpenseDate(e.ExpenseDate).Year == report.SelectedYear)
                        : allExpenses)
                    .OrderByDescending(e => ParseExpenseDate(e.ExpenseDate))
                    .ThenByDescending(e => e.Id)
                    .ToList();

                var expenseHeaders = new[]
                {
                    "STT", "Mã phiếu chi", "Ngày chi", "Nhóm chi phí",
                    "Nội dung khoản chi", "Giảng viên / Phòng học", "Số tiền (VND)", "Ghi chú"
                };
                var expenseRows = exportExpenses.Select((e, i) => (IReadOnlyList<object?>)
                [
                    i + 1,
                    e.ExpenseCode,
                    e.ExpenseDate,
                    FormatExpenseCategoryVi(e.Category),
                    e.Title,
                    BuildExpenseTargetLabel(e),
                    e.Amount,
                    e.Note ?? ""
                ]).ToList();

                // Sheet 6: ThongKe_TheoThang
                var monthlyHeaders = new[]
                {
                    "Tháng", "Lượt ghi danh", "Hoàn thành",
                    "Doanh thu (VND)", "Tổng chi (VND)", "Thu - Chi (VND)"
                };
                var monthlyRows = report.MonthlyTrend.Select(m => (IReadOnlyList<object?>)
                [
                    m.label,
                    m.enrollments,
                    m.completed,
                    m.revenue,
                    m.expense,
                    m.netBalance
                ]).ToList();
                monthlyRows.Add(
                [
                    "TỔNG CỘNG",
                    report.MonthlyTrend.Sum(m => m.enrollments),
                    report.MonthlyTrend.Sum(m => m.completed),
                    report.MonthlyTrend.Sum(m => m.revenue),
                    report.MonthlyTrend.Sum(m => m.expense),
                    report.MonthlyTrend.Sum(m => m.netBalance)
                ]);

                var bytes = AdminCoreHelpers.BuildXlsxWorkbook(
                    new AdminCoreHelpers.ExcelSheetSpec(
                        "Thu - Chi Nam",
                        "TỔNG HỢP THU - CHI - CHÊNH LỆCH THEO NĂM",
                        overviewHeaders,
                        overviewRows),
                    new AdminCoreHelpers.ExcelSheetSpec(
                        "ThongKe_TheoThang",
                        $"THỐNG KÊ DOANH THU, CHI PHÍ & GHI DANH THEO THÁNG ({periodLabel})",
                        monthlyHeaders,
                        monthlyRows),
                    new AdminCoreHelpers.ExcelSheetSpec(
                        "Mon Hoc Theo Quy",
                        $"DOANH THU MÔN HỌC THEO QUÝ ({periodLabel})",
                        qCourseHeaders,
                        qCourseRows),
                    new AdminCoreHelpers.ExcelSheetSpec(
                        "Theo Giảng viên",
                        $"TỔNG TIỀN THU HỌC PHÍ THEO GIẢNG VIÊN ({periodLabel})",
                        byTeacherHeaders,
                        byTeacherRows),
                    new AdminCoreHelpers.ExcelSheetSpec(
                        "Theo Học viên",
                        $"TỔNG TIỀN THU HỌC PHÍ THEO HỌC VIÊN ({periodLabel})",
                        byStudentHeaders,
                        byStudentRows),
                    new AdminCoreHelpers.ExcelSheetSpec(
                        "Khoản chi",
                        $"DANH SÁCH KHOẢN CHI TRUNG TÂM ({yearLabel})",
                        expenseHeaders,
                        expenseRows));

                return File(bytes, AdminCoreHelpers.ExcelContentType, $"bao-cao-thong-ke-{periodLabel}.xlsx");
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể xuất báo cáo Excel.");
                return this.ApiServerError("Không thể xuất tệp báo cáo.");
            }
        }

        private async Task<ReportSummaryResult> BuildReportDataAsync(
            int? year,
            int? quarter,
            int? month,
            int? topMonths,
            string normalizedTopScope,
            CancellationToken cancellationToken)
        {
            await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);

            var todayVn = AdminCoreHelpers.GetTodayVnDate();
            var currentVnYear = todayVn.Year;

            var rawAllEnrollments = await (
                from e in _context.Enrollments.AsNoTracking()
                join u in _context.Users.AsNoTracking() on e.UserId equals u.Id
                join cc in _context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                join c in _context.Courses.AsNoTracking() on cc.CourseId equals c.Id
                join s in _context.Subjects.AsNoTracking() on c.SubjectId equals s.Id into subjGroup
                from subj in subjGroup.DefaultIfEmpty()
                where (e.Status == "active" || e.Status == "completed")
                      && cc.Status != "cancelled"
                select new RawEnrollmentInfo(
                    e.Id,
                    e.UserId,
                    u.FullName,
                    u.Email,
                    e.Status,
                    e.EnrolledAt,
                    cc.Id,
                    cc.ClassCode,
                    cc.ClassName,
                    cc.Status,
                    cc.Price,
                    c.Id,
                    c.Title,
                    c.SubjectId,
                    subj != null ? subj.Name : "Chưa phân khóa")
            ).ToListAsync(cancellationToken);

            var paymentLookup = await LoadLatestPaymentsForEnrollmentsAsync(
                rawAllEnrollments.Select(x => (x.EnrollmentId, x.UserId, x.ClassId)).ToList(),
                cancellationToken);

            var hasAnyMatchedPayment = false;
            var allReconciled = rawAllEnrollments.Select(x =>
            {
                var pay = ResolveLatestPayment(paymentLookup, x.EnrollmentId, x.UserId, x.ClassId);
                if (pay != null) hasAnyMatchedPayment = true;

                var revenue = pay != null
                    ? (string.Equals(pay.Status, "completed", StringComparison.OrdinalIgnoreCase) ? pay.Amount : 0m)
                    : x.Price;

                var isCompleted = string.Equals(x.EnrollmentStatus, "completed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.ClassStatus, "completed", StringComparison.OrdinalIgnoreCase);

                var txDate = ToVnTime(pay?.PaidAt ?? x.EnrolledAt);
                var code = ExtractInvoiceOrTxCode(pay, x.EnrollmentId);

                return new ReconciledTxRow(
                    x.EnrollmentId,
                    x.UserId,
                    x.StudentName,
                    x.StudentEmail,
                    txDate,
                    txDate.Year,
                    txDate.Month,
                    (txDate.Month - 1) / 3 + 1,
                    x.ClassId,
                    x.ClassCode,
                    x.ClassName,
                    x.CourseId,
                    x.CourseTitle,
                    x.SubjectId,
                    x.SubjectName,
                    isCompleted,
                    code,
                    revenue);
            }).ToList();

            var allExpenses = await LoadAllExpensesWithTeacherSalariesAsync(cancellationToken);

            // Cố định tối thiểu 3 năm [2024, 2025, 2026] cộng các năm có phát sinh thu/chi
            var baseYears = new[] { 2024, 2025, 2026, currentVnYear };
            var dataYears = allReconciled.Select(r => r.Year)
                .Concat(allExpenses.Select(e => ParseExpenseDate(e.ExpenseDate).Year))
                .Where(y => y >= 2000 && y <= 2100);

            var overviewYears = baseYears
                .Concat(dataYears)
                .Distinct()
                .OrderBy(y => y)
                .ToList();

            var availableYears = overviewYears
                .OrderByDescending(y => y)
                .ToList();

            int selectedYear;
            if (year.HasValue && year.Value == 0)
            {
                selectedYear = 0; // Tất cả các năm
            }
            else if (year.HasValue && year.Value >= 2000 && year.Value <= 2100)
            {
                selectedYear = year.Value;
                if (!overviewYears.Contains(selectedYear))
                {
                    overviewYears.Add(selectedYear);
                    overviewYears.Sort();
                    availableYears = overviewYears.OrderByDescending(y => y).ToList();
                }
            }
            else
            {
                selectedYear = allReconciled.Any(r => r.Year == currentVnYear) || allReconciled.Count == 0
                    ? currentVnYear
                    : allReconciled.Max(r => r.Year);
            }

            var selectedMonth = month.HasValue && month.Value is >= 1 and <= 12
                ? month.Value
                : 0;

            var selectedQuarter = selectedMonth > 0
                ? 0
                : (quarter.HasValue && quarter.Value is >= 1 and <= 4 ? quarter.Value : 0);

            var selectedTopMonths = topMonths.HasValue && (topMonths.Value is 3 or 6 or 9)
                ? topMonths.Value
                : 0;

            var effectiveTopScope = selectedYear == 0 ? "all" : normalizedTopScope;

            // =================================================================================
            // KHỐI ①: Tổng Thu - Tổng Chi - Thu trừ Chi theo các năm (2024 | 2025 | 2026 | ...)
            // =================================================================================
            var yearlyOverview = overviewYears.Select(y =>
            {
                var yRevRows = allReconciled
                    .Where(r => r.Year == y && r.Revenue > 0)
                    .OrderByDescending(r => r.TxDate)
                    .ThenByDescending(r => r.EnrollmentId)
                    .ToList();

                var yExpRows = allExpenses
                    .Where(e => ParseExpenseDate(e.ExpenseDate).Year == y && e.Amount > 0)
                    .OrderByDescending(e => ParseExpenseDate(e.ExpenseDate))
                    .ThenByDescending(e => e.Id)
                    .ToList();

                var totalRev = yRevRows.Sum(r => r.Revenue);
                var totalExp = yExpRows.Sum(e => e.Amount);

                var revDetails = yRevRows.Select(r => new YearlyRevenueDetailDto(
                    r.Code,
                    r.StudentName,
                    r.CourseTitle,
                    r.ClassCode,
                    r.TxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    r.Revenue)).ToList();

                var expDetails = yExpRows.Select(e => new YearlyExpenseDetailDto(
                    e.ExpenseCode,
                    FormatExpenseCategoryVi(e.Category),
                    BuildExpenseTargetLabel(e),
                    e.Title,
                    e.ExpenseDate,
                    e.Amount)).ToList();

                return new YearlyOverviewItemDto(
                    y,
                    totalRev,
                    totalExp,
                    totalRev - totalExp,
                    revDetails,
                    expDetails);
            }).ToList();

            var yearlyTotals = new YearlyTotalsDto(
                yearlyOverview.Sum(x => x.totalRevenue),
                yearlyOverview.Sum(x => x.totalExpense),
                yearlyOverview.Sum(x => x.netBalance));

            // =================================================================================
            // Load danh mục Môn học, Khóa học, Lớp học, Giảng viên để đối soát đa chiều
            // =================================================================================
            var allCourses = await (
                from c in _context.Courses.AsNoTracking()
                join s in _context.Subjects.AsNoTracking() on c.SubjectId equals s.Id into subjGroup
                from subj in subjGroup.DefaultIfEmpty()
                select new
                {
                    c.Id,
                    c.Title,
                    c.SubjectId,
                    SubjectName = subj != null ? subj.Name : "Chưa phân khóa"
                }
            ).ToListAsync(cancellationToken);

            var allSubjects = await _context.Subjects
                .AsNoTracking()
                .Select(s => new { s.Id, s.Name, s.IsActive })
                .ToListAsync(cancellationToken);

            var allNonCancelledClasses = await _context.CourseClasses
                .AsNoTracking()
                .Where(cc => cc.Status != "cancelled")
                .Select(cc => new { cc.Id, cc.CourseId, cc.ClassCode, cc.ClassName, cc.StartDate, cc.EndDate })
                .ToListAsync(cancellationToken);

            var allTeachers = await (
                from t in _context.Teachers.AsNoTracking()
                join u in _context.Users.AsNoTracking() on t.UserId equals u.Id
                select new
                {
                    t.Id,
                    u.FullName,
                    t.Qualification,
                    t.IsVerified
                }
            ).ToListAsync(cancellationToken);

            var classTeacherLinks = await (
                from ct in _context.ClassTeachers.AsNoTracking()
                join cc in _context.CourseClasses.AsNoTracking() on ct.ClassId equals cc.Id
                where cc.Status != "cancelled"
                select new
                {
                    ct.ClassId,
                    ct.TeacherId,
                    Role = (ct.Role ?? "main").ToLower()
                }
            ).ToListAsync(cancellationToken);

            var linksByClass = classTeacherLinks
                .GroupBy(x => x.ClassId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var reviewStats = await _context.CourseReviews
                .AsNoTracking()
                .GroupBy(r => r.CourseId)
                .Select(g => new
                {
                    CourseId = g.Key,
                    Count = g.Count(),
                    Avg = g.Average(r => (double)r.Rating)
                })
                .ToDictionaryAsync(x => x.CourseId, cancellationToken);

            // =================================================================================
            // KHỐI ②: Doanh thu Môn học (SP1..SPn) theo Quý (Q1, Q2, Q3, Q4, TC)
            // =================================================================================
            var yearScopedRows = selectedYear > 0
                ? allReconciled.Where(r => r.Year == selectedYear).ToList()
                : allReconciled;

            var yearPositiveByCourse = yearScopedRows
                .Where(r => r.Revenue > 0)
                .GroupBy(r => r.CourseId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.TxDate).ThenByDescending(x => x.EnrollmentId).ToList());

            var quarterlyCourseItems = allCourses
                .Select(c =>
                {
                    yearPositiveByCourse.TryGetValue(c.Id, out var cRows);
                    cRows ??= [];

                    var q1List = cRows.Where(r => r.Quarter == 1).ToList();
                    var q2List = cRows.Where(r => r.Quarter == 2).ToList();
                    var q3List = cRows.Where(r => r.Quarter == 3).ToList();
                    var q4List = cRows.Where(r => r.Quarter == 4).ToList();

                    var q1Val = q1List.Sum(r => r.Revenue);
                    var q2Val = q2List.Sum(r => r.Revenue);
                    var q3Val = q3List.Sum(r => r.Revenue);
                    var q4Val = q4List.Sum(r => r.Revenue);
                    var totalVal = q1Val + q2Val + q3Val + q4Val;

                    return new QuarterlyCourseItemDto(
                        c.Id,
                        c.Title,
                        c.SubjectName,
                        q1Val,
                        q2Val,
                        q3Val,
                        q4Val,
                        totalVal,
                        new QuarterlyCourseDetailsDto(
                            MapCourseTxDetails(q1List),
                            MapCourseTxDetails(q2List),
                            MapCourseTxDetails(q3List),
                            MapCourseTxDetails(q4List),
                            MapCourseTxDetails(cRows)));
                })
                .OrderByDescending(x => x.total)
                .ThenBy(x => x.courseTitle)
                .ToList();

            var quarterlyTotals = new QuarterlyTotalsDto(
                quarterlyCourseItems.Sum(x => x.q1),
                quarterlyCourseItems.Sum(x => x.q2),
                quarterlyCourseItems.Sum(x => x.q3),
                quarterlyCourseItems.Sum(x => x.q4),
                quarterlyCourseItems.Sum(x => x.total));

            var quarterlyByCourse = new QuarterlyByCourseEnvelopeDto(
                selectedYear,
                quarterlyCourseItems,
                quarterlyTotals);

            // =================================================================================
            // KHỐI TOP 10 Môn học (3 tháng / 6 tháng / 9 tháng / All)
            // =================================================================================
            IEnumerable<ReconciledTxRow> topSourceRows = effectiveTopScope == "all" || selectedYear == 0
                ? allReconciled
                : allReconciled.Where(r => r.Year == selectedYear);

            if (selectedTopMonths > 0)
            {
                DateTime cutoffStart;
                DateTime cutoffEndExclusive;
                if (effectiveTopScope == "year" && selectedYear > 0 && selectedYear != currentVnYear)
                {
                    cutoffEndExclusive = new DateTime(selectedYear + 1, 1, 1);
                    cutoffStart = new DateTime(selectedYear, Math.Max(1, 12 - selectedTopMonths + 1), 1);
                }
                else
                {
                    cutoffEndExclusive = todayVn.AddDays(1);
                    cutoffStart = todayVn.AddMonths(-selectedTopMonths);
                }

                topSourceRows = topSourceRows.Where(r => r.TxDate.Date >= cutoffStart.Date && r.TxDate.Date < cutoffEndExclusive.Date);
            }

            var topFilteredList = topSourceRows.ToList();
            var topGrandTotal = topFilteredList.Where(r => r.Revenue > 0).Sum(r => r.Revenue);
            var topByCourse = topFilteredList
                .GroupBy(r => r.CourseId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.TxDate).ThenByDescending(x => x.EnrollmentId).ToList());

            var top10Courses = allCourses
                .Select(c =>
                {
                    topByCourse.TryGetValue(c.Id, out var list);
                    list ??= [];
                    var posList = list.Where(r => r.Revenue > 0).ToList();
                    var rev = posList.Sum(r => r.Revenue);
                    var classCnt = list.Select(r => r.ClassId).Distinct().Count();
                    var share = topGrandTotal > 0 ? Math.Round((double)(rev / topGrandTotal) * 100.0, 1) : 0.0;
                    return new
                    {
                        c.Id,
                        c.Title,
                        c.SubjectName,
                        EnrollmentCount = list.Count,
                        ClassCount = classCnt,
                        Revenue = rev,
                        SharePercent = share,
                        Details = MapCourseTxDetails(posList)
                    };
                })
                .OrderByDescending(x => x.Revenue)
                .ThenByDescending(x => x.EnrollmentCount)
                .ThenBy(x => x.Title)
                .Take(10)
                .Select((x, idx) => new TopCourseItemDto(
                    idx + 1,
                    x.Id,
                    x.Title,
                    x.SubjectName,
                    x.EnrollmentCount,
                    x.ClassCount,
                    x.Revenue,
                    x.SharePercent,
                    x.Details))
                .ToList();

            // =================================================================================
            // KHỐI ③: Tổng tiền thu theo Giảng viên phụ trách (NV) & Học viên (KH) theo Quý/Năm
            // =================================================================================
            var teacherAllocMap = new Dictionary<int, List<TeacherRevenueDetailEntry>>();
            var unassignedTeacherEntries = new List<TeacherRevenueDetailEntry>();

            foreach (var row in yearScopedRows.Where(r => r.Revenue > 0))
            {
                if (!linksByClass.TryGetValue(row.ClassId, out var assigned) || assigned.Count == 0)
                {
                    unassignedTeacherEntries.Add(new TeacherRevenueDetailEntry(
                        row.Quarter,
                        row.ClassId,
                        new TeacherTxDetailDto(
                            row.Code,
                            row.StudentName,
                            row.CourseTitle,
                            row.ClassCode,
                            $"Q{row.Quarter}/{row.Year}",
                            row.TxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            row.Revenue)));
                    continue;
                }

                var mains = assigned.Where(a => a.Role == "main").Select(a => a.TeacherId).Distinct().OrderBy(x => x).ToList();
                var recipients = mains.Count > 0
                    ? mains
                    : assigned.Select(a => a.TeacherId).Distinct().OrderBy(x => x).ToList();

                var perTeacher = Math.Floor(row.Revenue / recipients.Count);
                var remainder = row.Revenue - (perTeacher * recipients.Count);

                for (var i = 0; i < recipients.Count; i++)
                {
                    var tid = recipients[i];
                    var shareAmt = perTeacher + (i == 0 ? remainder : 0m);
                    if (shareAmt <= 0) continue;

                    if (!teacherAllocMap.TryGetValue(tid, out var list))
                    {
                        list = [];
                        teacherAllocMap[tid] = list;
                    }

                    list.Add(new TeacherRevenueDetailEntry(
                        row.Quarter,
                        row.ClassId,
                        new TeacherTxDetailDto(
                            row.Code,
                            row.StudentName,
                            row.CourseTitle,
                            row.ClassCode,
                            $"Q{row.Quarter}/{row.Year}",
                            row.TxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            shareAmt)));
                }
            }

            DateTime? yearStart = selectedYear > 0 ? new DateTime(selectedYear, 1, 1) : null;
            DateTime? yearEnd = selectedYear > 0 ? new DateTime(selectedYear + 1, 1, 1) : null;
            var yearActiveClassIds = allNonCancelledClasses
                .Where(cc => !yearStart.HasValue || (cc.StartDate < yearEnd!.Value && cc.EndDate >= yearStart.Value))
                .Select(cc => cc.Id)
                .ToHashSet();

            var byTeacher = allTeachers
                .Select(t =>
                {
                    teacherAllocMap.TryGetValue(t.Id, out var entries);
                    entries ??= [];
                    var ordered = entries.OrderByDescending(e => e.Detail.date).ToList();

                    var assignedClassIds = classTeacherLinks
                        .Where(l => l.TeacherId == t.Id && (yearActiveClassIds.Contains(l.ClassId) || ordered.Any(o => o.ClassId == l.ClassId)))
                        .Select(l => l.ClassId)
                        .Distinct()
                        .Count();

                    var q1List = ordered.Where(e => e.Quarter == 1).Select(e => e.Detail).ToList();
                    var q2List = ordered.Where(e => e.Quarter == 2).Select(e => e.Detail).ToList();
                    var q3List = ordered.Where(e => e.Quarter == 3).Select(e => e.Detail).ToList();
                    var q4List = ordered.Where(e => e.Quarter == 4).Select(e => e.Detail).ToList();
                    var allDetails = ordered.Select(e => e.Detail).ToList();
                    var activeDetails = selectedQuarter > 0
                        ? ordered.Where(e => e.Quarter == selectedQuarter).Select(e => e.Detail).ToList()
                        : allDetails;

                    var q1Val = q1List.Sum(d => d.amount);
                    var q2Val = q2List.Sum(d => d.amount);
                    var q3Val = q3List.Sum(d => d.amount);
                    var q4Val = q4List.Sum(d => d.amount);

                    return new ByTeacherItemDto(
                        t.Id,
                        t.FullName,
                        t.Qualification,
                        assignedClassIds,
                        q1Val,
                        q2Val,
                        q3Val,
                        q4Val,
                        q1Val + q2Val + q3Val + q4Val,
                        activeDetails,
                        new QuarterlyTeacherDetailsDto(q1List, q2List, q3List, q4List, allDetails));
                })
                .OrderByDescending(x => selectedQuarter switch
                {
                    1 => x.q1,
                    2 => x.q2,
                    3 => x.q3,
                    4 => x.q4,
                    _ => x.total
                })
                .ThenByDescending(x => x.total)
                .ThenBy(x => x.teacherName)
                .ToList();

            if (unassignedTeacherEntries.Count > 0)
            {
                var orderedUn = unassignedTeacherEntries.OrderByDescending(e => e.Detail.date).ToList();
                var q1List = orderedUn.Where(e => e.Quarter == 1).Select(e => e.Detail).ToList();
                var q2List = orderedUn.Where(e => e.Quarter == 2).Select(e => e.Detail).ToList();
                var q3List = orderedUn.Where(e => e.Quarter == 3).Select(e => e.Detail).ToList();
                var q4List = orderedUn.Where(e => e.Quarter == 4).Select(e => e.Detail).ToList();
                var allDetails = orderedUn.Select(e => e.Detail).ToList();
                var activeDetails = selectedQuarter > 0
                    ? orderedUn.Where(e => e.Quarter == selectedQuarter).Select(e => e.Detail).ToList()
                    : allDetails;

                var q1Val = q1List.Sum(d => d.amount);
                var q2Val = q2List.Sum(d => d.amount);
                var q3Val = q3List.Sum(d => d.amount);
                var q4Val = q4List.Sum(d => d.amount);

                byTeacher.Add(new ByTeacherItemDto(
                    0,
                    "Lớp chưa phân công giảng viên",
                    "Chưa gán GV",
                    orderedUn.Select(e => e.ClassId).Distinct().Count(),
                    q1Val,
                    q2Val,
                    q3Val,
                    q4Val,
                    q1Val + q2Val + q3Val + q4Val,
                    activeDetails,
                    new QuarterlyTeacherDetailsDto(q1List, q2List, q3List, q4List, allDetails)));
            }

            var byStudent = yearScopedRows
                .GroupBy(r => new { r.UserId, r.StudentName, r.StudentEmail })
                .Select(g =>
                {
                    var ordered = g.OrderByDescending(r => r.TxDate).ThenByDescending(r => r.EnrollmentId).ToList();
                    var posOrdered = ordered.Where(r => r.Revenue > 0).ToList();

                    var q1List = MapStudentTxDetails(posOrdered.Where(r => r.Quarter == 1));
                    var q2List = MapStudentTxDetails(posOrdered.Where(r => r.Quarter == 2));
                    var q3List = MapStudentTxDetails(posOrdered.Where(r => r.Quarter == 3));
                    var q4List = MapStudentTxDetails(posOrdered.Where(r => r.Quarter == 4));
                    var allDetails = MapStudentTxDetails(posOrdered);
                    var activeDetails = selectedQuarter > 0
                        ? MapStudentTxDetails(posOrdered.Where(r => r.Quarter == selectedQuarter))
                        : allDetails;

                    var q1Val = q1List.Sum(d => d.amount);
                    var q2Val = q2List.Sum(d => d.amount);
                    var q3Val = q3List.Sum(d => d.amount);
                    var q4Val = q4List.Sum(d => d.amount);

                    return new ByStudentItemDto(
                        g.Key.UserId,
                        g.Key.StudentName,
                        g.Key.StudentEmail,
                        ordered.Select(r => r.ClassId).Distinct().Count(),
                        q1Val,
                        q2Val,
                        q3Val,
                        q4Val,
                        q1Val + q2Val + q3Val + q4Val,
                        activeDetails,
                        new QuarterlyStudentDetailsDto(q1List, q2List, q3List, q4List, allDetails));
                })
                .OrderByDescending(x => selectedQuarter switch
                {
                    1 => x.q1,
                    2 => x.q2,
                    3 => x.q3,
                    4 => x.q4,
                    _ => x.total
                })
                .ThenByDescending(x => x.total)
                .ThenBy(x => x.studentName)
                .ToList();

            // =================================================================================
            // Giữ tương thích 100% KPI & các bảng phân tích kỳ báo cáo (Year + Quarter / Month)
            // =================================================================================
            var validEnrollments = selectedMonth > 0
                ? yearScopedRows.Where(r => r.Month == selectedMonth).ToList()
                : (selectedQuarter > 0
                    ? yearScopedRows.Where(r => r.Quarter == selectedQuarter).ToList()
                    : yearScopedRows);

            var yearScopedExpenses = (selectedYear > 0
                    ? allExpenses.Where(e => ParseExpenseDate(e.ExpenseDate).Year == selectedYear)
                    : allExpenses)
                .ToList();

            var periodRevenue = validEnrollments.Sum(x => x.Revenue);
            var periodExpenses = yearScopedExpenses
                .Where(e =>
                {
                    var expMonth = ParseExpenseDate(e.ExpenseDate).Month;
                    if (selectedMonth > 0) return expMonth == selectedMonth;
                    if (selectedQuarter > 0) return ((expMonth - 1) / 3 + 1) == selectedQuarter;
                    return true;
                })
                .Sum(e => e.Amount);

            var completedCount = validEnrollments.Count(x => x.IsCompleted);
            var completionRate = validEnrollments.Count > 0
                ? Math.Round(completedCount * 100.0 / validEnrollments.Count, 1)
                : 0.0;

            decimal previousRevenue = 0m;
            double? revenueGrowthPercent = null;
            if (selectedYear > 0)
            {
                DateTime rangeStart;
                DateTime prevStart;
                DateTime prevEnd;
                if (selectedMonth > 0)
                {
                    rangeStart = new DateTime(selectedYear, selectedMonth, 1);
                    prevStart = rangeStart.AddMonths(-1);
                    prevEnd = rangeStart;
                }
                else
                {
                    var startMonth = selectedQuarter > 0 ? (selectedQuarter - 1) * 3 + 1 : 1;
                    var monthCount = selectedQuarter > 0 ? 3 : 12;
                    rangeStart = new DateTime(selectedYear, startMonth, 1);
                    prevStart = rangeStart.AddMonths(-monthCount);
                    prevEnd = rangeStart;
                }

                previousRevenue = allReconciled
                    .Where(r => r.TxDate >= prevStart && r.TxDate < prevEnd)
                    .Sum(r => r.Revenue);
                if (previousRevenue > 0)
                {
                    revenueGrowthPercent = Math.Round((double)((periodRevenue - previousRevenue) / previousRevenue) * 100.0, 1);
                }
            }

            var retentionCutoff = selectedYear > 0
                ? (selectedMonth > 0
                    ? new DateTime(selectedYear, selectedMonth, 1).AddMonths(1)
                    : (selectedQuarter > 0
                        ? new DateTime(selectedYear, (selectedQuarter - 1) * 3 + 1, 1).AddMonths(3)
                        : new DateTime(selectedYear + 1, 1, 1)))
                : DateTime.MaxValue;

            var studentClassCounts = allReconciled
                .Where(r => r.TxDate < retentionCutoff)
                .GroupBy(r => r.UserId)
                .Select(g => g.Select(x => x.ClassId).Distinct().Count())
                .ToList();

            var totalEnrolledStudents = studentClassCounts.Count;
            var returningStudents = studentClassCounts.Count(cnt => cnt >= 2);
            var retentionRate = totalEnrolledStudents > 0
                ? Math.Round(returningStudents * 100.0 / totalEnrolledStudents, 1)
                : 0.0;

            var activeStudents = await _context.Users
                .AsNoTracking()
                .CountAsync(u => u.Role == "student" && u.IsActive, cancellationToken);

            var openClasses = await _context.CourseClasses
                .AsNoTracking()
                .CountAsync(cc => cc.Status == "ongoing" || cc.Status == "upcoming", cancellationToken);

            var totalReviewCount = reviewStats.Values.Sum(x => x.Count);
            var overallRating = totalReviewCount > 0
                ? Math.Round(reviewStats.Values.Sum(x => x.Avg * x.Count) / totalReviewCount, 1)
                : 0.0;

            var trendStartMonth = (selectedMonth == 0 && selectedQuarter > 0) ? (selectedQuarter - 1) * 3 + 1 : 1;
            var trendMonthCount = (selectedMonth == 0 && selectedQuarter > 0) ? 3 : 12;

            var periodStartMonth = selectedMonth > 0
                ? selectedMonth
                : (selectedQuarter > 0 ? (selectedQuarter - 1) * 3 + 1 : 1);
            var periodMonthCount = selectedMonth > 0
                ? 1
                : (selectedQuarter > 0 ? 3 : 12);

            var monthlyTrend = Enumerable.Range(trendStartMonth, trendMonthCount)
                .Select(m =>
                {
                    var monthRows = yearScopedRows.Where(x => x.Month == m).ToList();
                    var monthPosRows = monthRows
                        .Where(r => r.Revenue > 0)
                        .OrderByDescending(r => r.TxDate)
                        .ThenByDescending(r => r.EnrollmentId)
                        .ToList();
                    var monthExpRows = yearScopedExpenses
                        .Where(e => ParseExpenseDate(e.ExpenseDate).Month == m && e.Amount > 0)
                        .OrderByDescending(e => ParseExpenseDate(e.ExpenseDate))
                        .ThenByDescending(e => e.Id)
                        .ToList();

                    var mRev = monthPosRows.Sum(x => x.Revenue);
                    var mExp = monthExpRows.Sum(e => e.Amount);

                    var revDetails = monthPosRows.Select(r => new YearlyRevenueDetailDto(
                        r.Code,
                        r.StudentName,
                        r.CourseTitle,
                        r.ClassCode,
                        r.TxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        r.Revenue)).ToList();

                    var expDetails = monthExpRows.Select(e => new YearlyExpenseDetailDto(
                        e.ExpenseCode,
                        FormatExpenseCategoryVi(e.Category),
                        BuildExpenseTargetLabel(e),
                        e.Title,
                        e.ExpenseDate,
                        e.Amount)).ToList();

                    return new MonthlyTrendItemDto(
                        m,
                        $"T{m}",
                        monthRows.Count,
                        monthRows.Count(x => x.IsCompleted),
                        mRev,
                        mExp,
                        mRev - mExp,
                        revDetails,
                        expDetails);
                })
                .ToList();

            var enrolledClassIdsInPeriod = validEnrollments.Select(x => x.ClassId).ToHashSet();
            var periodClassIds = allNonCancelledClasses
                .Where(cc =>
                {
                    if (enrolledClassIdsInPeriod.Contains(cc.Id)) return true;
                    if (selectedYear <= 0) return true;
                    var pStart = new DateTime(selectedYear, periodStartMonth, 1);
                    var pEnd = pStart.AddMonths(periodMonthCount);
                    return cc.StartDate < pEnd && cc.EndDate >= pStart;
                })
                .Select(cc => cc.Id)
                .ToHashSet();

            var periodClassCountByCourse = allNonCancelledClasses
                .Where(cc => periodClassIds.Contains(cc.Id))
                .GroupBy(cc => cc.CourseId)
                .ToDictionary(g => g.Key, g => g.Count());

            var enrollmentsByCourse = validEnrollments
                .GroupBy(x => x.CourseId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var courseBreakdown = allCourses
                .Select(c =>
                {
                    enrollmentsByCourse.TryGetValue(c.Id, out var list);
                    var classCount = periodClassCountByCourse.GetValueOrDefault(c.Id);
                    var count = list?.Count ?? 0;
                    var completed = list?.Count(x => x.IsCompleted) ?? 0;
                    var revenue = list?.Sum(x => x.Revenue) ?? 0m;
                    var rate = count > 0 ? Math.Round(completed * 100.0 / count, 1) : 0.0;
                    double? avgRating = reviewStats.TryGetValue(c.Id, out var rInfo)
                        ? Math.Round(rInfo.Avg, 1)
                        : null;

                    return new CourseBreakdownRow(
                        c.Id,
                        c.Title,
                        c.SubjectName,
                        classCount,
                        count,
                        completed,
                        rate,
                        avgRating,
                        revenue);
                })
                .OrderByDescending(x => x.revenue)
                .ThenByDescending(x => x.enrollmentCount)
                .ThenBy(x => x.courseTitle)
                .ToList();

            var coursesBySubject = allCourses.GroupBy(c => c.SubjectId).ToDictionary(g => g.Key, g => g.ToList());
            var enrollmentsBySubject = validEnrollments.GroupBy(x => x.SubjectId).ToDictionary(g => g.Key, g => g.ToList());

            var subjectBreakdown = allSubjects
                .Select(s =>
                {
                    coursesBySubject.TryGetValue(s.Id, out var subjCourses);
                    enrollmentsBySubject.TryGetValue(s.Id, out var list);
                    var count = list?.Count ?? 0;
                    var completed = list?.Count(x => x.IsCompleted) ?? 0;
                    var revenue = list?.Sum(x => x.Revenue) ?? 0m;
                    var rate = count > 0 ? Math.Round(completed * 100.0 / count, 1) : 0.0;
                    var share = periodRevenue > 0 ? Math.Round((double)(revenue / periodRevenue) * 100.0, 1) : 0.0;
                    var subjClassCount = subjCourses?.Sum(c => periodClassCountByCourse.GetValueOrDefault(c.Id)) ?? 0;

                    return new SubjectBreakdownRow(
                        s.Id,
                        s.Name,
                        s.IsActive,
                        subjCourses?.Count ?? 0,
                        subjClassCount,
                        count,
                        completed,
                        rate,
                        share,
                        revenue);
                })
                .OrderByDescending(x => x.revenue)
                .ThenByDescending(x => x.enrollmentCount)
                .ThenBy(x => x.subjectName)
                .ToList();

            var periodLinksByTeacher = classTeacherLinks
                .Where(x => periodClassIds.Contains(x.ClassId))
                .GroupBy(x => x.TeacherId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var revByTeacher = new Dictionary<int, decimal>();
            var enrollByTeacher = new Dictionary<int, int>();
            var compByTeacher = new Dictionary<int, int>();
            decimal unassignedRevenue = 0m;
            int unassignedEnrollments = 0;
            int unassignedCompleted = 0;
            int unassignedClassCount = 0;

            foreach (var kv in validEnrollments.GroupBy(x => x.ClassId))
            {
                var classId = kv.Key;
                var clsList = kv.ToList();
                var clsRevenue = clsList.Sum(x => x.Revenue);
                var clsCount = clsList.Count;
                var clsCompleted = clsList.Count(x => x.IsCompleted);

                if (!linksByClass.TryGetValue(classId, out var assigned) || assigned.Count == 0)
                {
                    unassignedRevenue += clsRevenue;
                    unassignedEnrollments += clsCount;
                    unassignedCompleted += clsCompleted;
                    unassignedClassCount++;
                    continue;
                }

                var mains = assigned.Where(a => a.Role == "main").Select(a => a.TeacherId).Distinct().OrderBy(x => x).ToList();
                var recipients = mains.Count > 0
                    ? mains
                    : assigned.Select(a => a.TeacherId).Distinct().OrderBy(x => x).ToList();

                var perTeacher = Math.Floor(clsRevenue / recipients.Count);
                var remainder = clsRevenue - (perTeacher * recipients.Count);

                for (var i = 0; i < recipients.Count; i++)
                {
                    var tid = recipients[i];
                    enrollByTeacher[tid] = enrollByTeacher.GetValueOrDefault(tid) + clsCount;
                    compByTeacher[tid] = compByTeacher.GetValueOrDefault(tid) + clsCompleted;
                    var share = perTeacher + (i == 0 ? remainder : 0m);
                    revByTeacher[tid] = revByTeacher.GetValueOrDefault(tid) + share;
                }
            }

            var teacherBreakdown = allTeachers
                .Select(t =>
                {
                    periodLinksByTeacher.TryGetValue(t.Id, out var tLinks);
                    var assignedClasses = tLinks?.Select(x => x.ClassId).Distinct().Count() ?? 0;
                    var mainClasses = tLinks?.Where(x => x.Role == "main").Select(x => x.ClassId).Distinct().Count() ?? 0;
                    var count = enrollByTeacher.GetValueOrDefault(t.Id);
                    var completed = compByTeacher.GetValueOrDefault(t.Id);
                    var revenue = revByTeacher.GetValueOrDefault(t.Id);
                    var rate = count > 0 ? Math.Round(completed * 100.0 / count, 1) : 0.0;
                    var share = periodRevenue > 0 ? Math.Round((double)(revenue / periodRevenue) * 100.0, 1) : 0.0;

                    return new TeacherBreakdownRow(
                        t.Id,
                        t.FullName,
                        t.Qualification,
                        t.IsVerified,
                        assignedClasses,
                        mainClasses,
                        count,
                        completed,
                        rate,
                        share,
                        revenue);
                })
                .OrderByDescending(x => x.revenue)
                .ThenByDescending(x => x.enrollmentCount)
                .ThenBy(x => x.teacherName)
                .ToList();

            if (unassignedRevenue > 0 || unassignedEnrollments > 0)
            {
                var unRate = unassignedEnrollments > 0 ? Math.Round(unassignedCompleted * 100.0 / unassignedEnrollments, 1) : 0.0;
                var unShare = periodRevenue > 0 ? Math.Round((double)(unassignedRevenue / periodRevenue) * 100.0, 1) : 0.0;
                teacherBreakdown.Add(new TeacherBreakdownRow(
                    0,
                    "Lớp chưa phân công giảng viên",
                    null,
                    false,
                    unassignedClassCount,
                    0,
                    unassignedEnrollments,
                    unassignedCompleted,
                    unRate,
                    unShare,
                    unassignedRevenue));
            }

            var kpi = new
            {
                periodRevenue,
                periodExpenses,
                periodNetBalance = periodRevenue - periodExpenses,
                previousRevenue,
                revenueGrowthPercent,
                validEnrollmentCount = validEnrollments.Count,
                completedCount,
                completionRate,
                retentionRate,
                returningStudents,
                totalEnrolledStudents,
                activeStudents,
                openClasses,
                overallRating,
                totalReviewCount,
                revenueSource = hasAnyMatchedPayment ? "payments" : "enrollments_estimate"
            };

            return new ReportSummaryResult(
                selectedYear,
                selectedQuarter,
                selectedMonth,
                selectedTopMonths,
                effectiveTopScope,
                availableYears,
                overviewYears,
                kpi,
                yearlyOverview,
                yearlyTotals,
                quarterlyByCourse,
                top10Courses,
                byTeacher,
                byStudent,
                monthlyTrend,
                courseBreakdown,
                subjectBreakdown,
                teacherBreakdown);
        }

        // =================================================================================
        // Quản lý lưu trữ Khoản chi không đổi DB (App_Data/admin-expenses.json)
        // =================================================================================
        private string GetExpensesFilePath() =>
            Path.Combine(_env.ContentRootPath, "App_Data", "admin-expenses.json");

        private async Task<List<ExpenseRecord>> EnsureAndLoadExpensesAsync(CancellationToken cancellationToken)
        {
            var filePath = GetExpensesFilePath();
            if (!System.IO.File.Exists(filePath))
            {
                return [];
            }

            await _expenseFileLock.WaitAsync(cancellationToken);
            try
            {
                return await ReadExpensesUnsafeAsync(cancellationToken);
            }
            finally
            {
                _expenseFileLock.Release();
            }
        }

        private async Task<List<ExpenseRecord>> LoadAllExpensesWithTeacherSalariesAsync(CancellationToken cancellationToken)
        {
            var manualExpenses = await EnsureAndLoadExpensesAsync(cancellationToken);

            var activeTeachers = await (
                from t in _context.Teachers.AsNoTracking()
                join u in _context.Users.AsNoTracking() on t.UserId equals u.Id
                where u.IsActive && t.Salary > 0
                select new { t.Id, u.FullName, t.Salary, t.CreatedAt }
            ).ToListAsync(cancellationToken);

            if (activeTeachers.Count == 0)
            {
                return manualExpenses;
            }

            var manualSalaryKeys = new HashSet<(int TeacherId, int Year, int Month)>();
            foreach (var exp in manualExpenses)
            {
                if (string.Equals(exp.Category, "teacher_salary", StringComparison.OrdinalIgnoreCase)
                    && exp.TeacherId is int manualTeacherId)
                {
                    var parsedDate = ParseExpenseDate(exp.ExpenseDate);
                    manualSalaryKeys.Add((manualTeacherId, parsedDate.Year, parsedDate.Month));
                }
            }

            var merged = new List<ExpenseRecord>(manualExpenses);
            var todayVn = AdminCoreHelpers.GetTodayVnDate();

            foreach (var teacher in activeTeachers)
            {
                var startVn = ToVnTime(teacher.CreatedAt);
                if (startVn.Year < 2024)
                {
                    startVn = new DateTime(2024, 1, 1);
                }

                var teacherName = string.IsNullOrWhiteSpace(teacher.FullName)
                    ? $"GV #{teacher.Id}"
                    : teacher.FullName.Trim();

                var curYear = startVn.Year;
                var curMonth = startVn.Month;

                while (curYear < todayVn.Year || (curYear == todayVn.Year && curMonth <= todayVn.Month))
                {
                    if (!manualSalaryKeys.Contains((teacher.Id, curYear, curMonth)))
                    {
                        var expenseDate = (curYear == todayVn.Year && curMonth == todayVn.Month)
                            ? todayVn
                            : new DateTime(curYear, curMonth, DateTime.DaysInMonth(curYear, curMonth));

                        merged.Add(new ExpenseRecord
                        {
                            Id = -(teacher.Id * 10000 + curYear * 100 + curMonth),
                            ExpenseCode = $"LUONG-{curYear}{curMonth:D2}-GV{teacher.Id}",
                            Category = "teacher_salary",
                            TeacherId = teacher.Id,
                            TeacherName = teacherName,
                            Title = $"Lương giảng viên tháng {curMonth:D2}/{curYear} - {teacherName}",
                            Amount = teacher.Salary,
                            ExpenseDate = expenseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            Note = "Tự động tổng hợp từ mức lương giảng viên"
                        });
                    }

                    curMonth++;
                    if (curMonth > 12)
                    {
                        curMonth = 1;
                        curYear++;
                    }
                }
            }

            return merged;
        }

        private async Task<List<ExpenseRecord>> ReadExpensesUnsafeAsync(CancellationToken cancellationToken)
        {
            var filePath = GetExpensesFilePath();
            if (!System.IO.File.Exists(filePath))
            {
                return [];
            }

            var rawJson = (await System.IO.File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken)).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<ExpenseRecord>>(rawJson, _jsonOptions) ?? [];
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Tệp admin-expenses.json bị lỗi định dạng JSON.");
                return [];
            }
        }

        private async Task WriteExpensesUnsafeAsync(List<ExpenseRecord> items, CancellationToken cancellationToken)
        {
            var filePath = GetExpensesFilePath();
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(items, _jsonOptions);
            var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
            await System.IO.File.WriteAllTextAsync(tempPath, json, new UTF8Encoding(false), cancellationToken);
            System.IO.File.Move(tempPath, filePath, overwrite: true);
        }

        private static string NormalizeTopScope(string? topScope) =>
            string.Equals((topScope ?? string.Empty).Trim(), "all", StringComparison.OrdinalIgnoreCase)
                ? "all"
                : "year";

        private static string NormalizeExpenseCategory(string? category) =>
            (category ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "teacher_salary" => "teacher_salary",
                "facility" => "facility",
                "equipment" => "equipment",
                _ => "other"
            };

        private static string FormatExpenseCategoryVi(string? category) =>
            (category ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "teacher_salary" => "Lương hợp đồng GV",
                "facility" => "Vận hành phòng học",
                "equipment" => "Trang thiết bị",
                _ => "Chi phí khác"
            };

        private static string BuildExpenseTargetLabel(ExpenseRecord e)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(e.TeacherName)) parts.Add($"GV: {e.TeacherName}");
            if (!string.IsNullOrWhiteSpace(e.ClassroomName)) parts.Add($"Phòng: {e.ClassroomName}");
            return parts.Count > 0 ? string.Join(" • ", parts) : "Trung tâm chung";
        }

        private static DateTime ParseExpenseDate(string? dateStr)
        {
            if (!string.IsNullOrWhiteSpace(dateStr)
                && DateTime.TryParseExact(dateStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                return dt;
            }
            if (!string.IsNullOrWhiteSpace(dateStr)
                && DateTime.TryParse(dateStr.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                return dt;
            }
            return new DateTime(2026, 1, 1);
        }

        private static bool TryParseExcelAmount(string raw, out decimal amount)
        {
            amount = 0m;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            var cleaned = raw
                .Replace("₫", "", StringComparison.Ordinal)
                .Replace("VND", "", StringComparison.OrdinalIgnoreCase)
                .Replace("vnđ", "", StringComparison.OrdinalIgnoreCase)
                .Replace(" ", "", StringComparison.Ordinal)
                .Trim();

            if (_vnThousandDotRegex.IsMatch(cleaned))
            {
                var noDots = cleaned.Replace(".", "", StringComparison.Ordinal);
                return decimal.TryParse(noDots, NumberStyles.Integer | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount);
            }

            if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out amount))
            {
                return true;
            }

            var digitsOnly = cleaned.Replace(".", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal);
            return decimal.TryParse(digitsOnly, NumberStyles.Any, CultureInfo.InvariantCulture, out amount);
        }

        private static bool TryParseExcelExpenseDate(string raw, out DateTime date)
        {
            date = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var trimmed = raw.Trim();

            string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy/MM/dd", "MM/dd/yyyy"];
            if (DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                return true;
            }

            if (double.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out var oaSerial)
                && oaSerial >= 30000 && oaSerial <= 80000)
            {
                date = DateTime.FromOADate(oaSerial).Date;
                return true;
            }

            return DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        private static ExpenseItemDto MapExpenseDto(ExpenseRecord e) => new(
            e.Id,
            e.ExpenseCode,
            e.Category,
            FormatExpenseCategoryVi(e.Category),
            e.TeacherId,
            e.TeacherName,
            e.ClassroomId,
            e.ClassroomName,
            BuildExpenseTargetLabel(e),
            e.Title,
            e.Amount,
            e.ExpenseDate,
            e.Note,
            e.Id < 0);

        private static string ExtractInvoiceOrTxCode(PaymentMiniRow? pay, int enrollmentId)
        {
            if (pay != null)
            {
                if (!string.IsNullOrWhiteSpace(pay.Note))
                {
                    var m = _invCodeRegex.Match(pay.Note);
                    if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value))
                    {
                        return m.Groups[1].Value.Trim();
                    }
                }
                if (!string.IsNullOrWhiteSpace(pay.TransactionCode))
                {
                    return pay.TransactionCode;
                }
            }
            return $"GD-{enrollmentId:D4}";
        }

        private static List<CourseTxDetailDto> MapCourseTxDetails(IEnumerable<ReconciledTxRow> rows) =>
            rows.Select(r => new CourseTxDetailDto(
                r.Code,
                r.StudentName,
                r.ClassCode,
                $"Q{r.Quarter}/{r.Year}",
                r.TxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.Revenue)).ToList();

        private static List<StudentTxDetailDto> MapStudentTxDetails(IEnumerable<ReconciledTxRow> rows) =>
            rows.Select(r => new StudentTxDetailDto(
                r.Code,
                r.CourseTitle,
                r.ClassCode,
                $"Q{r.Quarter}/{r.Year}",
                r.TxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.Revenue)).ToList();

        private async Task<EnrollmentPaymentLookup> LoadLatestPaymentsForEnrollmentsAsync(
            List<(int EnrollmentId, int UserId, int ClassId)> keys,
            CancellationToken cancellationToken)
        {
            if (keys.Count == 0)
            {
                return new EnrollmentPaymentLookup(
                    new Dictionary<int, PaymentMiniRow>(),
                    new Dictionary<(int UserId, int ClassId), PaymentMiniRow>());
            }

            var enrollmentIds = keys.Select(k => k.EnrollmentId).Distinct().ToList();
            var userIds = keys.Select(k => k.UserId).Distinct().ToList();
            var classIds = keys.Select(k => k.ClassId).Distinct().ToList();

            var rawPayments = await _context.Payments
                .AsNoTracking()
                .Where(p => (p.EnrollmentId != null && enrollmentIds.Contains(p.EnrollmentId.Value))
                            || (p.EnrollmentId == null && userIds.Contains(p.UserId) && classIds.Contains(p.ClassId)))
                .OrderByDescending(p => p.Id)
                .Select(p => new PaymentMiniRow(
                    p.Id,
                    p.EnrollmentId,
                    p.UserId,
                    p.ClassId,
                    p.TransactionCode,
                    p.Status,
                    p.Amount,
                    p.PaidAt ?? p.CreatedAt,
                    p.Note))
                .ToListAsync(cancellationToken);

            var byEnrollment = rawPayments
                .Where(p => p.EnrollmentId.HasValue)
                .GroupBy(p => p.EnrollmentId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var byLegacyPair = rawPayments
                .Where(p => !p.EnrollmentId.HasValue)
                .GroupBy(p => (p.UserId, p.ClassId))
                .ToDictionary(g => g.Key, g => g.First());

            return new EnrollmentPaymentLookup(byEnrollment, byLegacyPair);
        }

        private static PaymentMiniRow? ResolveLatestPayment(
            EnrollmentPaymentLookup lookup,
            int enrollmentId,
            int userId,
            int classId)
        {
            if (lookup.ByEnrollment.TryGetValue(enrollmentId, out var pay))
            {
                return pay;
            }
            lookup.ByLegacyPair.TryGetValue((userId, classId), out pay);
            return pay;
        }

        // =================================================================================
        // Records & DTOs
        // =================================================================================
        public sealed class CreateExpenseRequest
        {
            public string? Category { get; set; }
            public int? TeacherId { get; set; }
            public int? ClassroomId { get; set; }
            public string? Title { get; set; }
            public decimal Amount { get; set; }
            public string? ExpenseDate { get; set; }
            public string? Note { get; set; }
        }

        private sealed class ExpenseRecord
        {
            public int Id { get; set; }
            public string ExpenseCode { get; set; } = string.Empty;
            public string Category { get; set; } = "other";
            public int? TeacherId { get; set; }
            public string? TeacherName { get; set; }
            public int? ClassroomId { get; set; }
            public string? ClassroomName { get; set; }
            public string Title { get; set; } = string.Empty;
            public decimal Amount { get; set; }
            public string ExpenseDate { get; set; } = string.Empty;
            public string? Note { get; set; }
        }

        private sealed record ExpenseItemDto(
            int id,
            string expenseCode,
            string category,
            string categoryLabel,
            int? teacherId,
            string? teacherName,
            int? classroomId,
            string? classroomName,
            string targetName,
            string title,
            decimal amount,
            string expenseDate,
            string? note,
            bool isAutoSalary);

        private sealed record PaymentMiniRow(
            int Id,
            int? EnrollmentId,
            int UserId,
            int ClassId,
            string TransactionCode,
            string Status,
            decimal Amount,
            DateTime? PaidAt,
            string? Note);

        private sealed record EnrollmentPaymentLookup(
            Dictionary<int, PaymentMiniRow> ByEnrollment,
            Dictionary<(int UserId, int ClassId), PaymentMiniRow> ByLegacyPair);

        private sealed record RawEnrollmentInfo(
            int EnrollmentId,
            int UserId,
            string StudentName,
            string StudentEmail,
            string EnrollmentStatus,
            DateTime EnrolledAt,
            int ClassId,
            string ClassCode,
            string ClassName,
            string ClassStatus,
            decimal Price,
            int CourseId,
            string CourseTitle,
            int SubjectId,
            string SubjectName);

        private sealed record ReconciledTxRow(
            int EnrollmentId,
            int UserId,
            string StudentName,
            string StudentEmail,
            DateTime TxDate,
            int Year,
            int Month,
            int Quarter,
            int ClassId,
            string ClassCode,
            string ClassName,
            int CourseId,
            string CourseTitle,
            int SubjectId,
            string SubjectName,
            bool IsCompleted,
            string Code,
            decimal Revenue);

        private sealed record YearlyRevenueDetailDto(
            string code,
            string studentName,
            string courseTitle,
            string classCode,
            string date,
            decimal amount);

        private sealed record YearlyExpenseDetailDto(
            string code,
            string categoryLabel,
            string targetName,
            string title,
            string date,
            decimal amount);

        private sealed record YearlyOverviewItemDto(
            int year,
            decimal totalRevenue,
            decimal totalExpense,
            decimal netBalance,
            List<YearlyRevenueDetailDto> revenueItems,
            List<YearlyExpenseDetailDto> expenseItems);

        private sealed record YearlyTotalsDto(
            decimal totalRevenue,
            decimal totalExpense,
            decimal netBalance);

        private sealed record CourseTxDetailDto(
            string code,
            string studentName,
            string classCode,
            string quarter,
            string date,
            decimal amount);

        private sealed record QuarterlyCourseDetailsDto(
            List<CourseTxDetailDto> q1,
            List<CourseTxDetailDto> q2,
            List<CourseTxDetailDto> q3,
            List<CourseTxDetailDto> q4,
            List<CourseTxDetailDto> total);

        private sealed record QuarterlyCourseItemDto(
            int courseId,
            string courseTitle,
            string subjectName,
            decimal q1,
            decimal q2,
            decimal q3,
            decimal q4,
            decimal total,
            QuarterlyCourseDetailsDto qDetails);

        private sealed record QuarterlyTotalsDto(
            decimal q1,
            decimal q2,
            decimal q3,
            decimal q4,
            decimal total);

        private sealed record QuarterlyByCourseEnvelopeDto(
            int selectedYear,
            List<QuarterlyCourseItemDto> items,
            QuarterlyTotalsDto totals);

        private sealed record TopCourseItemDto(
            int rank,
            int courseId,
            string courseTitle,
            string subjectName,
            int enrollmentCount,
            int classCount,
            decimal revenue,
            double sharePercent,
            List<CourseTxDetailDto> details);

        private sealed record TeacherTxDetailDto(
            string code,
            string studentName,
            string courseTitle,
            string classCode,
            string quarter,
            string date,
            decimal amount);

        private sealed record TeacherRevenueDetailEntry(
            int Quarter,
            int ClassId,
            TeacherTxDetailDto Detail);

        private sealed record QuarterlyTeacherDetailsDto(
            List<TeacherTxDetailDto> q1,
            List<TeacherTxDetailDto> q2,
            List<TeacherTxDetailDto> q3,
            List<TeacherTxDetailDto> q4,
            List<TeacherTxDetailDto> total);

        private sealed record ByTeacherItemDto(
            int teacherId,
            string teacherName,
            string? qualification,
            int classCount,
            decimal q1,
            decimal q2,
            decimal q3,
            decimal q4,
            decimal total,
            List<TeacherTxDetailDto> details,
            QuarterlyTeacherDetailsDto qDetails);

        private sealed record StudentTxDetailDto(
            string code,
            string courseTitle,
            string classCode,
            string quarter,
            string date,
            decimal amount);

        private sealed record QuarterlyStudentDetailsDto(
            List<StudentTxDetailDto> q1,
            List<StudentTxDetailDto> q2,
            List<StudentTxDetailDto> q3,
            List<StudentTxDetailDto> q4,
            List<StudentTxDetailDto> total);

        private sealed record ByStudentItemDto(
            int studentId,
            string studentName,
            string studentEmail,
            int classCount,
            decimal q1,
            decimal q2,
            decimal q3,
            decimal q4,
            decimal total,
            List<StudentTxDetailDto> details,
            QuarterlyStudentDetailsDto qDetails);

        private sealed record CourseBreakdownRow(
            int courseId,
            string courseTitle,
            string subjectName,
            int classCount,
            int enrollmentCount,
            int completedCount,
            double completionRate,
            double? averageRating,
            decimal revenue);

        private sealed record SubjectBreakdownRow(
            int subjectId,
            string subjectName,
            bool isActive,
            int courseCount,
            int classCount,
            int enrollmentCount,
            int completedCount,
            double completionRate,
            double revenueSharePercent,
            decimal revenue);

        private sealed record TeacherBreakdownRow(
            int teacherId,
            string teacherName,
            string? qualification,
            bool isVerified,
            int assignedClassCount,
            int mainClassCount,
            int enrollmentCount,
            int completedCount,
            double completionRate,
            double revenueSharePercent,
            decimal revenue);

        private sealed record MonthlyTrendItemDto(
            int month,
            string label,
            int enrollments,
            int completed,
            decimal revenue,
            decimal expense,
            decimal netBalance,
            List<YearlyRevenueDetailDto> revenueItems,
            List<YearlyExpenseDetailDto> expenseItems);

        private sealed record ReportSummaryResult(
            int SelectedYear,
            int SelectedQuarter,
            int SelectedMonth,
            int SelectedTopMonths,
            string SelectedTopScope,
            List<int> AvailableYears,
            List<int> OverviewYears,
            object Kpi,
            List<YearlyOverviewItemDto> YearlyOverview,
            YearlyTotalsDto YearlyTotals,
            QuarterlyByCourseEnvelopeDto QuarterlyByCourse,
            List<TopCourseItemDto> Top10Courses,
            List<ByTeacherItemDto> ByTeacher,
            List<ByStudentItemDto> ByStudent,
            List<MonthlyTrendItemDto> MonthlyTrend,
            List<CourseBreakdownRow> CourseBreakdown,
            List<SubjectBreakdownRow> SubjectBreakdown,
            List<TeacherBreakdownRow> TeacherBreakdown);
    }
}
