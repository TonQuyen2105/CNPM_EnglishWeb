using System.IO.Compression;
using CNPM_EnglishLearning.Areas.Admin.Controllers;
using CNPM_EnglishLearning.Services.Auth;
using CNPM_EnglishLearning.Services.Interfaces;
using CNPM_EnglishLearning.Services.Implementations;
using CNPM_EnglishLearning.Data;
using CNPM_EnglishLearning.Models.Entities;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;

// Kích hoạt LegacyTimestampBehavior cho Npgsql để tương thích linh hoạt với cả UTC và Unspecified DateTime
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var migrateGradeHistory = args.Contains("--migrate-grade-history", StringComparer.Ordinal);
var migrateExamReview = args.Contains("--migrate-exam-review", StringComparer.Ordinal);
var migrateLessonClasses = args.Contains("--migrate-lesson-classes", StringComparer.Ordinal);
var seedTeacherDemo = args.Contains("--seed-teacher-demo", StringComparer.Ordinal);
var seedTeacherTest = args.Contains("--seed-teacher-test", StringComparer.Ordinal);
var inspectDatabase = args.Contains("--inspect-database", StringComparer.Ordinal);
var seedAll = args.Contains("--seed-all", StringComparer.Ordinal);
var resetTeacherPassword = args.Contains("--reset-teacher-password", StringComparer.Ordinal);
var exportLocalDb = args.Contains("--export-local-db", StringComparer.Ordinal);
var importLocalDb = args.Contains("--import-local-db", StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--seed-teacher-demo"
    && arg != "--seed-teacher-test" && arg != "--inspect-database"
    && arg != "--seed-all" && arg != "--reset-teacher-password"
    && arg != "--migrate-lesson-classes" && arg != "--migrate-exam-review"
    && arg != "--migrate-grade-history"
    && arg != "--export-local-db" && arg != "--import-local-db").ToArray());

builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

var rawDefaultConn = builder.Configuration.GetConnectionString("DefaultConnection") ?? string.Empty;
var pooledNpgsqlConn = rawDefaultConn;
if (!string.IsNullOrWhiteSpace(rawDefaultConn))
{
    try
    {
        var csb = new Npgsql.NpgsqlConnectionStringBuilder(rawDefaultConn);
        if (csb.KeepAlive == 0)
        {
            csb.KeepAlive = 30;
        }
        pooledNpgsqlConn = csb.ConnectionString;
    }
    catch
    {
        pooledNpgsqlConn = rawDefaultConn;
    }
}

builder.Services.AddDbContextPool<ApplicationDbContext>(options =>
    options.UseNpgsql(pooledNpgsqlConn));

// Add MVC services, memory cache & Brotli/Gzip response compression
builder.Services.AddControllersWithViews();
builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});
builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

// Cấu hình CORS mở cho mọi nguồn (hỗ trợ Live Server port 5500, file://, hoặc localhost:5000)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

builder.Services.AddScoped<CNPM_EnglishLearning.Services.Lessons.LessonFileStore>();
builder.Services.AddScoped<CNPM_EnglishLearning.Services.Lessons.SupabaseLessonStorage>();
builder.Services.AddHttpClient("LessonStorage", client => client.Timeout = TimeSpan.FromMinutes(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
static bool IsApiRequest(HttpRequest request) =>
    request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
    || request.Path.StartsWithSegments("/Admin/api", StringComparison.OrdinalIgnoreCase)
    || request.Headers.Accept.Any(a => a is not null && a.Contains("application/json", StringComparison.OrdinalIgnoreCase));

static void ConfigurePortalCookie(CookieAuthenticationOptions options, string cookieName)
{
    options.Cookie.Name = cookieName;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.LoginPath = "/login.html";
    options.AccessDeniedPath = "/login.html";
    options.Events.OnRedirectToLogin = context =>
    {
        if (IsApiRequest(context.Request))
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        else
            context.Response.Redirect(context.RedirectUri);

        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (IsApiRequest(context.Request))
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
        else
            context.Response.Redirect(context.RedirectUri);

        return Task.CompletedTask;
    };
}

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = PortalAuthSchemes.PortalSelector;
        options.DefaultAuthenticateScheme = PortalAuthSchemes.PortalSelector;
        options.DefaultChallengeScheme = PortalAuthSchemes.PortalSelector;
        options.DefaultForbidScheme = PortalAuthSchemes.PortalSelector;
    })
    .AddPolicyScheme(PortalAuthSchemes.PortalSelector, "Portal Cookie Selector", options =>
    {
        options.ForwardDefaultSelector = context =>
        {
            var path = context.Request.Path;

            if (path.StartsWithSegments("/Admin", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/Areas/Admin", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/api/admin", StringComparison.OrdinalIgnoreCase))
                return PortalAuthSchemes.AdminCookie;

            if (path.StartsWithSegments("/Teacher", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/Areas/Teacher", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/api/teacher", StringComparison.OrdinalIgnoreCase))
                return PortalAuthSchemes.TeacherCookie;

            if (path.StartsWithSegments("/Student", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/Areas/Student", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/api/v1/student", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/api/student", StringComparison.OrdinalIgnoreCase))
                return PortalAuthSchemes.StudentCookie;

            if (path.StartsWithSegments("/api/lessons", StringComparison.OrdinalIgnoreCase))
            {
                var referer = context.Request.Headers.Referer.ToString();
                if (referer.Contains("/Teacher", StringComparison.OrdinalIgnoreCase))
                    return PortalAuthSchemes.TeacherCookie;
                if (referer.Contains("/Student", StringComparison.OrdinalIgnoreCase))
                    return PortalAuthSchemes.StudentCookie;
                if (context.Request.Cookies.ContainsKey(PortalAuthSchemes.StudentCookieName))
                    return PortalAuthSchemes.StudentCookie;
                return PortalAuthSchemes.TeacherCookie;
            }

            return PortalAuthSchemes.TeacherCookie;
        };
    })
    .AddCookie(PortalAuthSchemes.AdminCookie, options => ConfigurePortalCookie(options, PortalAuthSchemes.AdminCookieName))
    .AddCookie(PortalAuthSchemes.TeacherCookie, options => ConfigurePortalCookie(options, PortalAuthSchemes.TeacherCookieName))
    .AddCookie(PortalAuthSchemes.StudentCookie, options => ConfigurePortalCookie(options, PortalAuthSchemes.StudentCookieName));

// Register HtmlViewEngine to render static .html views seamlessly alongside .cshtml
builder.Services.Configure<MvcViewOptions>(options =>
{
    options.ViewEngines.Insert(0, new HtmlViewEngine());
});

// Register application services (Dependency Injection)
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<ICourseService, CourseService>();
builder.Services.AddScoped<IExamService, ExamService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAutomaticGradingService, AutomaticGradingService>();
builder.Services.AddHostedService<AutomaticGradingWorker>();

var app = builder.Build();

if (exportLocalDb || importLocalDb)
{
    var backupFilePath = Path.Combine(app.Environment.ContentRootPath, "Database", "local_full_backup.sql");
    var activeConnStr = app.Configuration.GetConnectionString("DefaultConnection") ?? string.Empty;

    try
    {
        if (exportLocalDb)
        {
            Console.WriteLine("Đang trích xuất toàn bộ schema & dữ liệu từ DefaultConnection ra Database/local_full_backup.sql...");
            var summary = await LocalDatabaseSyncTool.ExportToSqlFileAsync(activeConnStr, backupFilePath);
            Console.WriteLine($"Xuất thành công {summary.TableCount} bảng với tổng cộng {summary.TotalRowCount:N0} dòng dữ liệu.");
            foreach (var (tableName, rowCount) in summary.TableStats)
            {
                Console.WriteLine($"  - {tableName}: {rowCount:N0} dòng");
            }
            Console.WriteLine($"File SQL: {summary.OutputPath}");
        }
        else
        {
            Console.WriteLine("Đang nạp Database/local_full_backup.sql vào PostgreSQL Local...");
            var result = await LocalDatabaseSyncTool.ImportFromSqlFileAsync(activeConnStr, backupFilePath);
            Console.WriteLine($"Nạp dữ liệu thành công vào {result.Host} / Database '{result.Database}' từ '{result.SqlFilePath}'.");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(exportLocalDb
            ? $"Lỗi khi xuất database: {ex.Message}"
            : $"Lỗi khi nạp database local: {ex.Message}");
        Environment.ExitCode = 1;
    }

    return;
}

if (migrateLessonClasses || migrateExamReview || migrateGradeHistory)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    try
    {
        var filename = migrateGradeHistory ? "20261122_grade_changes.sql" : migrateExamReview ? "20261122_exam_review.sql" : "20261122_lesson_class_scope.sql";
        var sql = await File.ReadAllTextAsync(Path.Combine(app.Environment.ContentRootPath, "Database", filename));
        await db.Database.ExecuteSqlRawAsync(sql);
        Console.WriteLine(migrateGradeHistory ? "Đã tạo lịch sử chấm và sửa điểm." : migrateExamReview ? "Đã cập nhật trạng thái duyệt đề thi." : "Đã chuyển liên kết bài giảng và lớp sang class_lessons.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Không cập nhật được schema: " + ex.GetType().Name + ". Kiểm tra kết nối hoặc chạy file SQL trong Supabase SQL Editor.");
        Environment.ExitCode = 1;
    }
    return;
}

if (seedTeacherTest || inspectDatabase)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    db.Database.SetCommandTimeout(20);
    try
    {
        await TeacherTestDataSeeder.RunAsync(db, inspectDatabase);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Không hoàn tất nhập dữ liệu; các thay đổi trong giao dịch đã được hủy.");
        Console.Error.WriteLine(ex.GetBaseException() is Npgsql.PostgresException pg
            ? $"PostgreSQL {pg.SqlState}: {pg.MessageText}"
            : ex is InvalidOperationException ? ex.Message : ex.GetBaseException().GetType().Name);
        Environment.ExitCode = 1;
    }
    return;
}

if (resetTeacherPassword)
{
    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        await TeacherPasswordReset.RunAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine(ex.Message);
        Environment.ExitCode = 1;
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Không đặt lại được mật khẩu. Kiểm tra kết nối database rồi thử lại.");
        Environment.ExitCode = 1;
    }
    return;
}

if (seedTeacherDemo || seedAll)
{
    var password = Environment.GetEnvironmentVariable("TEACHER_DEMO_PASSWORD");
    if (string.IsNullOrWhiteSpace(password) || password.Length < 12)
    {
        Console.Error.WriteLine("Đặt biến TEACHER_DEMO_PASSWORD với mật khẩu ít nhất 12 ký tự.");
        Environment.ExitCode = 1;
        return;
    }

    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    try
    {
        var inserted = seedAll
            ? await ApplicationDataSeeder.SeedAsync(db, password)
            : await TeacherDemoSeeder.SeedAsync(db, password);
        if (seedAll)
        {
            Console.WriteLine(inserted ? "Đã nhập và kiểm tra đủ 22 bảng nghiệp vụ." : "Bộ dữ liệu đã tồn tại.");
            return;
        }
        Console.WriteLine(inserted
            ? $"Đã nhập bộ dữ liệu demo Teacher. Tài khoản: {TeacherDemoSeeder.Email}"
            : $"Tài khoản {TeacherDemoSeeder.Email} đã tồn tại. Không tạo thêm dữ liệu.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Không nhập được dữ liệu demo. Giao dịch đã được hủy.");
        Console.Error.WriteLine(ex.GetBaseException() is Npgsql.PostgresException postgres
            ? $"PostgreSQL {postgres.SqlState}: {postgres.MessageText}"
            : ex.GetBaseException().GetType().Name);
        Environment.ExitCode = 1;
    }
    return;
}

// Đảm bảo schema PostgreSQL có cột phone_number trong bảng users (Student profile/register)
using (var scope = app.Services.CreateScope())
{
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Database.ExecuteSqlRaw("ALTER TABLE users ADD COLUMN IF NOT EXISTS phone_number VARCHAR(50);");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Database Migration Note] {ex.Message}");
    }
}

app.UseCors("AllowAll");

// Configure the HTTP request pipeline
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseResponseCompression();

// Uploaded files must only be served through the authorized, range-enabled media endpoint.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/App_Data", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = 404;
        return;
    }
    await next(context);
});

// Keep Teacher entry links canonical before legacy static Views can be served.
var teacherAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "/js/site.js", "/wwwroot/js/site.js",
    "/css/teacher.css", "/js/teacher.js", "/js/teacher-exams.js", "/wwwroot/js/teacher-exams.js",
    "/js/teacher-questions.js", "/wwwroot/js/teacher-questions.js", "/js/teacher-lessons.js", "/wwwroot/js/teacher-lessons.js",
    "/js/teacher-gradebook.js", "/wwwroot/js/teacher-gradebook.js", "/wwwroot/css/teacher.css", "/wwwroot/js/teacher.js"
};
var teacherPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "/dashboard.html", "/classes.html", "/class-detail.html", "/schedule.html", "/lessons.html",
    "/questions.html", "/exams.html", "/grading.html", "/results.html", "/profile.html"
};

app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var teacherPage = path.StartsWithSegments("/Teacher", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/Areas/Teacher/Views", StringComparison.OrdinalIgnoreCase);
    var teacherApi = path.StartsWithSegments("/api/teacher", StringComparison.OrdinalIgnoreCase);
    var loginPage = path.Equals(new PathString("/login.html"), StringComparison.OrdinalIgnoreCase)
        || path.Equals(new PathString("/login"), StringComparison.OrdinalIgnoreCase);
    var teacherAsset = path.Value is not null && teacherAssets.Contains(path.Value);
    if (teacherPage || teacherApi || loginPage || teacherAsset)
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = teacherAsset ? "no-cache" : "no-store";
            return Task.CompletedTask;
        });

    if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
    {
        if (path.StartsWithSegments("/Areas/Teacher/Views", StringComparison.OrdinalIgnoreCase, out var remaining)
            || path.StartsWithSegments("/Teacher/Views", StringComparison.OrdinalIgnoreCase, out remaining))
        {
            if (remaining.Value is not null && teacherPages.Contains(remaining.Value))
            {
                context.Response.Redirect("/Teacher" + remaining.Value.ToLowerInvariant() + context.Request.QueryString);
                return;
            }
        }
    }
    await next(context);
});

// Serve static files from wwwroot at root (/css/...) and with /wwwroot prefix (/wwwroot/css/...)
Action<StaticFileResponseContext> applyVersionedStaticCache = ctx =>
{
    var reqPath = ctx.Context.Request.Path.Value;
    if (ctx.Context.Request.QueryString.HasValue
        && (reqPath is null || !teacherAssets.Contains(reqPath)))
    {
        ctx.Context.Response.Headers.CacheControl = "public, max-age=86400";
    }
};

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = applyVersionedStaticCache
});
app.UseStaticFiles(new StaticFileOptions
{
    RequestPath = "/wwwroot",
    OnPrepareResponse = applyVersionedStaticCache
});

// Cho phép truy cập trực tiếp các view tĩnh trong Areas/ nếu được gọi trực tiếp qua URL
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(
        Path.Combine(builder.Environment.ContentRootPath, "Areas")),
    RequestPath = "/Areas"
});

// Phục vụ các file tĩnh ở thư mục gốc (index.html, styleguide.html)
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(builder.Environment.ContentRootPath),
    RequestPath = ""
});

// Middleware tự động bắt và phân giải chính xác mọi đường dẫn HTML trên cả 3 cổng
// (chống 100% lỗi trang trắng 404 khi học viên / giảng viên / admin chuyển trang)
app.UseMiddleware<HtmlRouteMiddleware>();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

// Middleware 1: Tự động vô hiệu hóa tức thì AdminReadCache (& class sync cooldown khi liên quan lớp/lịch/ghi danh)
// ngay sau mọi thao tác ghi dữ liệu thành công trên cả 3 cổng Admin, Teacher, Student.
app.Use(async (context, next) =>
{
    await next();

    var method = context.Request.Method;
    if ((HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method) || HttpMethods.IsPatch(method))
        && context.Response.StatusCode < 400)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/Admin/api", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/admin", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/v1/student", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/student", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/teacher", StringComparison.OrdinalIgnoreCase))
        {
            var pathVal = path.Value ?? string.Empty;
            var isReadOnlyCheck = pathVal.EndsWith("/CheckConflicts", StringComparison.OrdinalIgnoreCase)
                || pathVal.EndsWith("/CheckRoomConflicts", StringComparison.OrdinalIgnoreCase)
                || pathVal.EndsWith("/AutoPreview", StringComparison.OrdinalIgnoreCase);

            if (!isReadOnlyCheck)
            {
                AdminReadCache.BumpVersion();
                if (pathVal.Contains("class", StringComparison.OrdinalIgnoreCase)
                    || pathVal.Contains("schedule", StringComparison.OrdinalIgnoreCase)
                    || pathVal.Contains("enrollment", StringComparison.OrdinalIgnoreCase)
                    || pathVal.Contains("payment", StringComparison.OrdinalIgnoreCase)
                    || pathVal.Contains("course", StringComparison.OrdinalIgnoreCase))
                {
                    AdminCoreHelpers.InvalidateClassSyncCache();
                }
            }
        }
    }
});

// Middleware 2: Cache JSON phản hồi tự động theo _version cho toàn bộ GET /Admin/api/* (0 SQL, < 2ms khi HIT)
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method)
        && context.Request.Path.StartsWithSegments("/Admin/api", StringComparison.OrdinalIgnoreCase)
        && context.User.Identity?.IsAuthenticated == true
        && context.User.IsInRole("admin"))
    {
        var pathValue = context.Request.Path.Value ?? string.Empty;
        if (!pathValue.Contains("Export", StringComparison.OrdinalIgnoreCase)
            && !pathValue.Contains("Template", StringComparison.OrdinalIgnoreCase))
        {
            var rawQuery = (context.Request.QueryString.Value ?? string.Empty).TrimStart('?');
            var isManualRefresh = string.Equals(context.Request.Query["refresh"], "true", StringComparison.OrdinalIgnoreCase);

            if (isManualRefresh)
            {
                AdminReadCache.BumpVersion();
                AdminCoreHelpers.InvalidateClassSyncCache();
                await next();
                return;
            }

            var memoryCache = context.RequestServices.GetRequiredService<IMemoryCache>();
            var cacheKey = AdminReadCache.BuildKey("admin-api-get", pathValue.ToLowerInvariant(), rawQuery);

            if (memoryCache.TryGetValue<CachedJsonResponse>(cacheKey, out var cached) && cached is not null)
            {
                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.ContentType = cached.ContentType;
                context.Response.Headers["X-Admin-Cache"] = "HIT";
                await context.Response.Body.WriteAsync(cached.Body, context.RequestAborted);
                return;
            }

            var originalBodyStream = context.Response.Body;
            using var bufferStream = new MemoryStream();
            context.Response.Body = bufferStream;

            try
            {
                await next();
            }
            finally
            {
                context.Response.Body = originalBodyStream;
            }

            var contentType = context.Response.ContentType ?? string.Empty;
            if (context.Response.StatusCode == StatusCodes.Status200OK
                && contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase)
                && bufferStream.Length > 0
                && bufferStream.Length <= 2 * 1024 * 1024)
            {
                var bytes = bufferStream.ToArray();
                memoryCache.Set(
                    cacheKey,
                    new CachedJsonResponse(bytes, contentType),
                    new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = AdminReadCache.DefaultTtl
                    });
            }

            if (!context.Response.HasStarted)
            {
                context.Response.Headers["X-Admin-Cache"] = "MISS";
            }

            if (bufferStream.Length > 0)
            {
                bufferStream.Position = 0;
                await bufferStream.CopyToAsync(originalBodyStream, context.RequestAborted);
            }

            return;
        }
    }

    await next();
});

// Area routing for Admin, Teacher, and Student
app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}");

// Default fallback route
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Endpoint kiểm tra nhanh trạng thái dữ liệu trong ApplicationDbContext
app.MapGet("/api/db-status", (ApplicationDbContext db) =>
{
    return Results.Ok(new
    {
        status = "Success",
        message = "Đã truy vấn dữ liệu từ database.",
        users = db.Users.Count(),
        teachers = db.Teachers.Count(),
        subjects = db.Subjects.Count(),
        courses = db.Courses.Count(),
        classes = db.CourseClasses.Count(),
        enrollments = db.Enrollments.Count(),
        flashcards = db.Flashcards.Count(),
        estimatedRevenue = db.CalculateEstimatedRevenue()
    });
});

app.Run();
