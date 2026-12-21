using System.Linq.Expressions;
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
    public class VouchersController : Controller
    {
        private const int MaxCodeLength = 50;
        private const int MaxTitleLength = 200;
        private const int MaxDescriptionLength = 2000;
        private const decimal MaxMoneyAmount = 99_999_999.99m;
        private const long VoucherGeneralLockKey = 900_000_000L;
        private const long VoucherLockOffset = 900_000_000L;

        private readonly ApplicationDbContext _context;
        private readonly ILogger<VouchersController> _logger;

        public VouchersController(ApplicationDbContext context, ILogger<VouchersController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // GET: /Admin/Vouchers
        [HttpGet("/Admin/Vouchers")]
        public IActionResult Index()
        {
            return View("~/Areas/Admin/Views/vouchers.html");
        }

        [HttpGet("/Admin/api/Vouchers/List")]
        public async Task<IActionResult> List(
            string? search,
            string? scope = "all",
            string? status = "all",
            int page = 1,
            int pageSize = 10,
            CancellationToken cancellationToken = default,
            [FromQuery] string? filters = null)
        {
            try
            {
                page = Math.Max(1, page);
                pageSize = Math.Clamp(pageSize, 1, 100);
                var nowUtc = DateTime.UtcNow;

                var allVoucherStats = await _context.Vouchers
                    .AsNoTracking()
                    .Select(v => new
                    {
                        v.IsActive,
                        v.IsPublic,
                        v.UsedCount,
                        v.ValidFrom,
                        v.ValidUntil
                    })
                    .ToListAsync(cancellationToken);

                var kpi = new
                {
                    totalVouchers = allVoucherStats.Count,
                    activeVouchers = allVoucherStats.Count(v => v.IsActive && v.ValidFrom <= nowUtc && v.ValidUntil >= nowUtc),
                    publicVouchers = allVoucherStats.Count(v => v.IsPublic),
                    totalUsedCount = allVoucherStats.Sum(v => v.UsedCount)
                };

                var query = _context.Vouchers.AsNoTracking().AsQueryable();

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var searchExpr = AdminSmartFilterEngine.BuildSearchExpression<Voucher>(search, term =>
                    {
                        var pat = AdminSmartFilterEngine.BuildContainsLikePattern(term);
                        return v =>
                            EF.Functions.ILike(v.Code, pat, "\\") ||
                            EF.Functions.ILike(v.Title, pat, "\\") ||
                            (v.Description != null && EF.Functions.ILike(v.Description, pat, "\\"));
                    });
                    if (searchExpr != null)
                    {
                        query = query.Where(searchExpr);
                    }
                }

                if (!string.IsNullOrWhiteSpace(scope) && !scope.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    var normScope = scope.Trim().ToLowerInvariant();
                    if (normScope == "public")
                    {
                        query = query.Where(v => v.IsPublic);
                    }
                    else if (normScope == "private")
                    {
                        query = query.Where(v => !v.IsPublic);
                    }
                }

                if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    var normStatus = status.Trim().ToLowerInvariant();
                    switch (normStatus)
                    {
                        case "active":
                            query = query.Where(v => v.IsActive && v.ValidFrom <= nowUtc && v.ValidUntil >= nowUtc);
                            break;
                        case "inactive":
                            query = query.Where(v => !v.IsActive);
                            break;
                        case "expired":
                            query = query.Where(v => v.IsActive && v.ValidUntil < nowUtc);
                            break;
                        case "upcoming":
                            query = query.Where(v => v.IsActive && v.ValidFrom > nowUtc);
                            break;
                    }
                }

                var facetGroups = AdminSmartFilterEngine.ParseFacetGroups(filters);
                if (facetGroups.Count > 0)
                {
                    query = AdminSmartFilterEngine.ApplyFacetExpressions(query, facetGroups, g =>
                    {
                        switch (g.Field.ToLowerInvariant())
                        {
                            case "ispublic":
                            {
                                var boolSet = AdminSmartFilterEngine.ParseBoolSet(g);
                                if (boolSet.Count != 1) return null;
                                var expected = boolSet.First();
                                return v => v.IsPublic == expected;
                            }
                            case "status":
                            {
                                var statuses = AdminSmartFilterEngine.ParseLowerStringValues(g);
                                if (statuses.Count == 0) return null;
                                var exprs = new List<Expression<Func<Voucher, bool>>>();
                                foreach (var st in statuses)
                                {
                                    switch (st)
                                    {
                                        case "active":
                                            exprs.Add(v => v.IsActive && v.ValidFrom <= nowUtc && v.ValidUntil >= nowUtc);
                                            break;
                                        case "upcoming":
                                            exprs.Add(v => v.IsActive && v.ValidFrom > nowUtc);
                                            break;
                                        case "expired":
                                            exprs.Add(v => v.IsActive && v.ValidUntil < nowUtc);
                                            break;
                                        case "inactive":
                                            exprs.Add(v => !v.IsActive);
                                            break;
                                    }
                                }
                                return AdminSmartFilterEngine.CombineOrExpressions(exprs);
                            }
                            case "discounttype":
                            {
                                var types = AdminSmartFilterEngine.ParseLowerStringValues(g);
                                return types.Count == 0 ? null : v => types.Contains(v.DiscountType.ToLower());
                            }
                            case "discountvalue":
                            {
                                if (!g.Min.HasValue && !g.Max.HasValue) return null;
                                var hasMin = g.Min.HasValue;
                                var hasMax = g.Max.HasValue;
                                var minVal = g.Min ?? 0m;
                                var maxVal = g.Max ?? 0m;
                                return v => (!hasMin || v.DiscountValue >= minVal) && (!hasMax || v.DiscountValue <= maxVal);
                            }
                            case "minorderamount":
                            {
                                if (!g.Min.HasValue && !g.Max.HasValue) return null;
                                var hasMin = g.Min.HasValue;
                                var hasMax = g.Max.HasValue;
                                var minVal = g.Min ?? 0m;
                                var maxVal = g.Max ?? 0m;
                                return v => (!hasMin || v.MinOrderAmount >= minVal) && (!hasMax || v.MinOrderAmount <= maxVal);
                            }
                            default:
                                return null;
                        }
                    });
                }

                var totalCount = await query.CountAsync(cancellationToken);
                var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
                if (page > totalPages)
                {
                    page = totalPages;
                }

                var pagedVouchers = await query
                    .OrderByDescending(v => v.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync(cancellationToken);

                var voucherIds = pagedVouchers.Select(v => v.Id).ToList();
                var holderStatsDict = voucherIds.Count == 0
                    ? new Dictionary<int, (int HolderCount, int WalletUsedCount)>()
                    : (await _context.UserVouchers
                        .AsNoTracking()
                        .Where(uv => voucherIds.Contains(uv.VoucherId))
                        .GroupBy(uv => uv.VoucherId)
                        .Select(g => new
                        {
                            VoucherId = g.Key,
                            HolderCount = g.Count(),
                            WalletUsedCount = g.Count(x => x.IsUsed)
                        })
                        .ToListAsync(cancellationToken))
                        .ToDictionary(x => x.VoucherId, x => (x.HolderCount, x.WalletUsedCount));

                var items = pagedVouchers.Select(v =>
                {
                    var holderInfo = holderStatsDict.TryGetValue(v.Id, out var hi) ? hi : (0, 0);
                    string effectiveStatus;
                    if (!v.IsActive)
                    {
                        effectiveStatus = "inactive";
                    }
                    else if (v.ValidUntil < nowUtc)
                    {
                        effectiveStatus = "expired";
                    }
                    else if (v.ValidFrom > nowUtc)
                    {
                        effectiveStatus = "upcoming";
                    }
                    else
                    {
                        effectiveStatus = "active";
                    }

                    return new
                    {
                        id = v.Id,
                        code = v.Code,
                        title = v.Title,
                        description = v.Description,
                        discountType = v.DiscountType,
                        discountValue = v.DiscountValue,
                        maxDiscountAmount = v.MaxDiscountAmount,
                        minOrderAmount = v.MinOrderAmount,
                        isPublic = v.IsPublic,
                        usageLimit = v.UsageLimit,
                        usedCount = v.UsedCount,
                        validFrom = v.ValidFrom,
                        validUntil = v.ValidUntil,
                        isActive = v.IsActive,
                        createdAt = v.CreatedAt,
                        effectiveStatus,
                        isQuotaExhausted = v.UsageLimit.HasValue && v.UsedCount >= v.UsageLimit.Value,
                        holderCount = holderInfo.Item1,
                        walletUsedCount = holderInfo.Item2
                    };
                }).ToList();

                return Ok(new
                {
                    success = true,
                    items,
                    kpi,
                    page,
                    pageSize,
                    totalCount,
                    totalPages,
                    pagination = new
                    {
                        page,
                        pageSize,
                        totalItems = totalCount,
                        totalPages
                    }
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải danh sách voucher.");
                return this.ApiServerError("Không thể tải danh sách voucher.");
            }
        }

        [HttpPost("/Admin/api/Vouchers/Create")]
        public async Task<IActionResult> Create([FromBody] VoucherUpsertDto? dto, CancellationToken cancellationToken)
        {
            var validationError = NormalizeAndValidateVoucher(
                dto,
                currentUsedCount: 0,
                out var code,
                out var title,
                out var description,
                out var discountType,
                out var maxDiscountAmount,
                out var usageLimit,
                out var validFromUtc,
                out var validUntilUtc);

            if (validationError != null)
            {
                return this.ApiBadRequest(validationError);
            }

            var target = dto!;

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({VoucherGeneralLockKey})",
                    cancellationToken);

                var lowerCode = code.ToLowerInvariant();
                var duplicateExists = await _context.Vouchers
                    .AsNoTracking()
                    .AnyAsync(v => v.Code.ToLower() == lowerCode, cancellationToken);
                if (duplicateExists)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return StatusCode(StatusCodes.Status409Conflict, new
                    {
                        success = false,
                        message = $"Mã voucher \"{code}\" đã tồn tại trong hệ thống."
                    });
                }

                var voucher = new Voucher
                {
                    Code = code,
                    Title = title,
                    Description = description,
                    DiscountType = discountType,
                    DiscountValue = target.DiscountValue,
                    MaxDiscountAmount = maxDiscountAmount,
                    MinOrderAmount = target.MinOrderAmount,
                    IsPublic = target.IsPublic,
                    UsageLimit = usageLimit,
                    UsedCount = 0,
                    ValidFrom = validFromUtc,
                    ValidUntil = validUntilUtc,
                    IsActive = target.IsActive ?? true,
                    CreatedAt = DateTime.UtcNow
                };

                _context.Vouchers.Add(voucher);
                try
                {
                    await _context.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return StatusCode(StatusCodes.Status409Conflict, new
                    {
                        success = false,
                        message = $"Mã voucher \"{code}\" đã tồn tại trong hệ thống."
                    });
                }

                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = $"Đã tạo mã khuyến mãi \"{voucher.Code}\" thành công.",
                    id = voucher.Id
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tạo voucher mới.");
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể tạo mã khuyến mãi mới.");
            }
        }

        [HttpPost("/Admin/api/Vouchers/Update/{id}")]
        [HttpPut("/Admin/api/Vouchers/Update/{id}")]
        public async Task<IActionResult> Update(int id, [FromBody] VoucherUpsertDto? dto, CancellationToken cancellationToken)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã định danh voucher không hợp lệ.");
            }

            if (dto == null)
            {
                return this.ApiBadRequest("Dữ liệu gửi lên không hợp lệ.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({VoucherLockOffset + id})",
                    cancellationToken);

                var voucher = await _context.Vouchers.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
                if (voucher == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy voucher cần cập nhật.");
                }

                var validationError = NormalizeAndValidateVoucher(
                    dto,
                    currentUsedCount: voucher.UsedCount,
                    out var code,
                    out var title,
                    out var description,
                    out var discountType,
                    out var maxDiscountAmount,
                    out var usageLimit,
                    out var validFromUtc,
                    out var validUntilUtc);

                if (validationError != null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest(validationError);
                }

                var lowerCode = code.ToLowerInvariant();
                var duplicateExists = await _context.Vouchers
                    .AsNoTracking()
                    .AnyAsync(v => v.Id != id && v.Code.ToLower() == lowerCode, cancellationToken);
                if (duplicateExists)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return StatusCode(StatusCodes.Status409Conflict, new
                    {
                        success = false,
                        message = $"Mã voucher \"{code}\" đã được sử dụng bởi chương trình khác."
                    });
                }

                voucher.Code = code;
                voucher.Title = title;
                voucher.Description = description;
                voucher.DiscountType = discountType;
                voucher.DiscountValue = dto.DiscountValue;
                voucher.MaxDiscountAmount = maxDiscountAmount;
                voucher.MinOrderAmount = dto.MinOrderAmount;
                voucher.IsPublic = dto.IsPublic;
                voucher.UsageLimit = usageLimit;
                voucher.ValidFrom = validFromUtc;
                voucher.ValidUntil = validUntilUtc;
                if (dto.IsActive.HasValue)
                {
                    voucher.IsActive = dto.IsActive.Value;
                }

                try
                {
                    await _context.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return StatusCode(StatusCodes.Status409Conflict, new
                    {
                        success = false,
                        message = $"Mã voucher \"{code}\" đã tồn tại trong hệ thống."
                    });
                }

                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = $"Đã cập nhật voucher \"{voucher.Code}\" thành công.",
                    id = voucher.Id
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể cập nhật voucher {VoucherId}.", id);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể cập nhật thông tin voucher.");
            }
        }

        [HttpPost("/Admin/api/Vouchers/ToggleActive/{id}")]
        public async Task<IActionResult> ToggleActive(int id, CancellationToken cancellationToken)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã định danh voucher không hợp lệ.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({VoucherLockOffset + id})",
                    cancellationToken);

                var voucher = await _context.Vouchers.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
                if (voucher == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy voucher.");
                }

                voucher.IsActive = !voucher.IsActive;
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    id = voucher.Id,
                    isActive = voucher.IsActive,
                    message = voucher.IsActive
                        ? $"Đã kích hoạt lại voucher \"{voucher.Code}\"."
                        : $"Đã tạm ngưng hoạt động voucher \"{voucher.Code}\"."
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể bật/tắt voucher {VoucherId}.", id);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể thay đổi trạng thái hoạt động của voucher.");
            }
        }

        [HttpPost("/Admin/api/Vouchers/Delete/{id}")]
        [HttpDelete("/Admin/api/Vouchers/Delete/{id}")]
        public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã định danh voucher không hợp lệ.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({VoucherLockOffset + id})",
                    cancellationToken);

                var voucher = await _context.Vouchers.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
                if (voucher == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy voucher cần xóa.");
                }

                var hasUsedUserVoucher = await _context.UserVouchers
                    .AsNoTracking()
                    .AnyAsync(uv => uv.VoucherId == id && uv.IsUsed, cancellationToken);

                var hasPaymentRef = await (
                    from p in _context.Payments.AsNoTracking()
                    join uv in _context.UserVouchers.AsNoTracking() on p.UserVoucherId equals uv.Id
                    where uv.VoucherId == id
                    select p.Id
                ).AnyAsync(cancellationToken);

                if (voucher.UsedCount > 0 || hasUsedUserVoucher || hasPaymentRef)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest(
                        $"Voucher \"{voucher.Code}\" đã phát sinh lượt sử dụng hoặc gắn với giao dịch thanh toán nên không thể xóa. Vui lòng bấm \"Tạm ngưng\" (Ngừng hoạt động) thay vì xóa.");
                }

                var unusedHolders = await _context.UserVouchers
                    .Where(uv => uv.VoucherId == id)
                    .ToListAsync(cancellationToken);

                if (unusedHolders.Count > 0)
                {
                    _context.UserVouchers.RemoveRange(unusedHolders);
                }

                _context.Vouchers.Remove(voucher);
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = $"Đã xóa voucher \"{voucher.Code}\" (cùng {unusedHolders.Count} bản ghi ví chưa sử dụng)."
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể xóa voucher {VoucherId}.", id);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể xóa voucher.");
            }
        }

        [HttpGet("/Admin/api/Vouchers/{id}/Holders")]
        public async Task<IActionResult> Holders(int id, string? search, CancellationToken cancellationToken)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã định danh voucher không hợp lệ.");
            }

            try
            {
                var voucher = await _context.Vouchers
                    .AsNoTracking()
                    .Where(v => v.Id == id)
                    .Select(v => new
                    {
                        v.Id,
                        v.Code,
                        v.Title,
                        v.IsPublic,
                        v.IsActive,
                        v.ValidFrom,
                        v.ValidUntil,
                        v.UsageLimit,
                        v.UsedCount
                    })
                    .FirstOrDefaultAsync(cancellationToken);

                if (voucher == null)
                {
                    return this.ApiNotFound("Không tìm thấy voucher.");
                }

                var baseQuery =
                    from uv in _context.UserVouchers.AsNoTracking()
                    join u in _context.Users.AsNoTracking() on uv.UserId equals u.Id
                    where uv.VoucherId == id
                    select new
                    {
                        userVoucherId = uv.Id,
                        userId = u.Id,
                        fullName = u.FullName,
                        email = u.Email,
                        phoneNumber = u.PhoneNumber,
                        assignedAt = uv.AssignedAt,
                        expiresAt = uv.ExpiresAt,
                        isUsed = uv.IsUsed,
                        usedAt = uv.UsedAt
                    };

                var totalHolders = await baseQuery.CountAsync(cancellationToken);
                var usedHolders = await baseQuery.CountAsync(x => x.isUsed, cancellationToken);

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var term = search.Trim().ToLower();
                    baseQuery = baseQuery.Where(x =>
                        x.fullName.ToLower().Contains(term) ||
                        x.email.ToLower().Contains(term) ||
                        (x.phoneNumber != null && x.phoneNumber.ToLower().Contains(term)));
                }

                var items = await baseQuery
                    .OrderByDescending(x => x.assignedAt)
                    .ThenByDescending(x => x.userVoucherId)
                    .Take(300)
                    .ToListAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    voucher,
                    totalHolders,
                    usedHolders,
                    items
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tải danh sách học viên sở hữu voucher {VoucherId}.", id);
                return this.ApiServerError("Không thể tải danh sách học viên sở hữu voucher.");
            }
        }

        [HttpGet("/Admin/api/Vouchers/LookupStudents")]
        public async Task<IActionResult> LookupStudents(
            string? search,
            int? voucherId,
            CancellationToken cancellationToken)
        {
            try
            {
                var query = _context.Users
                    .AsNoTracking()
                    .Where(u => u.Role == "student" && u.IsActive);

                var totalActiveStudents = await query.CountAsync(cancellationToken);

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var term = search.Trim().ToLower();
                    query = query.Where(u =>
                        u.FullName.ToLower().Contains(term) ||
                        u.Email.ToLower().Contains(term) ||
                        (u.PhoneNumber != null && u.PhoneNumber.ToLower().Contains(term)));
                }

                var students = await query
                    .OrderBy(u => u.FullName)
                    .ThenBy(u => u.Id)
                    .Take(100)
                    .Select(u => new
                    {
                        u.Id,
                        u.FullName,
                        u.Email,
                        u.PhoneNumber
                    })
                    .ToListAsync(cancellationToken);

                HashSet<int> assignedUserIds = [];
                if (voucherId.HasValue && voucherId.Value > 0 && students.Count > 0)
                {
                    var sids = students.Select(s => s.Id).ToList();
                    var existing = await _context.UserVouchers
                        .AsNoTracking()
                        .Where(uv => uv.VoucherId == voucherId.Value && sids.Contains(uv.UserId))
                        .Select(uv => uv.UserId)
                        .ToListAsync(cancellationToken);
                    assignedUserIds = existing.ToHashSet();
                }

                var items = students.Select(s => new
                {
                    id = s.Id,
                    fullName = s.FullName,
                    email = s.Email,
                    phoneNumber = s.PhoneNumber,
                    alreadyAssigned = assignedUserIds.Contains(s.Id)
                }).ToList();

                return Ok(new
                {
                    success = true,
                    totalActiveStudents,
                    items
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tra cứu học viên để phát voucher.");
                return this.ApiServerError("Không thể tra cứu danh sách học viên.");
            }
        }

        [HttpPost("/Admin/api/Vouchers/{id}/Assign")]
        public async Task<IActionResult> Assign(int id, [FromBody] VoucherAssignDto? dto, CancellationToken cancellationToken)
        {
            if (id <= 0)
            {
                return this.ApiBadRequest("Mã định danh voucher không hợp lệ.");
            }

            if (dto == null)
            {
                return this.ApiBadRequest("Dữ liệu cấp phát voucher không hợp lệ.");
            }

            var requestedIds = (dto.StudentIds ?? [])
                .Where(sid => sid > 0)
                .Distinct()
                .ToList();

            if (!dto.AssignAllActive && requestedIds.Count == 0)
            {
                return this.ApiBadRequest("Vui lòng chọn ít nhất một học viên hoặc bật tùy chọn phát cho toàn bộ học viên đang hoạt động.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({VoucherLockOffset + id})",
                    cancellationToken);

                var voucher = await _context.Vouchers
                    .AsNoTracking()
                    .FirstOrDefaultAsync(v => v.Id == id, cancellationToken);

                if (voucher == null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiNotFound("Không tìm thấy voucher cần phát.");
                }

                var nowUtc = DateTime.UtcNow;
                var voucherValidUntilUtc = NormalizeToUtc(voucher.ValidUntil);

                if (voucherValidUntilUtc <= nowUtc)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest($"Voucher \"{voucher.Code}\" đã hết hạn sử dụng nên không thể phát thêm cho học viên.");
                }

                DateTime effectiveExpiresAtUtc;
                if (dto.ExpiresAt.HasValue)
                {
                    effectiveExpiresAtUtc = NormalizeToUtc(dto.ExpiresAt.Value);
                    if (effectiveExpiresAtUtc <= nowUtc)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Hạn dùng trong ví phải lớn hơn thời điểm hiện tại.");
                    }

                    if (effectiveExpiresAtUtc > voucherValidUntilUtc)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        return this.ApiBadRequest("Hạn dùng trong ví không được vượt quá ngày hết hạn chung của voucher.");
                    }
                }
                else
                {
                    effectiveExpiresAtUtc = voucherValidUntilUtc;
                }

                List<int> targetStudentIds;
                if (dto.AssignAllActive)
                {
                    targetStudentIds = await _context.Users
                        .AsNoTracking()
                        .Where(u => u.Role == "student" && u.IsActive)
                        .OrderBy(u => u.Id)
                        .Select(u => u.Id)
                        .ToListAsync(cancellationToken);
                }
                else
                {
                    targetStudentIds = await _context.Users
                        .AsNoTracking()
                        .Where(u => u.Role == "student" && u.IsActive && requestedIds.Contains(u.Id))
                        .OrderBy(u => u.Id)
                        .Select(u => u.Id)
                        .ToListAsync(cancellationToken);
                }

                if (targetStudentIds.Count == 0)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return this.ApiBadRequest("Không tìm thấy học viên đang hoạt động nào phù hợp để phát voucher.");
                }

                var existingHolderIds = (await _context.UserVouchers
                    .AsNoTracking()
                    .Where(uv => uv.VoucherId == id && targetStudentIds.Contains(uv.UserId))
                    .Select(uv => uv.UserId)
                    .ToListAsync(cancellationToken))
                    .ToHashSet();

                var newRows = new List<UserVoucher>();
                foreach (var sid in targetStudentIds)
                {
                    if (existingHolderIds.Contains(sid))
                    {
                        continue;
                    }

                    newRows.Add(new UserVoucher
                    {
                        UserId = sid,
                        VoucherId = id,
                        AssignedAt = nowUtc,
                        ExpiresAt = effectiveExpiresAtUtc,
                        IsUsed = false,
                        UsedAt = null
                    });
                }

                if (newRows.Count > 0)
                {
                    _context.UserVouchers.AddRange(newRows);
                    await _context.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);

                var assignedCount = newRows.Count;
                var skippedCount = targetStudentIds.Count - assignedCount;

                var message = assignedCount > 0
                    ? (skippedCount > 0
                        ? $"Đã phát voucher \"{voucher.Code}\" cho {assignedCount} học viên mới (bỏ qua {skippedCount} học viên đã có trong ví)."
                        : $"Đã phát voucher \"{voucher.Code}\" thành công cho {assignedCount} học viên.")
                    : $"Tất cả {skippedCount} học viên được chọn đều đã có sẵn voucher \"{voucher.Code}\" trong ví.";

                return Ok(new
                {
                    success = true,
                    assignedCount,
                    skippedCount,
                    totalTargeted = targetStudentIds.Count,
                    message
                });
            }
            catch (OperationCanceledException)
            {
                return this.ApiCancelled();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể cấp phát voucher {VoucherId} cho học viên.", id);
                await transaction.RollbackAsync(CancellationToken.None);
                return this.ApiServerError("Không thể cấp phát voucher cho học viên.");
            }
        }

        private static string? NormalizeAndValidateVoucher(
            VoucherUpsertDto? dto,
            int currentUsedCount,
            out string code,
            out string title,
            out string? description,
            out string discountType,
            out decimal? maxDiscountAmount,
            out int? usageLimit,
            out DateTime validFromUtc,
            out DateTime validUntilUtc)
        {
            code = string.Empty;
            title = string.Empty;
            description = null;
            discountType = "percentage";
            maxDiscountAmount = null;
            usageLimit = null;
            validFromUtc = DateTime.UtcNow;
            validUntilUtc = DateTime.UtcNow;

            if (dto == null)
            {
                return "Dữ liệu gửi lên không hợp lệ.";
            }

            code = (dto.Code ?? string.Empty).Trim().ToUpperInvariant();
            if (code.Length < 2 || code.Length > MaxCodeLength)
            {
                return $"Mã voucher phải có độ dài từ 2 đến {MaxCodeLength} ký tự.";
            }

            if (!code.All(ch => (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_'))
            {
                return "Mã voucher chỉ được chứa chữ cái không dấu (A-Z), chữ số (0-9), dấu gạch ngang (-) hoặc gạch dưới (_).";
            }

            title = (dto.Title ?? string.Empty).Trim();
            if (title.Length == 0 || title.Length > MaxTitleLength)
            {
                return $"Tên chương trình khuyến mãi phải từ 1 đến {MaxTitleLength} ký tự.";
            }

            description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim();
            if (description != null && description.Length > MaxDescriptionLength)
            {
                return $"Mô tả voucher không được vượt quá {MaxDescriptionLength} ký tự.";
            }

            discountType = (dto.DiscountType ?? string.Empty).Trim().ToLowerInvariant();
            if (discountType is not ("percentage" or "fixed_amount"))
            {
                return "Loại giảm giá không hợp lệ (chỉ chấp nhận 'percentage' hoặc 'fixed_amount').";
            }

            if (dto.DiscountValue <= 0 || dto.DiscountValue > MaxMoneyAmount)
            {
                return "Giá trị giảm giá phải lớn hơn 0.";
            }

            if (discountType == "percentage" && dto.DiscountValue > 100m)
            {
                return "Mức giảm theo phần trăm (%) không được vượt quá 100%.";
            }

            if (dto.MaxDiscountAmount.HasValue)
            {
                if (dto.MaxDiscountAmount.Value < 0m || dto.MaxDiscountAmount.Value > MaxMoneyAmount)
                {
                    return "Mức giảm tối đa không được nhỏ hơn 0.";
                }

                maxDiscountAmount = discountType == "percentage"
                    ? (dto.MaxDiscountAmount.Value == 0m ? null : dto.MaxDiscountAmount.Value)
                    : null;
            }

            if (dto.MinOrderAmount < 0m || dto.MinOrderAmount > MaxMoneyAmount)
            {
                return "Giá trị đơn hàng tối thiểu phải lớn hơn hoặc bằng 0.";
            }

            if (dto.UsageLimit.HasValue)
            {
                if (dto.UsageLimit.Value <= 0)
                {
                    return "Giới hạn tổng lượt sử dụng phải lớn hơn 0 (hoặc để trống nếu không giới hạn).";
                }

                if (dto.UsageLimit.Value < currentUsedCount)
                {
                    return $"Giới hạn lượt sử dụng ({dto.UsageLimit.Value}) không được nhỏ hơn số lượt đã dùng ({currentUsedCount}).";
                }

                usageLimit = dto.UsageLimit.Value;
            }

            if (!dto.ValidFrom.HasValue || !dto.ValidUntil.HasValue)
            {
                return "Vui lòng nhập đầy đủ thời gian bắt đầu và kết thúc hiệu lực của voucher.";
            }

            validFromUtc = NormalizeToUtc(dto.ValidFrom.Value);
            validUntilUtc = NormalizeToUtc(dto.ValidUntil.Value);

            if (validUntilUtc <= validFromUtc)
            {
                return "Thời điểm kết thúc hiệu lực phải sau thời điểm bắt đầu.";
            }

            return null;
        }

        private static DateTime NormalizeToUtc(DateTime value)
        {
            return value.Kind switch
            {
                DateTimeKind.Utc => value,
                DateTimeKind.Local => value.ToUniversalTime(),
                _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
            };
        }

        public class VoucherUpsertDto
        {
            public string? Code { get; set; }
            public string? Title { get; set; }
            public string? Description { get; set; }
            public string? DiscountType { get; set; }
            public decimal DiscountValue { get; set; }
            public decimal? MaxDiscountAmount { get; set; }
            public decimal MinOrderAmount { get; set; } = 0m;
            public bool IsPublic { get; set; } = false;
            public int? UsageLimit { get; set; }
            public DateTime? ValidFrom { get; set; }
            public DateTime? ValidUntil { get; set; }
            public bool? IsActive { get; set; }
        }

        public class VoucherAssignDto
        {
            public List<int>? StudentIds { get; set; }
            public bool AssignAllActive { get; set; }
            public DateTime? ExpiresAt { get; set; }
        }
    }
}
