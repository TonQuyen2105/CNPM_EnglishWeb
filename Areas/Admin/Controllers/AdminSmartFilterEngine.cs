using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;

namespace CNPM_EnglishLearning.Areas.Admin.Controllers
{
    public sealed class SmartSearchBranch
    {
        public SmartSearchBranch(IReadOnlyList<string> include, IReadOnlyList<string> exclude)
        {
            Include = include;
            Exclude = exclude;
        }

        public IReadOnlyList<string> Include { get; }
        public IReadOnlyList<string> Exclude { get; }
    }

    public sealed class AdminFacetFilterGroupDto
    {
        public string Field { get; set; } = string.Empty;
        public string Join { get; set; } = "and";
        public List<string>? Values { get; set; }
        public decimal? Min { get; set; }
        public decimal? Max { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
    }

    internal static class AdminSmartFilterEngine
    {
        private const int MaxSearchLength = 512;
        private const int MaxSearchBranches = 8;
        private const int MaxTermsPerBranch = 8;
        private const int MaxFacetJsonLength = 4096;
        private const int MaxFacetGroups = 10;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        /// <summary>
        /// Phân tích chuỗi tìm kiếm tự nhiên thành các nhánh OR (tách theo '|', ',' hoặc ' OR ' ngoài ngoặc kép).
        /// Trong mỗi nhánh: từ bắt đầu bằng '-' là loại trừ (NOT), các từ còn lại bắt buộc (AND).
        /// </summary>
        public static IReadOnlyList<SmartSearchBranch> ParseSearchQuery(string? rawSearch)
        {
            if (string.IsNullOrWhiteSpace(rawSearch))
            {
                return Array.Empty<SmartSearchBranch>();
            }

            var input = rawSearch.Trim();
            if (input.Length > MaxSearchLength)
            {
                input = input[..MaxSearchLength];
            }

            var rawBranches = SplitOrBranches(input);
            var branches = new List<SmartSearchBranch>(Math.Min(rawBranches.Count, MaxSearchBranches));

            foreach (var rawBranch in rawBranches)
            {
                if (branches.Count >= MaxSearchBranches)
                {
                    break;
                }

                var include = new List<string>();
                var exclude = new List<string>();
                var tokens = TokenizeBranch(rawBranch);

                foreach (var token in tokens)
                {
                    if (include.Count + exclude.Count >= MaxTermsPerBranch)
                    {
                        break;
                    }

                    if (token.IsExclude)
                    {
                        exclude.Add(token.Text);
                    }
                    else
                    {
                        include.Add(token.Text);
                    }
                }

                if (include.Count > 0 || exclude.Count > 0)
                {
                    branches.Add(new SmartSearchBranch(include, exclude));
                }
            }

            return branches;
        }

        private static List<string> SplitOrBranches(string input)
        {
            var result = new List<string>();
            var sb = new StringBuilder(input.Length);
            var inQuotes = false;

            for (var i = 0; i < input.Length; i++)
            {
                var ch = input[i];
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    sb.Append(ch);
                    continue;
                }

                if (!inQuotes)
                {
                    if (ch is '|' or ',')
                    {
                        var seg = sb.ToString().Trim();
                        if (seg.Length > 0) result.Add(seg);
                        sb.Clear();
                        continue;
                    }

                    // Khớp từ khóa độc lập " OR " (không phân biệt hoa/thường, có khoảng trắng hai bên)
                    if (i + 3 < input.Length
                        && char.IsWhiteSpace(input[i])
                        && (input[i + 1] == 'o' || input[i + 1] == 'O')
                        && (input[i + 2] == 'r' || input[i + 2] == 'R')
                        && char.IsWhiteSpace(input[i + 3]))
                    {
                        var seg = sb.ToString().Trim();
                        if (seg.Length > 0) result.Add(seg);
                        sb.Clear();
                        i += 3;
                        while (i + 1 < input.Length && char.IsWhiteSpace(input[i + 1]))
                        {
                            i++;
                        }
                        continue;
                    }
                }

                sb.Append(ch);
            }

            var tail = sb.ToString().Trim();
            if (tail.Length > 0)
            {
                result.Add(tail);
            }

            return result;
        }

        private static List<(bool IsExclude, string Text)> TokenizeBranch(string branch)
        {
            var tokens = new List<(bool IsExclude, string Text)>();
            var i = 0;
            var n = branch.Length;

            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(branch[i])) i++;
                if (i >= n) break;

                var isExclude = false;
                if (branch[i] == '-' && i + 1 < n && !char.IsWhiteSpace(branch[i + 1]))
                {
                    isExclude = true;
                    i++;
                }

                string text;
                if (i < n && branch[i] == '"')
                {
                    i++;
                    var start = i;
                    while (i < n && branch[i] != '"') i++;
                    text = branch[start..i].Trim();
                    if (i < n && branch[i] == '"') i++;
                }
                else
                {
                    var start = i;
                    while (i < n && !char.IsWhiteSpace(branch[i])) i++;
                    text = branch[start..i].Trim();
                }

                if (text.Length > 0)
                {
                    tokens.Add((isExclude, text));
                }
            }

            return tokens;
        }

        public static Expression<Func<T, bool>>? BuildSearchExpression<T>(
            string? rawSearch,
            Func<string, Expression<Func<T, bool>>> termMatcher)
        {
            var branches = ParseSearchQuery(rawSearch);
            if (branches.Count == 0)
            {
                return null;
            }

            var param = Expression.Parameter(typeof(T), "x");
            Expression? combinedOr = null;

            foreach (var branch in branches)
            {
                Expression? branchAnd = null;

                foreach (var incTerm in branch.Include)
                {
                    var expr = termMatcher(incTerm);
                    var rebound = ParameterReplaceVisitor.Replace(expr.Body, expr.Parameters[0], param);
                    branchAnd = branchAnd == null ? rebound : Expression.AndAlso(branchAnd, rebound);
                }

                foreach (var excTerm in branch.Exclude)
                {
                    var expr = termMatcher(excTerm);
                    var rebound = ParameterReplaceVisitor.Replace(expr.Body, expr.Parameters[0], param);
                    var negated = Expression.Not(rebound);
                    branchAnd = branchAnd == null ? negated : Expression.AndAlso(branchAnd, negated);
                }

                if (branchAnd != null)
                {
                    combinedOr = combinedOr == null ? branchAnd : Expression.OrElse(combinedOr, branchAnd);
                }
            }

            return combinedOr == null ? null : Expression.Lambda<Func<T, bool>>(combinedOr, param);
        }

        public static bool MatchesSearchMemory<T>(
            T item,
            string? rawSearch,
            Func<T, string, bool> termMatcher)
        {
            var branches = ParseSearchQuery(rawSearch);
            if (branches.Count == 0)
            {
                return true;
            }

            foreach (var branch in branches)
            {
                var ok = true;
                for (var i = 0; i < branch.Include.Count; i++)
                {
                    if (!termMatcher(item, branch.Include[i]))
                    {
                        ok = false;
                        break;
                    }
                }

                if (!ok) continue;

                for (var i = 0; i < branch.Exclude.Count; i++)
                {
                    if (termMatcher(item, branch.Exclude[i]))
                    {
                        ok = false;
                        break;
                    }
                }

                if (ok) return true;
            }

            return false;
        }

        public static IReadOnlyList<AdminFacetFilterGroupDto> ParseFacetGroups(string? filtersJson)
        {
            if (string.IsNullOrWhiteSpace(filtersJson) || filtersJson.Length > MaxFacetJsonLength)
            {
                return Array.Empty<AdminFacetFilterGroupDto>();
            }

            List<AdminFacetFilterGroupDto>? raw;
            try
            {
                raw = JsonSerializer.Deserialize<List<AdminFacetFilterGroupDto>>(filtersJson, JsonOptions);
            }
            catch
            {
                return Array.Empty<AdminFacetFilterGroupDto>();
            }

            if (raw == null || raw.Count == 0)
            {
                return Array.Empty<AdminFacetFilterGroupDto>();
            }

            var result = new List<AdminFacetFilterGroupDto>(Math.Min(raw.Count, MaxFacetGroups));
            foreach (var item in raw)
            {
                if (result.Count >= MaxFacetGroups)
                {
                    break;
                }

                if (item == null) continue;
                var field = (item.Field ?? string.Empty).Trim();
                if (field.Length == 0) continue;

                List<string>? cleanValues = null;
                if (item.Values != null && item.Values.Count > 0)
                {
                    cleanValues = item.Values
                        .Where(v => !string.IsNullOrWhiteSpace(v))
                        .Select(v => v.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (cleanValues.Count == 0) cleanValues = null;
                }

                var from = string.IsNullOrWhiteSpace(item.From) ? null : item.From.Trim();
                var to = string.IsNullOrWhiteSpace(item.To) ? null : item.To.Trim();

                if (cleanValues == null && !item.Min.HasValue && !item.Max.HasValue && from == null && to == null)
                {
                    continue;
                }

                var join = string.Equals((item.Join ?? string.Empty).Trim(), "or", StringComparison.OrdinalIgnoreCase)
                    ? "or"
                    : "and";

                result.Add(new AdminFacetFilterGroupDto
                {
                    Field = field,
                    Join = result.Count == 0 ? "and" : join,
                    Values = cleanValues,
                    Min = item.Min,
                    Max = item.Max,
                    From = from,
                    To = to
                });
            }

            return result;
        }

        /// <summary>
        /// Áp dụng các nhóm Facet theo độ ưu tiên chuẩn toán học: AND kết chặt hơn OR
        /// tức (G1 AND G2) OR (G3 AND G4).
        /// </summary>
        public static IQueryable<T> ApplyFacetExpressions<T>(
            IQueryable<T> query,
            IReadOnlyList<AdminFacetFilterGroupDto> groups,
            Func<AdminFacetFilterGroupDto, Expression<Func<T, bool>>?> builder)
        {
            if (groups.Count == 0)
            {
                return query;
            }

            var orGroups = new List<List<Expression<Func<T, bool>>>>();
            var currentAndGroup = new List<Expression<Func<T, bool>>>();
            var splitOr = false;

            foreach (var g in groups)
            {
                if (string.Equals(g.Join, "or", StringComparison.OrdinalIgnoreCase))
                {
                    splitOr = true;
                }

                var expr = builder(g);
                if (expr == null) continue;

                if (currentAndGroup.Count > 0 && splitOr)
                {
                    orGroups.Add(currentAndGroup);
                    currentAndGroup = new List<Expression<Func<T, bool>>>();
                }

                splitOr = false;
                currentAndGroup.Add(expr);
            }

            if (currentAndGroup.Count > 0)
            {
                orGroups.Add(currentAndGroup);
            }

            if (orGroups.Count == 0)
            {
                return query;
            }

            var param = Expression.Parameter(typeof(T), "x");
            Expression? combinedOr = null;

            foreach (var andGroup in orGroups)
            {
                Expression? combinedAnd = null;
                foreach (var expr in andGroup)
                {
                    var rebound = ParameterReplaceVisitor.Replace(expr.Body, expr.Parameters[0], param);
                    combinedAnd = combinedAnd == null ? rebound : Expression.AndAlso(combinedAnd, rebound);
                }

                if (combinedAnd != null)
                {
                    combinedOr = combinedOr == null ? combinedAnd : Expression.OrElse(combinedOr, combinedAnd);
                }
            }

            if (combinedOr == null)
            {
                return query;
            }

            return query.Where(Expression.Lambda<Func<T, bool>>(combinedOr, param));
        }

        public static IEnumerable<T> ApplyFacetMemory<T>(
            IEnumerable<T> source,
            IReadOnlyList<AdminFacetFilterGroupDto> groups,
            Func<AdminFacetFilterGroupDto, Func<T, bool>?> builder)
        {
            if (groups.Count == 0)
            {
                return source;
            }

            var orGroups = new List<List<Func<T, bool>>>();
            var currentAndGroup = new List<Func<T, bool>>();
            var splitOr = false;

            foreach (var g in groups)
            {
                if (string.Equals(g.Join, "or", StringComparison.OrdinalIgnoreCase))
                {
                    splitOr = true;
                }

                var pred = builder(g);
                if (pred == null) continue;

                if (currentAndGroup.Count > 0 && splitOr)
                {
                    orGroups.Add(currentAndGroup);
                    currentAndGroup = new List<Func<T, bool>>();
                }

                splitOr = false;
                currentAndGroup.Add(pred);
            }

            if (currentAndGroup.Count > 0)
            {
                orGroups.Add(currentAndGroup);
            }

            if (orGroups.Count == 0)
            {
                return source;
            }

            return source.Where(item => orGroups.Any(andGroup => andGroup.All(pred => pred(item))));
        }

        public static Expression<Func<T, bool>>? CombineOrExpressions<T>(
            IReadOnlyList<Expression<Func<T, bool>>> expressions)
        {
            if (expressions.Count == 0) return null;
            if (expressions.Count == 1) return expressions[0];

            var param = Expression.Parameter(typeof(T), "x");
            Expression? combined = null;

            foreach (var expr in expressions)
            {
                var rebound = ParameterReplaceVisitor.Replace(expr.Body, expr.Parameters[0], param);
                combined = combined == null ? rebound : Expression.OrElse(combined, rebound);
            }

            return combined == null ? null : Expression.Lambda<Func<T, bool>>(combined, param);
        }

        public static string BuildContainsLikePattern(string term)
        {
            return AdminCoreHelpers.BuildContainsLikePattern(term.Trim());
        }

        public static List<int> ParseIntValues(AdminFacetFilterGroupDto group)
        {
            var list = new List<int>();
            if (group.Values == null) return list;

            foreach (var raw in group.Values)
            {
                if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
                {
                    list.Add(val);
                }
            }

            return list;
        }

        public static List<string> ParseLowerStringValues(AdminFacetFilterGroupDto group)
        {
            if (group.Values == null || group.Values.Count == 0)
            {
                return new List<string>();
            }

            return group.Values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToLowerInvariant())
                .Distinct()
                .ToList();
        }

        public static HashSet<bool> ParseBoolSet(AdminFacetFilterGroupDto group)
        {
            var set = new HashSet<bool>();
            if (group.Values == null) return set;

            foreach (var raw in group.Values)
            {
                switch (raw.Trim().ToLowerInvariant())
                {
                    case "true":
                    case "1":
                    case "yes":
                    case "active":
                    case "published":
                    case "public":
                    case "verified":
                        set.Add(true);
                        break;
                    case "false":
                    case "0":
                    case "no":
                    case "inactive":
                    case "locked":
                    case "unpublished":
                    case "draft":
                    case "private":
                    case "unverified":
                    case "pending":
                        set.Add(false);
                        break;
                }
            }

            return set;
        }

        public static bool TryParseDate(string? raw, out DateOnly date)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                date = default;
                return false;
            }

            var trimmed = raw.Trim();
            if (DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                && date.Year is >= 1900 and <= 9998)
            {
                return true;
            }

            if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                && dt.Year is >= 1900 and <= 9998)
            {
                date = DateOnly.FromDateTime(dt);
                return true;
            }

            date = default;
            return false;
        }

        public static (DateTime UtcStart, DateTime UtcEnd) GetVnDayUtcBounds(DateOnly vnDate)
        {
            var utcStart = DateTime.SpecifyKind(vnDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc).AddHours(-7);
            return (utcStart, utcStart.AddDays(1));
        }

        public static (DateTime DayStart, DateTime DayEnd) GetLocalDayBounds(DateOnly date)
        {
            var start = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
            return (start, start.AddDays(1));
        }

        public static DateOnly ToVnDate(DateTime dt)
        {
            var vn = dt.Kind switch
            {
                DateTimeKind.Utc => dt.AddHours(7),
                DateTimeKind.Local => dt.ToUniversalTime().AddHours(7),
                _ => dt
            };
            return DateOnly.FromDateTime(vn);
        }

        private sealed class ParameterReplaceVisitor : ExpressionVisitor
        {
            private readonly ParameterExpression _from;
            private readonly ParameterExpression _to;

            private ParameterReplaceVisitor(ParameterExpression from, ParameterExpression to)
            {
                _from = from;
                _to = to;
            }

            public static Expression Replace(Expression body, ParameterExpression from, ParameterExpression to)
            {
                return new ParameterReplaceVisitor(from, to).Visit(body)!;
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                return ReferenceEquals(node, _from) ? _to : base.VisitParameter(node);
            }
        }
    }
}
