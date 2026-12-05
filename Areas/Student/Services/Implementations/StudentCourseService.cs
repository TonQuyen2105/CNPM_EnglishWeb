using CNPM_EnglishLearning.Areas.Student.DTOs;
using CNPM_EnglishLearning.Areas.Student.DTOs.Common;
using CNPM_EnglishLearning.Areas.Student.Models;
using CNPM_EnglishLearning.Areas.Student.Services.Interfaces;
using CNPM_EnglishLearning.Data;
using CNPM_EnglishLearning.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace CNPM_EnglishLearning.Areas.Student.Services.Implementations
{
    /// <summary>
    /// Nhóm 2 & Nhóm 8: Nghiệp vụ Khám phá Khóa học, Đăng ký Tư vấn, Đăng ký Lớp học & Đánh giá Khóa học.
    /// </summary>
    public class StudentCourseService : BaseStudentService, IStudentCourseService
    {
        public StudentCourseService(ApplicationDbContext db) : base(db)
        {
        }

        /// <summary>
        /// 2.1. Lấy danh sách khóa học công khai (có lọc theo môn, trình độ, từ khóa và phân trang).
        /// </summary>
        public async Task<ServiceResult<List<CourseListItemDto>>> GetPublishedCoursesAsync(CourseFilterQueryDto query)
        {
            var (page, limit, skip) = NormalizePagination(query.Page, query.Limit);

            var coursesQuery = Db.Courses.AsNoTracking().Where(c => c.IsPublished);

            if (query.SubjectId.HasValue && query.SubjectId.Value > 0)
            {
                var subjectId = query.SubjectId.Value;
                coursesQuery = coursesQuery.Where(c => c.SubjectId == subjectId);
            }

            if (!string.IsNullOrWhiteSpace(query.Level))
            {
                var normalizedLevel = query.Level.Trim().ToLower();
                coursesQuery = coursesQuery.Where(c => c.Level != null && c.Level.ToLower() == normalizedLevel);
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                var keyword = query.Search.Trim().ToLower();
                coursesQuery = coursesQuery.Where(c =>
                    c.Title.ToLower().Contains(keyword) ||
                    (c.Description != null && c.Description.ToLower().Contains(keyword)));
            }

            var totalCount = await coursesQuery.CountAsync();

            var pagedCourses = await (
                from c in coursesQuery
                join s in Db.Subjects.AsNoTracking() on c.SubjectId equals s.Id into sGroup
                from s in sGroup.DefaultIfEmpty()
                orderby c.CreatedAt descending, c.Id
                select new
                {
                    c.Id,
                    c.SubjectId,
                    SubjectName = s != null ? s.Name : "Tiếng Anh Tổng Quát",
                    c.Title,
                    c.Description,
                    c.ThumbnailUrl,
                    c.Level,
                    c.DiscountPercent
                }
            ).Skip(skip).Take(limit).ToListAsync();

            // Tái sử dụng danh sách CourseId của trang hiện tại để truy vấn gộp (Batch Aggregation)
            var courseIds = pagedCourses.Select(c => c.Id).ToList();

            var reviewStatsByCourse = courseIds.Count == 0
                ? new Dictionary<int, (double AvgRating, int Count)>()
                : (await Db.CourseReviews.AsNoTracking()
                    .Where(r => courseIds.Contains(r.CourseId))
                    .GroupBy(r => r.CourseId)
                    .Select(g => new
                    {
                        CourseId = g.Key,
                        AvgRating = g.Average(x => (double)x.Rating),
                        Count = g.Count()
                    })
                    .ToListAsync())
                    .ToDictionary(x => x.CourseId, x => (AvgRating: Math.Round(x.AvgRating, 1), Count: x.Count));

            var lessonCountByCourse = courseIds.Count == 0
                ? new Dictionary<int, int>()
                : (await Db.Lessons.AsNoTracking()
                    .Where(l => courseIds.Contains(l.CourseId))
                    .GroupBy(l => l.CourseId)
                    .Select(g => new { CourseId = g.Key, Count = g.Count() })
                    .ToListAsync())
                    .ToDictionary(x => x.CourseId, x => x.Count);

            // Tính toán số lớp mở và tổng giá các lớp thuộc từng khóa học (không lấy giá từ bảng courses)
            var classStatsByCourse = courseIds.Count == 0
                ? new Dictionary<int, (int OpenCount, int TotalCount, decimal TotalPrice)>()
                : (await Db.CourseClasses.AsNoTracking()
                    .Where(cc => courseIds.Contains(cc.CourseId))
                    .GroupBy(cc => cc.CourseId)
                    .Select(g => new
                    {
                        CourseId = g.Key,
                        OpenCount = g.Count(x => x.Status != "cancelled" && x.Status != "completed"),
                        TotalCount = g.Count(),
                        TotalPrice = g.Where(x => x.Status != "cancelled").Sum(x => x.Price)
                    })
                    .ToListAsync())
                    .ToDictionary(x => x.CourseId, x => (OpenCount: x.OpenCount, TotalCount: x.TotalCount, TotalPrice: x.TotalPrice));

            var resultList = pagedCourses.Select(c =>
            {
                var reviewStat = reviewStatsByCourse.GetValueOrDefault(c.Id, (AvgRating: 5.0, Count: 0));
                var classStat = classStatsByCourse.GetValueOrDefault(c.Id, (OpenCount: 0, TotalCount: 0, TotalPrice: 0m));
                // Nếu trong danh sách không có lớp nào (TotalCount == 0) thì không hiện tổng giá (Price = null)
                decimal? originalPrice = classStat.TotalCount > 0 ? classStat.TotalPrice : null;
                decimal? discountedPrice = originalPrice.HasValue
                    ? ComputeCourseDiscount(originalPrice.Value, c.DiscountPercent).AfterCourseAmount
                    : null;

                return new CourseListItemDto
                {
                    Id = c.Id,
                    SubjectId = c.SubjectId,
                    SubjectName = c.SubjectName,
                    Title = c.Title,
                    Description = c.Description,
                    ThumbnailUrl = c.ThumbnailUrl,
                    Level = c.Level,
                    Price = discountedPrice,
                    OriginalPrice = originalPrice,
                    DiscountPercent = (int)c.DiscountPercent,
                    DiscountedPrice = discountedPrice,
                    AverageRating = reviewStat.Count > 0 ? reviewStat.AvgRating : 5.0,
                    ReviewsCount = reviewStat.Count,
                    TotalLessons = lessonCountByCourse.GetValueOrDefault(c.Id, 0),
                    OpenClassesCount = classStat.OpenCount
                };
            }).ToList();

            var meta = new PaginationMeta(page, limit, totalCount);
            return ServiceResult<List<CourseListItemDto>>.Ok(resultList, "Lấy danh sách khóa học thành công.", meta);
        }

        /// <summary>
        /// 2.2. Xem chi tiết khóa học, đề cương (syllabus) & danh sách lớp đang mở đăng ký.
        /// </summary>
        public async Task<ServiceResult<CourseDetailDto>> GetCourseDetailAsync(int courseId, int? studentId)
        {
            var courseData = await (
                from c in Db.Courses.AsNoTracking()
                join s in Db.Subjects.AsNoTracking() on c.SubjectId equals s.Id into sGroup
                from s in sGroup.DefaultIfEmpty()
                where c.Id == courseId && c.IsPublished
                select new
                {
                    c.Id,
                    c.SubjectId,
                    SubjectName = s != null ? s.Name : "Tiếng Anh Tổng Quát",
                    c.Title,
                    c.Description,
                    c.ThumbnailUrl,
                    c.Level,
                    c.DiscountPercent
                }
            ).FirstOrDefaultAsync();

            if (courseData == null)
            {
                return ServiceResult<CourseDetailDto>.NotFound($"Không tìm thấy khóa học có ID = {courseId}.");
            }

            // 1. Thống kê đánh giá của khóa học
            var reviewSummary = await Db.CourseReviews.AsNoTracking()
                .Where(r => r.CourseId == courseId)
                .GroupBy(r => r.CourseId)
                .Select(g => new
                {
                    AvgRating = g.Average(x => (double)x.Rating),
                    Count = g.Count()
                })
                .FirstOrDefaultAsync();

            // 2. Lấy danh sách bài học (syllabus) kèm trạng thái hoàn thành của học sinh (nếu có)
            var lessons = await Db.Lessons.AsNoTracking()
                .Where(l => l.CourseId == courseId)
                .OrderBy(l => l.OrderIndex)
                .ThenBy(l => l.Id)
                .ToListAsync();

            var lessonIds = lessons.Select(l => l.Id).ToList();
            var progressByLessonId = (studentId.HasValue && lessonIds.Count > 0)
                ? (await Db.UserProgresses.AsNoTracking()
                    .Where(p => p.UserId == studentId.Value && lessonIds.Contains(p.LessonId))
                    .ToListAsync())
                    .GroupBy(p => p.LessonId)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CompletedAt).First())
                : new Dictionary<int, UserProgress>();

            var syllabusDtos = lessons.Select(l =>
            {
                progressByLessonId.TryGetValue(l.Id, out var prog);
                return new CourseSyllabusLessonItemDto
                {
                    LessonId = l.Id,
                    Title = l.Title,
                    OrderIndex = l.OrderIndex,
                    ContentType = l.ContentType ?? string.Empty,
                    IsCompleted = prog?.IsCompleted ?? false,
                    Score = prog?.Score,
                    CompletedAt = prog?.CompletedAt
                };
            }).ToList();

            // 3. Lấy danh sách lớp của khóa học (bao gồm đầy đủ tất cả các lớp thuộc khóa học trong cơ sở dữ liệu)
            var openClasses = await Db.CourseClasses.AsNoTracking()
                .Where(cc => cc.CourseId == courseId)
                .OrderBy(cc => cc.StartDate)
                .ToListAsync();

            var classIds = openClasses.Select(cc => cc.Id).ToList();

            // Truy vấn gộp số lượng học sinh đang active trong từng lớp
            var enrollmentCountsByClass = classIds.Count == 0
                ? new Dictionary<int, int>()
                : (await Db.Enrollments.AsNoTracking()
                    .Where(e => classIds.Contains(e.ClassId) && e.Status == EnrollmentActive)
                    .GroupBy(e => e.ClassId)
                    .Select(g => new { ClassId = g.Key, Count = g.Count() })
                    .ToListAsync())
                    .ToDictionary(x => x.ClassId, x => x.Count);

            // Kiểm tra các lớp học sinh hiện tại đã đăng ký
            var studentEnrolledClassIds = (studentId.HasValue && classIds.Count > 0)
                ? (await Db.Enrollments.AsNoTracking()
                    .Where(e => e.UserId == studentId.Value && classIds.Contains(e.ClassId) && e.Status == EnrollmentActive)
                    .Select(e => e.ClassId)
                    .ToListAsync())
                    .ToHashSet()
                : new HashSet<int>();

            // Tái sử dụng phương thức lấy lịch học theo danh sách ClassId từ BaseStudentService
            var schedulesByClass = await GetSchedulesByClassIdsAsync(classIds);
            var teachersByClass = await GetTeachersByClassIdsAsync(classIds);

            var availableClassesDto = openClasses.Select(cc =>
            {
                var enrolledCount = enrollmentCountsByClass.GetValueOrDefault(cc.Id, 0);
                var availableSlots = Math.Max(0, cc.MaxStudents - enrolledCount);
                var teachers = teachersByClass.GetValueOrDefault(cc.Id, new List<ClassTeacherInfoDto>());
                var mainTeacher = teachers.FirstOrDefault(t => t.Role == "main") ?? teachers.FirstOrDefault();
                var (_, classDiscountedPrice) = ComputeCourseDiscount(cc.Price, courseData.DiscountPercent);

                return new CourseOpenClassDto
                {
                    ClassId = cc.Id,
                    ClassCode = cc.ClassCode,
                    ClassName = cc.ClassName,
                    StartDate = cc.StartDate,
                    EndDate = cc.EndDate,
                    Price = classDiscountedPrice,
                    OriginalPrice = cc.Price,
                    DiscountPercent = (int)courseData.DiscountPercent,
                    DiscountedPrice = classDiscountedPrice,
                    Status = cc.Status,
                    MaxStudents = cc.MaxStudents,
                    EnrolledStudents = enrolledCount,
                    AvailableSlots = availableSlots,
                    IsEnrolled = studentEnrolledClassIds.Contains(cc.Id),
                    Schedules = schedulesByClass.GetValueOrDefault(cc.Id, new List<ClassScheduleItemDto>()),
                    TeacherName = mainTeacher?.FullName,
                    Teachers = teachers
                };
            }).ToList();

            // Tính tổng giá từ các lớp thuộc khóa học, nếu không có lớp nào thì Price = null
            var activeClasses = openClasses.Where(cc => cc.Status != "cancelled").ToList();
            decimal? detailOriginalPrice = openClasses.Count > 0 ? activeClasses.Sum(cc => cc.Price) : null;
            decimal? detailDiscountedPrice = detailOriginalPrice.HasValue
                ? ComputeCourseDiscount(detailOriginalPrice.Value, courseData.DiscountPercent).AfterCourseAmount
                : null;

            var detailDto = new CourseDetailDto
            {
                Id = courseData.Id,
                SubjectId = courseData.SubjectId,
                SubjectName = courseData.SubjectName,
                Title = courseData.Title,
                Description = courseData.Description,
                ThumbnailUrl = courseData.ThumbnailUrl,
                Level = courseData.Level,
                Price = detailDiscountedPrice,
                OriginalPrice = detailOriginalPrice,
                DiscountPercent = (int)courseData.DiscountPercent,
                DiscountedPrice = detailDiscountedPrice,
                AverageRating = reviewSummary != null ? Math.Round(reviewSummary.AvgRating, 1) : 5.0,
                ReviewsCount = reviewSummary?.Count ?? 0,
                Syllabus = syllabusDtos,
                AvailableClasses = availableClassesDto
            };

            return ServiceResult<CourseDetailDto>.Ok(detailDto, "Lấy chi tiết khóa học thành công.");
        }

        /// <summary>
        /// 2.4. Đăng ký tham gia lớp học (Kiểm tra sĩ số tối đa & kiểm tra trùng lịch học cá nhân).
        /// </summary>
        public async Task<ServiceResult<EnrollmentResultDto>> EnrollClassAsync(int studentId, CreateEnrollmentRequestDto request)
        {
            // 1. Lấy thông tin lớp cần đăng ký kèm khóa học
            var targetClassInfo = await (
                from cc in Db.CourseClasses.AsNoTracking()
                join c in Db.Courses.AsNoTracking() on cc.CourseId equals c.Id
                where cc.Id == request.ClassId
                select new
                {
                    Class = cc,
                    CourseTitle = c.Title,
                    CourseDiscountPercent = c.DiscountPercent
                }
            ).FirstOrDefaultAsync();

            if (targetClassInfo == null)
            {
                return ServiceResult<EnrollmentResultDto>.NotFound($"Không tìm thấy lớp học có ID = {request.ClassId}.");
            }

            var targetClass = targetClassInfo.Class;
            // Ràng buộc 1: Trạng thái lớp không được là cancelled hoặc completed
            if (string.Equals(targetClass.Status, "cancelled", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(targetClass.Status, "completed", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<EnrollmentResultDto>.BadRequest(
                    $"Lớp học '{targetClass.ClassName}' hiện không mở đăng ký (trạng thái: {targetClass.Status}).");
            }

            // Ràng buộc 2: Kiểm tra học sinh đã đăng ký lớp này chưa
            var existingEnrollment = await Db.Enrollments
                .FirstOrDefaultAsync(e => e.UserId == studentId && e.ClassId == request.ClassId);

            if (existingEnrollment != null && (existingEnrollment.Status == EnrollmentActive || existingEnrollment.Status == "active"))
            {
                return ServiceResult<EnrollmentResultDto>.Conflict($"Bạn đã đăng ký tham gia lớp '{targetClass.ClassName}' rồi.");
            }

            // Ràng buộc 2b: Nếu học sinh đã đăng ký một lớp và đang theo học khóa học này thì không được đăng ký tiếp khóa học này nữa
            var alreadyStudyingCourseClass = await (
                from e in Db.Enrollments.AsNoTracking()
                join cc in Db.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                where e.UserId == studentId
                      && cc.CourseId == targetClass.CourseId
                      && (e.Status == EnrollmentActive || e.Status == "active")
                      && cc.Status != "cancelled"
                      && cc.Status != "completed"
                select cc.ClassName
            ).FirstOrDefaultAsync();

            if (alreadyStudyingCourseClass != null)
            {
                return ServiceResult<EnrollmentResultDto>.Conflict(
                    $"Bạn đã đăng ký lớp '{alreadyStudyingCourseClass}' và đang theo học khóa học này.");
            }

            // Ràng buộc 3: Kiểm tra sĩ số tối đa (dựa trên số lượng enrollment active hiện tại)
            var currentActiveCount = await Db.Enrollments.AsNoTracking()
                .CountAsync(e => e.ClassId == request.ClassId && (e.Status == EnrollmentActive || e.Status == "active"));

            if (currentActiveCount >= targetClass.MaxStudents)
            {
                return ServiceResult<EnrollmentResultDto>.BadRequest(
                    $"Lớp '{targetClass.ClassName}' đã đủ sĩ số tối đa ({currentActiveCount}/{targetClass.MaxStudents} học viên).");
            }

            // 4. Kiểm tra trùng lịch học (Schedule Conflict Check) với các lớp đang active của học sinh
            var targetSchedules = await (
                from cs in Db.ClassSchedules.AsNoTracking()
                join ts in Db.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                where cs.ClassId == request.ClassId
                select new
                {
                    cs.DayOfWeek,
                    cs.TimeSlotId,
                    ts.Name,
                    ts.StartTime,
                    ts.EndTime
                }
            ).ToListAsync();

            if (targetSchedules.Count > 0)
            {
                var existingSchedules = await (
                    from e in Db.Enrollments.AsNoTracking()
                    join cc in Db.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                    join cs in Db.ClassSchedules.AsNoTracking() on cc.Id equals cs.ClassId
                    join ts in Db.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                    where e.UserId == studentId
                          && e.Status == EnrollmentActive
                          && cc.Id != request.ClassId
                          && (cc.Status == ClassUpcoming || cc.Status == ClassOngoing)
                          && cc.StartDate <= targetClass.EndDate
                          && cc.EndDate >= targetClass.StartDate
                    select new
                    {
                        cc.ClassName,
                        cs.DayOfWeek,
                        cs.TimeSlotId,
                        ts.StartTime,
                        ts.EndTime
                    }
                ).ToListAsync();

                foreach (var targetSlot in targetSchedules)
                {
                    var conflict = existingSchedules.FirstOrDefault(ex =>
                        ex.DayOfWeek == targetSlot.DayOfWeek &&
                        (ex.TimeSlotId == targetSlot.TimeSlotId ||
                         (ex.StartTime < targetSlot.EndTime && targetSlot.StartTime < ex.EndTime)));

                    if (conflict != null)
                    {
                        var dayName = GetDayOfWeekName(IsoToScheduleDayOfWeek(targetSlot.DayOfWeek));
                        var timeRange = FormatTimeRange(targetSlot.StartTime, targetSlot.EndTime);
                        return ServiceResult<EnrollmentResultDto>.Conflict(
                            $"Trùng lịch học vào {dayName} ({timeRange}) với lớp '{conflict.ClassName}' mà bạn đang theo học.");
                    }
                }
            }

            // 5. Thực hiện lưu Enrollment và Payment trong Transaction đảm bảo toàn vẹn dữ liệu
            using var transaction = await Db.Database.BeginTransactionAsync();
            try
            {
                var (courseDiscountAmount, afterCourseAmount) = ComputeCourseDiscount(
                    targetClass.Price,
                    targetClassInfo.CourseDiscountPercent);

                var voucherCheck = await ResolveAndConsumeVoucherForCheckoutAsync(
                    studentId,
                    afterCourseAmount,
                    request.UserVoucherId,
                    request.VoucherId,
                    request.VoucherCode);

                if (!voucherCheck.IsSuccess)
                {
                    await transaction.RollbackAsync();
                    return PropagateVoucherError<EnrollmentResultDto>(voucherCheck);
                }

                var appliedVoucher = voucherCheck.Data;
                var voucherDiscountAmount = appliedVoucher?.DiscountAmount ?? 0m;
                var finalAmount = Math.Max(0m, afterCourseAmount - voucherDiscountAmount);

                Enrollment enrollmentEntity;
                if (existingEnrollment != null)
                {
                    existingEnrollment.Status = EnrollmentActive;
                    existingEnrollment.EnrolledAt = DateTime.UtcNow;
                    enrollmentEntity = existingEnrollment;
                }
                else
                {
                    var nextEnrollmentId = await GetNextIdAsync(Db.Enrollments, e => e.Id);
                    enrollmentEntity = new Enrollment
                    {
                        Id = nextEnrollmentId,
                        UserId = studentId,
                        ClassId = request.ClassId,
                        EnrolledAt = DateTime.UtcNow,
                        Status = EnrollmentActive
                    };
                    Db.Enrollments.Add(enrollmentEntity);
                }

                // Tự động chuyển lớp từ "upcoming" sang "ongoing" khi có học viên đăng ký active
                var trackedClass = await Db.CourseClasses.FirstOrDefaultAsync(cc => cc.Id == targetClass.Id);
                if (trackedClass != null && string.Equals(trackedClass.Status, ClassUpcoming, StringComparison.OrdinalIgnoreCase))
                {
                    trackedClass.Status = ClassOngoing;
                }

                await Db.SaveChangesAsync();

                // RÀNG BUỘC TOÀN VẸN: Kiểm tra bản ghi ghi danh (Enrollment) phải được lưu thành công trước khi ghi nhận Payment
                if (enrollmentEntity.Id <= 0)
                {
                    throw new InvalidOperationException("Không thể tạo hoặc cập nhật bản ghi đăng ký lớp học.");
                }

                // 6. Lưu thông tin giao dịch thanh toán vào bảng payments (PostgreSQL)
                var transactionCode = $"PAY-{DateTime.UtcNow:yyyyMMddHHmmss}-{studentId:D4}-{targetClass.Id:D4}";
                var normalizedMethod = "bank_transfer";
                if (!string.IsNullOrWhiteSpace(request.PaymentMethod))
                {
                    var lower = request.PaymentMethod.Trim().ToLowerInvariant();
                    if (lower.Contains("cash") || lower.Contains("tien_mat") || lower.Contains("tiền mặt"))
                    {
                        normalizedMethod = "cash";
                    }
                }

                var paymentEntity = new Payment
                {
                    UserId = studentId,
                    ClassId = targetClass.Id,
                    EnrollmentId = enrollmentEntity.Id,
                    TransactionCode = transactionCode,
                    OriginalAmount = targetClass.Price,
                    CourseDiscountAmount = courseDiscountAmount,
                    VoucherDiscountAmount = voucherDiscountAmount,
                    UserVoucherId = appliedVoucher?.UserVoucherId,
                    Amount = finalAmount,
                    PaymentMethod = normalizedMethod,
                    Status = "completed",
                    PaidAt = DateTime.UtcNow,
                    Note = request.Note ?? $"Thanh toán học phí lớp {targetClass.ClassName} ({targetClass.ClassCode})",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };

                Db.Payments.Add(paymentEntity);
                await Db.SaveChangesAsync();

                // RÀNG BUỘC TOÀN VẸN: Kiểm tra bản ghi ghi danh (Enrollment) phải được lưu thành công trước khi ghi nhận Payment
                if (enrollmentEntity.Id <= 0)
                {
                    throw new InvalidOperationException("Không thể tạo hoặc cập nhật bản ghi đăng ký lớp học.");
                }

                await transaction.CommitAsync();

                var paymentDto = new PaymentDto
                {
                    Id = paymentEntity.Id,
                    UserId = studentId,
                    ClassId = targetClass.Id,
                    ClassCode = targetClass.ClassCode,
                    ClassName = targetClass.ClassName,
                    CourseId = targetClass.CourseId,
                    CourseTitle = targetClassInfo.CourseTitle,
                    EnrollmentId = enrollmentEntity.Id,
                    TransactionCode = paymentEntity.TransactionCode,
                    Amount = paymentEntity.Amount,
                    OriginalAmount = paymentEntity.OriginalAmount,
                    CourseDiscountAmount = paymentEntity.CourseDiscountAmount,
                    VoucherDiscountAmount = paymentEntity.VoucherDiscountAmount,
                    UserVoucherId = paymentEntity.UserVoucherId,
                    VoucherCode = appliedVoucher?.VoucherCode,
                    PaymentMethod = paymentEntity.PaymentMethod,
                    Status = paymentEntity.Status,
                    PaidAt = paymentEntity.PaidAt,
                    Note = paymentEntity.Note,
                    CreatedAt = paymentEntity.CreatedAt
                };

                var resultDto = new EnrollmentResultDto
                {
                    EnrollmentId = enrollmentEntity.Id,
                    UserId = studentId,
                    ClassId = targetClass.Id,
                    ClassCode = targetClass.ClassCode,
                    ClassName = targetClass.ClassName,
                    CourseTitle = targetClassInfo.CourseTitle,
                    Status = enrollmentEntity.Status,
                    EnrolledAt = enrollmentEntity.EnrolledAt,
                    Payment = paymentDto
                };

                return ServiceResult<EnrollmentResultDto>.Created(resultDto, "Đăng ký tham gia lớp học thành công.");
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// 2.5. Đăng ký các lớp học của khóa học (Hỗ trợ chọn 1 hoặc nhiều lớp cùng lúc, kiểm tra không trùng lịch).
        /// </summary>
        public async Task<ServiceResult<BatchEnrollmentResultDto>> EnrollCourseAsync(
            int studentId,
            int courseId,
            CreateCourseEnrollmentRequestDto request)
        {
            var courseExists = await Db.Courses.AsNoTracking().AnyAsync(c => c.Id == courseId);
            if (!courseExists)
            {
                return ServiceResult<BatchEnrollmentResultDto>.NotFound($"Không tìm thấy khóa học có ID = {courseId}.");
            }

            var targetClassIds = new List<int>();
            if (request.ClassIds != null && request.ClassIds.Count > 0)
            {
                targetClassIds = request.ClassIds.Distinct().ToList();
            }
            else if (request.ClassId.HasValue && request.ClassId.Value > 0)
            {
                targetClassIds.Add(request.ClassId.Value);
            }

            // RÀNG BUỘC BẮT BUỘC: Học sinh phải chọn ít nhất một lớp học cụ thể trước khi thực hiện thanh toán
            if (targetClassIds.Count == 0)
            {
                return ServiceResult<BatchEnrollmentResultDto>.BadRequest(
                    "Vui lòng chọn ít nhất một lớp học của khóa học này trước khi thực hiện thanh toán.");
            }

            // Kiểm tra tất cả các lớp phải thuộc khóa học courseId
            var invalidClasses = await Db.CourseClasses.AsNoTracking()
                .Where(cc => targetClassIds.Contains(cc.Id) && cc.CourseId != courseId)
                .Select(cc => cc.Id)
                .ToListAsync();

            if (invalidClasses.Count > 0)
            {
                return ServiceResult<BatchEnrollmentResultDto>.BadRequest(
                    $"Các lớp học ID [{string.Join(", ", invalidClasses)}] không thuộc khóa học này.");
            }

            return await EnrollBatchClassesAsync(studentId, new BatchEnrollmentRequestDto
            {
                ClassIds = targetClassIds,
                PaymentMethod = request.PaymentMethod,
                UserVoucherId = request.UserVoucherId,
                VoucherId = request.VoucherId,
                VoucherCode = request.VoucherCode,
                Note = request.Note
            });
        }

        /// <summary>
        /// 2.5b. Đăng ký nhiều khóa học / lớp học cùng lúc (Kiểm tra sĩ số, không trùng lịch & thanh toán).
        /// </summary>
        public async Task<ServiceResult<BatchEnrollmentResultDto>> EnrollBatchClassesAsync(
            int studentId,
            BatchEnrollmentRequestDto request)
        {
            if (request == null || request.ClassIds == null || request.ClassIds.Count == 0)
            {
                return ServiceResult<BatchEnrollmentResultDto>.BadRequest("Vui lòng chọn ít nhất một lớp học để đăng ký.");
            }

            var distinctClassIds = request.ClassIds.Where(id => id > 0).Distinct().ToList();
            if (distinctClassIds.Count == 0)
            {
                return ServiceResult<BatchEnrollmentResultDto>.BadRequest("Danh sách lớp học không hợp lệ.");
            }

            // 1. Kiểm tra sự tồn tại của các lớp học
            var targetClassesInfo = await (
                from cc in Db.CourseClasses.AsNoTracking()
                join c in Db.Courses.AsNoTracking() on cc.CourseId equals c.Id
                where distinctClassIds.Contains(cc.Id)
                select new
                {
                    Class = cc,
                    CourseTitle = c.Title,
                    CourseDiscountPercent = c.DiscountPercent
                }
            ).ToListAsync();

            if (targetClassesInfo.Count < distinctClassIds.Count)
            {
                var foundIds = targetClassesInfo.Select(x => x.Class.Id).ToHashSet();
                var missing = distinctClassIds.First(id => !foundIds.Contains(id));
                return ServiceResult<BatchEnrollmentResultDto>.NotFound($"Không tìm thấy lớp học có ID = {missing}.");
            }

            // 2. Ràng buộc: Trạng thái không được là cancelled hoặc completed
            foreach (var info in targetClassesInfo)
            {
                var st = info.Class.Status;
                if (string.Equals(st, "cancelled", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "completed", StringComparison.OrdinalIgnoreCase))
                {
                    return ServiceResult<BatchEnrollmentResultDto>.BadRequest(
                        $"Lớp '{info.Class.ClassName}' hiện không mở đăng ký (trạng thái: {st}).");
                }
            }

            // 3. Ràng buộc: Kiểm tra học sinh đã đăng ký lớp nào trong danh sách chưa
            var existingActiveEnrollments = await Db.Enrollments.AsNoTracking()
                .Where(e => e.UserId == studentId && distinctClassIds.Contains(e.ClassId) && (e.Status == EnrollmentActive || e.Status == "active"))
                .Select(e => e.ClassId)
                .ToListAsync();

            if (existingActiveEnrollments.Count > 0)
            {
                var firstCls = targetClassesInfo.First(x => x.Class.Id == existingActiveEnrollments[0]).Class;
                return ServiceResult<BatchEnrollmentResultDto>.Conflict($"Bạn đã đăng ký tham gia lớp '{firstCls.ClassName}' rồi.");
            }

            // 3b. Ràng buộc: Học sinh đã đăng ký và đang học khóa học này thì không được đăng ký tiếp lớp khác của khóa học đó
            var targetCourseIds = targetClassesInfo.Select(x => x.Class.CourseId).Distinct().ToList();
            if (targetClassesInfo.GroupBy(x => x.Class.CourseId).Any(g => g.Count() > 1))
            {
                return ServiceResult<BatchEnrollmentResultDto>.BadRequest("Mỗi khóa học chỉ được đăng ký tối đa một lớp đang mở.");
            }

            var existingCourseEnrollment = await (
                from e in Db.Enrollments.AsNoTracking()
                join cc in Db.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                where e.UserId == studentId
                      && targetCourseIds.Contains(cc.CourseId)
                      && (e.Status == EnrollmentActive || e.Status == "active")
                      && cc.Status != "cancelled"
                      && cc.Status != "completed"
                select new { cc.ClassName, cc.CourseId }
            ).FirstOrDefaultAsync();

            if (existingCourseEnrollment != null)
            {
                var courseTitle = targetClassesInfo.First(x => x.Class.CourseId == existingCourseEnrollment.CourseId).CourseTitle;
                return ServiceResult<BatchEnrollmentResultDto>.Conflict(
                    $"Bạn đã đăng ký lớp '{existingCourseEnrollment.ClassName}' và đang theo học khóa học '{courseTitle}'.");
            }

            // 4. Ràng buộc: Kiểm tra sĩ số tối đa cho từng lớp
            var currentActiveCounts = await Db.Enrollments.AsNoTracking()
                .Where(e => distinctClassIds.Contains(e.ClassId) && (e.Status == EnrollmentActive || e.Status == "active"))
                .GroupBy(e => e.ClassId)
                .Select(g => new { ClassId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ClassId, x => x.Count);

            foreach (var info in targetClassesInfo)
            {
                var current = currentActiveCounts.GetValueOrDefault(info.Class.Id, 0);
                if (current >= info.Class.MaxStudents)
                {
                    return ServiceResult<BatchEnrollmentResultDto>.BadRequest(
                        $"Lớp '{info.Class.ClassName}' đã đủ sĩ số tối đa ({current}/{info.Class.MaxStudents} học viên).");
                }
            }

            // 5. Kiểm tra trùng lịch học:
            // Lấy thời khóa biểu của tất cả các lớp đang đăng ký
            var targetClassSchedules = await (
                from cs in Db.ClassSchedules.AsNoTracking()
                join ts in Db.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                where distinctClassIds.Contains(cs.ClassId)
                select new
                {
                    cs.ClassId,
                    cs.DayOfWeek,
                    cs.TimeSlotId,
                    ts.Name,
                    ts.StartTime,
                    ts.EndTime
                }
            ).ToListAsync();

            // 5a. Kiểm tra trùng lịch nội bộ GIỮA CÁC LỚP ĐƯỢC CHỌN VỚI NHAU
            for (int i = 0; i < targetClassesInfo.Count; i++)
            {
                var c1 = targetClassesInfo[i].Class;
                var sched1 = targetClassSchedules.Where(s => s.ClassId == c1.Id).ToList();

                for (int j = i + 1; j < targetClassesInfo.Count; j++)
                {
                    var c2 = targetClassesInfo[j].Class;
                    // Nếu thời gian mở lớp trùng nhau
                    if (c1.StartDate <= c2.EndDate && c2.StartDate <= c1.EndDate)
                    {
                        var sched2 = targetClassSchedules.Where(s => s.ClassId == c2.Id).ToList();
                        foreach (var s1 in sched1)
                        {
                            var conflict = sched2.FirstOrDefault(s2 =>
                                s2.DayOfWeek == s1.DayOfWeek &&
                                (s2.TimeSlotId == s1.TimeSlotId ||
                                 (s2.StartTime < s1.EndTime && s1.StartTime < s2.EndTime)));

                            if (conflict != null)
                            {
                                var dayName = GetDayOfWeekName(IsoToScheduleDayOfWeek(s1.DayOfWeek));
                                var timeRange = FormatTimeRange(s1.StartTime, s1.EndTime);
                                return ServiceResult<BatchEnrollmentResultDto>.Conflict(
                                    $"Trùng lịch học giữa các lớp được chọn: Lớp '{c1.ClassName}' và lớp '{c2.ClassName}' đều có lịch học vào {dayName} ({timeRange}). Vui lòng chọn lớp khác.");
                            }
                        }
                    }
                }
            }

            // 5b. Kiểm tra trùng lịch VỚI CÁC LỚP HỌC SINH ĐÃ ĐANG THEO HỌC (Existing Enrollments)
            var existingSchedules = await (
                from e in Db.Enrollments.AsNoTracking()
                join cc in Db.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                join cs in Db.ClassSchedules.AsNoTracking() on cc.Id equals cs.ClassId
                join ts in Db.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                where e.UserId == studentId
                      && e.Status == EnrollmentActive
                      && !distinctClassIds.Contains(cc.Id)
                      && (cc.Status == ClassUpcoming || cc.Status == ClassOngoing)
                select new
                {
                    cc.Id,
                    cc.ClassName,
                    cc.StartDate,
                    cc.EndDate,
                    cs.DayOfWeek,
                    cs.TimeSlotId,
                    ts.StartTime,
                    ts.EndTime
                }
            ).ToListAsync();

            foreach (var info in targetClassesInfo)
            {
                var c = info.Class;
                var cSched = targetClassSchedules.Where(s => s.ClassId == c.Id).ToList();
                foreach (var slot in cSched)
                {
                    var conflict = existingSchedules.FirstOrDefault(ex =>
                        c.StartDate <= ex.EndDate && c.EndDate >= ex.StartDate &&
                        ex.DayOfWeek == slot.DayOfWeek &&
                        (ex.TimeSlotId == slot.TimeSlotId ||
                         (ex.StartTime < slot.EndTime && slot.StartTime < ex.EndTime)));

                    if (conflict != null)
                    {
                        var dayName = GetDayOfWeekName(IsoToScheduleDayOfWeek(slot.DayOfWeek));
                        var timeRange = FormatTimeRange(slot.StartTime, slot.EndTime);
                        return ServiceResult<BatchEnrollmentResultDto>.Conflict(
                            $"Trùng lịch học vào {dayName} ({timeRange}) giữa lớp '{c.ClassName}' và lớp '{conflict.ClassName}' mà bạn đang theo học.");
                    }
                }
            }

            // 6. Ghi danh & Thanh toán trong Database Transaction
            using var transaction = await Db.Database.BeginTransactionAsync();
            try
            {
                var itemBreakdowns = targetClassesInfo.Select(info =>
                {
                    var original = info.Class.Price;
                    var (courseDisc, afterCourse) = ComputeCourseDiscount(original, info.CourseDiscountPercent);
                    return (Info: info, Original: original, CourseDiscount: courseDisc, AfterCourse: afterCourse);
                }).ToList();

                var totalOriginalAmount = itemBreakdowns.Sum(x => x.Original);
                var totalCourseDiscountAmount = itemBreakdowns.Sum(x => x.CourseDiscount);
                var totalAfterCourseAmount = itemBreakdowns.Sum(x => x.AfterCourse);

                var voucherCheck = await ResolveAndConsumeVoucherForCheckoutAsync(
                    studentId,
                    totalAfterCourseAmount,
                    request.UserVoucherId,
                    request.VoucherId,
                    request.VoucherCode);

                if (!voucherCheck.IsSuccess)
                {
                    await transaction.RollbackAsync();
                    return PropagateVoucherError<BatchEnrollmentResultDto>(voucherCheck);
                }

                var appliedVoucher = voucherCheck.Data;
                var totalVoucherDiscountAmount = appliedVoucher?.DiscountAmount ?? 0m;

                // Phân bổ mức giảm voucher theo tỷ lệ trên từng lớp có học phí > 0 để tổng khớp chính xác
                var voucherAllocations = new decimal[itemBreakdowns.Count];
                if (totalVoucherDiscountAmount > 0 && totalAfterCourseAmount > 0)
                {
                    var positiveIndices = Enumerable.Range(0, itemBreakdowns.Count)
                        .Where(i => itemBreakdowns[i].AfterCourse > 0)
                        .ToList();
                    var remainingVoucherDisc = totalVoucherDiscountAmount;
                    for (int idx = 0; idx < positiveIndices.Count; idx++)
                    {
                        var itemIdx = positiveIndices[idx];
                        if (idx == positiveIndices.Count - 1)
                        {
                            voucherAllocations[itemIdx] = Math.Clamp(remainingVoucherDisc, 0m, itemBreakdowns[itemIdx].AfterCourse);
                        }
                        else
                        {
                            var share = Math.Round(
                                totalVoucherDiscountAmount * (itemBreakdowns[itemIdx].AfterCourse / totalAfterCourseAmount),
                                0,
                                MidpointRounding.AwayFromZero);
                            share = Math.Clamp(share, 0m, Math.Min(remainingVoucherDisc, itemBreakdowns[itemIdx].AfterCourse));
                            voucherAllocations[itemIdx] = share;
                            remainingVoucherDisc -= share;
                        }
                    }
                }

                var normalizedMethod = "bank_transfer";
                if (!string.IsNullOrWhiteSpace(request.PaymentMethod))
                {
                    var lower = request.PaymentMethod.Trim().ToLowerInvariant();
                    if (lower.Contains("cash") || lower.Contains("tien_mat") || lower.Contains("tiền mặt"))
                    {
                        normalizedMethod = "cash";
                    }
                }

                var results = new List<EnrollmentResultDto>();
                decimal totalAmount = 0m;

                var existingRecords = await Db.Enrollments
                    .Where(e => e.UserId == studentId && distinctClassIds.Contains(e.ClassId))
                    .ToListAsync();
                var existingMap = existingRecords.ToDictionary(e => e.ClassId, e => e);

                var trackedClassesMap = await Db.CourseClasses
                    .Where(cc => distinctClassIds.Contains(cc.Id))
                    .ToDictionaryAsync(cc => cc.Id, cc => cc);

                for (int idx = 0; idx < itemBreakdowns.Count; idx++)
                {
                    var item = itemBreakdowns[idx];
                    var info = item.Info;
                    var c = info.Class;
                    var itemVoucherDiscount = voucherAllocations[idx];
                    var itemFinalAmount = Math.Max(0m, item.AfterCourse - itemVoucherDiscount);
                    totalAmount += itemFinalAmount;

                    Enrollment enrollmentEntity;
                    if (existingMap.TryGetValue(c.Id, out var existing))
                    {
                        existing.Status = EnrollmentActive;
                        existing.EnrolledAt = DateTime.UtcNow;
                        enrollmentEntity = existing;
                    }
                    else
                    {
                        var nextEnrollmentId = await GetNextIdAsync(Db.Enrollments, e => e.Id);
                        enrollmentEntity = new Enrollment
                        {
                            Id = nextEnrollmentId,
                            UserId = studentId,
                            ClassId = c.Id,
                            EnrolledAt = DateTime.UtcNow,
                            Status = EnrollmentActive
                        };
                        Db.Enrollments.Add(enrollmentEntity);
                    }

                    // Tự động chuyển lớp từ "upcoming" sang "ongoing" khi có học viên đăng ký active
                    if (trackedClassesMap.TryGetValue(c.Id, out var trackedClass) &&
                        string.Equals(trackedClass.Status, ClassUpcoming, StringComparison.OrdinalIgnoreCase))
                    {
                        trackedClass.Status = ClassOngoing;
                    }

                    await Db.SaveChangesAsync();

                    var transactionCode = $"PAY-{DateTime.UtcNow:yyyyMMddHHmmss}-{studentId:D4}-{c.Id:D4}";
                    var paymentEntity = new Payment
                    {
                        UserId = studentId,
                        ClassId = c.Id,
                        EnrollmentId = enrollmentEntity.Id,
                        TransactionCode = transactionCode,
                        OriginalAmount = item.Original,
                        CourseDiscountAmount = item.CourseDiscount,
                        VoucherDiscountAmount = itemVoucherDiscount,
                        UserVoucherId = appliedVoucher?.UserVoucherId,
                        Amount = itemFinalAmount,
                        PaymentMethod = normalizedMethod,
                        Status = "completed",
                        PaidAt = DateTime.UtcNow,
                        Note = request.Note ?? $"Thanh toán học phí lớp {c.ClassName} ({c.ClassCode})",
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    Db.Payments.Add(paymentEntity);
                    await Db.SaveChangesAsync();

                    var paymentDto = new PaymentDto
                    {
                        Id = paymentEntity.Id,
                        UserId = studentId,
                        ClassId = c.Id,
                        ClassCode = c.ClassCode,
                        ClassName = c.ClassName,
                        CourseId = c.CourseId,
                        CourseTitle = info.CourseTitle,
                        EnrollmentId = enrollmentEntity.Id,
                        TransactionCode = paymentEntity.TransactionCode,
                        Amount = paymentEntity.Amount,
                        OriginalAmount = paymentEntity.OriginalAmount,
                        CourseDiscountAmount = paymentEntity.CourseDiscountAmount,
                        VoucherDiscountAmount = paymentEntity.VoucherDiscountAmount,
                        UserVoucherId = paymentEntity.UserVoucherId,
                        VoucherCode = appliedVoucher?.VoucherCode,
                        PaymentMethod = paymentEntity.PaymentMethod,
                        Status = paymentEntity.Status,
                        PaidAt = paymentEntity.PaidAt,
                        Note = paymentEntity.Note,
                        CreatedAt = paymentEntity.CreatedAt
                    };

                    results.Add(new EnrollmentResultDto
                    {
                        EnrollmentId = enrollmentEntity.Id,
                        UserId = studentId,
                        ClassId = c.Id,
                        ClassCode = c.ClassCode,
                        ClassName = c.ClassName,
                        CourseTitle = info.CourseTitle,
                        Status = enrollmentEntity.Status,
                        EnrolledAt = enrollmentEntity.EnrolledAt,
                        Payment = paymentDto
                    });
                }

                await transaction.CommitAsync();

                var batchResult = new BatchEnrollmentResultDto
                {
                    TotalEnrolled = results.Count,
                    TotalOriginalAmount = totalOriginalAmount,
                    TotalCourseDiscountAmount = totalCourseDiscountAmount,
                    TotalVoucherDiscountAmount = totalVoucherDiscountAmount,
                    TotalAmount = totalAmount,
                    AppliedVoucherCode = appliedVoucher?.VoucherCode,
                    AppliedVoucherTitle = appliedVoucher?.VoucherTitle,
                    Results = results
                };

                return ServiceResult<BatchEnrollmentResultDto>.Created(
                    batchResult,
                    $"Đăng ký thành công {results.Count} khóa/lớp học. Tổng học phí: {totalAmount:N0} ₫.");
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// 2.6. Lấy lịch sử giao dịch thanh toán của học sinh.
        /// </summary>
        public async Task<ServiceResult<List<PaymentDto>>> GetStudentPaymentsAsync(
            int studentId,
            int page,
            int limit,
            string? status)
        {
            var (safePage, safeLimit, skip) = NormalizePagination(page, limit);

            var query = Db.Payments.AsNoTracking()
                .Where(p => p.UserId == studentId);

            if (!string.IsNullOrWhiteSpace(status))
            {
                var normalizedStatus = status.Trim().ToLowerInvariant();
                query = query.Where(p => p.Status.ToLower() == normalizedStatus);
            }

            var payments = await (
                from p in query
                join cc in Db.CourseClasses.AsNoTracking() on p.ClassId equals cc.Id into ccGroup
                from cc in ccGroup.DefaultIfEmpty()
                join c in Db.Courses.AsNoTracking() on cc.CourseId equals c.Id into cGroup
                from c in cGroup.DefaultIfEmpty()
                join uv in Db.UserVouchers.AsNoTracking() on p.UserVoucherId equals uv.Id into uvGroup
                from uv in uvGroup.DefaultIfEmpty()
                join v in Db.Vouchers.AsNoTracking() on uv.VoucherId equals v.Id into vGroup
                from v in vGroup.DefaultIfEmpty()
                orderby p.CreatedAt descending, p.Id descending
                select new PaymentDto
                {
                    Id = p.Id,
                    UserId = p.UserId,
                    ClassId = p.ClassId,
                    ClassCode = cc != null ? cc.ClassCode : null,
                    ClassName = cc != null ? cc.ClassName : null,
                    CourseId = c != null ? c.Id : null,
                    CourseTitle = c != null ? c.Title : null,
                    EnrollmentId = p.EnrollmentId,
                    TransactionCode = p.TransactionCode,
                    Amount = p.Amount,
                    OriginalAmount = p.OriginalAmount > 0 ? p.OriginalAmount : p.Amount,
                    CourseDiscountAmount = p.CourseDiscountAmount,
                    VoucherDiscountAmount = p.VoucherDiscountAmount,
                    UserVoucherId = p.UserVoucherId,
                    VoucherCode = v != null ? v.Code : null,
                    PaymentMethod = p.PaymentMethod,
                    Status = p.Status,
                    PaidAt = p.PaidAt,
                    Note = p.Note,
                    CreatedAt = p.CreatedAt
                }
            )
            .Skip(skip)
            .Take(safeLimit)
            .ToListAsync();

            return ServiceResult<List<PaymentDto>>.Ok(payments, "Lấy lịch sử thanh toán thành công.");
        }

        /// <summary>
        /// 2.7. Lấy chi tiết một giao dịch thanh toán.
        /// </summary>
        public async Task<ServiceResult<PaymentDto>> GetPaymentDetailAsync(int studentId, int paymentId)
        {
            var payment = await (
                from p in Db.Payments.AsNoTracking()
                where p.UserId == studentId && p.Id == paymentId
                join cc in Db.CourseClasses.AsNoTracking() on p.ClassId equals cc.Id into ccGroup
                from cc in ccGroup.DefaultIfEmpty()
                join c in Db.Courses.AsNoTracking() on cc.CourseId equals c.Id into cGroup
                from c in cGroup.DefaultIfEmpty()
                join uv in Db.UserVouchers.AsNoTracking() on p.UserVoucherId equals uv.Id into uvGroup
                from uv in uvGroup.DefaultIfEmpty()
                join v in Db.Vouchers.AsNoTracking() on uv.VoucherId equals v.Id into vGroup
                from v in vGroup.DefaultIfEmpty()
                select new PaymentDto
                {
                    Id = p.Id,
                    UserId = p.UserId,
                    ClassId = p.ClassId,
                    ClassCode = cc != null ? cc.ClassCode : null,
                    ClassName = cc != null ? cc.ClassName : null,
                    CourseId = c != null ? c.Id : null,
                    CourseTitle = c != null ? c.Title : null,
                    EnrollmentId = p.EnrollmentId,
                    TransactionCode = p.TransactionCode,
                    Amount = p.Amount,
                    OriginalAmount = p.OriginalAmount > 0 ? p.OriginalAmount : p.Amount,
                    CourseDiscountAmount = p.CourseDiscountAmount,
                    VoucherDiscountAmount = p.VoucherDiscountAmount,
                    UserVoucherId = p.UserVoucherId,
                    VoucherCode = v != null ? v.Code : null,
                    PaymentMethod = p.PaymentMethod,
                    Status = p.Status,
                    PaidAt = p.PaidAt,
                    Note = p.Note,
                    CreatedAt = p.CreatedAt
                }
            ).FirstOrDefaultAsync();

            if (payment == null)
            {
                return ServiceResult<PaymentDto>.NotFound($"Không tìm thấy giao dịch thanh toán có ID = {paymentId}.");
            }

            return ServiceResult<PaymentDto>.Ok(payment, "Lấy chi tiết giao dịch thanh toán thành công.");
        }

        /// <summary>
        /// 8.1. Lấy danh sách đánh giá gần đây của khóa học (có phân trang).
        /// </summary>
        public async Task<ServiceResult<List<CourseReviewItemDto>>> GetCourseReviewsAsync(int courseId, int page, int limit)
        {
            var courseExists = await Db.Courses.AsNoTracking().AnyAsync(c => c.Id == courseId);
            if (!courseExists)
            {
                return ServiceResult<List<CourseReviewItemDto>>.NotFound($"Không tìm thấy khóa học có ID = {courseId}.");
            }

            var (safePage, safeLimit, skip) = NormalizePagination(page, limit);

            var baseQuery = Db.CourseReviews.AsNoTracking().Where(r => r.CourseId == courseId);
            var totalCount = await baseQuery.CountAsync();

            var reviews = await (
                from r in baseQuery
                join u in Db.Users.AsNoTracking() on r.UserId equals u.Id into uGroup
                from u in uGroup.DefaultIfEmpty()
                orderby r.CreatedAt descending, r.Id descending
                select new CourseReviewItemDto
                {
                    Id = r.Id,
                    CourseId = r.CourseId,
                    UserId = r.UserId,
                    UserFullName = u != null ? u.FullName : "Học viên ẩn danh",
                    UserAvatarUrl = u != null ? u.AvatarUrl : null,
                    Rating = r.Rating,
                    Comment = r.Comment,
                    CreatedAt = r.CreatedAt
                }
            ).Skip(skip).Take(safeLimit).ToListAsync();

            var meta = new PaginationMeta(safePage, safeLimit, totalCount);
            return ServiceResult<List<CourseReviewItemDto>>.Ok(reviews, "Lấy danh sách đánh giá khóa học thành công.", meta);
        }

        /// <summary>
        /// 8.2. Gửi đánh giá khóa học (kiểm tra học sinh đã từng đăng ký lớp thuộc khóa học này).
        /// </summary>
        public async Task<ServiceResult<CourseReviewItemDto>> SubmitCourseReviewAsync(
            int studentId,
            int courseId,
            CreateCourseReviewRequestDto request)
        {
            if (request.Rating < 1 || request.Rating > 5)
            {
                return ServiceResult<CourseReviewItemDto>.BadRequest("Điểm đánh giá (rating) phải nằm trong khoảng từ 1 đến 5.");
            }

            var courseExists = await Db.Courses.AsNoTracking().AnyAsync(c => c.Id == courseId);
            if (!courseExists)
            {
                return ServiceResult<CourseReviewItemDto>.NotFound($"Không tìm thấy khóa học có ID = {courseId}.");
            }

            // Nếu học sinh đã đánh giá khóa học này trước đó thì cập nhật, ngược lại tạo mới
            var reviewEntity = await Db.CourseReviews
                .FirstOrDefaultAsync(r => r.UserId == studentId && r.CourseId == courseId);

            if (reviewEntity != null)
            {
                reviewEntity.Rating = request.Rating;
                reviewEntity.Comment = request.Comment?.Trim();
                reviewEntity.CreatedAt = DateTime.UtcNow;
            }
            else
            {
                var nextReviewId = await GetNextIdAsync(Db.CourseReviews, r => r.Id);
                reviewEntity = new CourseReview
                {
                    Id = nextReviewId,
                    UserId = studentId,
                    CourseId = courseId,
                    Rating = request.Rating,
                    Comment = request.Comment?.Trim(),
                    CreatedAt = DateTime.UtcNow
                };
                Db.CourseReviews.Add(reviewEntity);
            }

            await Db.SaveChangesAsync();

            var studentUser = await Db.Users.AsNoTracking()
                .Where(u => u.Id == studentId)
                .Select(u => new { u.FullName, u.AvatarUrl })
                .FirstOrDefaultAsync();

            var dto = new CourseReviewItemDto
            {
                Id = reviewEntity.Id,
                CourseId = reviewEntity.CourseId,
                UserId = reviewEntity.UserId,
                UserFullName = studentUser?.FullName ?? "Học viên",
                UserAvatarUrl = studentUser?.AvatarUrl,
                Rating = reviewEntity.Rating,
                Comment = reviewEntity.Comment,
                CreatedAt = reviewEntity.CreatedAt
            };

            return ServiceResult<CourseReviewItemDto>.Created(dto, "Gửi đánh giá khóa học thành công.");
        }

        /// <summary>
        /// 2.8. Lấy danh sách các chủ đề (Subjects) đang hoạt động kèm số lượng khóa học công khai.
        /// </summary>
        public async Task<ServiceResult<List<StudentSubjectListItemDto>>> GetActiveSubjectsAsync()
        {
            var subjects = await Db.Subjects.AsNoTracking()
                .Where(s => s.IsActive)
                .OrderBy(s => s.Id)
                .Select(s => new StudentSubjectListItemDto
                {
                    Id = s.Id,
                    Name = s.Name,
                    Description = s.Description,
                    CoursesCount = Db.Courses.Count(c => c.SubjectId == s.Id && c.IsPublished)
                })
                .ToListAsync();

            return ServiceResult<List<StudentSubjectListItemDto>>.Ok(subjects, "Lấy danh sách chủ đề thành công.");
        }

        /// <summary>
        /// 2.9. Lấy danh sách voucher hợp lệ / đang hoạt động của học sinh (bao gồm voucher được cấp &amp; voucher công khai).
        /// </summary>
        public async Task<ServiceResult<StudentVouchersResponseDto>> GetStudentVouchersAsync(
            int studentId,
            string? status,
            decimal? orderAmount,
            string? search)
        {
            var now = DateTime.UtcNow;

            var assignedRows = await (
                from uv in Db.UserVouchers.AsNoTracking()
                join v in Db.Vouchers.AsNoTracking() on uv.VoucherId equals v.Id
                where uv.UserId == studentId
                select new { UserVoucher = uv, Voucher = v }
            ).ToListAsync();

            var claimedVoucherIds = assignedRows.Select(x => x.Voucher.Id).ToHashSet();

            var publicVouchers = await Db.Vouchers.AsNoTracking()
                .Where(v => v.IsPublic && !claimedVoucherIds.Contains(v.Id))
                .ToListAsync();

            var allItems = new List<StudentVoucherItemDto>();

            foreach (var row in assignedRows)
            {
                allItems.Add(BuildStudentVoucherDto(row.Voucher, row.UserVoucher, orderAmount, now));
            }

            foreach (var pv in publicVouchers)
            {
                var dto = BuildStudentVoucherDto(pv, null, orderAmount, now);
                if (dto.StatusCode == "valid" || string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
                {
                    allItems.Add(dto);
                }
            }

            var stats = new StudentVoucherStatsDto
            {
                ActiveCount = allItems.Count(x => x.StatusCode == "valid"),
                ExpiringSoonCount = allItems.Count(x => x.StatusCode == "valid" && x.RemainingDays <= 7),
                PublicClaimableCount = allItems.Count(x => x.StatusCode == "valid" && !x.IsClaimed),
                UsedCount = allItems.Count(x => x.StatusCode == "used"),
                ExpiredCount = allItems.Count(x => x.StatusCode is "expired" or "exhausted" or "inactive")
            };

            var normStatus = string.IsNullOrWhiteSpace(status) ? "active" : status.Trim().ToLowerInvariant();
            IEnumerable<StudentVoucherItemDto> filtered = normStatus switch
            {
                "active" => allItems.Where(x => x.StatusCode == "valid"),
                "public" => allItems.Where(x => x.StatusCode == "valid" && !x.IsClaimed),
                "claimed" => allItems.Where(x => x.StatusCode == "valid" && x.IsClaimed),
                "expiring_soon" => allItems.Where(x => x.StatusCode == "valid" && x.RemainingDays <= 7),
                "used" => allItems.Where(x => x.StatusCode == "used"),
                "expired" => allItems.Where(x => x.StatusCode is "expired" or "exhausted" or "inactive"),
                "all" => allItems,
                _ => allItems.Where(x => x.StatusCode == "valid")
            };

            if (!string.IsNullOrWhiteSpace(search))
            {
                var keyword = search.Trim().ToLowerInvariant();
                filtered = filtered.Where(x =>
                    x.Code.ToLowerInvariant().Contains(keyword) ||
                    x.Title.ToLowerInvariant().Contains(keyword) ||
                    (x.Description != null && x.Description.ToLowerInvariant().Contains(keyword)));
            }

            var ordered = filtered
                .OrderByDescending(x => x.IsUsable)
                .ThenByDescending(x => x.IsEligibleForOrder)
                .ThenByDescending(x => x.EstimatedDiscount)
                .ThenBy(x => x.ExpiresAt)
                .ToList();

            return ServiceResult<StudentVouchersResponseDto>.Ok(
                new StudentVouchersResponseDto
                {
                    Stats = stats,
                    Items = ordered
                },
                "Lấy danh sách voucher thành công.");
        }

        /// <summary>
        /// 2.10. Học sinh lưu voucher công khai về tài khoản.
        /// </summary>
        public async Task<ServiceResult<StudentVoucherItemDto>> ClaimPublicVoucherAsync(int studentId, int voucherId)
        {
            if (voucherId <= 0)
            {
                return ServiceResult<StudentVoucherItemDto>.BadRequest("Mã voucher không hợp lệ.");
            }

            using var transaction = await Db.Database.BeginTransactionAsync();
            try
            {
                await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({800_000_000L + studentId})");
                var voucher = await Db.Vouchers.FirstOrDefaultAsync(v => v.Id == voucherId);
                if (voucher == null)
                {
                    await transaction.RollbackAsync();
                    return ServiceResult<StudentVoucherItemDto>.NotFound("Không tìm thấy voucher yêu cầu.");
                }

                return await ClaimVoucherCoreAsync(studentId, voucher, transaction);
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// 2.11. Học sinh lưu voucher công khai bằng mã voucher.
        /// </summary>
        public async Task<ServiceResult<StudentVoucherItemDto>> ClaimVoucherByCodeAsync(int studentId, string code)
        {
            var normalized = (code ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(normalized))
            {
                return ServiceResult<StudentVoucherItemDto>.BadRequest("Vui lòng nhập mã voucher.");
            }

            using var transaction = await Db.Database.BeginTransactionAsync();
            try
            {
                await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({800_000_000L + studentId})");
                var lowerCode = normalized.ToLowerInvariant();
                var voucher = await Db.Vouchers.FirstOrDefaultAsync(v => v.Code.ToLower() == lowerCode);
                if (voucher == null)
                {
                    await transaction.RollbackAsync();
                    return ServiceResult<StudentVoucherItemDto>.NotFound($"Không tìm thấy voucher có mã '{normalized}'.");
                }

                return await ClaimVoucherCoreAsync(studentId, voucher, transaction);
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        private async Task<ServiceResult<StudentVoucherItemDto>> ClaimVoucherCoreAsync(
            int studentId,
            Voucher voucher,
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
        {
            var now = DateTime.UtcNow;

            var existingRows = await Db.UserVouchers.AsNoTracking()
                .Where(uv => uv.UserId == studentId && uv.VoucherId == voucher.Id)
                .ToListAsync();

            if (existingRows.Any(uv => uv.IsUsed))
            {
                await transaction.RollbackAsync();
                return ServiceResult<StudentVoucherItemDto>.Conflict("Bạn đã sử dụng voucher này rồi và không thể lưu hoặc tái sử dụng.");
            }

            var existingUnused = existingRows.FirstOrDefault(uv => !uv.IsUsed);
            if (existingUnused != null)
            {
                await transaction.CommitAsync();
                return ServiceResult<StudentVoucherItemDto>.Ok(
                    BuildStudentVoucherDto(voucher, existingUnused, null, now),
                    "Voucher này đã có sẵn trong ví voucher của bạn.");
            }

            if (!voucher.IsPublic)
            {
                await transaction.RollbackAsync();
                return ServiceResult<StudentVoucherItemDto>.Forbidden("Voucher này không phải voucher công khai.");
            }

            if (!voucher.IsActive)
            {
                await transaction.RollbackAsync();
                return ServiceResult<StudentVoucherItemDto>.BadRequest("Voucher hiện đang tạm ngưng hoạt động.");
            }

            if (now < voucher.ValidFrom)
            {
                await transaction.RollbackAsync();
                return ServiceResult<StudentVoucherItemDto>.BadRequest("Voucher chưa đến thời gian mở phát hành.");
            }

            if (now > voucher.ValidUntil)
            {
                await transaction.RollbackAsync();
                return ServiceResult<StudentVoucherItemDto>.BadRequest("Voucher đã hết hạn phát hành.");
            }

            if (voucher.UsageLimit.HasValue && voucher.UsedCount >= voucher.UsageLimit.Value)
            {
                await transaction.RollbackAsync();
                return ServiceResult<StudentVoucherItemDto>.BadRequest("Voucher đã hết lượt sử dụng.");
            }

            var userVoucher = new UserVoucher
            {
                UserId = studentId,
                VoucherId = voucher.Id,
                AssignedAt = now,
                ExpiresAt = DateTime.SpecifyKind(voucher.ValidUntil, DateTimeKind.Utc),
                IsUsed = false,
                UsedAt = null
            };

            Db.UserVouchers.Add(userVoucher);
            await Db.SaveChangesAsync();
            await transaction.CommitAsync();

            return ServiceResult<StudentVoucherItemDto>.Created(
                BuildStudentVoucherDto(voucher, userVoucher, null, now),
                $"Đã lưu voucher '{voucher.Code}' về ví của bạn.");
        }

        private sealed record ResolvedVoucherResult(
            int UserVoucherId,
            int VoucherId,
            string VoucherCode,
            string VoucherTitle,
            decimal DiscountAmount);

        private static (decimal CourseDiscountAmount, decimal AfterCourseAmount) ComputeCourseDiscount(
            decimal originalAmount,
            short discountPercent)
        {
            if (originalAmount <= 0) return (0m, 0m);
            var clampedPct = Math.Clamp((int)discountPercent, 0, 100);
            if (clampedPct == 0) return (0m, originalAmount);
            var discount = Math.Round(originalAmount * clampedPct / 100m, 0, MidpointRounding.AwayFromZero);
            if (discount > originalAmount) discount = originalAmount;
            return (discount, Math.Max(0m, originalAmount - discount));
        }

        private static decimal ComputeVoucherDiscount(decimal subtotalAfterCourse, Voucher voucher)
        {
            if (subtotalAfterCourse <= 0 || voucher.DiscountValue <= 0) return 0m;
            if (subtotalAfterCourse < voucher.MinOrderAmount) return 0m;

            decimal discount;
            if (string.Equals(voucher.DiscountType, "percentage", StringComparison.OrdinalIgnoreCase))
            {
                discount = Math.Round(subtotalAfterCourse * voucher.DiscountValue / 100m, 0, MidpointRounding.AwayFromZero);
                if (voucher.MaxDiscountAmount.HasValue &&
                    voucher.MaxDiscountAmount.Value > 0 &&
                    discount > voucher.MaxDiscountAmount.Value)
                {
                    discount = voucher.MaxDiscountAmount.Value;
                }
            }
            else
            {
                discount = voucher.DiscountValue;
            }

            return Math.Clamp(discount, 0m, subtotalAfterCourse);
        }

        private static StudentVoucherItemDto BuildStudentVoucherDto(
            Voucher voucher,
            UserVoucher? userVoucher,
            decimal? orderAmount,
            DateTime nowUtc)
        {
            var effectiveExpiry = userVoucher != null && userVoucher.ExpiresAt < voucher.ValidUntil
                ? userVoucher.ExpiresAt
                : voucher.ValidUntil;

            var isClaimed = userVoucher != null;
            var isUsed = userVoucher?.IsUsed ?? false;
            var isExhausted = voucher.UsageLimit.HasValue && voucher.UsedCount >= voucher.UsageLimit.Value;

            string statusCode;
            if (isUsed)
            {
                statusCode = "used";
            }
            else if (!voucher.IsActive)
            {
                statusCode = "inactive";
            }
            else if (isExhausted)
            {
                statusCode = "exhausted";
            }
            else if (nowUtc < voucher.ValidFrom)
            {
                statusCode = "upcoming";
            }
            else if (nowUtc > effectiveExpiry)
            {
                statusCode = "expired";
            }
            else
            {
                statusCode = "valid";
            }

            var isUsable = statusCode == "valid";
            var isEligibleForOrder = isUsable && (!orderAmount.HasValue || (orderAmount.Value > 0m && orderAmount.Value >= voucher.MinOrderAmount));
            var estimatedDiscount = isUsable && orderAmount.HasValue && orderAmount.Value > 0m
                ? ComputeVoucherDiscount(orderAmount.Value, voucher)
                : 0m;

            var diffDays = (int)Math.Ceiling((effectiveExpiry - nowUtc).TotalDays);
            var remainingDays = effectiveExpiry > nowUtc ? Math.Max(0, diffDays) : 0;

            return new StudentVoucherItemDto
            {
                UserVoucherId = userVoucher?.Id,
                VoucherId = voucher.Id,
                Code = voucher.Code,
                Title = voucher.Title,
                Description = voucher.Description,
                DiscountType = voucher.DiscountType,
                DiscountValue = voucher.DiscountValue,
                MaxDiscountAmount = voucher.MaxDiscountAmount,
                MinOrderAmount = voucher.MinOrderAmount,
                IsPublic = voucher.IsPublic,
                UsageLimit = voucher.UsageLimit,
                UsedCount = voucher.UsedCount,
                ValidFrom = voucher.ValidFrom,
                ValidUntil = voucher.ValidUntil,
                AssignedAt = userVoucher?.AssignedAt,
                ExpiresAt = effectiveExpiry,
                IsActive = voucher.IsActive,
                IsClaimed = isClaimed,
                IsUsed = isUsed,
                UsedAt = userVoucher?.UsedAt,
                StatusCode = statusCode,
                IsUsable = isUsable,
                IsEligibleForOrder = isEligibleForOrder,
                EstimatedDiscount = estimatedDiscount,
                RemainingDays = remainingDays
            };
        }

        private async Task<ServiceResult<ResolvedVoucherResult?>> ResolveAndConsumeVoucherForCheckoutAsync(
            int studentId,
            decimal subtotalAfterCourse,
            int? userVoucherId,
            int? voucherId,
            string? voucherCode)
        {
            var hasUserVoucherId = userVoucherId.HasValue && userVoucherId.Value > 0;
            var hasVoucherId = voucherId.HasValue && voucherId.Value > 0;
            var normalizedCode = string.IsNullOrWhiteSpace(voucherCode) ? null : voucherCode.Trim();
            var hasCode = normalizedCode != null;

            if (!hasUserVoucherId && !hasVoucherId && !hasCode)
            {
                return ServiceResult<ResolvedVoucherResult?>.Ok(null, "Không sử dụng voucher.");
            }

            if (subtotalAfterCourse <= 0m)
            {
                return ServiceResult<ResolvedVoucherResult?>.BadRequest(
                    "Học phí sau giảm giá khóa học đã bằng 0 ₫, không cần áp dụng voucher.");
            }

            // Chặn giao dịch đồng thời sử dụng cùng voucher bởi cùng một học viên
            await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({800_000_000L + studentId})");

            var now = DateTime.UtcNow;
            UserVoucher? targetUserVoucher = null;
            Voucher? targetVoucher = null;

            if (hasUserVoucherId)
            {
                targetUserVoucher = await Db.UserVouchers.FirstOrDefaultAsync(uv => uv.Id == userVoucherId!.Value && uv.UserId == studentId);
                if (targetUserVoucher == null)
                {
                    return ServiceResult<ResolvedVoucherResult?>.NotFound("Không tìm thấy voucher trong tài khoản của bạn.");
                }

                targetVoucher = await Db.Vouchers.FirstOrDefaultAsync(v => v.Id == targetUserVoucher.VoucherId);
                if (targetVoucher == null)
                {
                    return ServiceResult<ResolvedVoucherResult?>.NotFound("Thông tin voucher gốc không tồn tại.");
                }

                if ((hasVoucherId && voucherId!.Value != targetVoucher.Id) ||
                    (hasCode && !string.Equals(normalizedCode, targetVoucher.Code, StringComparison.OrdinalIgnoreCase)))
                {
                    return ServiceResult<ResolvedVoucherResult?>.BadRequest("Mỗi lần đăng ký chỉ được áp dụng tối đa 1 voucher.");
                }
            }
            else
            {
                if (hasVoucherId)
                {
                    targetVoucher = await Db.Vouchers.FirstOrDefaultAsync(v => v.Id == voucherId!.Value);
                }
                else
                {
                    var lowerCode = normalizedCode!.ToLowerInvariant();
                    targetVoucher = await Db.Vouchers.FirstOrDefaultAsync(v => v.Code.ToLower() == lowerCode);
                }

                if (targetVoucher == null)
                {
                    return ServiceResult<ResolvedVoucherResult?>.NotFound("Mã voucher không tồn tại trong hệ thống.");
                }

                if (hasVoucherId && hasCode && !string.Equals(normalizedCode, targetVoucher.Code, StringComparison.OrdinalIgnoreCase))
                {
                    return ServiceResult<ResolvedVoucherResult?>.BadRequest("Mỗi lần đăng ký chỉ được áp dụng tối đa 1 voucher.");
                }

                var userRows = await Db.UserVouchers
                    .Where(uv => uv.UserId == studentId && uv.VoucherId == targetVoucher.Id)
                    .OrderBy(uv => uv.IsUsed)
                    .ThenBy(uv => uv.ExpiresAt)
                    .ToListAsync();

                targetUserVoucher = userRows.FirstOrDefault(uv => !uv.IsUsed);
                if (targetUserVoucher == null)
                {
                    if (userRows.Any(uv => uv.IsUsed))
                    {
                        return ServiceResult<ResolvedVoucherResult?>.Conflict(
                            $"Bạn đã sử dụng voucher '{targetVoucher.Code}' rồi và không thể tái sử dụng.");
                    }

                    if (!targetVoucher.IsPublic)
                    {
                        return ServiceResult<ResolvedVoucherResult?>.Forbidden(
                            "Bạn chưa sở hữu voucher này hoặc voucher chỉ dành cho học viên được chỉ định.");
                    }
                }
            }

            // Lock cấp voucher để bảo toàn usage_limit khi nhiều học viên thanh toán song song
            await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({900_000_000L + targetVoucher.Id})");
            await Db.Entry(targetVoucher).ReloadAsync();

            if (targetUserVoucher != null)
            {
                await Db.Entry(targetUserVoucher).ReloadAsync();
                if (targetUserVoucher.IsUsed)
                {
                    return ServiceResult<ResolvedVoucherResult?>.Conflict(
                        $"Voucher '{targetVoucher.Code}' đã được sử dụng và không thể tái sử dụng.");
                }
            }

            if (!targetVoucher.IsActive)
            {
                return ServiceResult<ResolvedVoucherResult?>.BadRequest($"Voucher '{targetVoucher.Code}' hiện đã ngừng hoạt động.");
            }

            if (now < targetVoucher.ValidFrom)
            {
                return ServiceResult<ResolvedVoucherResult?>.BadRequest($"Voucher '{targetVoucher.Code}' chưa đến thời gian áp dụng.");
            }

            var effectiveExpiry = targetUserVoucher != null && targetUserVoucher.ExpiresAt < targetVoucher.ValidUntil
                ? targetUserVoucher.ExpiresAt
                : targetVoucher.ValidUntil;

            if (now > effectiveExpiry)
            {
                return ServiceResult<ResolvedVoucherResult?>.BadRequest($"Voucher '{targetVoucher.Code}' đã hết hạn sử dụng.");
            }

            if (targetVoucher.UsageLimit.HasValue && targetVoucher.UsedCount >= targetVoucher.UsageLimit.Value)
            {
                return ServiceResult<ResolvedVoucherResult?>.BadRequest($"Voucher '{targetVoucher.Code}' đã đạt giới hạn lượt sử dụng.");
            }

            if (subtotalAfterCourse < targetVoucher.MinOrderAmount)
            {
                return ServiceResult<ResolvedVoucherResult?>.BadRequest(
                    $"Đơn đăng ký cần tối thiểu {targetVoucher.MinOrderAmount:N0} ₫ (sau giảm giá khóa học) để áp dụng voucher '{targetVoucher.Code}'.");
            }

            var discountAmount = ComputeVoucherDiscount(subtotalAfterCourse, targetVoucher);

            if (targetUserVoucher == null)
            {
                targetUserVoucher = new UserVoucher
                {
                    UserId = studentId,
                    VoucherId = targetVoucher.Id,
                    AssignedAt = now,
                    ExpiresAt = DateTime.SpecifyKind(targetVoucher.ValidUntil, DateTimeKind.Utc),
                    IsUsed = true,
                    UsedAt = now
                };
                Db.UserVouchers.Add(targetUserVoucher);
            }
            else
            {
                targetUserVoucher.IsUsed = true;
                targetUserVoucher.UsedAt = now;
            }

            targetVoucher.UsedCount += 1;
            await Db.SaveChangesAsync();

            return ServiceResult<ResolvedVoucherResult?>.Ok(
                new ResolvedVoucherResult(
                    targetUserVoucher.Id,
                    targetVoucher.Id,
                    targetVoucher.Code,
                    targetVoucher.Title,
                    discountAmount),
                "Áp dụng voucher thành công.");
        }

        private static ServiceResult<T> PropagateVoucherError<T>(ServiceResult<ResolvedVoucherResult?> err) => err.StatusCode switch
        {
            403 => ServiceResult<T>.Forbidden(err.Message),
            404 => ServiceResult<T>.NotFound(err.Message),
            409 => ServiceResult<T>.Conflict(err.Message),
            _ => ServiceResult<T>.BadRequest(err.Message)
        };
    }
}
