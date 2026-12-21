using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CNPM_EnglishLearning.Data;
using CNPM_EnglishLearning.Models.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CNPM_EnglishLearning.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "admin")]
    public class EnrollmentsController : Controller
    {
        private const long ClassLockOffset = 100_000_000L;
        private const long TimeSlotLockKey = 700_000_000L;
        private const long StudentLockOffset = 800_000_000L;
        private const long VoucherLockOffset = 900_000_000L;

        private readonly ApplicationDbContext _context;
        private readonly ILogger<EnrollmentsController> _logger;

        private static readonly HashSet<string> ValidStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "active", "completed", "cancelled"
        };

        private static readonly HashSet<string> ValidPaymentMethods = new(StringComparer.OrdinalIgnoreCase)
        {
            "bank_transfer", "cash"
        };

        private static readonly HashSet<string> ValidPaymentStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "pending", "completed", "failed", "refunded"
        };

        public EnrollmentsController(ApplicationDbContext context, ILogger<EnrollmentsController> logger)
        {
            _context = context;
            _logger = logger;
        }

        public IActionResult Index()
        {
            return View("~/Areas/Admin/Views/enrollments.html");
        }

        /// <param name="lookups">
        /// true: trả kèm danh sách học viên + toàn bộ danh sách lớp (phục vụ dropdown lọc lớp & modal ghi danh).
        /// Frontend gửi false khi chỉ lọc/chuyển trang để tránh tải lại dữ liệu không đổi.
        /// </param>
        [HttpGet("/Admin/api/Enrollments/List")]
        public async Task<IActionResult> List(
            string? status,
            string? paymentStatus,
            int? classId,
            string? search,
            int page = 1,
            int pageSize = 15,
            CancellationToken cancellationToken = default,
            bool lookups = true)
        {
            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);

                if (page < 1) page = 1;
                if (pageSize < 1) pageSize = 15;
                if (pageSize > 50) pageSize = 50;

                var query = BuildFilteredEnrollmentsQuery(status, paymentStatus, classId, search);

                var totalItems = await query.CountAsync(cancellationToken);
                var totalPages = totalItems > 0 ? (int)Math.Ceiling(totalItems / (double)pageSize) : 1;
                if (page > totalPages) page = totalPages;

                var rows = await query
                    .OrderByDescending(x => x.EnrolledAt)
                    .ThenByDescending(x => x.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync(cancellationToken);

                var paymentLookup = await LoadLatestPaymentsAsync(rows, cancellationToken);

                var items = rows.Select(x =>
                {
                    var pay = ResolvePaymentForRow(paymentLookup, x);
                    return new
                    {
                        id = x.Id,
                        userId = x.UserId,
                        studentName = x.StudentName,
                        studentEmail = x.StudentEmail,
                        classId = x.ClassId,
                        classCode = x.ClassCode,
                        className = x.ClassName,
                        courseTitle = x.CourseTitle,
                        price = x.Price,
                        classStatus = x.ClassStatus,
                        enrolledAt = x.EnrolledAt,
                        status = x.Status,
                        paymentId = pay?.Id,
                        paymentStatus = pay?.Status,
                        paymentMethod = pay?.PaymentMethod,
                        paidAmount = pay?.Amount,
                        transactionCode = pay?.TransactionCode,
                        paidAt = pay?.PaidAt ?? pay?.CreatedAt,
                        paymentNote = pay?.Note
                    };
                }).ToList();

                var pagination = new
                {
                    page,
                    pageSize,
                    totalItems,
                    totalPages
                };

                var completedStats = await (
                    from p in _context.Payments.AsNoTracking()
                    join cc in _context.CourseClasses.AsNoTracking() on p.ClassId equals cc.Id
                    where p.Status == "completed"
                          && cc.Status != "cancelled"
                          && _context.Enrollments.Any(e =>
                              (e.Id == p.EnrollmentId || (p.EnrollmentId == null && e.UserId == p.UserId && e.ClassId == p.ClassId))
                              && e.Status != "cancelled")
                    group p by 1 into g
                    select new
                    {
                        Count = g.Count(),
                        StudentCount = g.Select(p => p.UserId).Distinct().Count(),
                        TotalAmount = g.Sum(p => (decimal?)p.Amount) ?? 0m
                    }
                ).FirstOrDefaultAsync(cancellationToken);

                var pendingPaymentCount = await (
                    from e in _context.Enrollments.AsNoTracking()
                    join cc in _context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                    where e.Status != "cancelled"
                          && cc.Status != "cancelled"
                          && _context.Payments
                              .Where(p => p.EnrollmentId == e.Id || (p.EnrollmentId == null && p.UserId == e.UserId && p.ClassId == e.ClassId))
                              .OrderByDescending(p => p.Id)
                              .Select(p => p.Status)
                              .FirstOrDefault() == "pending"
                    select e.Id
                ).CountAsync(cancellationToken);

                var paidEnrollmentCount = await (
                    from e in _context.Enrollments.AsNoTracking()
                    join cc in _context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                    where e.Status != "cancelled"
                          && cc.Status != "cancelled"
                          && _context.Payments
                              .Where(p => p.EnrollmentId == e.Id || (p.EnrollmentId == null && p.UserId == e.UserId && p.ClassId == e.ClassId))
                              .OrderByDescending(p => p.Id)
                              .Select(p => p.Status)
                              .FirstOrDefault() == "completed"
                    select e.Id
                ).CountAsync(cancellationToken);

                var unpaidEnrollmentCount = await (
                    from e in _context.Enrollments.AsNoTracking()
                    join cc in _context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                    where (e.Status == "active" || e.Status == "completed")
                          && cc.Status != "cancelled"
                          && (_context.Payments
                              .Where(p => p.EnrollmentId == e.Id || (p.EnrollmentId == null && p.UserId == e.UserId && p.ClassId == e.ClassId))
                              .OrderByDescending(p => p.Id)
                              .Select(p => p.Status)
                              .FirstOrDefault() ?? string.Empty) != "completed"
                    select e.Id
                ).CountAsync(cancellationToken);

                var paymentStats = new
                {
                    totalPaidStudents = completedStats?.StudentCount ?? 0,
                    totalPaidTransactions = completedStats?.Count ?? 0,
                    totalPaidEnrollments = paidEnrollmentCount,
                    totalCollectedAmount = completedStats?.TotalAmount ?? 0m,
                    pendingPaymentCount,
                    unpaidEnrollmentCount
                };

                if (!lookups)
                {
                    return Ok(new { success = true, items, pagination, paymentStats });
                }

                var students = await _context.Users
                    .AsNoTracking()
                    .Where(u => u.Role == "student" && u.IsActive)
                    .OrderBy(u => u.FullName)
                    .Select(u => new
                    {
                        id = u.Id,
                        fullName = u.FullName,
                        email = u.Email
                    })
                    .ToListAsync(cancellationToken);

                // Trả đủ danh sách lớp để lọc theo lớp (modal ghi danh chỉ hiển thị lớp upcoming/ongoing)
                var rawClasses = await _context.CourseClasses
                    .AsNoTracking()
                    .OrderBy(cc => cc.ClassCode)
                    .Select(cc => new
                    {
                        cc.Id,
                        cc.ClassCode,
                        cc.ClassName,
                        cc.Price,
                        cc.Status,
                        cc.MaxStudents
                    })
                    .ToListAsync(cancellationToken);

                var lookupClassIds = rawClasses.Select(cc => cc.Id).ToList();
                var activeCounts = lookupClassIds.Count == 0
                    ? new Dictionary<int, int>()
                    : await _context.Enrollments
                        .AsNoTracking()
                        .Where(e => lookupClassIds.Contains(e.ClassId) && e.Status == "active")
                        .GroupBy(e => e.ClassId)
                        .Select(g => new { ClassId = g.Key, Count = g.Count() })
                        .ToDictionaryAsync(x => x.ClassId, x => x.Count, cancellationToken);

                var classes = rawClasses.Select(cc => new
                {
                    id = cc.Id,
                    classCode = cc.ClassCode,
                    className = cc.ClassName,
                    price = cc.Price,
                    status = cc.Status,
                    activeStudents = activeCounts.GetValueOrDefault(cc.Id),
                    maxStudents = cc.MaxStudents
                }).ToList();

                return Ok(new { success = true, items, pagination, paymentStats, students, classes });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải danh sách ghi danh.");
                return this.ApiServerError("Không thể tải danh sách ghi danh.");
            }
        }

        [HttpGet("/Admin/api/Enrollments/ExportCsv")]
        public async Task<IActionResult> ExportCsv(
            string? status,
            string? paymentStatus,
            int? classId,
            string? search,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);

                var rows = await BuildFilteredEnrollmentsQuery(status, paymentStatus, classId, search)
                    .OrderByDescending(x => x.EnrolledAt)
                    .ThenByDescending(x => x.Id)
                    .ToListAsync(cancellationToken);

                var paymentLookup = await LoadLatestPaymentsAsync(rows, cancellationToken);

                var headers = new[]
                {
                    "STT", "Học viên", "Email", "Mã lớp", "Tên lớp", "Môn học",
                    "Ngày ghi danh", "Học phí (VND)", "Trạng thái", "Thanh toán", "Phương thức", "Mã giao dịch"
                };

                var excelRows = new List<IReadOnlyList<object?>>(rows.Count);
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    var pay = ResolvePaymentForRow(paymentLookup, row);
                    var isCancelled = string.Equals(row.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(row.ClassStatus, "cancelled", StringComparison.OrdinalIgnoreCase);
                    var fee = isCancelled
                        ? 0m
                        : (pay != null
                            ? (string.Equals(pay.Status, "completed", StringComparison.OrdinalIgnoreCase) ? pay.Amount : 0m)
                            : row.Price);

                    excelRows.Add(
                    [
                        i + 1,
                        row.StudentName,
                        row.StudentEmail,
                        row.ClassCode,
                        row.ClassName,
                        row.CourseTitle,
                        row.EnrolledAt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                        fee,
                        AdminCoreHelpers.FormatEnrollmentStatusVi(row.Status),
                        FormatPaymentStatusVi(pay?.Status),
                        FormatPaymentMethodVi(pay?.PaymentMethod),
                        pay?.TransactionCode ?? string.Empty
                    ]);
                }

                var dateTag = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                var bytes = AdminCoreHelpers.BuildXlsxWorkbook(
                    new AdminCoreHelpers.ExcelSheetSpec(
                        "Danh sách ghi danh",
                        $"DANH SÁCH HỌC VIÊN GHI DANH & HỌC PHÍ ({DateTime.UtcNow.AddHours(7):dd/MM/yyyy})",
                        headers,
                        excelRows));

                return File(bytes, AdminCoreHelpers.ExcelContentType, $"danh-sach-ghi-danh-{dateTag}.xlsx");
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể xuất CSV danh sách ghi danh.");
                return this.ApiServerError("Không thể xuất tệp CSV danh sách ghi danh.");
            }
        }

        [HttpPost("/Admin/api/Enrollments/Create")]
        public async Task<IActionResult> Create([FromBody] EnrollmentCreateDto? dto, CancellationToken cancellationToken)
        {
            if (dto == null || dto.UserId <= 0 || dto.ClassId <= 0)
            {
                return this.ApiBadRequest("Vui lòng chọn học viên và lớp học hợp lệ.");
            }

            var status = string.IsNullOrWhiteSpace(dto.Status) ? "active" : dto.Status.Trim().ToLowerInvariant();
            if (!ValidStatuses.Contains(status))
            {
                return this.ApiBadRequest("Trạng thái ghi danh không hợp lệ (chỉ chấp nhận active, completed, cancelled).");
            }

            string? paymentMethod = string.IsNullOrWhiteSpace(dto.PaymentMethod) ? null : dto.PaymentMethod.Trim().ToLowerInvariant();
            string paymentStatus = string.IsNullOrWhiteSpace(dto.PaymentStatus) ? "completed" : dto.PaymentStatus.Trim().ToLowerInvariant();
            if (paymentMethod != null)
            {
                if (!ValidPaymentMethods.Contains(paymentMethod))
                {
                    return this.ApiBadRequest("Phương thức thanh toán không hợp lệ (chỉ chấp nhận bank_transfer hoặc cash).");
                }
                if (!ValidPaymentStatuses.Contains(paymentStatus))
                {
                    return this.ApiBadRequest("Trạng thái thanh toán không hợp lệ (pending, completed, failed, refunded).");
                }
                if (dto.PaidAmount.HasValue && dto.PaidAmount.Value < 0)
                {
                    return this.ApiBadRequest("Số tiền thanh toán không được nhỏ hơn 0.");
                }
                if (paymentStatus == "completed" && status == "cancelled")
                {
                    return this.ApiBadRequest("Không thể ghi nhận thanh toán hoàn tất (completed) cho ghi danh ở trạng thái đã hủy (cancelled).");
                }
            }

            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể đồng bộ lớp hết hạn trước khi ghi danh.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var student = await _context.Users
                    .AsNoTracking()
                    .Where(u => u.Id == dto.UserId && u.Role == "student" && u.IsActive)
                    .Select(u => new { u.FullName })
                    .FirstOrDefaultAsync(cancellationToken);
                if (student == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Học viên không tồn tại hoặc tài khoản đang bị khóa.");
                }

                // Khóa giao dịch tăng dần: Lớp (100M) -> Ca học shared (700M khi kích hoạt) -> Học viên (800M)
                long classLockKey = ClassLockOffset + dto.ClassId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({classLockKey})", cancellationToken);
                if (status == "active")
                {
                    await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({TimeSlotLockKey})", cancellationToken);
                }
                long studentLockKey = StudentLockOffset + dto.UserId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({studentLockKey})", cancellationToken);

                var courseClass = await _context.CourseClasses
                    .FirstOrDefaultAsync(c => c.Id == dto.ClassId, cancellationToken);
                if (courseClass == null || (courseClass.Status != "upcoming" && courseClass.Status != "ongoing"))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Lớp học không tồn tại hoặc không còn nhận ghi danh (chỉ nhận lớp upcoming hoặc ongoing).");
                }

                if (status == "completed" && courseClass.Status == "upcoming")
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest($"Không thể tạo ghi danh ở trạng thái hoàn thành (completed) cho lớp {courseClass.ClassCode} đang sắp khai giảng (upcoming).");
                }

                var existingEnrollment = await _context.Enrollments
                    .FirstOrDefaultAsync(e => e.UserId == dto.UserId && e.ClassId == dto.ClassId, cancellationToken);

                if (existingEnrollment != null)
                {
                    var existingStatus = (existingEnrollment.Status ?? string.Empty).Trim().ToLowerInvariant();
                    if (existingStatus == "active")
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Học viên này đã được ghi danh vào lớp.");
                    }

                    if (existingStatus == "completed")
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Học viên đã hoàn thành lớp học này.");
                    }

                    if (existingStatus == "cancelled" && status == "active")
                    {
                        var activeCount = await _context.Enrollments
                            .CountAsync(e => e.ClassId == dto.ClassId && e.Status == "active", cancellationToken);
                        if (activeCount >= courseClass.MaxStudents)
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest($"Lớp {courseClass.ClassCode} đã đạt sĩ số tối đa ({activeCount}/{courseClass.MaxStudents}).");
                        }

                        var scheduleConflict = await AdminCoreHelpers.CheckStudentScheduleConflictAsync(
                            _context,
                            dto.UserId,
                            dto.ClassId,
                            courseClass.ClassCode,
                            courseClass.StartDate,
                            courseClass.EndDate,
                            cancellationToken);
                        if (scheduleConflict != null)
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest(scheduleConflict);
                        }

                        var nowUtc = DateTime.UtcNow;
                        existingEnrollment.Status = "active";
                        existingEnrollment.EnrolledAt = nowUtc;
                        if (string.Equals(courseClass.Status, "upcoming", StringComparison.OrdinalIgnoreCase))
                        {
                            courseClass.Status = "ongoing";
                            courseClass.UpdatedAt = nowUtc;
                        }

                        try
                        {
                            await _context.SaveChangesAsync(cancellationToken);
                            await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken, force: true);
                        }
                        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest("Học viên này đã được ghi danh vào lớp.");
                        }

                        if (paymentMethod != null)
                        {
                            var payAmount = dto.PaidAmount ?? courseClass.Price;
                            if (payAmount < 0)
                            {
                                await transaction.RollbackAsync(CancellationToken.None);
                                return this.ApiBadRequest("Số tiền thanh toán không được nhỏ hơn 0.");
                            }

                            var payNow = DateTime.UtcNow;
                            _context.Payments.Add(new Payment
                            {
                                UserId = dto.UserId,
                                ClassId = dto.ClassId,
                                EnrollmentId = existingEnrollment.Id,
                                TransactionCode = GenerateTransactionCode(existingEnrollment.Id, payNow),
                                Amount = payAmount,
                                PaymentMethod = paymentMethod,
                                Status = paymentStatus,
                                PaidAt = paymentStatus == "completed" ? payNow : null,
                                Note = string.IsNullOrWhiteSpace(dto.PaymentNote) ? null : dto.PaymentNote.Trim(),
                                CreatedAt = payNow,
                                UpdatedAt = payNow
                            });
                            try
                            {
                                await _context.SaveChangesAsync(cancellationToken);
                            }
                            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                            {
                                await transaction.RollbackAsync(CancellationToken.None);
                                return this.ApiBadRequest("Mã giao dịch thanh toán bị trùng lặp. Vui lòng thử lại.");
                            }
                        }

                        await transaction.CommitAsync(cancellationToken);
                        return Ok(new
                        {
                            success = true,
                            message = $"Đã kích hoạt lại ghi danh cho học viên {student.FullName} vào lớp {courseClass.ClassCode}.",
                            id = existingEnrollment.Id,
                            item = existingEnrollment
                        });
                    }

                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest($"Học viên {student.FullName} đã có hồ sơ ghi danh ở trạng thái '{existingStatus}' trong lớp {courseClass.ClassCode}; chỉ có thể tái kích hoạt sang trạng thái active.");
                }

                if (status == "active")
                {
                    var activeCount = await _context.Enrollments
                        .CountAsync(e => e.ClassId == dto.ClassId && e.Status == "active", cancellationToken);
                    if (activeCount >= courseClass.MaxStudents)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Lớp {courseClass.ClassCode} đã đạt sĩ số tối đa ({activeCount}/{courseClass.MaxStudents}).");
                    }

                    var scheduleConflict = await AdminCoreHelpers.CheckStudentScheduleConflictAsync(
                        _context,
                        dto.UserId,
                        dto.ClassId,
                        courseClass.ClassCode,
                        courseClass.StartDate,
                        courseClass.EndDate,
                        cancellationToken);
                    if (scheduleConflict != null)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest(scheduleConflict);
                    }
                }

                var enrollNow = DateTime.UtcNow;
                var enrollment = new Enrollment
                {
                    UserId = dto.UserId,
                    ClassId = dto.ClassId,
                    EnrolledAt = enrollNow,
                    Status = status
                };

                _context.Enrollments.Add(enrollment);
                if (status == "active" && string.Equals(courseClass.Status, "upcoming", StringComparison.OrdinalIgnoreCase))
                {
                    courseClass.Status = "ongoing";
                    courseClass.UpdatedAt = enrollNow;
                }

                try
                {
                    await _context.SaveChangesAsync(cancellationToken);
                    await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken, force: true);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Học viên này đã được ghi danh vào lớp.");
                }

                if (paymentMethod != null)
                {
                    var payAmount = dto.PaidAmount ?? courseClass.Price;
                    if (payAmount < 0)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Số tiền thanh toán không được nhỏ hơn 0.");
                    }

                    var payNow = DateTime.UtcNow;
                    _context.Payments.Add(new Payment
                    {
                        UserId = dto.UserId,
                        ClassId = dto.ClassId,
                        EnrollmentId = enrollment.Id,
                        TransactionCode = GenerateTransactionCode(enrollment.Id, payNow),
                        Amount = payAmount,
                        PaymentMethod = paymentMethod,
                        Status = paymentStatus,
                        PaidAt = paymentStatus == "completed" ? payNow : null,
                        Note = string.IsNullOrWhiteSpace(dto.PaymentNote) ? null : dto.PaymentNote.Trim(),
                        CreatedAt = payNow,
                        UpdatedAt = payNow
                    });
                    try
                    {
                        await _context.SaveChangesAsync(cancellationToken);
                    }
                    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Mã giao dịch thanh toán bị trùng lặp. Vui lòng thử lại.");
                    }
                }

                await transaction.CommitAsync(cancellationToken);

                return Ok(new { success = true, message = "Ghi danh học viên thành công.", id = enrollment.Id, item = enrollment });
            }
            catch (OperationCanceledException)
            {
                // Dispose của transaction sẽ tự ROLLBACK và nhả advisory lock
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể ghi danh học viên {UserId} vào lớp {ClassId}.", dto.UserId, dto.ClassId);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể ghi danh học viên.");
            }
        }

        [HttpPost("/Admin/api/Enrollments/UpdateStatus/{id}")]
        public async Task<IActionResult> UpdateStatus(int id, [FromBody] EnrollmentStatusDto? dto, CancellationToken cancellationToken)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã bản ghi ghi danh không hợp lệ.");
            }

            if (dto == null)
            {
                return this.ApiBadRequest("Dữ liệu cập nhật không hợp lệ.");
            }

            var newStatus = (dto.Status ?? string.Empty).Trim().ToLowerInvariant();
            if (!ValidStatuses.Contains(newStatus))
            {
                return this.ApiBadRequest("Trạng thái ghi danh phải là active, completed hoặc cancelled.");
            }

            int targetClassId;
            int targetUserId;
            try
            {
                var targetInfo = await _context.Enrollments
                    .AsNoTracking()
                    .Where(e => e.Id == id)
                    .Select(e => new { e.ClassId, e.UserId })
                    .FirstOrDefaultAsync(cancellationToken);
                if (targetInfo == null)
                {
                    return this.ApiNotFound("Không tìm thấy bản ghi ghi danh.");
                }

                targetClassId = targetInfo.ClassId;
                targetUserId = targetInfo.UserId;
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tra cứu ghi danh {EnrollmentId}.", id);
                return this.ApiServerError("Không thể cập nhật trạng thái ghi danh.");
            }

            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể đồng bộ lớp hết hạn trước khi ghi danh.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                // Khóa giao dịch tăng dần: Lớp (100M) -> Ca học shared (700M khi kích hoạt) -> Học viên (800M)
                var classLockKey = ClassLockOffset + targetClassId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({classLockKey})", cancellationToken);
                if (newStatus == "active")
                {
                    await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({TimeSlotLockKey})", cancellationToken);
                }
                if (newStatus is "active" or "cancelled")
                {
                    var studentLockKey = StudentLockOffset + targetUserId;
                    await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({studentLockKey})", cancellationToken);
                }

                var enrollment = await _context.Enrollments.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
                if (enrollment == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy bản ghi ghi danh.");
                }

                var courseClass = await _context.CourseClasses
                    .FirstOrDefaultAsync(c => c.Id == enrollment.ClassId, cancellationToken);
                if (courseClass == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy lớp học của bản ghi ghi danh.");
                }

                if (newStatus == "completed" && (courseClass.Status == "upcoming" || courseClass.Status == "cancelled"))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    var reason = courseClass.Status == "upcoming" ? "chưa khai giảng (upcoming)" : "đã bị hủy (cancelled)";
                    return this.ApiBadRequest($"Không thể chuyển ghi danh sang hoàn thành (completed) vì lớp {courseClass.ClassCode} {reason}.");
                }

                if (newStatus == "active" && enrollment.Status != "active")
                {
                    var studentValid = await _context.Users
                        .AsNoTracking()
                        .AnyAsync(u => u.Id == enrollment.UserId && u.Role == "student" && u.IsActive, cancellationToken);
                    if (!studentValid)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Không thể kích hoạt lại ghi danh vì tài khoản học viên đã bị khóa hoặc đã đổi vai trò.");
                    }

                    if (courseClass.Status != "upcoming" && courseClass.Status != "ongoing")
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        var statusLabel = courseClass.Status == "completed" ? "đã kết thúc" : "đã bị hủy";
                        return this.ApiBadRequest($"Không thể kích hoạt lại ghi danh vì lớp {courseClass.ClassCode} {statusLabel}.");
                    }

                    var duplicateActive = await _context.Enrollments
                        .AnyAsync(e => e.Id != enrollment.Id && e.UserId == enrollment.UserId && e.ClassId == enrollment.ClassId && e.Status == "active", cancellationToken);
                    if (duplicateActive)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Học viên này đã có một ghi danh active khác trong cùng lớp.");
                    }

                    var activeCount = await _context.Enrollments
                        .CountAsync(e => e.ClassId == enrollment.ClassId && e.Status == "active", cancellationToken);
                    if (activeCount >= courseClass.MaxStudents)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Lớp {courseClass.ClassCode} đã đạt sĩ số tối đa ({activeCount}/{courseClass.MaxStudents}).");
                    }

                    var scheduleConflict = await AdminCoreHelpers.CheckStudentScheduleConflictAsync(
                        _context,
                        enrollment.UserId,
                        enrollment.ClassId,
                        courseClass.ClassCode,
                        courseClass.StartDate,
                        courseClass.EndDate,
                        cancellationToken);
                    if (scheduleConflict != null)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest(scheduleConflict);
                    }
                }

                enrollment.Status = newStatus;
                if (newStatus == "active" && string.Equals(courseClass.Status, "upcoming", StringComparison.OrdinalIgnoreCase))
                {
                    courseClass.Status = "ongoing";
                    courseClass.UpdatedAt = DateTime.UtcNow;
                }
                if (newStatus == "cancelled")
                {
                    var relatedPayments = await _context.Payments
                        .Where(p => p.EnrollmentId == enrollment.Id
                                    || (p.EnrollmentId == null && p.UserId == enrollment.UserId && p.ClassId == enrollment.ClassId))
                        .ToListAsync(cancellationToken);
                    var payNow = DateTime.UtcNow;
                    foreach (var pay in relatedPayments)
                    {
                        pay.EnrollmentId ??= enrollment.Id;
                        if (string.Equals(pay.Status, "pending", StringComparison.OrdinalIgnoreCase))
                        {
                            pay.Status = "failed";
                            pay.UpdatedAt = payNow;
                        }
                        else if (string.Equals(pay.Status, "completed", StringComparison.OrdinalIgnoreCase))
                        {
                            pay.Status = "refunded";
                            pay.UpdatedAt = payNow;
                        }
                    }
                }
                await _context.SaveChangesAsync(cancellationToken);
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken, force: true);
                await transaction.CommitAsync(cancellationToken);

                return Ok(new { success = true, message = "Cập nhật trạng thái ghi danh thành công.", status = enrollment.Status });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể cập nhật trạng thái ghi danh {EnrollmentId}.", id);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể cập nhật trạng thái ghi danh.");
            }
        }

        [HttpGet("/Admin/api/Enrollments/PaymentDetail/{id}")]
        public async Task<IActionResult> PaymentDetail(int id, CancellationToken cancellationToken)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã ghi danh không hợp lệ.");
            }

            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);

                var enrollmentInfo = await (
                    from e in _context.Enrollments.AsNoTracking()
                    join u in _context.Users.AsNoTracking() on e.UserId equals u.Id
                    join cc in _context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                    join c in _context.Courses.AsNoTracking() on cc.CourseId equals c.Id
                    where e.Id == id
                    select new
                    {
                        enrollmentId = e.Id,
                        enrolledAt = e.EnrolledAt,
                        enrollmentStatus = e.Status,
                        userId = u.Id,
                        fullName = u.FullName,
                        email = u.Email,
                        isUserActive = u.IsActive,
                        userCreatedAt = u.CreatedAt,
                        classId = cc.Id,
                        classCode = cc.ClassCode,
                        className = cc.ClassName,
                        classStatus = cc.Status,
                        tuitionFee = cc.Price,
                        courseId = c.Id,
                        courseTitle = c.Title
                    }
                ).FirstOrDefaultAsync(cancellationToken);

                if (enrollmentInfo == null)
                {
                    return this.ApiNotFound("Không tìm thấy hồ sơ ghi danh.");
                }

                var enrollmentPayments = await _context.Payments
                    .AsNoTracking()
                    .Where(p => p.EnrollmentId == id
                                || (p.EnrollmentId == null && p.UserId == enrollmentInfo.userId && p.ClassId == enrollmentInfo.classId))
                    .OrderByDescending(p => p.Id)
                    .Select(p => new
                    {
                        id = p.Id,
                        transactionCode = p.TransactionCode,
                        amount = p.Amount,
                        paymentMethod = p.PaymentMethod,
                        status = p.Status,
                        paidAt = p.PaidAt,
                        note = p.Note,
                        createdAt = p.CreatedAt,
                        updatedAt = p.UpdatedAt
                    })
                    .ToListAsync(cancellationToken);

                var studentPaymentHistory = await (
                    from p in _context.Payments.AsNoTracking()
                    join cc in _context.CourseClasses.AsNoTracking() on p.ClassId equals cc.Id
                    join c in _context.Courses.AsNoTracking() on cc.CourseId equals c.Id
                    where p.UserId == enrollmentInfo.userId
                    orderby p.PaidAt ?? p.CreatedAt descending, p.Id descending
                    select new
                    {
                        id = p.Id,
                        enrollmentId = p.EnrollmentId,
                        classId = cc.Id,
                        classCode = cc.ClassCode,
                        className = cc.ClassName,
                        classStatus = cc.Status,
                        courseTitle = c.Title,
                        transactionCode = p.TransactionCode,
                        amount = p.Amount,
                        paymentMethod = p.PaymentMethod,
                        status = p.Status,
                        paidAt = p.PaidAt,
                        createdAt = p.CreatedAt,
                        note = p.Note
                    }
                ).ToListAsync(cancellationToken);

                var studentEnrollments = await _context.Enrollments
                    .AsNoTracking()
                    .Where(e => e.UserId == enrollmentInfo.userId)
                    .Select(e => new { e.Id, e.ClassId, e.Status })
                    .ToListAsync(cancellationToken);

                var enrollmentStatusById = studentEnrollments.ToDictionary(e => e.Id, e => e.Status);
                var enrollmentStatusByClass = studentEnrollments
                    .GroupBy(e => e.ClassId)
                    .ToDictionary(g => g.Key, g => g.First().Status);

                var totalStudentPaid = studentPaymentHistory
                    .Where(p =>
                    {
                        if (!string.Equals(p.status, "completed", StringComparison.OrdinalIgnoreCase)) return false;
                        if (string.Equals(p.classStatus, "cancelled", StringComparison.OrdinalIgnoreCase)) return false;
                        string? enrStatus = null;
                        if (p.enrollmentId.HasValue)
                        {
                            enrollmentStatusById.TryGetValue(p.enrollmentId.Value, out enrStatus);
                        }
                        if (enrStatus == null)
                        {
                            enrollmentStatusByClass.TryGetValue(p.classId, out enrStatus);
                        }
                        return enrStatus != null && !string.Equals(enrStatus, "cancelled", StringComparison.OrdinalIgnoreCase);
                    })
                    .Sum(p => p.amount);

                return Ok(new
                {
                    success = true,
                    student = new
                    {
                        id = enrollmentInfo.userId,
                        fullName = enrollmentInfo.fullName,
                        email = enrollmentInfo.email,
                        isActive = enrollmentInfo.isUserActive,
                        createdAt = enrollmentInfo.userCreatedAt,
                        totalStudentPaid
                    },
                    enrollment = new
                    {
                        id = enrollmentInfo.enrollmentId,
                        enrolledAt = enrollmentInfo.enrolledAt,
                        status = enrollmentInfo.enrollmentStatus,
                        classId = enrollmentInfo.classId,
                        classCode = enrollmentInfo.classCode,
                        className = enrollmentInfo.className,
                        classStatus = enrollmentInfo.classStatus,
                        courseId = enrollmentInfo.courseId,
                        courseTitle = enrollmentInfo.courseTitle,
                        tuitionFee = enrollmentInfo.tuitionFee
                    },
                    currentPayment = enrollmentPayments.FirstOrDefault(),
                    enrollmentPayments,
                    studentPaymentHistory
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải chi tiết thanh toán cho ghi danh {EnrollmentId}.", id);
                return this.ApiServerError("Không thể tải chi tiết thanh toán của học viên.");
            }
        }

        [HttpPost("/Admin/api/Enrollments/{id}/Payment")]
        public async Task<IActionResult> RecordPayment(int id, [FromBody] EnrollmentPaymentDto? dto, CancellationToken cancellationToken)
        {
            if (id <= 0 || dto == null)
            {
                return this.ApiBadRequest("Dữ liệu thanh toán không hợp lệ.");
            }

            var paymentMethod = (dto.PaymentMethod ?? string.Empty).Trim().ToLowerInvariant();
            if (!ValidPaymentMethods.Contains(paymentMethod))
            {
                return this.ApiBadRequest("Phương thức thanh toán không hợp lệ (chỉ chấp nhận bank_transfer hoặc cash).");
            }

            var paymentStatus = string.IsNullOrWhiteSpace(dto.Status) ? "completed" : dto.Status.Trim().ToLowerInvariant();
            if (!ValidPaymentStatuses.Contains(paymentStatus))
            {
                return this.ApiBadRequest("Trạng thái thanh toán không hợp lệ (pending, completed, failed, refunded).");
            }

            if (dto.Amount.HasValue && dto.Amount.Value < 0)
            {
                return this.ApiBadRequest("Số tiền thanh toán không được nhỏ hơn 0.");
            }

            int targetClassId;
            int targetUserId;
            try
            {
                var targetInfo = await _context.Enrollments
                    .AsNoTracking()
                    .Where(e => e.Id == id)
                    .Select(e => new { e.ClassId, e.UserId })
                    .FirstOrDefaultAsync(cancellationToken);
                if (targetInfo == null)
                {
                    return this.ApiNotFound("Không tìm thấy hồ sơ ghi danh.");
                }

                targetClassId = targetInfo.ClassId;
                targetUserId = targetInfo.UserId;
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tra cứu hồ sơ ghi danh {EnrollmentId} khi ghi nhận thanh toán.", id);
                return this.ApiServerError("Không thể cập nhật thông tin thanh toán.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                // Khóa giao dịch tăng dần: Lớp (100M) -> Học viên (800M) trước khi đọc tracked entity
                long classLockKey = ClassLockOffset + targetClassId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({classLockKey})", cancellationToken);
                long studentLockKey = StudentLockOffset + targetUserId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({studentLockKey})", cancellationToken);

                var enrollment = await _context.Enrollments.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
                if (enrollment == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy hồ sơ ghi danh.");
                }

                var courseClass = await _context.CourseClasses
                    .AsNoTracking()
                    .Where(cc => cc.Id == enrollment.ClassId)
                    .Select(cc => new { cc.Price, cc.Status })
                    .FirstOrDefaultAsync(cancellationToken);
                if (courseClass == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy lớp học tương ứng với hồ sơ ghi danh.");
                }

                if (paymentStatus == "completed" &&
                    (string.Equals(enrollment.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(courseClass.Status, "cancelled", StringComparison.OrdinalIgnoreCase)))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Không thể ghi nhận thanh toán hoàn tất (completed) cho ghi danh hoặc lớp học đã bị hủy.");
                }

                var amount = dto.Amount ?? courseClass.Price;
                if (amount < 0)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Số tiền thanh toán không được nhỏ hơn 0.");
                }

                var now = DateTime.UtcNow;
                var existingPayment = await _context.Payments
                    .Where(p => p.EnrollmentId == enrollment.Id || (p.UserId == enrollment.UserId && p.ClassId == enrollment.ClassId))
                    .OrderByDescending(p => p.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                if (existingPayment != null)
                {
                    existingPayment.EnrollmentId ??= enrollment.Id;
                    existingPayment.PaymentMethod = paymentMethod;
                    existingPayment.Status = paymentStatus;
                    existingPayment.Amount = amount;
                    existingPayment.PaidAt = paymentStatus == "completed" ? (existingPayment.PaidAt ?? now) : null;
                    if (dto.Note != null)
                    {
                        existingPayment.Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim();
                    }
                    existingPayment.UpdatedAt = now;
                }
                else
                {
                    existingPayment = new Payment
                    {
                        UserId = enrollment.UserId,
                        ClassId = enrollment.ClassId,
                        EnrollmentId = enrollment.Id,
                        TransactionCode = GenerateTransactionCode(enrollment.Id, now),
                        Amount = amount,
                        PaymentMethod = paymentMethod,
                        Status = paymentStatus,
                        PaidAt = paymentStatus == "completed" ? now : null,
                        Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim(),
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    _context.Payments.Add(existingPayment);
                }

                try
                {
                    await _context.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Mã giao dịch thanh toán bị trùng lặp. Vui lòng thử lại.");
                }
                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Cập nhật thông tin thanh toán thành công.",
                    payment = new
                    {
                        id = existingPayment.Id,
                        transactionCode = existingPayment.TransactionCode,
                        amount = existingPayment.Amount,
                        paymentMethod = existingPayment.PaymentMethod,
                        status = existingPayment.Status,
                        paidAt = existingPayment.PaidAt
                    }
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể cập nhật thanh toán cho ghi danh {EnrollmentId}.", id);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể cập nhật thông tin thanh toán.");
            }
        }

        private async Task<PaymentLookup> LoadLatestPaymentsAsync(List<EnrollmentListRow> rows, CancellationToken cancellationToken)
        {
            if (rows.Count == 0)
            {
                return new PaymentLookup(new Dictionary<int, PaymentSummaryRow>(), new Dictionary<(int UserId, int ClassId), PaymentSummaryRow>());
            }

            var enrollmentIds = rows.Select(r => r.Id).Distinct().ToList();
            var userIds = rows.Select(r => r.UserId).Distinct().ToList();
            var classIds = rows.Select(r => r.ClassId).Distinct().ToList();

            var rawPayments = await _context.Payments
                .AsNoTracking()
                .Where(p => (p.EnrollmentId != null && enrollmentIds.Contains(p.EnrollmentId.Value))
                            || (userIds.Contains(p.UserId) && classIds.Contains(p.ClassId)))
                .OrderByDescending(p => p.Id)
                .Select(p => new PaymentSummaryRow(
                    p.Id,
                    p.EnrollmentId,
                    p.UserId,
                    p.ClassId,
                    p.Status,
                    p.PaymentMethod,
                    p.Amount,
                    p.OriginalAmount,
                    p.CourseDiscountAmount,
                    p.VoucherDiscountAmount,
                    p.UserVoucherId,
                    p.TransactionCode,
                    p.PaidAt,
                    p.CreatedAt,
                    p.Note))
                .ToListAsync(cancellationToken);

            var byEnrollment = rawPayments
                .Where(p => p.EnrollmentId.HasValue)
                .GroupBy(p => p.EnrollmentId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var byPair = rawPayments
                .Where(p => !p.EnrollmentId.HasValue)
                .GroupBy(p => (p.UserId, p.ClassId))
                .ToDictionary(g => g.Key, g => g.First());

            return new PaymentLookup(byEnrollment, byPair);
        }

        private static PaymentSummaryRow? ResolvePaymentForRow(PaymentLookup lookup, EnrollmentListRow row)
        {
            if (lookup.ByEnrollment.TryGetValue(row.Id, out var pay))
            {
                return pay;
            }
            lookup.ByPair.TryGetValue((row.UserId, row.ClassId), out pay);
            return pay;
        }

        private static string GenerateTransactionCode(int enrollmentId, DateTime utcNow)
            => $"PAY-{utcNow:yyyyMMddHHmmss}-{enrollmentId}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";

        private static string FormatPaymentStatusVi(string? status) => (status ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "completed" => "Đã thanh toán",
            "pending" => "Chờ thanh toán",
            "failed" => "Thất bại",
            "refunded" => "Đã hoàn tiền",
            _ => "Chưa có giao dịch"
        };

        private static string FormatPaymentMethodVi(string? method) => (method ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "bank_transfer" => "Chuyển khoản",
            "vnpay" => "VNPAY",
            "momo" => "MoMo",
            "cash" => "Tiền mặt",
            _ => "--"
        };

        private sealed record PaymentSummaryRow(
            int Id,
            int? EnrollmentId,
            int UserId,
            int ClassId,
            string Status,
            string PaymentMethod,
            decimal Amount,
            decimal OriginalAmount,
            decimal CourseDiscountAmount,
            decimal VoucherDiscountAmount,
            int? UserVoucherId,
            string TransactionCode,
            DateTime? PaidAt,
            DateTime? CreatedAt,
            string? Note);

        private sealed record PaymentLookup(
            Dictionary<int, PaymentSummaryRow> ByEnrollment,
            Dictionary<(int UserId, int ClassId), PaymentSummaryRow> ByPair);

        private IQueryable<EnrollmentListRow> BuildFilteredEnrollmentsQuery(string? status, string? paymentStatus, int? classId, string? search)
        {
            var query =
                from e in _context.Enrollments.AsNoTracking()
                join u in _context.Users.AsNoTracking() on e.UserId equals u.Id
                join cc in _context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                join c in _context.Courses.AsNoTracking() on cc.CourseId equals c.Id
                select new EnrollmentListRow
                {
                    Id = e.Id,
                    UserId = u.Id,
                    StudentName = u.FullName,
                    StudentEmail = u.Email,
                    ClassId = cc.Id,
                    ClassCode = cc.ClassCode,
                    ClassName = cc.ClassName,
                    CourseTitle = c.Title,
                    Price = cc.Price,
                    ClassStatus = cc.Status,
                    EnrolledAt = e.EnrolledAt,
                    Status = e.Status
                };

            if (classId.HasValue && classId.Value > 0)
            {
                var targetClassId = classId.Value;
                query = query.Where(x => x.ClassId == targetClassId);
            }

            if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var normalizedStatus = status.Trim().ToLowerInvariant();
                query = query.Where(x => x.Status == normalizedStatus);
            }

            if (!string.IsNullOrWhiteSpace(paymentStatus) && !paymentStatus.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var normPay = paymentStatus.Trim().ToLowerInvariant();
                if (normPay is "paid" or "completed")
                {
                    query = query.Where(x =>
                        x.Status != "cancelled"
                        && x.ClassStatus != "cancelled"
                        && _context.Payments
                            .Where(p => p.EnrollmentId == x.Id || (p.EnrollmentId == null && p.UserId == x.UserId && p.ClassId == x.ClassId))
                            .OrderByDescending(p => p.Id)
                            .Select(p => p.Status)
                            .FirstOrDefault() == "completed");
                }
                else if (normPay == "unpaid")
                {
                    query = query.Where(x =>
                        (x.Status == "active" || x.Status == "completed")
                        && x.ClassStatus != "cancelled"
                        && (_context.Payments
                            .Where(p => p.EnrollmentId == x.Id || (p.EnrollmentId == null && p.UserId == x.UserId && p.ClassId == x.ClassId))
                            .OrderByDescending(p => p.Id)
                            .Select(p => p.Status)
                            .FirstOrDefault() ?? string.Empty) != "completed");
                }
                else if (ValidPaymentStatuses.Contains(normPay))
                {
                    query = query.Where(x => _context.Payments
                        .Where(p => p.EnrollmentId == x.Id || (p.EnrollmentId == null && p.UserId == x.UserId && p.ClassId == x.ClassId))
                        .OrderByDescending(p => p.Id)
                        .Select(p => p.Status)
                        .FirstOrDefault() == normPay);
                }
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var pattern = AdminCoreHelpers.BuildContainsLikePattern(search.Trim());
                query = query.Where(x =>
                    EF.Functions.ILike(x.StudentName, pattern, "\\") ||
                    EF.Functions.ILike(x.StudentEmail, pattern, "\\") ||
                    EF.Functions.ILike(x.ClassCode, pattern, "\\") ||
                    EF.Functions.ILike(x.ClassName, pattern, "\\") ||
                    EF.Functions.ILike(x.CourseTitle, pattern, "\\"));
            }

            return query;
        }

        private sealed class EnrollmentListRow
        {
            public int Id { get; set; }
            public int UserId { get; set; }
            public string StudentName { get; set; } = string.Empty;
            public string StudentEmail { get; set; } = string.Empty;
            public int ClassId { get; set; }
            public string ClassCode { get; set; } = string.Empty;
            public string ClassName { get; set; } = string.Empty;
            public string CourseTitle { get; set; } = string.Empty;
            public decimal Price { get; set; }
            public string ClassStatus { get; set; } = string.Empty;
            public DateTime EnrolledAt { get; set; }
            public string Status { get; set; } = string.Empty;
        }

        public class EnrollmentCreateDto
        {
            public int UserId { get; set; }
            public int ClassId { get; set; }
            public string? Status { get; set; }
            public string? PaymentMethod { get; set; }
            public string? PaymentStatus { get; set; }
            public decimal? PaidAmount { get; set; }
            public string? PaymentNote { get; set; }
        }

        public class EnrollmentPaymentDto
        {
            public string PaymentMethod { get; set; } = "bank_transfer";
            public string? Status { get; set; }
            public decimal? Amount { get; set; }
            public string? Note { get; set; }
        }

        public class EnrollmentStatusDto
        {
            public string Status { get; set; } = string.Empty;
        }

        // =========================================================================
        // ĐỢT 1: HÓA ĐƠN & GHI DANH MAIN–SUB + UPDATE SỐ LƯỢNG + TRA CỨU NÚT [...]
        // (100% dựa trên bảng enrollments & payments hiện có — 0 thay đổi Database)
        // =========================================================================

        private static readonly Regex InvoiceMetaNoteRegex = new(
            @"^\[INV:(?<inv>[^\]]+)\](?:\[QTY:(?<qty>\d+)\])?\s*(?<note>.*)$",
            RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex InvoiceTxCodePrefixRegex = new(
            @"^(?<inv>HD-\d{8}-\d{6}(?:-\d{3})?)(?:-\d+.*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static DateTime ToVnTime(DateTime dt)
            => dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime().AddHours(7) : dt.AddHours(7);

        private static string BuildInvoicePaymentNote(string invoiceCode, int quantity, string? userNote)
        {
            var cleanNote = CleanInvoiceUserNote(userNote);
            var safeQty = quantity < 1 ? 1 : quantity;
            return string.IsNullOrWhiteSpace(cleanNote)
                ? $"[INV:{invoiceCode}][QTY:{safeQty}]"
                : $"[INV:{invoiceCode}][QTY:{safeQty}] {cleanNote}";
        }

        private static string CleanInvoiceUserNote(string? rawNote)
        {
            if (string.IsNullOrWhiteSpace(rawNote)) return string.Empty;
            var trimmed = rawNote.Trim();
            var m = InvoiceMetaNoteRegex.Match(trimmed);
            return m.Success ? m.Groups["note"].Value.Trim() : trimmed;
        }

        private static (string InvoiceCode, int Quantity, string CleanNote) ParseInvoiceMetadata(
            PaymentSummaryRow? pay,
            int enrollmentId,
            decimal unitPrice,
            DateTime enrolledAt)
        {
            string? invCode = null;
            int qty = 0;
            string cleanNote = string.Empty;

            if (pay != null)
            {
                if (!string.IsNullOrWhiteSpace(pay.Note))
                {
                    var match = InvoiceMetaNoteRegex.Match(pay.Note.Trim());
                    if (match.Success)
                    {
                        invCode = match.Groups["inv"].Value.Trim();
                        if (int.TryParse(match.Groups["qty"].Value, out var parsedQty) && parsedQty >= 1)
                        {
                            qty = parsedQty;
                        }
                        cleanNote = match.Groups["note"].Value.Trim();
                    }
                    else
                    {
                        cleanNote = pay.Note.Trim();
                    }
                }

                if (string.IsNullOrWhiteSpace(invCode) && !string.IsNullOrWhiteSpace(pay.TransactionCode))
                {
                    var txMatch = InvoiceTxCodePrefixRegex.Match(pay.TransactionCode.Trim());
                    if (txMatch.Success)
                    {
                        invCode = txMatch.Groups["inv"].Value.ToUpperInvariant();
                    }
                    else
                    {
                        invCode = pay.TransactionCode.Trim();
                    }
                }

                if (qty < 1)
                {
                    var basisAmount = pay.OriginalAmount > 0 ? pay.OriginalAmount : pay.Amount;
                    if (unitPrice > 0 && basisAmount > 0)
                    {
                        var inferred = (int)Math.Round(basisAmount / unitPrice, MidpointRounding.AwayFromZero);
                        qty = inferred >= 1 ? inferred : 1;
                    }
                    else
                    {
                        qty = 1;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(invCode))
            {
                invCode = $"HD-{enrolledAt.AddHours(7):yyyyMMdd}-GD{enrollmentId:D4}";
            }
            if (qty < 1) qty = 1;

            return (invCode, qty, cleanNote);
        }

        [HttpGet("/Admin/api/Enrollments/LookupStudents")]
        public async Task<IActionResult> LookupStudents(string? search, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = _context.Users
                    .AsNoTracking()
                    .Where(u => u.Role == "student" && u.IsActive);

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var pattern = AdminCoreHelpers.BuildContainsLikePattern(search.Trim());
                    query = query.Where(u =>
                        EF.Functions.ILike(u.FullName, pattern, "\\") ||
                        EF.Functions.ILike(u.Email, pattern, "\\") ||
                        (u.PhoneNumber != null && EF.Functions.ILike(u.PhoneNumber, pattern, "\\")));
                }

                var rawStudents = await query
                    .OrderBy(u => u.FullName)
                    .ThenBy(u => u.Id)
                    .Take(60)
                    .Select(u => new
                    {
                        u.Id,
                        u.FullName,
                        u.Email,
                        PhoneNumber = u.PhoneNumber ?? string.Empty
                    })
                    .ToListAsync(cancellationToken);

                var studentIds = rawStudents.Select(s => s.Id).ToList();
                var activeClassCounts = studentIds.Count == 0
                    ? new Dictionary<int, int>()
                    : await _context.Enrollments
                        .AsNoTracking()
                        .Where(e => studentIds.Contains(e.UserId) && e.Status == "active")
                        .GroupBy(e => e.UserId)
                        .Select(g => new { UserId = g.Key, Count = g.Count() })
                        .ToDictionaryAsync(x => x.UserId, x => x.Count, cancellationToken);

                var items = rawStudents.Select(s => new
                {
                    id = s.Id,
                    fullName = s.FullName,
                    email = s.Email,
                    phoneNumber = s.PhoneNumber,
                    activeClassesCount = activeClassCounts.GetValueOrDefault(s.Id)
                }).ToList();

                return Ok(new { success = true, items });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tra cứu danh sách học viên.");
                return this.ApiServerError("Không thể tra cứu danh sách học viên.");
            }
        }

        [HttpGet("/Admin/api/Enrollments/LookupClasses")]
        public async Task<IActionResult> LookupClasses(string? search, CancellationToken cancellationToken = default)
        {
            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);

                var baseQuery =
                    from cc in _context.CourseClasses.AsNoTracking()
                    join c in _context.Courses.AsNoTracking() on cc.CourseId equals c.Id
                    where cc.Status == "upcoming" || cc.Status == "ongoing"
                    select new
                    {
                        cc.Id,
                        cc.ClassCode,
                        cc.ClassName,
                        cc.CourseId,
                        CourseTitle = c.Title,
                        cc.StartDate,
                        cc.EndDate,
                        cc.Status,
                        cc.Price,
                        CourseDiscountPercent = c.DiscountPercent,
                        cc.MaxStudents
                    };

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var pattern = AdminCoreHelpers.BuildContainsLikePattern(search.Trim());
                    baseQuery = baseQuery.Where(x =>
                        EF.Functions.ILike(x.ClassCode, pattern, "\\") ||
                        EF.Functions.ILike(x.ClassName, pattern, "\\") ||
                        EF.Functions.ILike(x.CourseTitle, pattern, "\\"));
                }

                var rawClasses = await baseQuery
                    .OrderBy(x => x.ClassCode)
                    .Take(60)
                    .ToListAsync(cancellationToken);

                var classIds = rawClasses.Select(x => x.Id).ToList();

                var activeCounts = classIds.Count == 0
                    ? new Dictionary<int, int>()
                    : await _context.Enrollments
                        .AsNoTracking()
                        .Where(e => classIds.Contains(e.ClassId) && e.Status == "active")
                        .GroupBy(e => e.ClassId)
                        .Select(g => new { ClassId = g.Key, Count = g.Count() })
                        .ToDictionaryAsync(x => x.ClassId, x => x.Count, cancellationToken);

                var mainTeachers = classIds.Count == 0
                    ? new Dictionary<int, string>()
                    : (await (
                        from ct in _context.ClassTeachers.AsNoTracking()
                        join t in _context.Teachers.AsNoTracking() on ct.TeacherId equals t.Id
                        join u in _context.Users.AsNoTracking() on t.UserId equals u.Id
                        where classIds.Contains(ct.ClassId)
                        orderby ct.Role == "main" ? 0 : 1, ct.Id
                        select new { ct.ClassId, u.FullName }
                    ).ToListAsync(cancellationToken))
                    .GroupBy(x => x.ClassId)
                    .ToDictionary(g => g.Key, g => g.First().FullName);

                var rawSchedules = classIds.Count == 0
                    ? []
                    : await (
                        from cs in _context.ClassSchedules.AsNoTracking()
                        join ts in _context.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                        join r in _context.Classrooms.AsNoTracking() on cs.ClassroomId equals r.Id
                        where classIds.Contains(cs.ClassId)
                        select new
                        {
                            cs.ClassId,
                            cs.DayOfWeek,
                            SlotName = ts.Name,
                            ts.StartTime,
                            ts.EndTime,
                            RoomName = r.Name
                        }
                    ).ToListAsync(cancellationToken);

                var scheduleByClass = rawSchedules
                    .GroupBy(x => x.ClassId)
                    .ToDictionary(
                        g => g.Key,
                        g =>
                        {
                            var first = g.OrderBy(x => x.DayOfWeek).First();
                            var daysLabel = string.Join("-", g.Select(x => x.DayOfWeek).Distinct().OrderBy(d => d).Select(AdminCoreHelpers.FormatDayShort));
                            var timeRange = AdminCoreHelpers.FormatTimeRange(first.StartTime, first.EndTime);
                            return $"{first.RoomName} • {daysLabel} • {first.SlotName} ({timeRange})";
                        });

                var items = rawClasses.Select(cc =>
                {
                    var active = activeCounts.GetValueOrDefault(cc.Id);
                    var remaining = Math.Max(0, cc.MaxStudents - active);
                    var clampedPct = Math.Clamp((int)cc.CourseDiscountPercent, 0, 100);
                    var discountedPrice = Math.Round(cc.Price * (100m - clampedPct) / 100m, 0, MidpointRounding.AwayFromZero);
                    return new
                    {
                        id = cc.Id,
                        classCode = cc.ClassCode,
                        className = cc.ClassName,
                        courseId = cc.CourseId,
                        courseTitle = cc.CourseTitle,
                        teacherName = mainTeachers.GetValueOrDefault(cc.Id, "Chưa phân công"),
                        scheduleSummary = scheduleByClass.GetValueOrDefault(cc.Id, "Chưa xếp lịch"),
                        startDate = cc.StartDate,
                        endDate = cc.EndDate,
                        status = cc.Status,
                        price = cc.Price,
                        courseDiscountPercent = clampedPct,
                        discountedPrice,
                        activeStudents = active,
                        maxStudents = cc.MaxStudents,
                        remainingSeats = remaining,
                        isFull = active >= cc.MaxStudents
                    };
                }).ToList();

                return Ok(new { success = true, items });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tra cứu danh sách lớp học.");
                return this.ApiServerError("Không thể tra cứu danh sách lớp học.");
            }
        }

        [HttpGet("/Admin/api/Enrollments/LookupStudentVouchers")]
        public async Task<IActionResult> LookupStudentVouchers(int studentId, CancellationToken cancellationToken = default)
        {
            if (studentId <= 0)
            {
                return this.ApiBadRequest("Mã học viên không hợp lệ.");
            }

            try
            {
                var nowUtc = DateTime.UtcNow;

                var studentWalletRows = await (
                    from uv in _context.UserVouchers.AsNoTracking()
                    join v in _context.Vouchers.AsNoTracking() on uv.VoucherId equals v.Id
                    where uv.UserId == studentId
                    select new { UserVoucher = uv, Voucher = v }
                ).ToListAsync(cancellationToken);

                var ownedOrUsedVoucherIds = studentWalletRows
                    .Select(x => x.Voucher.Id)
                    .ToHashSet();

                var usableItems = new List<object>();

                foreach (var row in studentWalletRows
                    .Where(x => !x.UserVoucher.IsUsed)
                    .OrderBy(x => x.UserVoucher.ExpiresAt)
                    .ThenByDescending(x => x.UserVoucher.Id))
                {
                    var uv = row.UserVoucher;
                    var v = row.Voucher;
                    if (!v.IsActive || nowUtc < v.ValidFrom)
                    {
                        continue;
                    }

                    var effectiveExpiry = uv.ExpiresAt < v.ValidUntil ? uv.ExpiresAt : v.ValidUntil;
                    if (nowUtc > effectiveExpiry)
                    {
                        continue;
                    }

                    if (v.UsageLimit.HasValue && v.UsedCount >= v.UsageLimit.Value)
                    {
                        continue;
                    }

                    usableItems.Add(new
                    {
                        userVoucherId = (int?)uv.Id,
                        voucherId = v.Id,
                        code = v.Code,
                        title = v.Title,
                        description = v.Description,
                        discountType = v.DiscountType,
                        discountValue = v.DiscountValue,
                        maxDiscountAmount = v.MaxDiscountAmount,
                        minOrderAmount = v.MinOrderAmount,
                        isPublic = v.IsPublic,
                        isInWallet = true,
                        expiresAt = effectiveExpiry
                    });
                }

                var unclaimedPublic = await _context.Vouchers
                    .AsNoTracking()
                    .Where(v => v.IsPublic
                                && v.IsActive
                                && v.ValidFrom <= nowUtc
                                && v.ValidUntil >= nowUtc
                                && (!v.UsageLimit.HasValue || v.UsedCount < v.UsageLimit.Value)
                                && !ownedOrUsedVoucherIds.Contains(v.Id))
                    .OrderBy(v => v.ValidUntil)
                    .ThenByDescending(v => v.Id)
                    .ToListAsync(cancellationToken);

                foreach (var v in unclaimedPublic)
                {
                    usableItems.Add(new
                    {
                        userVoucherId = (int?)null,
                        voucherId = v.Id,
                        code = v.Code,
                        title = v.Title,
                        description = v.Description,
                        discountType = v.DiscountType,
                        discountValue = v.DiscountValue,
                        maxDiscountAmount = v.MaxDiscountAmount,
                        minOrderAmount = v.MinOrderAmount,
                        isPublic = true,
                        isInWallet = false,
                        expiresAt = v.ValidUntil
                    });
                }

                return Ok(new { success = true, items = usableItems });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải danh sách voucher khả dụng cho học viên {StudentId}.", studentId);
                return this.ApiServerError("Không thể tải danh sách voucher khả dụng của học viên.");
            }
        }

        [HttpGet("/Admin/api/Enrollments/Invoices")]
        public async Task<IActionResult> GetInvoices(
            string? search,
            string? status,
            string? paymentMethod,
            string? fromDate,
            string? toDate,
            decimal? minAmount,
            decimal? maxAmount,
            string? matchMode = "and",
            CancellationToken cancellationToken = default,
            [FromQuery] string? filters = null)
        {
            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);

                var allInvoices = await BuildAllInvoicesAsync(cancellationToken);

                var completedInvoices = allInvoices.Count(x => x.Status == "completed");
                var pendingInvoices = allInvoices.Count(x => x.Status == "pending");
                var refundedInvoices = allInvoices.Count(x => x.Status == "refunded");
                var totalCollectedAmount = allInvoices
                    .Where(x => x.Status == "completed")
                    .SelectMany(x => x.Items)
                    .Where(i => i.PaymentStatus == "completed" && i.EnrollmentStatus != "cancelled")
                    .Sum(i => i.LineTotal);
                var totalPaidStudents = allInvoices
                    .Where(x => x.Status == "completed")
                    .Select(x => x.StudentId)
                    .Distinct()
                    .Count();

                var stats = new
                {
                    totalInvoices = allInvoices.Count,
                    completedInvoices,
                    pendingInvoices,
                    refundedInvoices,
                    totalCollectedAmount,
                    totalPaidStudents
                };

                var predicates = new List<Func<InvoiceMainVm, bool>>();

                if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    var normStatus = status.Trim().ToLowerInvariant();
                    predicates.Add(x => string.Equals(x.Status, normStatus, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(paymentMethod) && !paymentMethod.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    var normMethod = paymentMethod.Trim().ToLowerInvariant();
                    predicates.Add(x => string.Equals(x.PaymentMethod, normMethod, StringComparison.OrdinalIgnoreCase));
                }

                DateTime parsedFrom = default;
                var hasFromDate = !string.IsNullOrWhiteSpace(fromDate)
                    && DateTime.TryParse(fromDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedFrom);
                var dFrom = hasFromDate ? parsedFrom.Date : default;

                DateTime parsedTo = default;
                var hasToDate = !string.IsNullOrWhiteSpace(toDate)
                    && DateTime.TryParse(toDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedTo);
                var dTo = hasToDate ? parsedTo.Date : default;

                if (hasFromDate || hasToDate)
                {
                    predicates.Add(x =>
                    {
                        var createdDate = ToVnTime(x.CreatedAt).Date;
                        return (!hasFromDate || createdDate >= dFrom) && (!hasToDate || createdDate <= dTo);
                    });
                }

                if (minAmount.HasValue || maxAmount.HasValue)
                {
                    var minVal = minAmount;
                    var maxVal = maxAmount;
                    predicates.Add(x =>
                        (!minVal.HasValue || x.TotalAmount >= minVal.Value) &&
                        (!maxVal.HasValue || x.TotalAmount <= maxVal.Value));
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var rawSearch = search;
                    predicates.Add(x => AdminSmartFilterEngine.MatchesSearchMemory(x, rawSearch, (inv, term) =>
                        inv.InvoiceCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        inv.StudentName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        inv.StudentEmail.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        inv.StudentPhone.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(inv.AppliedVoucherCode) && inv.AppliedVoucherCode.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                        inv.Items.Any(i =>
                            i.ClassCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                            i.ClassName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                            i.CourseTitle.Contains(term, StringComparison.OrdinalIgnoreCase))));
                }

                IEnumerable<InvoiceMainVm> filtered = allInvoices;
                if (predicates.Count > 0)
                {
                    var isOrMode = string.Equals(matchMode?.Trim(), "or", StringComparison.OrdinalIgnoreCase);
                    filtered = isOrMode
                        ? allInvoices.Where(x => predicates.Any(p => p(x)))
                        : allInvoices.Where(x => predicates.All(p => p(x)));
                }

                var facetGroups = AdminSmartFilterEngine.ParseFacetGroups(filters);
                if (facetGroups.Count > 0)
                {
                    filtered = AdminSmartFilterEngine.ApplyFacetMemory(filtered, facetGroups, g =>
                    {
                        switch (g.Field.ToLowerInvariant())
                        {
                            case "status":
                            {
                                var statuses = AdminSmartFilterEngine.ParseLowerStringValues(g);
                                if (statuses.Count == 0) return null;
                                var set = new HashSet<string>(statuses, StringComparer.OrdinalIgnoreCase);
                                return x => set.Contains(x.Status);
                            }
                            case "paymentmethod":
                            {
                                var methods = AdminSmartFilterEngine.ParseLowerStringValues(g);
                                if (methods.Count == 0) return null;
                                var set = new HashSet<string>(methods, StringComparer.OrdinalIgnoreCase);
                                return x => set.Contains(x.PaymentMethod);
                            }
                            case "hasvoucher":
                            {
                                var boolSet = AdminSmartFilterEngine.ParseBoolSet(g);
                                if (boolSet.Count != 1) return null;
                                var expected = boolSet.First();
                                return x => !string.IsNullOrWhiteSpace(x.AppliedVoucherCode) == expected;
                            }
                            case "totalamount":
                            {
                                if (!g.Min.HasValue && !g.Max.HasValue) return null;
                                var minVal = g.Min;
                                var maxVal = g.Max;
                                return x => (!minVal.HasValue || x.TotalAmount >= minVal.Value)
                                    && (!maxVal.HasValue || x.TotalAmount <= maxVal.Value);
                            }
                            case "createdat":
                            {
                                var hasFrom = AdminSmartFilterEngine.TryParseDate(g.From, out var fromDate);
                                var hasTo = AdminSmartFilterEngine.TryParseDate(g.To, out var toDate);
                                if (!hasFrom && !hasTo) return null;
                                return x =>
                                {
                                    var d = AdminSmartFilterEngine.ToVnDate(x.CreatedAt);
                                    return (!hasFrom || d >= fromDate) && (!hasTo || d <= toDate);
                                };
                            }
                            default:
                                return null;
                        }
                    });
                }

                var items = filtered
                    .OrderByDescending(x => x.CreatedAt)
                    .ThenByDescending(x => x.SortId)
                    .ToList();

                return Ok(new { success = true, items, stats });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải danh sách hóa đơn ghi danh.");
                return this.ApiServerError("Không thể tải danh sách hóa đơn ghi danh.");
            }
        }

        [HttpGet("/Admin/api/Enrollments/Invoices/ExportPdf")]
        public async Task<IActionResult> ExportInvoicePdf(string? invoiceKey, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(invoiceKey))
            {
                return this.ApiBadRequest("Thiếu mã định danh hóa đơn (invoiceKey) cần xuất PDF.");
            }

            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);
                var allInvoices = await BuildAllInvoicesAsync(cancellationToken);
                var target = allInvoices.FirstOrDefault(x =>
                    string.Equals(x.InvoiceKey, invoiceKey.Trim(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.InvoiceCode, invoiceKey.Trim(), StringComparison.OrdinalIgnoreCase));

                if (target == null)
                {
                    return this.ApiNotFound("Không tìm thấy hóa đơn cần xuất PDF.");
                }

                var pdfBytes = AdminPdfReportBuilder.BuildInvoicePdf(target);
                return File(pdfBytes, AdminPdfReportBuilder.PdfContentType, $"hoa-don-{target.InvoiceCode}.pdf");
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể xuất PDF hóa đơn {InvoiceKey}.", invoiceKey);
                return this.ApiServerError("Không thể xuất tệp PDF hóa đơn.");
            }
        }

        [HttpPost("/Admin/api/Enrollments/Invoices/Create")]
        public async Task<IActionResult> CreateInvoice([FromBody] InvoiceCreateDto? dto, CancellationToken cancellationToken)
        {
            if (dto == null)
            {
                return this.ApiBadRequest("Dữ liệu lập hóa đơn không hợp lệ.");
            }

            var studentId = dto.StudentId > 0 ? dto.StudentId : dto.UserId;
            if (studentId <= 0)
            {
                return this.ApiBadRequest("Vui lòng bấm nút [...] để chọn học viên cho hóa đơn.");
            }

            if (dto.Items == null || dto.Items.Count == 0)
            {
                return this.ApiBadRequest("Hóa đơn phải có ít nhất 1 dòng lớp học ở bảng chi tiết bên phải.");
            }

            var paymentMethod = string.IsNullOrWhiteSpace(dto.PaymentMethod)
                ? "bank_transfer"
                : dto.PaymentMethod.Trim().ToLowerInvariant();
            if (!ValidPaymentMethods.Contains(paymentMethod))
            {
                return this.ApiBadRequest("Phương thức thanh toán không hợp lệ (chỉ chấp nhận Chuyển khoản hoặc Tiền mặt).");
            }

            var requestedItems = new List<(int ClassId, int Quantity)>();
            var seenClassIds = new HashSet<int>();
            foreach (var rawItem in dto.Items)
            {
                if (rawItem == null || rawItem.ClassId <= 0)
                {
                    return this.ApiBadRequest("Dòng chi tiết lớp học trong hóa đơn không hợp lệ.");
                }
                if (rawItem.Quantity < 1 || rawItem.Quantity > 100)
                {
                    return this.ApiBadRequest("Số lượng trên mỗi dòng lớp học phải từ 1 đến 100.");
                }
                if (!seenClassIds.Add(rawItem.ClassId))
                {
                    return this.ApiBadRequest("Mỗi lớp học chỉ được xuất hiện 1 dòng trong cùng hóa đơn (hãy tăng Số lượng trên dòng đó).");
                }
                requestedItems.Add((rawItem.ClassId, rawItem.Quantity));
            }

            try
            {
                await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể đồng bộ lớp hết hạn trước khi lập hóa đơn.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                // Khóa giao dịch theo thứ tự tăng dần: Các lớp (100M + classId) -> Ca học shared (700M) -> Học viên (800M + studentId)
                foreach (var cid in seenClassIds.OrderBy(x => x))
                {
                    var classLockKey = ClassLockOffset + cid;
                    await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({classLockKey})", cancellationToken);
                }
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({TimeSlotLockKey})", cancellationToken);
                var studentLockKey = StudentLockOffset + studentId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({studentLockKey})", cancellationToken);

                var student = await _context.Users
                    .AsNoTracking()
                    .Where(u => u.Id == studentId && u.Role == "student" && u.IsActive)
                    .Select(u => new { u.Id, u.FullName, u.Email })
                    .FirstOrDefaultAsync(cancellationToken);
                if (student == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Học viên không tồn tại hoặc tài khoản đang bị khóa.");
                }

                var targetClasses = await _context.CourseClasses
                    .Where(cc => seenClassIds.Contains(cc.Id))
                    .ToDictionaryAsync(cc => cc.Id, cancellationToken);

                if (targetClasses.Count != seenClassIds.Count)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Một hoặc nhiều lớp học trong hóa đơn không tồn tại.");
                }

                // Kiểm tra trùng lịch giữa các lớp được chọn trong cùng 1 hóa đơn mới
                if (requestedItems.Count > 1)
                {
                    var batchSchedules = await (
                        from cs in _context.ClassSchedules.AsNoTracking()
                        join ts in _context.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                        where seenClassIds.Contains(cs.ClassId)
                        select new
                        {
                            cs.ClassId,
                            cs.DayOfWeek,
                            SlotName = ts.Name,
                            ts.StartTime,
                            ts.EndTime
                        }
                    ).ToListAsync(cancellationToken);

                    for (int i = 0; i < requestedItems.Count; i++)
                    {
                        for (int j = i + 1; j < requestedItems.Count; j++)
                        {
                            var clsA = targetClasses[requestedItems[i].ClassId];
                            var clsB = targetClasses[requestedItems[j].ClassId];
                            if (clsA.StartDate.Date <= clsB.EndDate.Date && clsB.StartDate.Date <= clsA.EndDate.Date)
                            {
                                var schedA = batchSchedules.Where(s => s.ClassId == clsA.Id).ToList();
                                var schedB = batchSchedules.Where(s => s.ClassId == clsB.Id).ToList();
                                foreach (var sa in schedA)
                                {
                                    var hit = schedB.FirstOrDefault(sb =>
                                        sb.DayOfWeek == sa.DayOfWeek
                                        && sb.StartTime < sa.EndTime
                                        && sa.StartTime < sb.EndTime);
                                    if (hit != null)
                                    {
                                        await transaction.RollbackAsync(CancellationToken.None);
                                        return this.ApiBadRequest(
                                            $"Hai lớp {clsA.ClassCode} và {clsB.ClassCode} trong cùng hóa đơn bị trùng lịch học vào {AdminCoreHelpers.FormatDayFull(sa.DayOfWeek)} ({sa.SlotName}).");
                                    }
                                }
                            }
                        }
                    }
                }

                var existingEnrollments = await _context.Enrollments
                    .Where(e => e.UserId == studentId && seenClassIds.Contains(e.ClassId))
                    .ToDictionaryAsync(e => e.ClassId, cancellationToken);

                var activeCounts = await _context.Enrollments
                    .AsNoTracking()
                    .Where(e => seenClassIds.Contains(e.ClassId) && e.Status == "active")
                    .GroupBy(e => e.ClassId)
                    .Select(g => new { ClassId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.ClassId, x => x.Count, cancellationToken);

                foreach (var (classId, _) in requestedItems)
                {
                    var cc = targetClasses[classId];
                    if (cc.Status != "upcoming" && cc.Status != "ongoing")
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Lớp {cc.ClassCode} hiện ở trạng thái '{cc.Status}', chỉ nhận ghi danh lớp sắp khai giảng hoặc đang diễn ra.");
                    }

                    if (existingEnrollments.TryGetValue(classId, out var existing))
                    {
                        var st = (existing.Status ?? string.Empty).Trim().ToLowerInvariant();
                        if (st == "active")
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest($"Học viên {student.FullName} đã được ghi danh vào lớp {cc.ClassCode}.");
                        }
                        if (st == "completed")
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest($"Học viên {student.FullName} đã hoàn thành lớp {cc.ClassCode}.");
                        }
                    }

                    var currentActive = activeCounts.GetValueOrDefault(classId);
                    if (currentActive >= cc.MaxStudents)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Lớp {cc.ClassCode} đã đủ sĩ số tối đa ({currentActive}/{cc.MaxStudents}).");
                    }

                    var conflictErr = await AdminCoreHelpers.CheckStudentScheduleConflictAsync(
                        _context,
                        studentId,
                        cc.Id,
                        cc.ClassCode,
                        cc.StartDate,
                        cc.EndDate,
                        cancellationToken);
                    if (conflictErr != null)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest(conflictErr);
                    }
                }

                var nowUtc = DateTime.UtcNow;
                var courseIds = targetClasses.Values.Select(cc => cc.CourseId).Distinct().ToList();
                var courseDiscountMap = await _context.Courses
                    .AsNoTracking()
                    .Where(c => courseIds.Contains(c.Id))
                    .Select(c => new { c.Id, c.DiscountPercent })
                    .ToDictionaryAsync(x => x.Id, x => x.DiscountPercent, cancellationToken);

                var pricedLines = new List<(int ClassId, int Quantity, decimal OriginalLine, decimal CourseDiscount, decimal AfterCourse)>(requestedItems.Count);
                foreach (var (classId, quantity) in requestedItems)
                {
                    var cc = targetClasses[classId];
                    var originalLine = cc.Price * quantity;
                    var coursePct = courseDiscountMap.GetValueOrDefault(cc.CourseId, (short)0);
                    var (courseDiscount, afterCourse) = ComputeCourseDiscount(originalLine, coursePct);
                    pricedLines.Add((classId, quantity, originalLine, courseDiscount, afterCourse));
                }

                var totalOriginalAmount = pricedLines.Sum(x => x.OriginalLine);
                var totalCourseDiscount = pricedLines.Sum(x => x.CourseDiscount);
                var totalAfterCourse = pricedLines.Sum(x => x.AfterCourse);

                UserVoucher? appliedUserVoucher = null;
                Voucher? appliedVoucher = null;
                var totalVoucherDiscount = 0m;
                var itemVoucherDiscounts = new decimal[pricedLines.Count];

                var hasVoucherRequest = dto.UserVoucherId.GetValueOrDefault() > 0 || !string.IsNullOrWhiteSpace(dto.VoucherCode);
                if (hasVoucherRequest)
                {
                    int targetVoucherId;
                    if (dto.UserVoucherId.GetValueOrDefault() > 0)
                    {
                        var uvProbe = await _context.UserVouchers
                            .AsNoTracking()
                            .Where(uv => uv.Id == dto.UserVoucherId!.Value && uv.UserId == studentId)
                            .Select(uv => new { uv.Id, uv.VoucherId })
                            .FirstOrDefaultAsync(cancellationToken);

                        if (uvProbe == null)
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest("Voucher được chọn không tồn tại trong ví của học viên này.");
                        }

                        targetVoucherId = uvProbe.VoucherId;
                    }
                    else
                    {
                        var normCode = dto.VoucherCode!.Trim().ToUpperInvariant();
                        var lowerCode = normCode.ToLowerInvariant();
                        var vProbe = await _context.Vouchers
                            .AsNoTracking()
                            .Where(v => v.Code.ToLower() == lowerCode)
                            .Select(v => new { v.Id })
                            .FirstOrDefaultAsync(cancellationToken);

                        if (vProbe == null)
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest($"Không tìm thấy mã voucher \"{normCode}\".");
                        }

                        targetVoucherId = vProbe.Id;
                    }

                    // Khóa voucher (900M + voucherId) SAU các khóa lớp (100M), ca học (700M) và học viên (800M)
                    await _context.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock({VoucherLockOffset + targetVoucherId})",
                        cancellationToken);

                    appliedVoucher = await _context.Vouchers
                        .FirstOrDefaultAsync(v => v.Id == targetVoucherId, cancellationToken);
                    if (appliedVoucher == null)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Mã voucher không tồn tại.");
                    }

                    if (dto.UserVoucherId.GetValueOrDefault() > 0)
                    {
                        appliedUserVoucher = await _context.UserVouchers
                            .FirstOrDefaultAsync(uv => uv.Id == dto.UserVoucherId!.Value && uv.UserId == studentId, cancellationToken);
                        if (appliedUserVoucher == null)
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest("Voucher được chọn không thuộc ví của học viên này.");
                        }
                    }
                    else
                    {
                        appliedUserVoucher = await _context.UserVouchers
                            .FirstOrDefaultAsync(uv => uv.UserId == studentId && uv.VoucherId == appliedVoucher.Id, cancellationToken);
                        if (appliedUserVoucher == null && !appliedVoucher.IsPublic)
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiBadRequest($"Mã voucher \"{appliedVoucher.Code}\" là mã riêng tư và chưa được cấp vào ví của học viên này.");
                        }
                    }

                    if (appliedUserVoucher != null && appliedUserVoucher.IsUsed)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Học viên đã sử dụng mã voucher \"{appliedVoucher.Code}\" trước đó.");
                    }

                    if (!appliedVoucher.IsActive)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Mã voucher \"{appliedVoucher.Code}\" hiện đang tạm ngưng hoạt động.");
                    }

                    if (nowUtc < appliedVoucher.ValidFrom)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Mã voucher \"{appliedVoucher.Code}\" chưa đến thời gian có hiệu lực.");
                    }

                    var effectiveExpiry = appliedUserVoucher != null && appliedUserVoucher.ExpiresAt < appliedVoucher.ValidUntil
                        ? appliedUserVoucher.ExpiresAt
                        : appliedVoucher.ValidUntil;
                    if (nowUtc > effectiveExpiry)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Mã voucher \"{appliedVoucher.Code}\" đã hết hạn sử dụng.");
                    }

                    if (appliedVoucher.UsageLimit.HasValue && appliedVoucher.UsedCount >= appliedVoucher.UsageLimit.Value)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest($"Mã voucher \"{appliedVoucher.Code}\" đã hết lượt sử dụng.");
                    }

                    if (totalAfterCourse <= 0m)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Tổng học phí sau khuyến mãi môn học bằng 0 ₫ nên không cần áp dụng thêm voucher.");
                    }

                    if (totalAfterCourse < appliedVoucher.MinOrderAmount)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest(
                            $"Đơn tối thiểu để áp dụng mã \"{appliedVoucher.Code}\" là {appliedVoucher.MinOrderAmount:N0} ₫ (tạm tính sau giảm môn học hiện tại: {totalAfterCourse:N0} ₫).");
                    }

                    totalVoucherDiscount = ComputeVoucherDiscount(totalAfterCourse, appliedVoucher);
                    if (totalVoucherDiscount > 0m)
                    {
                        var positiveIndices = new List<int>();
                        for (var idx = 0; idx < pricedLines.Count; idx++)
                        {
                            if (pricedLines[idx].AfterCourse > 0m)
                            {
                                positiveIndices.Add(idx);
                            }
                        }

                        var remainingVoucher = totalVoucherDiscount;
                        for (var pIdx = 0; pIdx < positiveIndices.Count; pIdx++)
                        {
                            var lineIdx = positiveIndices[pIdx];
                            var lineAfterCourse = pricedLines[lineIdx].AfterCourse;
                            if (pIdx == positiveIndices.Count - 1)
                            {
                                itemVoucherDiscounts[lineIdx] = Math.Clamp(remainingVoucher, 0m, lineAfterCourse);
                            }
                            else
                            {
                                var share = Math.Round(totalVoucherDiscount * (lineAfterCourse / totalAfterCourse), 0, MidpointRounding.AwayFromZero);
                                share = Math.Clamp(share, 0m, Math.Min(remainingVoucher, lineAfterCourse));
                                itemVoucherDiscounts[lineIdx] = share;
                                remainingVoucher -= share;
                            }
                        }
                    }

                    if (appliedUserVoucher == null)
                    {
                        appliedUserVoucher = new UserVoucher
                        {
                            UserId = studentId,
                            VoucherId = appliedVoucher.Id,
                            AssignedAt = nowUtc,
                            ExpiresAt = appliedVoucher.ValidUntil.Kind == DateTimeKind.Utc
                                ? appliedVoucher.ValidUntil
                                : DateTime.SpecifyKind(appliedVoucher.ValidUntil, DateTimeKind.Utc),
                            IsUsed = true,
                            UsedAt = nowUtc
                        };
                        _context.UserVouchers.Add(appliedUserVoucher);
                    }
                    else
                    {
                        appliedUserVoucher.IsUsed = true;
                        appliedUserVoucher.UsedAt = nowUtc;
                    }

                    appliedVoucher.UsedCount += 1;
                }

                var invoiceCode = $"HD-{nowUtc.AddHours(7):yyyyMMdd-HHmmss}-{studentId:D3}";
                var createdEnrollments = new List<(Enrollment Enrollment, CourseClass CourseClass, int Quantity)>(requestedItems.Count);

                foreach (var (classId, quantity) in requestedItems)
                {
                    var cc = targetClasses[classId];
                    if (!existingEnrollments.TryGetValue(classId, out var enrollment))
                    {
                        enrollment = new Enrollment
                        {
                            UserId = studentId,
                            ClassId = classId,
                            EnrolledAt = nowUtc,
                            Status = "active"
                        };
                        _context.Enrollments.Add(enrollment);
                    }
                    else
                    {
                        enrollment.Status = "active";
                        enrollment.EnrolledAt = nowUtc;
                    }

                    if (string.Equals(cc.Status, "upcoming", StringComparison.OrdinalIgnoreCase))
                    {
                        cc.Status = "ongoing";
                        cc.UpdatedAt = nowUtc;
                    }

                    createdEnrollments.Add((enrollment, cc, quantity));
                }

                await _context.SaveChangesAsync(cancellationToken);

                var totalInvoiceAmount = 0m;
                for (var idx = 0; idx < createdEnrollments.Count; idx++)
                {
                    var (enrollment, cc, quantity) = createdEnrollments[idx];
                    var lineInfo = pricedLines[idx];
                    var itemVoucherDiscount = itemVoucherDiscounts[idx];
                    var lineAmount = Math.Max(0m, lineInfo.AfterCourse - itemVoucherDiscount);
                    totalInvoiceAmount += lineAmount;
                    var txCode = $"{invoiceCode}-{idx + 1:D2}-{enrollment.Id}";
                    _context.Payments.Add(new Payment
                    {
                        UserId = studentId,
                        ClassId = cc.Id,
                        EnrollmentId = enrollment.Id,
                        TransactionCode = txCode,
                        OriginalAmount = lineInfo.OriginalLine,
                        CourseDiscountAmount = lineInfo.CourseDiscount,
                        VoucherDiscountAmount = itemVoucherDiscount,
                        UserVoucherId = appliedUserVoucher?.Id,
                        Amount = lineAmount,
                        PaymentMethod = paymentMethod,
                        Status = "completed",
                        PaidAt = nowUtc,
                        Note = BuildInvoicePaymentNote(invoiceCode, quantity, dto.Note),
                        CreatedAt = nowUtc,
                        UpdatedAt = nowUtc
                    });
                }

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                try
                {
                    await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken, force: true);
                }
                catch (Exception syncEx)
                {
                    _logger.LogWarning(syncEx, "Không thể đồng bộ trạng thái lớp sau khi lập hóa đơn {InvoiceCode}.", invoiceCode);
                }

                return Ok(new
                {
                    success = true,
                    message = appliedVoucher != null
                        ? $"Đã lập hóa đơn {invoiceCode} cho học viên {student.FullName} ({createdEnrollments.Count} lớp • Áp mã {appliedVoucher.Code} • Thực thu: {totalInvoiceAmount:N0} ₫)."
                        : $"Đã lập hóa đơn {invoiceCode} cho học viên {student.FullName} ({createdEnrollments.Count} lớp • Tổng: {totalInvoiceAmount:N0} ₫).",
                    invoiceKey = $"{studentId}:{invoiceCode}",
                    invoiceCode,
                    originalTotal = totalOriginalAmount,
                    courseDiscountTotal = totalCourseDiscount,
                    voucherDiscountTotal = totalVoucherDiscount,
                    appliedVoucherCode = appliedVoucher?.Code,
                    totalAmount = totalInvoiceAmount
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiBadRequest("Dữ liệu ghi danh hoặc mã giao dịch bị trùng lặp. Vui lòng thử lại.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể lập hóa đơn mới cho học viên {StudentId}.", studentId);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể lập hóa đơn mới.");
            }
        }

        [HttpPost("/Admin/api/Enrollments/Invoices/UpdateItemQuantity")]
        public async Task<IActionResult> UpdateItemQuantity([FromBody] InvoiceUpdateQuantityDto? dto, CancellationToken cancellationToken)
        {
            if (dto == null || (dto.PaymentId.GetValueOrDefault() <= 0 && dto.EnrollmentId.GetValueOrDefault() <= 0))
            {
                return this.ApiBadRequest("Thiếu mã dòng hóa đơn cần cập nhật số lượng.");
            }

            if (dto.Quantity < 1 || dto.Quantity > 100)
            {
                return this.ApiBadRequest("Số lượng phải từ 1 đến 100.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                int targetEnrollmentId = 0;
                int probeClassId = 0;
                int probeUserId = 0;

                if (dto.PaymentId.GetValueOrDefault() > 0)
                {
                    var payProbe = await _context.Payments
                        .AsNoTracking()
                        .Where(p => p.Id == dto.PaymentId!.Value)
                        .Select(p => new { p.EnrollmentId, p.UserId, p.ClassId })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (payProbe != null)
                    {
                        probeUserId = payProbe.UserId;
                        probeClassId = payProbe.ClassId;
                        if (payProbe.EnrollmentId.HasValue)
                        {
                            targetEnrollmentId = payProbe.EnrollmentId.Value;
                        }
                        else
                        {
                            targetEnrollmentId = await _context.Enrollments
                                .AsNoTracking()
                                .Where(e => e.UserId == payProbe.UserId && e.ClassId == payProbe.ClassId)
                                .Select(e => e.Id)
                                .FirstOrDefaultAsync(cancellationToken);
                        }
                    }
                }

                if (targetEnrollmentId <= 0 && dto.EnrollmentId.GetValueOrDefault() > 0)
                {
                    var enrProbe = await _context.Enrollments
                        .AsNoTracking()
                        .Where(e => e.Id == dto.EnrollmentId!.Value)
                        .Select(e => new { e.Id, e.ClassId, e.UserId })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (enrProbe != null)
                    {
                        targetEnrollmentId = enrProbe.Id;
                        probeClassId = enrProbe.ClassId;
                        probeUserId = enrProbe.UserId;
                    }
                }

                if (targetEnrollmentId <= 0 || probeClassId <= 0 || probeUserId <= 0)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy dòng ghi danh của hóa đơn.");
                }

                var classLockKey = ClassLockOffset + probeClassId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({classLockKey})", cancellationToken);
                var studentLockKey = StudentLockOffset + probeUserId;
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({studentLockKey})", cancellationToken);

                var enrollment = await _context.Enrollments
                    .FirstOrDefaultAsync(e => e.Id == targetEnrollmentId, cancellationToken);
                if (enrollment == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy dòng ghi danh của hóa đơn.");
                }

                Payment? payment = null;
                if (dto.PaymentId.GetValueOrDefault() > 0)
                {
                    payment = await _context.Payments.FirstOrDefaultAsync(p => p.Id == dto.PaymentId!.Value, cancellationToken);
                }
                payment ??= await _context.Payments
                    .Where(p => p.EnrollmentId == enrollment.Id || (p.EnrollmentId == null && p.UserId == enrollment.UserId && p.ClassId == enrollment.ClassId))
                    .OrderByDescending(p => p.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                var courseClass = await (
                    from cc in _context.CourseClasses.AsNoTracking()
                    join c in _context.Courses.AsNoTracking() on cc.CourseId equals c.Id
                    where cc.Id == enrollment.ClassId
                    select new { cc.Id, cc.ClassCode, cc.Price, cc.Status, CourseDiscountPercent = c.DiscountPercent }
                ).FirstOrDefaultAsync(cancellationToken);
                if (courseClass == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy lớp học tương ứng.");
                }

                if (string.Equals(enrollment.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(payment?.Status, "refunded", StringComparison.OrdinalIgnoreCase))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Dòng hóa đơn này đã hủy / hoàn tiền nên không thể cập nhật số lượng.");
                }

                var nowUtc = DateTime.UtcNow;
                var newOriginalLine = courseClass.Price * dto.Quantity;
                var (newCourseDiscount, newAfterCourse) = ComputeCourseDiscount(newOriginalLine, courseClass.CourseDiscountPercent);
                var preservedVoucherDiscount = Math.Clamp(payment?.VoucherDiscountAmount ?? 0m, 0m, newAfterCourse);
                var newLineTotal = Math.Max(0m, newAfterCourse - preservedVoucherDiscount);
                string invoiceCode;

                if (payment != null)
                {
                    var summary = new PaymentSummaryRow(
                        payment.Id,
                        payment.EnrollmentId,
                        payment.UserId,
                        payment.ClassId,
                        payment.Status,
                        payment.PaymentMethod,
                        payment.Amount,
                        payment.OriginalAmount,
                        payment.CourseDiscountAmount,
                        payment.VoucherDiscountAmount,
                        payment.UserVoucherId,
                        payment.TransactionCode,
                        payment.PaidAt,
                        payment.CreatedAt,
                        payment.Note);
                    var parsed = ParseInvoiceMetadata(summary, enrollment.Id, courseClass.Price, enrollment.EnrolledAt);
                    invoiceCode = parsed.InvoiceCode;

                    payment.EnrollmentId ??= enrollment.Id;
                    payment.OriginalAmount = newOriginalLine;
                    payment.CourseDiscountAmount = newCourseDiscount;
                    payment.VoucherDiscountAmount = preservedVoucherDiscount;
                    payment.Amount = newLineTotal;
                    payment.Note = BuildInvoicePaymentNote(invoiceCode, dto.Quantity, parsed.CleanNote);
                    payment.UpdatedAt = nowUtc;
                }
                else
                {
                    invoiceCode = $"HD-{ToVnTime(enrollment.EnrolledAt):yyyyMMdd}-GD{enrollment.Id:D4}";
                    payment = new Payment
                    {
                        UserId = enrollment.UserId,
                        ClassId = enrollment.ClassId,
                        EnrollmentId = enrollment.Id,
                        TransactionCode = $"{invoiceCode}-01-{enrollment.Id}",
                        OriginalAmount = newOriginalLine,
                        CourseDiscountAmount = newCourseDiscount,
                        VoucherDiscountAmount = 0m,
                        Amount = newLineTotal,
                        PaymentMethod = "bank_transfer",
                        Status = "completed",
                        PaidAt = nowUtc,
                        Note = BuildInvoicePaymentNote(invoiceCode, dto.Quantity, null),
                        CreatedAt = nowUtc,
                        UpdatedAt = nowUtc
                    };
                    _context.Payments.Add(payment);
                }

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                var targetInvoiceKey = $"{enrollment.UserId}:{invoiceCode}";
                var updatedInvoices = await BuildAllInvoicesAsync(cancellationToken);
                var matchedInv = updatedInvoices.FirstOrDefault(x => x.InvoiceKey == targetInvoiceKey);
                var invoiceTotalAmount = matchedInv?.TotalAmount ?? newLineTotal;
                var invoiceTotalQuantity = matchedInv?.TotalQuantity ?? dto.Quantity;

                return Ok(new
                {
                    success = true,
                    message = $"Đã cập nhật số lượng lớp {courseClass.ClassCode} thành {dto.Quantity} (Tổng HĐ: {invoiceTotalAmount:N0} ₫).",
                    paymentId = payment.Id,
                    enrollmentId = enrollment.Id,
                    classId = courseClass.Id,
                    unitPrice = courseClass.Price,
                    quantity = dto.Quantity,
                    lineTotal = newLineTotal,
                    invoiceTotalAmount,
                    invoiceTotalQuantity,
                    invoiceKey = targetInvoiceKey
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiBadRequest("Giao dịch thanh toán đang được cập nhật đồng thời, vui lòng thử lại.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể cập nhật số lượng cho dòng hóa đơn.");
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể cập nhật số lượng cho dòng hóa đơn.");
            }
        }

        [HttpPost("/Admin/api/Enrollments/Invoices/Cancel")]
        public async Task<IActionResult> CancelInvoice([FromBody] InvoiceCancelDto? dto, CancellationToken cancellationToken)
        {
            if (dto == null || (string.IsNullOrWhiteSpace(dto.InvoiceKey) && dto.EnrollmentId.GetValueOrDefault() <= 0 && dto.PaymentId.GetValueOrDefault() <= 0))
            {
                return this.ApiBadRequest("Vui lòng chọn hóa đơn hoặc dòng lớp học cần hủy / hoàn tiền.");
            }

            try
            {
                var targetEnrollmentIds = new HashSet<int>();

                if (dto.EnrollmentId.GetValueOrDefault() > 0)
                {
                    targetEnrollmentIds.Add(dto.EnrollmentId!.Value);
                }
                else if (dto.PaymentId.GetValueOrDefault() > 0)
                {
                    var p = await _context.Payments
                        .AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Id == dto.PaymentId!.Value, cancellationToken);
                    if (p != null)
                    {
                        if (p.EnrollmentId.HasValue)
                        {
                            targetEnrollmentIds.Add(p.EnrollmentId.Value);
                        }
                        else
                        {
                            var enrId = await _context.Enrollments
                                .AsNoTracking()
                                .Where(e => e.UserId == p.UserId && e.ClassId == p.ClassId)
                                .Select(e => e.Id)
                                .FirstOrDefaultAsync(cancellationToken);
                            if (enrId > 0) targetEnrollmentIds.Add(enrId);
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(dto.InvoiceKey))
                {
                    var allInvoices = await BuildAllInvoicesAsync(cancellationToken);
                    var matchedInvoice = allInvoices.FirstOrDefault(x =>
                        string.Equals(x.InvoiceKey, dto.InvoiceKey.Trim(), StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(x.InvoiceCode, dto.InvoiceKey.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (matchedInvoice != null)
                    {
                        foreach (var item in matchedInvoice.Items)
                        {
                            if (item.EnrollmentId > 0) targetEnrollmentIds.Add(item.EnrollmentId);
                        }
                    }
                }

                if (targetEnrollmentIds.Count == 0)
                {
                    return this.ApiNotFound("Không tìm thấy hóa đơn hoặc dòng ghi danh cần hủy.");
                }

                var lockProbes = await _context.Enrollments
                    .AsNoTracking()
                    .Where(e => targetEnrollmentIds.Contains(e.Id))
                    .Select(e => new { e.Id, e.ClassId, e.UserId })
                    .ToListAsync(cancellationToken);

                if (lockProbes.Count == 0)
                {
                    return this.ApiNotFound("Không tìm thấy bản ghi ghi danh cần hủy.");
                }

                var cancelledCount = 0;
                await using (var transaction = await _context.Database.BeginTransactionAsync(cancellationToken))
                {
                    try
                    {
                        foreach (var cid in lockProbes.Select(e => e.ClassId).Distinct().OrderBy(x => x))
                        {
                            var classLockKey = ClassLockOffset + cid;
                            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({classLockKey})", cancellationToken);
                        }
                        foreach (var uid in lockProbes.Select(e => e.UserId).Distinct().OrderBy(x => x))
                        {
                            var studentLockKey = StudentLockOffset + uid;
                            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({studentLockKey})", cancellationToken);
                        }

                        var enrollments = await _context.Enrollments
                            .Where(e => targetEnrollmentIds.Contains(e.Id))
                            .ToListAsync(cancellationToken);
                        if (enrollments.Count == 0)
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return this.ApiNotFound("Không tìm thấy bản ghi ghi danh cần hủy.");
                        }

                        var nowUtc = DateTime.UtcNow;
                        var enrollmentIdList = enrollments.Select(e => e.Id).ToList();
                        var userIdList = enrollments.Select(e => e.UserId).Distinct().ToList();
                        var classIdList = enrollments.Select(e => e.ClassId).Distinct().ToList();

                        foreach (var enr in enrollments)
                        {
                            enr.Status = "cancelled";
                        }

                        var payments = await _context.Payments
                            .Where(p => (p.EnrollmentId != null && enrollmentIdList.Contains(p.EnrollmentId.Value))
                                        || (p.EnrollmentId == null && userIdList.Contains(p.UserId) && classIdList.Contains(p.ClassId)))
                            .ToListAsync(cancellationToken);

                        var refundedUserVoucherIds = new HashSet<int>();
                        foreach (var pay in payments)
                        {
                            var matchingEnr = enrollments.FirstOrDefault(e =>
                                e.Id == pay.EnrollmentId || (pay.EnrollmentId == null && e.UserId == pay.UserId && e.ClassId == pay.ClassId));
                            if (matchingEnr == null) continue;
                            pay.EnrollmentId ??= matchingEnr.Id;
                            pay.Status = "refunded";
                            pay.UpdatedAt = nowUtc;
                            if (pay.UserVoucherId.HasValue && pay.UserVoucherId.Value > 0)
                            {
                                refundedUserVoucherIds.Add(pay.UserVoucherId.Value);
                            }
                        }

                        cancelledCount = enrollments.Count;
                        await _context.SaveChangesAsync(cancellationToken);

                        // Nếu hóa đơn hủy có gắn UserVoucherId và không còn Payment hợp lệ nào khác tham chiếu UserVoucherId đó -> hoàn trả voucher
                        if (refundedUserVoucherIds.Count > 0)
                        {
                            var uvProbes = await _context.UserVouchers
                                .AsNoTracking()
                                .Where(uv => refundedUserVoucherIds.Contains(uv.Id))
                                .Select(uv => new { uv.Id, uv.VoucherId })
                                .ToListAsync(cancellationToken);

                            foreach (var vid in uvProbes.Select(x => x.VoucherId).Distinct().OrderBy(x => x))
                            {
                                await _context.Database.ExecuteSqlInterpolatedAsync(
                                    $"SELECT pg_advisory_xact_lock({VoucherLockOffset + vid})",
                                    cancellationToken);
                            }

                            var trackedUserVouchers = await _context.UserVouchers
                                .Where(uv => refundedUserVoucherIds.Contains(uv.Id))
                                .ToListAsync(cancellationToken);

                            var targetVoucherIds = trackedUserVouchers.Select(uv => uv.VoucherId).Distinct().ToList();
                            var trackedVouchers = await _context.Vouchers
                                .Where(v => targetVoucherIds.Contains(v.Id))
                                .ToDictionaryAsync(v => v.Id, cancellationToken);

                            var voucherRestored = false;
                            foreach (var uv in trackedUserVouchers)
                            {
                                var stillReferenced = await _context.Payments
                                    .AsNoTracking()
                                    .AnyAsync(p => p.UserVoucherId == uv.Id && p.Status != "refunded" && p.Status != "failed", cancellationToken);

                                if (!stillReferenced && uv.IsUsed)
                                {
                                    uv.IsUsed = false;
                                    uv.UsedAt = null;
                                    if (trackedVouchers.TryGetValue(uv.VoucherId, out var parentVoucher))
                                    {
                                        parentVoucher.UsedCount = Math.Max(0, parentVoucher.UsedCount - 1);
                                    }
                                    voucherRestored = true;
                                }
                            }

                            if (voucherRestored)
                            {
                                await _context.SaveChangesAsync(cancellationToken);
                            }
                        }

                        await transaction.CommitAsync(cancellationToken);
                    }
                    catch
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        throw;
                    }
                }

                try
                {
                    await AdminCoreHelpers.SyncExpiredClassesAsync(_context, cancellationToken, force: true);
                }
                catch (Exception syncEx)
                {
                    _logger.LogWarning(syncEx, "Không thể đồng bộ trạng thái lớp sau khi hủy hóa đơn.");
                }

                return Ok(new
                {
                    success = true,
                    message = cancelledCount > 1
                        ? $"Đã hủy và hoàn tiền toàn bộ {cancelledCount} lớp trong hóa đơn, trả lại chỗ trống cho lớp học."
                        : "Đã hủy dòng lớp học, hoàn tiền và trả lại chỗ trống cho lớp học."
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể hủy hóa đơn ghi danh.");
                return this.ApiServerError("Không thể hủy hóa đơn ghi danh.");
            }
        }

        private async Task<List<InvoiceMainVm>> BuildAllInvoicesAsync(CancellationToken cancellationToken)
        {
            var rawEnrollments = await (
                from e in _context.Enrollments.AsNoTracking()
                join u in _context.Users.AsNoTracking() on e.UserId equals u.Id
                join cc in _context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                join c in _context.Courses.AsNoTracking() on cc.CourseId equals c.Id
                orderby e.EnrolledAt descending, e.Id descending
                select new
                {
                    EnrollmentId = e.Id,
                    e.UserId,
                    StudentName = u.FullName,
                    StudentEmail = u.Email,
                    StudentPhone = u.PhoneNumber ?? string.Empty,
                    e.ClassId,
                    cc.ClassCode,
                    cc.ClassName,
                    CourseTitle = c.Title,
                    CourseDiscountPercent = c.DiscountPercent,
                    UnitPrice = cc.Price,
                    ClassStatus = cc.Status,
                    cc.MaxStudents,
                    e.EnrolledAt,
                    EnrollmentStatus = e.Status
                }
            ).ToListAsync(cancellationToken);

            if (rawEnrollments.Count == 0)
            {
                return [];
            }

            var classIds = rawEnrollments.Select(x => x.ClassId).Distinct().ToList();
            var activeCounts = await _context.Enrollments
                .AsNoTracking()
                .Where(e => classIds.Contains(e.ClassId) && e.Status == "active")
                .GroupBy(e => e.ClassId)
                .Select(g => new { ClassId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ClassId, x => x.Count, cancellationToken);

            var enrollmentRowsForLookup = rawEnrollments.Select(x => new EnrollmentListRow
            {
                Id = x.EnrollmentId,
                UserId = x.UserId,
                StudentName = x.StudentName,
                StudentEmail = x.StudentEmail,
                ClassId = x.ClassId,
                ClassCode = x.ClassCode,
                ClassName = x.ClassName,
                CourseTitle = x.CourseTitle,
                Price = x.UnitPrice,
                ClassStatus = x.ClassStatus,
                EnrolledAt = x.EnrolledAt,
                Status = x.EnrollmentStatus
            }).ToList();

            var paymentLookup = await LoadLatestPaymentsAsync(enrollmentRowsForLookup, cancellationToken);

            var allUserVoucherIds = paymentLookup.ByEnrollment.Values
                .Concat(paymentLookup.ByPair.Values)
                .Where(p => p.UserVoucherId.HasValue && p.UserVoucherId.Value > 0)
                .Select(p => p.UserVoucherId!.Value)
                .Distinct()
                .ToList();

            var voucherCodeByUserVoucherId = allUserVoucherIds.Count == 0
                ? new Dictionary<int, string>()
                : (await (
                    from uv in _context.UserVouchers.AsNoTracking()
                    join v in _context.Vouchers.AsNoTracking() on uv.VoucherId equals v.Id
                    where allUserVoucherIds.Contains(uv.Id)
                    select new { uv.Id, v.Code }
                ).ToListAsync(cancellationToken))
                .ToDictionary(x => x.Id, x => x.Code);

            var lineItemsWithGroup = new List<(string GroupKey, string InvoiceCode, int StudentId, string StudentName, string StudentEmail, string StudentPhone, string PaymentMethod, DateTime CreatedAt, string CleanNote, int SortId, InvoiceSubItemVm SubItem)>();

            foreach (var row in rawEnrollments)
            {
                var lookupProbe = new EnrollmentListRow
                {
                    Id = row.EnrollmentId,
                    UserId = row.UserId,
                    ClassId = row.ClassId
                };
                var pay = ResolvePaymentForRow(paymentLookup, lookupProbe);
                var (invoiceCode, quantity, cleanNote) = ParseInvoiceMetadata(pay, row.EnrollmentId, row.UnitPrice, row.EnrolledAt);

                var isCancelled = string.Equals(row.EnrollmentStatus, "cancelled", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pay?.Status, "refunded", StringComparison.OrdinalIgnoreCase);

                var payStatus = isCancelled
                    ? "refunded"
                    : (pay != null ? (pay.Status ?? "completed").ToLowerInvariant() : "pending");

                var originalLine = pay != null && pay.OriginalAmount > 0m
                    ? pay.OriginalAmount
                    : (row.UnitPrice * quantity);
                var courseDiscount = pay?.CourseDiscountAmount ?? 0m;
                var voucherDiscount = pay?.VoucherDiscountAmount ?? 0m;
                var lineTotal = pay != null
                    ? pay.Amount
                    : Math.Max(0m, originalLine - courseDiscount - voucherDiscount);
                string? appliedCode = null;
                if (pay?.UserVoucherId is > 0 && voucherCodeByUserVoucherId.TryGetValue(pay.UserVoucherId.Value, out var resolvedCode))
                {
                    appliedCode = resolvedCode;
                }

                var activeInClass = activeCounts.GetValueOrDefault(row.ClassId);
                var method = pay?.PaymentMethod ?? "bank_transfer";
                var createdAt = pay?.PaidAt ?? pay?.CreatedAt ?? row.EnrolledAt;
                var groupKey = $"{row.UserId}:{invoiceCode}";

                var subVm = new InvoiceSubItemVm
                {
                    PaymentId = pay?.Id ?? 0,
                    EnrollmentId = row.EnrollmentId,
                    ClassId = row.ClassId,
                    ClassCode = row.ClassCode,
                    ClassName = row.ClassName,
                    CourseTitle = row.CourseTitle,
                    CourseDiscountPercent = Math.Clamp((int)row.CourseDiscountPercent, 0, 100),
                    UnitPrice = row.UnitPrice,
                    Quantity = quantity,
                    OriginalAmount = originalLine,
                    CourseDiscountAmount = courseDiscount,
                    VoucherDiscountAmount = voucherDiscount,
                    UserVoucherId = pay?.UserVoucherId,
                    VoucherCode = appliedCode,
                    LineTotal = lineTotal,
                    EnrollmentStatus = row.EnrollmentStatus,
                    PaymentStatus = payStatus,
                    ActiveStudents = activeInClass,
                    MaxStudents = row.MaxStudents,
                    RemainingSeats = Math.Max(0, row.MaxStudents - activeInClass)
                };

                lineItemsWithGroup.Add((
                    groupKey,
                    invoiceCode,
                    row.UserId,
                    row.StudentName,
                    row.StudentEmail,
                    row.StudentPhone,
                    method,
                    createdAt,
                    cleanNote,
                    pay?.Id ?? row.EnrollmentId,
                    subVm));
            }

            var invoices = lineItemsWithGroup
                .GroupBy(x => x.GroupKey)
                .Select(g =>
                {
                    var first = g.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.SortId).First();
                    var subItems = g.OrderBy(x => x.SubItem.ClassCode).Select(x => x.SubItem).ToList();

                    string invoiceStatus;
                    if (subItems.All(i => i.PaymentStatus == "refunded" || i.EnrollmentStatus == "cancelled"))
                    {
                        invoiceStatus = "refunded";
                    }
                    else if (subItems.Any(i => i.PaymentStatus == "completed" && i.EnrollmentStatus != "cancelled"))
                    {
                        invoiceStatus = "completed";
                    }
                    else
                    {
                        invoiceStatus = "pending";
                    }

                    var firstNote = g.Select(x => x.CleanNote).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? string.Empty;
                    var activeSubItems = subItems
                        .Where(i => !string.Equals(i.EnrollmentStatus, "cancelled", StringComparison.OrdinalIgnoreCase)
                                    && !string.Equals(i.PaymentStatus, "refunded", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    var summarySource = activeSubItems.Count > 0 ? activeSubItems : subItems;
                    var appliedVoucherCode = subItems
                        .Select(i => i.VoucherCode)
                        .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));

                    return new InvoiceMainVm
                    {
                        InvoiceKey = first.GroupKey,
                        InvoiceCode = first.InvoiceCode,
                        StudentId = first.StudentId,
                        StudentName = first.StudentName,
                        StudentEmail = first.StudentEmail,
                        StudentPhone = first.StudentPhone,
                        ItemCount = subItems.Count,
                        TotalQuantity = summarySource.Sum(i => i.Quantity),
                        OriginalTotal = summarySource.Sum(i => i.OriginalAmount),
                        CourseDiscountTotal = summarySource.Sum(i => i.CourseDiscountAmount),
                        VoucherDiscountTotal = summarySource.Sum(i => i.VoucherDiscountAmount),
                        AppliedVoucherCode = appliedVoucherCode,
                        TotalAmount = summarySource.Sum(i => i.LineTotal),
                        PaymentMethod = first.PaymentMethod,
                        Status = invoiceStatus,
                        CreatedAt = first.CreatedAt,
                        Note = firstNote,
                        SortId = first.SortId,
                        Items = subItems
                    };
                })
                .OrderByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.SortId)
                .ToList();

            return invoices;
        }

        private static (decimal CourseDiscount, decimal AfterCourse) ComputeCourseDiscount(decimal originalAmount, short discountPercent)
        {
            var clampedPct = Math.Clamp((int)discountPercent, 0, 100);
            var courseDiscount = clampedPct == 0
                ? 0m
                : Math.Round(originalAmount * clampedPct / 100m, 0, MidpointRounding.AwayFromZero);
            var afterCourse = Math.Max(0m, originalAmount - courseDiscount);
            return (courseDiscount, afterCourse);
        }

        private static decimal ComputeVoucherDiscount(decimal subtotalAfterCourse, Voucher voucher)
        {
            if (subtotalAfterCourse <= 0m || subtotalAfterCourse < voucher.MinOrderAmount)
            {
                return 0m;
            }

            decimal discount;
            if (string.Equals(voucher.DiscountType, "percentage", StringComparison.OrdinalIgnoreCase))
            {
                discount = Math.Round(subtotalAfterCourse * voucher.DiscountValue / 100m, 0, MidpointRounding.AwayFromZero);
                if (voucher.MaxDiscountAmount.HasValue && voucher.MaxDiscountAmount.Value > 0m)
                {
                    discount = Math.Min(discount, voucher.MaxDiscountAmount.Value);
                }
            }
            else
            {
                discount = voucher.DiscountValue;
            }

            return Math.Clamp(discount, 0m, subtotalAfterCourse);
        }

        public sealed class InvoiceMainVm
        {
            public string InvoiceKey { get; set; } = string.Empty;
            public string InvoiceCode { get; set; } = string.Empty;
            public int StudentId { get; set; }
            public string StudentName { get; set; } = string.Empty;
            public string StudentEmail { get; set; } = string.Empty;
            public string StudentPhone { get; set; } = string.Empty;
            public int ItemCount { get; set; }
            public int TotalQuantity { get; set; }
            public decimal OriginalTotal { get; set; }
            public decimal CourseDiscountTotal { get; set; }
            public decimal VoucherDiscountTotal { get; set; }
            public string? AppliedVoucherCode { get; set; }
            public decimal TotalAmount { get; set; }
            public string PaymentMethod { get; set; } = "bank_transfer";
            public string Status { get; set; } = "completed";
            public DateTime CreatedAt { get; set; }
            public string Note { get; set; } = string.Empty;
            public int SortId { get; set; }
            public List<InvoiceSubItemVm> Items { get; set; } = [];
        }

        public sealed class InvoiceSubItemVm
        {
            public int PaymentId { get; set; }
            public int EnrollmentId { get; set; }
            public int ClassId { get; set; }
            public string ClassCode { get; set; } = string.Empty;
            public string ClassName { get; set; } = string.Empty;
            public string CourseTitle { get; set; } = string.Empty;
            public int CourseDiscountPercent { get; set; }
            public decimal UnitPrice { get; set; }
            public int Quantity { get; set; } = 1;
            public decimal OriginalAmount { get; set; }
            public decimal CourseDiscountAmount { get; set; }
            public decimal VoucherDiscountAmount { get; set; }
            public int? UserVoucherId { get; set; }
            public string? VoucherCode { get; set; }
            public decimal LineTotal { get; set; }
            public string EnrollmentStatus { get; set; } = "active";
            public string PaymentStatus { get; set; } = "completed";
            public int ActiveStudents { get; set; }
            public int MaxStudents { get; set; }
            public int RemainingSeats { get; set; }
        }

        public sealed class InvoiceCreateDto
        {
            public int StudentId { get; set; }
            public int UserId { get; set; }
            public string? PaymentMethod { get; set; }
            public string? Note { get; set; }
            public int? UserVoucherId { get; set; }
            public string? VoucherCode { get; set; }
            public List<InvoiceCreateItemDto> Items { get; set; } = [];
        }

        public sealed class InvoiceCreateItemDto
        {
            public int ClassId { get; set; }
            public int Quantity { get; set; } = 1;
        }

        public sealed class InvoiceUpdateQuantityDto
        {
            public int? PaymentId { get; set; }
            public int? EnrollmentId { get; set; }
            public int Quantity { get; set; } = 1;
        }

        public sealed class InvoiceCancelDto
        {
            public string? InvoiceKey { get; set; }
            public int? EnrollmentId { get; set; }
            public int? PaymentId { get; set; }
        }
    }
}
