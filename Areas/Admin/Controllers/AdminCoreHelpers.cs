using System.Globalization;
using System.IO.Compression;
using System.Linq.Expressions;
using System.Security;
using System.Text;
using System.Xml.Linq;
using CNPM_EnglishLearning.Data;
using Microsoft.EntityFrameworkCore;

namespace CNPM_EnglishLearning.Areas.Admin.Controllers
{
    /// <summary>
    /// Helper nội bộ dùng chung cho cụm quản trị cốt lõi (Classes, Schedules, Enrollments, Facilities),
    /// giúp chuẩn hóa định dạng lịch, chống CSV Formula Injection, escape ILike và tránh trùng lặp kiểm tra lịch học viên.
    /// </summary>
    internal static class AdminCoreHelpers
    {
        public static string FormatDayShort(int day) => day switch
        {
            1 => "T2",
            2 => "T3",
            3 => "T4",
            4 => "T5",
            5 => "T6",
            6 => "T7",
            7 => "CN",
            _ => $"T{day}"
        };

        public static string FormatDayFull(int day) => day switch
        {
            1 => "Thứ 2",
            2 => "Thứ 3",
            3 => "Thứ 4",
            4 => "Thứ 5",
            5 => "Thứ 6",
            6 => "Thứ 7",
            7 => "Chủ Nhật",
            _ => $"Thứ {day}"
        };

        public static string FormatTime24(TimeSpan time)
        {
            return $"{time.Hours:D2}:{time.Minutes:D2}";
        }

        public static string FormatTimeRange(TimeSpan start, TimeSpan end)
        {
            return $"{FormatTime24(start)} - {FormatTime24(end)}";
        }

        public static string FormatEnrollmentStatusVi(string? status) => (status ?? string.Empty).ToLowerInvariant() switch
        {
            "active" => "Đang học (active)",
            "completed" => "Hoàn thành (completed)",
            "cancelled" => "Đã hủy (cancelled)",
            _ => status ?? "--"
        };

        /// <summary>
        /// Escape chuỗi xuất CSV theo chuẩn RFC 4180 đồng thời chặn CSV Formula Injection
        /// (kể cả ký tự xuống dòng \n ở đầu hoặc khoảng trắng đứng trước =, +, -, @, \t, \r, \n).
        /// </summary>
        public static string EscapeCsv(string? value)
        {
            var raw = value ?? string.Empty;
            if (raw.Length > 0)
            {
                var trimmedStart = raw.TrimStart();
                if (raw[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n'
                    || (trimmedStart.Length > 0 && trimmedStart[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n'))
                {
                    raw = "'" + raw;
                }
            }

            return $"\"{raw.Replace("\"", "\"\"")}\"";
        }

        /// <summary>
        /// Escape các ký tự wildcard của PostgreSQL LIKE/ILIKE (\, %, _) với escape char là '\'.
        /// </summary>
        public static string EscapeLikePattern(string term)
        {
            return term
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");
        }

        public static string BuildContainsLikePattern(string term)
        {
            return $"%{EscapeLikePattern(term)}%";
        }

        /// <summary>
        /// Ghép danh sách biểu thức điều kiện bằng phép OR (Expression.OrElse),
        /// đồng nhất ParameterExpression để EF Core dịch 100% sang SQL WHERE (dk1 OR dk2 ...).
        /// </summary>
        public static Expression<Func<T, bool>> CombineWithOr<T>(IReadOnlyList<Expression<Func<T, bool>>> expressions)
        {
            if (expressions.Count == 0)
            {
                return _ => true;
            }

            if (expressions.Count == 1)
            {
                return expressions[0];
            }

            var parameter = Expression.Parameter(typeof(T), "x");
            Expression? combinedBody = null;

            foreach (var expr in expressions)
            {
                var rebound = ReplaceParameterVisitor.Replace(expr.Body, expr.Parameters[0], parameter);
                combinedBody = combinedBody is null ? rebound : Expression.OrElse(combinedBody, rebound);
            }

            return Expression.Lambda<Func<T, bool>>(combinedBody!, parameter);
        }

        private sealed class ReplaceParameterVisitor : ExpressionVisitor
        {
            private readonly ParameterExpression _source;
            private readonly ParameterExpression _target;

            private ReplaceParameterVisitor(ParameterExpression source, ParameterExpression target)
            {
                _source = source;
                _target = target;
            }

            public static Expression Replace(Expression body, ParameterExpression source, ParameterExpression target)
            {
                return new ReplaceParameterVisitor(source, target).Visit(body);
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                return node == _source ? _target : base.VisitParameter(node);
            }
        }

        /// <summary>
        /// Kiểm tra học viên có lịch học đang hoạt động (active enrollment + lớp upcoming/ongoing)
        /// trùng thứ, giao giờ và giao khoảng ngày [StartDate, EndDate] với lớp đích hay không.
        /// </summary>
        public static async Task<string?> CheckStudentScheduleConflictAsync(
            ApplicationDbContext context,
            int userId,
            int targetClassId,
            string targetClassCode,
            DateTime targetStart,
            DateTime targetEnd,
            CancellationToken cancellationToken)
        {
            var targetSchedules = await (
                from cs in context.ClassSchedules.AsNoTracking()
                join ts in context.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                where cs.ClassId == targetClassId
                select new { cs.DayOfWeek, SlotName = ts.Name, ts.StartTime, ts.EndTime }
            ).ToListAsync(cancellationToken);

            if (targetSchedules.Count == 0)
            {
                return null;
            }

            var targetDays = targetSchedules.Select(s => s.DayOfWeek).Distinct().ToList();
            var normalizedStart = DateTime.SpecifyKind(targetStart.Date, DateTimeKind.Unspecified);
            var normalizedEnd = DateTime.SpecifyKind(targetEnd.Date, DateTimeKind.Unspecified);

            var otherStudentSchedules = await (
                from e in context.Enrollments.AsNoTracking()
                join cc in context.CourseClasses.AsNoTracking() on e.ClassId equals cc.Id
                join cs in context.ClassSchedules.AsNoTracking() on cc.Id equals cs.ClassId
                join ts in context.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                where e.UserId == userId
                      && e.Status == "active"
                      && e.ClassId != targetClassId
                      && (cc.Status == "upcoming" || cc.Status == "ongoing")
                      && normalizedStart <= cc.EndDate
                      && cc.StartDate <= normalizedEnd
                      && targetDays.Contains(cs.DayOfWeek)
                select new
                {
                    cc.ClassCode,
                    cc.ClassName,
                    cs.DayOfWeek,
                    SlotName = ts.Name,
                    ts.StartTime,
                    ts.EndTime
                }
            ).ToListAsync(cancellationToken);

            foreach (var mine in targetSchedules)
            {
                var conflict = otherStudentSchedules.FirstOrDefault(other =>
                    other.DayOfWeek == mine.DayOfWeek
                    && other.StartTime < mine.EndTime
                    && mine.StartTime < other.EndTime);

                if (conflict != null)
                {
                    var myRange = $"{mine.SlotName} ({FormatTimeRange(mine.StartTime, mine.EndTime)})";
                    var conflictRange = $"{conflict.SlotName} ({FormatTimeRange(conflict.StartTime, conflict.EndTime)})";
                    return $"Trùng lịch học viên: Học viên đang theo học lớp {conflict.ClassCode} ({conflict.ClassName}) vào {FormatDayFull(mine.DayOfWeek)}, ca {conflictRange}, giao với lịch lớp {targetClassCode} ({myRange}).";
                }
            }

            return null;
        }

        public static int[] ParseScheduleDays(string? scheduleDays) => (scheduleDays ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "t246" => [1, 3, 5],
            "t357" => [2, 4, 6],
            "all" => [1, 2, 3, 4, 5, 6],
            _ => []
        };

        public static string? FormatScheduleDaysLabel(string? scheduleDays) => (scheduleDays ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "t246" => "Thứ 2 - Thứ 4 - Thứ 6",
            "t357" => "Thứ 3 - Thứ 5 - Thứ 7",
            "all" => "Cả tuần (Thứ 2 - Thứ 7)",
            _ => null
        };

        /// <summary>
        /// Tính số ca/tuần theo danh sách thứ (ví dụ T2-4-6 = 3 ca/tuần), tổng số tuần phòng/lớp mở
        /// và tổng số ca (buổi học) trong khoảng [startDate, endDate].
        /// </summary>
        public static SessionStatsInfo CalculateSessionStats(IEnumerable<int> daysOfWeek, DateTime? startDate, DateTime? endDate)
        {
            var distinctDays = daysOfWeek
                .Where(d => d >= 1 && d <= 7)
                .Distinct()
                .ToHashSet();

            var sessionsPerWeek = distinctDays.Count;
            if (sessionsPerWeek == 0 || !startDate.HasValue || !endDate.HasValue)
            {
                return new SessionStatsInfo(sessionsPerWeek, 0, 0);
            }

            var start = startDate.Value.Date;
            var end = endDate.Value.Date;
            if (end < start)
            {
                return new SessionStatsInfo(sessionsPerWeek, 0, 0);
            }

            var totalDays = (end - start).Days + 1;
            var totalWeeks = (int)Math.Ceiling(totalDays / 7.0);
            var fullWeeks = totalDays / 7;
            var remainder = totalDays % 7;

            var totalSessions = fullWeeks * sessionsPerWeek;
            for (var i = 0; i < remainder; i++)
            {
                var dow = start.AddDays(i).DayOfWeek;
                var isoDay = dow == DayOfWeek.Sunday ? 7 : (int)dow;
                if (distinctDays.Contains(isoDay))
                {
                    totalSessions++;
                }
            }

            return new SessionStatsInfo(sessionsPerWeek, totalWeeks, totalSessions);
        }

        public static DateTime GetTodayVnDate() =>
            DateTime.SpecifyKind(DateTime.UtcNow.AddHours(7).Date, DateTimeKind.Unspecified);

        private static int _legacyColumnsCleaned;
        private static readonly long ClassSyncCooldownTicks = TimeSpan.FromSeconds(60).Ticks;
        private static readonly System.Threading.SemaphoreSlim _classSyncLock = new(1, 1);
        private static long _lastClassSyncUtcTicks;

        /// <summary>
        /// Đánh dấu cần đồng bộ lại trạng thái lớp học ở lượt truy vấn tiếp theo (sau các thao tác ghi lớp/lịch/ghi danh).
        /// </summary>
        public static void InvalidateClassSyncCache()
        {
            System.Threading.Interlocked.Exchange(ref _lastClassSyncUtcTicks, 0);
        }

        private static bool IsClassSyncWithinCooldown()
        {
            var lastTicks = System.Threading.Interlocked.Read(ref _lastClassSyncUtcTicks);
            return lastTicks > 0 && (DateTime.UtcNow.Ticks - lastTicks) < ClassSyncCooldownTicks;
        }

        /// <summary>
        /// Xóa các cột dư từng thêm vào bảng classrooms và course_classes để database gọn đúng model chuẩn.
        /// Chỉ chạy 1 lần khi ứng dụng khởi động / truy vấn đầu tiên.
        /// </summary>
        public static async Task EnsureCleanDatabaseSchemaAsync(
            ApplicationDbContext context,
            CancellationToken cancellationToken)
        {
            if (System.Threading.Interlocked.Exchange(ref _legacyColumnsCleaned, 1) == 1)
            {
                return;
            }

            try
            {
                await context.Database.ExecuteSqlRawAsync(@"
                    ALTER TABLE public.classrooms
                        DROP COLUMN IF EXISTS default_teacher_id,
                        DROP COLUMN IF EXISTS default_course_id,
                        DROP COLUMN IF EXISTS schedule_days,
                        DROP COLUMN IF EXISTS default_time_slot_id,
                        DROP COLUMN IF EXISTS open_date,
                        DROP COLUMN IF EXISTS close_date;
                    ALTER TABLE public.course_classes
                        DROP COLUMN IF EXISTS classroom_id;
                ", cancellationToken);
            }
            catch
            {
                // Bỏ qua nếu quyền DDL hạn chế hoặc cột đã được xóa
            }
        }

        /// <summary>
        /// Tự động chuyển trạng thái các lớp sắp diễn ra / đang diễn ra sang đã kết thúc (completed)
        /// khi đã đến hoặc qua ngày kết thúc (EndDate <= hôm nay theo giờ Việt Nam UTC+7),
        /// tự động chuyển sang đang diễn ra (ongoing) khi đủ điều kiện,
        /// đồng thời dọn sạch lịch học (ClassSchedules) còn sót của các lớp đã hủy (cancelled).
        /// Có cooldown 60 giây cho các truy vấn đọc (force = false) để giảm roundtrip sang Supabase.
        /// </summary>
        public static async Task<int> SyncExpiredClassesAsync(
            ApplicationDbContext context,
            CancellationToken cancellationToken,
            bool force = false)
        {
            if (!force && IsClassSyncWithinCooldown())
            {
                return 0;
            }

            await _classSyncLock.WaitAsync(cancellationToken);
            try
            {
                if (!force && IsClassSyncWithinCooldown())
                {
                    return 0;
                }

                await EnsureCleanDatabaseSchemaAsync(context, cancellationToken);

                var tomorrowVn = DateTime.SpecifyKind(GetTodayVnDate().AddDays(1), DateTimeKind.Unspecified);
                var nowUtc = DateTime.UtcNow;
                var expiredCount = await context.CourseClasses
                    .Where(c => (c.Status == "upcoming" || c.Status == "ongoing") && c.EndDate < tomorrowVn)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(c => c.Status, "completed")
                        .SetProperty(c => c.UpdatedAt, nowUtc),
                        cancellationToken);

                // Tự động chuyển các ghi danh đang active thuộc các lớp đã kết thúc (completed) sang completed
                await context.Enrollments
                    .Where(e => e.Status == "active"
                                && context.CourseClasses.Any(cc => cc.Id == e.ClassId && cc.Status == "completed"))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(e => e.Status, "completed"),
                        cancellationToken);

                // Tự động chuyển lớp Sắp khai giảng (upcoming) sang Đang diễn ra (ongoing) khi đủ điều kiện
                await context.CourseClasses
                    .Where(c => c.Status == "upcoming"
                                && c.EndDate >= tomorrowVn
                                && c.StartDate < tomorrowVn
                                && context.ClassTeachers.Any(ct => ct.ClassId == c.Id)
                                && context.ClassSchedules.Any(cs => cs.ClassId == c.Id)
                                && context.Enrollments.Any(e => e.ClassId == c.Id && e.Status == "active"))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(c => c.Status, "ongoing")
                        .SetProperty(c => c.UpdatedAt, nowUtc),
                        cancellationToken);

                var cancelledScheduleIds = await (
                    from cs in context.ClassSchedules.AsNoTracking()
                    join cc in context.CourseClasses.AsNoTracking() on cs.ClassId equals cc.Id
                    where cc.Status == "cancelled"
                    select cs.Id
                ).ToListAsync(cancellationToken);

                if (cancelledScheduleIds.Count > 0)
                {
                    await context.ClassLessons
                        .Where(cl => cl.ScheduleId.HasValue && cancelledScheduleIds.Contains(cl.ScheduleId.Value))
                        .ExecuteUpdateAsync(s => s.SetProperty(cl => cl.ScheduleId, (int?)null), cancellationToken);

                    await context.ClassSchedules
                        .Where(cs => cancelledScheduleIds.Contains(cs.Id))
                        .ExecuteDeleteAsync(cancellationToken);
                }

                System.Threading.Interlocked.Exchange(ref _lastClassSyncUtcTicks, DateTime.UtcNow.Ticks);
                return expiredCount;
            }
            finally
            {
                _classSyncLock.Release();
            }
        }

        /// <summary>
        /// Đồng bộ trạng thái hết hạn và quét lịch lớp đang hoạt động (upcoming / ongoing).
        /// Thời khóa biểu chỉ hiển thị từ lớp học phần đang mở trong bảng class_schedules.
        /// </summary>
        public static async Task<SystemScheduleState> DetectSystemScheduleStateAsync(
            ApplicationDbContext context,
            CancellationToken cancellationToken)
        {
            await SyncExpiredClassesAsync(context, cancellationToken);

            var activeClassSchedules = await (
                from cs in context.ClassSchedules.AsNoTracking()
                join cc in context.CourseClasses.AsNoTracking() on cs.ClassId equals cc.Id
                join r in context.Classrooms.AsNoTracking() on cs.ClassroomId equals r.Id
                join ts in context.TimeSlots.AsNoTracking() on cs.TimeSlotId equals ts.Id
                where cc.Status == "upcoming" || cc.Status == "ongoing"
                select new ActiveClassScheduleSnapshot
                {
                    ScheduleId = cs.Id,
                    ClassId = cc.Id,
                    ClassCode = cc.ClassCode,
                    ClassName = cc.ClassName,
                    StartDate = cc.StartDate,
                    EndDate = cc.EndDate,
                    ClassroomId = r.Id,
                    ClassroomName = r.Name,
                    TimeSlotId = ts.Id,
                    SlotName = ts.Name,
                    StartTime = ts.StartTime,
                    EndTime = ts.EndTime,
                    DayOfWeek = cs.DayOfWeek
                }
            ).ToListAsync(cancellationToken);

            var classIds = activeClassSchedules.Select(s => s.ClassId).Distinct().ToList();
            var classTeachers = classIds.Count == 0
                ? []
                : await (
                    from ct in context.ClassTeachers.AsNoTracking()
                    join t in context.Teachers.AsNoTracking() on ct.TeacherId equals t.Id
                    join u in context.Users.AsNoTracking() on t.UserId equals u.Id
                    where classIds.Contains(ct.ClassId)
                    select new ClassTeacherLink(ct.ClassId, t.Id, u.FullName, ct.Role)
                ).ToListAsync(cancellationToken);

            var teachersByClass = classTeachers
                .GroupBy(x => x.ClassId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var configuredRooms = new List<ConfiguredRoomSchedule>();
            var conflicts = new List<SystemConflictDetail>();

            // 1. Xung đột giữa các ClassSchedule (lớp vs lớp)
            var reportedCrossDayRoomSlotPairs = new HashSet<(int, int, int, int, int)>();
            for (int i = 0; i < activeClassSchedules.Count; i++)
            {
                var a = activeClassSchedules[i];
                var aRange = FormatTimeRange(a.StartTime, a.EndTime);
                var aKey = $"cs-{a.ScheduleId}";
                teachersByClass.TryGetValue(a.ClassId, out var aTeachers);

                for (int j = i + 1; j < activeClassSchedules.Count; j++)
                {
                    var b = activeClassSchedules[j];
                    var timeOverlap = a.TimeSlotId == b.TimeSlotId || (a.StartTime < b.EndTime && b.StartTime < a.EndTime);
                    if (!timeOverlap) continue;

                    var bKey = $"cs-{b.ScheduleId}";
                    var bRange = FormatTimeRange(b.StartTime, b.EndTime);

                    if (a.DayOfWeek != b.DayOfWeek)
                    {
                        if (a.ClassId != b.ClassId
                            && a.ClassroomId == b.ClassroomId
                            && a.StartDate <= b.EndDate
                            && b.StartDate <= a.EndDate)
                        {
                            var pairKey = (
                                Math.Min(a.ClassId, b.ClassId),
                                Math.Max(a.ClassId, b.ClassId),
                                a.ClassroomId,
                                Math.Min(a.TimeSlotId, b.TimeSlotId),
                                Math.Max(a.TimeSlotId, b.TimeSlotId));
                            if (reportedCrossDayRoomSlotPairs.Add(pairKey))
                            {
                                conflicts.Add(new SystemConflictDetail(
                                    aKey, bKey, "class", "class",
                                    a.ScheduleId, b.ScheduleId, "room",
                                    a.ClassId, a.ClassCode, a.ClassName,
                                    b.ClassId, b.ClassCode, b.ClassName,
                                    null, null, a.ClassroomId, a.ClassroomName, b.ClassroomId,
                                    a.DayOfWeek, a.TimeSlotId, a.SlotName, aRange,
                                    $"Trùng ca học trong cùng phòng {a.ClassroomName}: Lớp {a.ClassCode} ({a.SlotName} {aRange}) trùng ca với lớp {b.ClassCode} ({b.SlotName} {bRange})."));
                            }
                        }
                        continue;
                    }

                    var dayLabel = FormatDayFull(a.DayOfWeek);

                    if (a.ClassId == b.ClassId)
                    {
                        conflicts.Add(new SystemConflictDetail(
                            aKey, bKey, "class", "class",
                            a.ScheduleId, b.ScheduleId, "class",
                            a.ClassId, a.ClassCode, a.ClassName,
                            b.ClassId, b.ClassCode, b.ClassName,
                            null, null, a.ClassroomId, a.ClassroomName, b.ClassroomId,
                            a.DayOfWeek, a.TimeSlotId, a.SlotName, aRange,
                            $"Lớp {a.ClassCode} có 2 ca giao giờ vào {dayLabel}: {a.SlotName} ({aRange}) và {b.SlotName} ({bRange})."));
                        continue;
                    }

                    if (!(a.StartDate <= b.EndDate && b.StartDate <= a.EndDate)) continue;

                    if (a.ClassroomId == b.ClassroomId)
                    {
                        conflicts.Add(new SystemConflictDetail(
                            aKey, bKey, "class", "class",
                            a.ScheduleId, b.ScheduleId, "room",
                            a.ClassId, a.ClassCode, a.ClassName,
                            b.ClassId, b.ClassCode, b.ClassName,
                            null, null, a.ClassroomId, a.ClassroomName, b.ClassroomId,
                            a.DayOfWeek, a.TimeSlotId, a.SlotName, aRange,
                            $"Trùng ca học trong cùng phòng {a.ClassroomName} ({dayLabel}, {a.SlotName} {aRange}): Lớp {a.ClassCode} trùng với {b.ClassCode}."));
                    }

                    if (aTeachers != null && teachersByClass.TryGetValue(b.ClassId, out var bTeachers))
                    {
                        var shared = aTeachers.FirstOrDefault(at => bTeachers.Any(bt => bt.TeacherId == at.TeacherId));
                        if (shared != null)
                        {
                            conflicts.Add(new SystemConflictDetail(
                                aKey, bKey, "class", "class",
                                a.ScheduleId, b.ScheduleId, "teacher",
                                a.ClassId, a.ClassCode, a.ClassName,
                                b.ClassId, b.ClassCode, b.ClassName,
                                shared.TeacherId, shared.TeacherName, a.ClassroomId, a.ClassroomName, b.ClassroomId,
                                a.DayOfWeek, a.TimeSlotId, a.SlotName, aRange,
                                $"Trùng lịch GV {shared.TeacherName} ({dayLabel}, {a.SlotName} {aRange}): Lớp {a.ClassCode} trùng với {b.ClassCode} ({b.SlotName} {bRange})."));
                        }
                    }
                }
            }

            return new SystemScheduleState(activeClassSchedules, configuredRooms, conflicts);
        }

        internal sealed record SessionStatsInfo(int SessionsPerWeek, int TotalWeeks, int TotalSessions);

        internal sealed record ClassTeacherLink(int ClassId, int TeacherId, string TeacherName, string Role);

        internal sealed class ActiveClassScheduleSnapshot
        {
            public int ScheduleId { get; set; }
            public int ClassId { get; set; }
            public string ClassCode { get; set; } = string.Empty;
            public string ClassName { get; set; } = string.Empty;
            public DateTime StartDate { get; set; }
            public DateTime EndDate { get; set; }
            public int ClassroomId { get; set; }
            public string ClassroomName { get; set; } = string.Empty;
            public int TimeSlotId { get; set; }
            public string SlotName { get; set; } = string.Empty;
            public TimeSpan StartTime { get; set; }
            public TimeSpan EndTime { get; set; }
            public int DayOfWeek { get; set; }
        }

        internal sealed class ConfiguredRoomSchedule
        {
            public int ClassroomId { get; set; }
            public string ClassroomName { get; set; } = string.Empty;
            public string? Location { get; set; }
            public int Capacity { get; set; }
            public string? Description { get; set; }
            public bool IsActive { get; set; }
            public int? DefaultTeacherId { get; set; }
            public string? DefaultTeacherName { get; set; }
            public int? DefaultCourseId { get; set; }
            public string? DefaultCourseTitle { get; set; }
            public string ScheduleDays { get; set; } = string.Empty;
            public string ScheduleDaysLabel { get; set; } = string.Empty;
            public int[] Days { get; set; } = [];
            public int TimeSlotId { get; set; }
            public string SlotName { get; set; } = string.Empty;
            public TimeSpan StartTime { get; set; }
            public TimeSpan EndTime { get; set; }
            public string TimeRange { get; set; } = string.Empty;
            public DateTime? OpenDate { get; set; }
            public DateTime? CloseDate { get; set; }
            public SessionStatsInfo Stats { get; set; } = new(0, 0, 0);
        }

        internal sealed record SystemConflictDetail(
            string EntryKey,
            string OtherEntryKey,
            string SourceType,
            string OtherSourceType,
            int? ScheduleId,
            int? OtherScheduleId,
            string ConflictType,
            int? ClassId,
            string CodeLabel,
            string TitleLabel,
            int? OtherClassId,
            string OtherCodeLabel,
            string OtherTitleLabel,
            int? TeacherId,
            string? TeacherName,
            int ClassroomId,
            string ClassroomName,
            int OtherClassroomId,
            int DayOfWeek,
            int TimeSlotId,
            string TimeSlotName,
            string TimeRange,
            string Message);

        internal sealed record SystemScheduleState(
            List<ActiveClassScheduleSnapshot> ActiveClassSchedules,
            List<ConfiguredRoomSchedule> ConfiguredRooms,
            List<SystemConflictDetail> Conflicts);

        public const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        public readonly record struct ExcelSheetSpec(
            string SheetName,
            string? Title,
            IReadOnlyList<string> Headers,
            IReadOnlyList<IReadOnlyList<object?>> Rows);

        /// <summary>
        /// Tạo file Excel chuẩn OpenXML (.xlsx) trực tiếp bằng ZipArchive (không cần thư viện bên thứ 3),
        /// tự chia đúng từng cột, định dạng bảng có khung viền, màu tiêu đề và độ rộng cột tự động.
        /// </summary>
        public static byte[] BuildXlsxWorkbook(params ExcelSheetSpec[] sheets)
        {
            if (sheets == null || sheets.Length == 0)
            {
                sheets = [new ExcelSheetSpec("Sheet1", null, ["Dữ liệu"], [])];
            }

            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipEntry(archive, "[Content_Types].xml", BuildContentTypesXml(sheets.Length));
                WriteZipEntry(archive, "_rels/.rels", BuildRootRelsXml());
                WriteZipEntry(archive, "xl/workbook.xml", BuildWorkbookXml(sheets));
                WriteZipEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(sheets.Length));
                WriteZipEntry(archive, "xl/styles.xml", BuildStylesXml());

                for (var i = 0; i < sheets.Length; i++)
                {
                    WriteZipEntry(archive, $"xl/worksheets/sheet{i + 1}.xml", BuildWorksheetXml(sheets[i]));
                }
            }

            return ms.ToArray();
        }

        /// <summary>
        /// Đọc danh sách các dòng từ sheet đầu tiên của file Excel chuẩn OpenXML (.xlsx) bằng ZipArchive + XDocument,
        /// hỗ trợ đầy đủ xl/sharedStrings.xml (t="s"), inlineStr (t="inlineStr"), số (<v>) và căn đúng tọa độ cột (r="A1", "C1"...).
        /// </summary>
        public static List<List<string>> ReadXlsxRows(Stream stream)
        {
            var rows = new List<List<string>>();
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            var sharedStrings = new List<string>();
            var sharedEntry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), "xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase));

            if (sharedEntry != null)
            {
                using var ssStream = sharedEntry.Open();
                var ssDoc = XDocument.Load(ssStream);
                foreach (var si in ssDoc.Descendants().Where(el => el.Name.LocalName == "si"))
                {
                    var textParts = si.Descendants()
                        .Where(el => el.Name.LocalName == "t" && !el.Ancestors().Any(a => a.Name.LocalName == "rPh"))
                        .Select(el => el.Value);
                    sharedStrings.Add(string.Concat(textParts));
                }
            }

            var sheetEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), "xl/worksheets/sheet1.xml", StringComparison.OrdinalIgnoreCase))
                ?? archive.Entries
                    .Where(e =>
                    {
                        var norm = e.FullName.Replace('\\', '/').TrimStart('/');
                        return norm.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                               && norm.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

            if (sheetEntry == null)
            {
                return rows;
            }

            using var wsStream = sheetEntry.Open();
            var wsDoc = XDocument.Load(wsStream);

            foreach (var rowEl in wsDoc.Descendants().Where(el => el.Name.LocalName == "row"))
            {
                var rowValues = new List<string>();
                var nextColIndex = 0;

                foreach (var cellEl in rowEl.Elements().Where(el => el.Name.LocalName == "c"))
                {
                    var refAttr = cellEl.Attribute("r")?.Value;
                    var colIndex = TryParseExcelColumnIndex(refAttr, out var parsedCol)
                        ? parsedCol
                        : nextColIndex;

                    while (rowValues.Count <= colIndex)
                    {
                        rowValues.Add(string.Empty);
                    }

                    var cellType = cellEl.Attribute("t")?.Value;
                    var cellText = ExtractXlsxCellValue(cellEl, cellType, sharedStrings);
                    rowValues[colIndex] = cellText.Trim();
                    nextColIndex = colIndex + 1;
                }

                rows.Add(rowValues);
            }

            return rows;
        }

        private static string ExtractXlsxCellValue(XElement cellEl, string? cellType, IReadOnlyList<string> sharedStrings)
        {
            if (string.Equals(cellType, "s", StringComparison.OrdinalIgnoreCase))
            {
                var rawIdx = cellEl.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                if (int.TryParse(rawIdx, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ssIdx)
                    && ssIdx >= 0 && ssIdx < sharedStrings.Count)
                {
                    return sharedStrings[ssIdx];
                }
                return string.Empty;
            }

            if (string.Equals(cellType, "inlineStr", StringComparison.OrdinalIgnoreCase))
            {
                var isEl = cellEl.Elements().FirstOrDefault(e => e.Name.LocalName == "is");
                if (isEl == null) return string.Empty;
                var parts = isEl.Descendants()
                    .Where(e => e.Name.LocalName == "t" && !e.Ancestors().Any(a => a.Name.LocalName == "rPh"))
                    .Select(e => e.Value);
                return string.Concat(parts);
            }

            if (string.Equals(cellType, "b", StringComparison.OrdinalIgnoreCase))
            {
                var v = cellEl.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                return v == "1" ? "TRUE" : "FALSE";
            }

            var valEl = cellEl.Elements().FirstOrDefault(e => e.Name.LocalName == "v");
            if (valEl != null)
            {
                return valEl.Value;
            }

            var fallbackIs = cellEl.Elements().FirstOrDefault(e => e.Name.LocalName == "is");
            if (fallbackIs != null)
            {
                return string.Concat(fallbackIs.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
            }

            return string.Empty;
        }

        private static bool TryParseExcelColumnIndex(string? cellReference, out int zeroBasedColIndex)
        {
            zeroBasedColIndex = 0;
            if (string.IsNullOrWhiteSpace(cellReference))
            {
                return false;
            }

            var colAcc = 0;
            var hasLetter = false;
            foreach (var ch in cellReference.Trim())
            {
                if (ch is >= 'A' and <= 'Z')
                {
                    colAcc = colAcc * 26 + (ch - 'A' + 1);
                    hasLetter = true;
                }
                else if (ch is >= 'a' and <= 'z')
                {
                    colAcc = colAcc * 26 + (ch - 'a' + 1);
                    hasLetter = true;
                }
                else if (ch == '$')
                {
                    continue;
                }
                else
                {
                    break;
                }
            }

            if (!hasLetter || colAcc <= 0)
            {
                return false;
            }

            zeroBasedColIndex = colAcc - 1;
            return true;
        }

        private static void WriteZipEntry(ZipArchive archive, string path, string xmlContent)
        {
            var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
            using var stream = entry.Open();
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(xmlContent);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static string BuildContentTypesXml(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (var i = 1; i <= sheetCount; i++)
            {
                sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            }
            sb.Append("</Types>");
            return sb.ToString();
        }

        private static string BuildRootRelsXml() =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>";

        private static string BuildWorkbookXml(IReadOnlyList<ExcelSheetSpec> sheets)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            sb.Append("<sheets>");
            for (var i = 0; i < sheets.Count; i++)
            {
                var safeName = SanitizeSheetName(sheets[i].SheetName, i + 1);
                sb.Append($"<sheet name=\"{XmlEscape(safeName)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
            }
            sb.Append("</sheets></workbook>");
            return sb.ToString();
        }

        private static string BuildWorkbookRelsXml(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (var i = 1; i <= sheetCount; i++)
            {
                sb.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
            }
            sb.Append($"<Relationship Id=\"rId{sheetCount + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string BuildStylesXml() =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<fonts count=\"2\">" +
            "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
            "</fonts>" +
            "<fills count=\"2\">" +
            "<fill><patternFill patternType=\"none\"/></fill>" +
            "<fill><patternFill patternType=\"gray125\"/></fill>" +
            "</fills>" +
            "<borders count=\"1\">" +
            "<border><left/><right/><top/><bottom/><diagonal/></border>" +
            "</borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"4\">" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "</cellXfs>" +
            "</styleSheet>";

        private static string BuildWorksheetXml(ExcelSheetSpec sheet)
        {
            var colCount = Math.Max(1, sheet.Headers.Count);
            var maxLens = new int[colCount];
            for (var c = 0; c < sheet.Headers.Count; c++)
            {
                maxLens[c] = Math.Max(10, (sheet.Headers[c] ?? string.Empty).Length + 3);
            }

            foreach (var row in sheet.Rows)
            {
                for (var c = 0; c < Math.Min(colCount, row.Count); c++)
                {
                    var textLen = Convert.ToString(row[c], CultureInfo.InvariantCulture)?.Length ?? 0;
                    if (textLen + 3 > maxLens[c])
                    {
                        maxLens[c] = Math.Min(45, textLen + 3);
                    }
                }
            }

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Append("<cols>");
            for (var c = 0; c < colCount; c++)
            {
                var width = Math.Clamp(maxLens[c], 10, 45);
                sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{width}\" customWidth=\"1\"/>");
            }
            sb.Append("</cols>");

            sb.Append("<sheetData>");
            var rowIdx = 1;

            // Header row (hàng 1 mặc định của Excel, không tô màu nền)
            sb.Append($"<row r=\"{rowIdx}\">");
            for (var c = 0; c < sheet.Headers.Count; c++)
            {
                var cellRef = $"{GetExcelColumnName(c)}{rowIdx}";
                sb.Append($"<c r=\"{cellRef}\" s=\"1\" t=\"inlineStr\"><is><t>{XmlEscape(sheet.Headers[c] ?? string.Empty)}</t></is></c>");
            }
            sb.Append("</row>");
            rowIdx++;

            // Data rows
            foreach (var row in sheet.Rows)
            {
                sb.Append($"<row r=\"{rowIdx}\">");
                for (var c = 0; c < colCount; c++)
                {
                    var val = c < row.Count ? row[c] : null;
                    var cellRef = $"{GetExcelColumnName(c)}{rowIdx}";
                    AppendCellXml(sb, cellRef, val);
                }
                sb.Append("</row>");
                rowIdx++;
            }

            sb.Append("</sheetData>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        private static void AppendCellXml(StringBuilder sb, string cellRef, object? value)
        {
            if (value == null)
            {
                sb.Append($"<c r=\"{cellRef}\" s=\"2\" t=\"inlineStr\"><is><t></t></is></c>");
                return;
            }

            switch (value)
            {
                case int iVal:
                    sb.Append($"<c r=\"{cellRef}\" s=\"3\"><v>{iVal.ToString(CultureInfo.InvariantCulture)}</v></c>");
                    return;
                case long lVal:
                    sb.Append($"<c r=\"{cellRef}\" s=\"3\"><v>{lVal.ToString(CultureInfo.InvariantCulture)}</v></c>");
                    return;
                case decimal decVal:
                    sb.Append($"<c r=\"{cellRef}\" s=\"3\"><v>{decVal.ToString("0.##", CultureInfo.InvariantCulture)}</v></c>");
                    return;
                case double dblVal when !double.IsNaN(dblVal) && !double.IsInfinity(dblVal):
                    sb.Append($"<c r=\"{cellRef}\" s=\"3\"><v>{dblVal.ToString("0.##", CultureInfo.InvariantCulture)}</v></c>");
                    return;
                case float fltVal when !float.IsNaN(fltVal) && !float.IsInfinity(fltVal):
                    sb.Append($"<c r=\"{cellRef}\" s=\"3\"><v>{fltVal.ToString("0.##", CultureInfo.InvariantCulture)}</v></c>");
                    return;
                default:
                    var str = SanitizeFormulaText(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                    sb.Append($"<c r=\"{cellRef}\" s=\"2\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XmlEscape(str)}</t></is></c>");
                    return;
            }
        }

        private static string SanitizeFormulaText(string raw)
        {
            if (raw.Length == 0) return string.Empty;
            var trimmed = raw.TrimStart();
            if (raw[0] is '=' or '+' or '-' or '@' || (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@'))
            {
                return "'" + raw;
            }
            return raw;
        }

        private static string GetExcelColumnName(int zeroBasedIndex)
        {
            var dividend = zeroBasedIndex + 1;
            var columnName = string.Empty;
            while (dividend > 0)
            {
                var modulo = (dividend - 1) % 26;
                columnName = Convert.ToChar('A' + modulo) + columnName;
                dividend = (dividend - modulo) / 26;
            }
            return columnName;
        }

        private static string SanitizeSheetName(string? name, int index)
        {
            var raw = string.IsNullOrWhiteSpace(name) ? $"Sheet{index}" : name.Trim();
            foreach (var bad in new[] { '\\', '/', '?', '*', ':', '[', ']' })
            {
                raw = raw.Replace(bad, '-');
            }
            return raw.Length > 31 ? raw[..31] : raw;
        }

        private static string XmlEscape(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (var ch in value)
            {
                if (ch == '\t' || ch == '\n' || ch == '\r' || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD))
                {
                    sb.Append(ch);
                }
            }
            return SecurityElement.Escape(sb.ToString()) ?? string.Empty;
        }
    }
}

