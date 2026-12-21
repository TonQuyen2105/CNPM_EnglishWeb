using System.Collections;
using System.Data;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace CNPM_EnglishLearning.Data;

/// <summary>
/// Công cụ đồng bộ toàn bộ schema &amp; dữ liệu PostgreSQL (Supabase -> Local PostgreSQL) thuần Npgsql,
/// không phụ thuộc công cụ pg_dump bên ngoài.
/// </summary>
public static class LocalDatabaseSyncTool
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> PostgresReservedKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "analyse", "analyze", "and", "any", "array", "as", "asc", "asymmetric", "authorization",
        "binary", "both", "case", "cast", "check", "collate", "collation", "column", "concurrently",
        "constraint", "create", "cross", "current_catalog", "current_date", "current_role", "current_schema",
        "current_time", "current_timestamp", "current_user", "default", "deferrable", "desc", "distinct",
        "do", "else", "end", "except", "false", "fetch", "for", "foreign", "freeze", "from", "full",
        "grant", "group", "having", "ilike", "in", "initially", "inner", "intersect", "into", "is",
        "isnull", "join", "lateral", "leading", "left", "like", "limit", "localtime", "localtimestamp",
        "natural", "not", "notnull", "null", "offset", "on", "only", "or", "order", "outer", "overlaps",
        "placing", "primary", "references", "returning", "right", "select", "session_user", "similar",
        "some", "symmetric", "system_user", "table", "tablesample", "then", "to", "trailing", "true",
        "union", "unique", "user", "using", "variadic", "verbose", "when", "where", "window", "with"
    };

    private static readonly Dictionary<string, int> RootTablePriority = new(StringComparer.OrdinalIgnoreCase)
    {
        ["users"] = 1,
        ["subjects"] = 2,
        ["classrooms"] = 3,
        ["time_slots"] = 4,
        ["vouchers"] = 5,
        ["teachers"] = 10,
        ["courses"] = 11,
        ["course_classes"] = 20,
        ["user_vouchers"] = 21,
        ["lessons"] = 22,
        ["questions"] = 23,
        ["exams"] = 24,
        ["class_teachers"] = 30,
        ["class_schedules"] = 31,
        ["class_lessons"] = 32,
        ["enrollments"] = 40,
        ["payments"] = 41
    };

    public sealed record ExportSummary(int TableCount, long TotalRowCount, string OutputPath, IReadOnlyList<(string TableName, long RowCount)> TableStats);

    public sealed record ImportSummary(string Host, string Database, string SqlFilePath);

    public static async Task<ExportSummary> ExportToSqlFileAsync(
        string connectionString,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Chuỗi kết nối DefaultConnection đang để trống, không thể xuất dữ liệu.");
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Đường dẫn file SQL đầu ra không hợp lệ.", nameof(outputPath));
        }

        var fullOutputPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var csb = new NpgsqlConnectionStringBuilder(connectionString);
        if (csb.CommandTimeout < 120)
        {
            csb.CommandTimeout = 120;
        }

        await using var conn = new NpgsqlConnection(csb.ConnectionString);
        await conn.OpenAsync(cancellationToken);

        var tables = await LoadPublicTablesAsync(conn, cancellationToken);
        var columnsByTable = await LoadColumnsAsync(conn, cancellationToken);
        var constraintsByTable = await LoadConstraintsAsync(conn, cancellationToken);
        var indexesByTable = await LoadIndexesAsync(conn, cancellationToken);

        var orderedTables = TopologicalSortTables(tables, constraintsByTable);

        var sb = new StringBuilder(capacity: 256 * 1024);
        AppendHeader(sb, csb.Host ?? "unknown", csb.Database ?? "postgres", orderedTables.Count);

        var deferredForeignKeys = new List<(string TableName, TableConstraintInfo Constraint)>();
        var createdSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        sb.AppendLine("-- =====================================================================");
        sb.AppendLine("-- 1. KHỞI TẠO CẤU TRÚC BẢNG & RÀNG BUỘC (SCHEMA PUBLIC)");
        sb.AppendLine("-- =====================================================================");
        sb.AppendLine();

        foreach (var table in orderedTables)
        {
            createdSet.Add(table);
            var cols = columnsByTable.GetValueOrDefault(table) ?? [];
            var cons = constraintsByTable.GetValueOrDefault(table) ?? [];

            sb.AppendLine($"CREATE TABLE IF NOT EXISTS public.{QuoteIdent(table)} (");

            var entryLines = new List<string>(cols.Count + cons.Count);
            foreach (var col in cols)
            {
                entryLines.Add("    " + BuildColumnDdl(col));
            }

            foreach (var con in cons)
            {
                if (con.ConstraintType == "f"
                    && !string.IsNullOrEmpty(con.ReferencedTableName)
                    && !string.Equals(con.ReferencedTableName, table, StringComparison.OrdinalIgnoreCase)
                    && !createdSet.Contains(con.ReferencedTableName))
                {
                    deferredForeignKeys.Add((table, con));
                    continue;
                }

                entryLines.Add($"    CONSTRAINT {QuoteIdent(con.ConstraintName)} {con.ConstraintDefinition}");
            }

            for (var i = 0; i < entryLines.Count; i++)
            {
                var suffix = i < entryLines.Count - 1 ? "," : string.Empty;
                sb.AppendLine(entryLines[i] + suffix);
            }

            sb.AppendLine(");");
            sb.AppendLine();
        }

        if (deferredForeignKeys.Count > 0)
        {
            sb.AppendLine("-- Khóa ngoại tham chiếu chéo (nếu có)");
            foreach (var (tableName, fk) in deferredForeignKeys)
            {
                var escapedConName = fk.ConstraintName.Replace("'", "''", StringComparison.Ordinal);
                sb.AppendLine("DO $$");
                sb.AppendLine("BEGIN");
                sb.AppendLine($"    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = '{escapedConName}') THEN");
                sb.AppendLine($"        ALTER TABLE public.{QuoteIdent(tableName)} ADD CONSTRAINT {QuoteIdent(fk.ConstraintName)} {fk.ConstraintDefinition};");
                sb.AppendLine("    END IF;");
                sb.AppendLine("END $$;");
            }
            sb.AppendLine();
        }

        sb.AppendLine("-- =====================================================================");
        sb.AppendLine("-- 2. CHỈ MỤC BỔ SUNG (INDEXES)");
        sb.AppendLine("-- =====================================================================");
        foreach (var table in orderedTables)
        {
            if (!indexesByTable.TryGetValue(table, out var idxList) || idxList.Count == 0)
            {
                continue;
            }

            foreach (var idx in idxList)
            {
                sb.AppendLine(EnsureCreateIndexIfNotExists(idx.IndexDef) + ";");
            }
        }
        sb.AppendLine();

        if (orderedTables.Count > 0)
        {
            sb.AppendLine("-- =====================================================================");
            sb.AppendLine("-- 3. LÀM SẠCH DỮ LIỆU CŨ TRƯỚC KHI NẠP LẠI (IDEMPOTENT RELOAD)");
            sb.AppendLine("-- =====================================================================");
            var truncateTargets = string.Join(", ", orderedTables.AsEnumerable().Reverse().Select(t => $"public.{QuoteIdent(t)}"));
            sb.AppendLine($"TRUNCATE TABLE {truncateTargets} RESTART IDENTITY CASCADE;");
            sb.AppendLine();
        }

        sb.AppendLine("-- =====================================================================");
        sb.AppendLine("-- 4. DỮ LIỆU BẢNG THẬT (THEO THỨ TỰ KHÓA NGOẠI CHA -> CON)");
        sb.AppendLine("-- =====================================================================");
        sb.AppendLine();

        long totalRows = 0;
        var tableStats = new List<(string TableName, long RowCount)>(orderedTables.Count);

        foreach (var table in orderedTables)
        {
            var cols = (columnsByTable.GetValueOrDefault(table) ?? [])
                .Where(c => !c.IsStoredGenerated)
                .ToList();

            if (cols.Count == 0)
            {
                tableStats.Add((table, 0));
                continue;
            }

            var rowCount = await AppendTableInsertsAsync(conn, sb, table, cols, cancellationToken);
            totalRows += rowCount;
            tableStats.Add((table, rowCount));
        }

        sb.AppendLine("-- =====================================================================");
        sb.AppendLine("-- 5. ĐỒNG BỘ LẠI SEQUENCE / IDENTITY CHO MỌI BẢNG CÓ CỘT IDENTITY ID");
        sb.AppendLine("-- =====================================================================");
        foreach (var table in orderedTables)
        {
            var cols = columnsByTable.GetValueOrDefault(table) ?? [];
            var idCol = cols.FirstOrDefault(c =>
                string.Equals(c.ColumnName, "id", StringComparison.OrdinalIgnoreCase)
                && c.IsIdentityOrSerial);

            if (idCol is null)
            {
                continue;
            }

            var qualifiedLiteral = $"public.{QuoteIdent(table)}".Replace("'", "''", StringComparison.Ordinal);
            var idColIdent = QuoteIdent(idCol.ColumnName);
            var idColLiteral = idCol.ColumnName.Replace("'", "''", StringComparison.Ordinal);
            sb.AppendLine(
                $"SELECT setval(pg_get_serial_sequence('{qualifiedLiteral}', '{idColLiteral}'), COALESCE((SELECT MAX({idColIdent}) FROM public.{QuoteIdent(table)}), 1), (SELECT COUNT(*) > 0 FROM public.{QuoteIdent(table)}));");
        }

        sb.AppendLine();
        sb.AppendLine("COMMIT;");

        // Chuẩn hóa 100% CRLF và ghi UTF-8 không BOM
        var normalizedSql = NormalizeToCrLf(sb.ToString());
        await File.WriteAllTextAsync(fullOutputPath, normalizedSql, Utf8NoBom, cancellationToken);

        return new ExportSummary(orderedTables.Count, totalRows, fullOutputPath, tableStats);
    }

    public static async Task<ImportSummary> ImportFromSqlFileAsync(
        string targetConnectionString,
        string sqlFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetConnectionString))
        {
            throw new InvalidOperationException("Chuỗi kết nối DefaultConnection đang để trống.");
        }

        var csb = new NpgsqlConnectionStringBuilder(targetConnectionString);
        var host = (csb.Host ?? string.Empty).Trim();

        var isAllowedLocalHost = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase);

        if (!isAllowedLocalHost)
        {
            throw new InvalidOperationException(
                $"Chặn bảo vệ an toàn: Host kết nối hiện tại là '{host}'. Chỉ cho phép chạy --import-local-db khi Host là 'localhost' hoặc '127.0.0.1' để tuyệt đối không ghi đè nhầm lên Supabase. Vui lòng cấu hình appsettings.Local.json trỏ về PostgreSQL Local trước.");
        }

        var fullSqlPath = Path.GetFullPath(sqlFilePath);
        if (!File.Exists(fullSqlPath))
        {
            throw new FileNotFoundException(
                $"Không tìm thấy file backup SQL tại '{fullSqlPath}'. Hãy chạy 'dotnet run -- --export-local-db' trước.",
                fullSqlPath);
        }

        var rawSql = await File.ReadAllTextAsync(fullSqlPath, Encoding.UTF8, cancellationToken);
        if (string.IsNullOrWhiteSpace(rawSql))
        {
            throw new InvalidOperationException("File SQL backup đang rỗng, không thể nạp dữ liệu.");
        }

        // Bỏ BEGIN;/COMMIT; bao ngoài (nếu có) vì toàn bộ script sẽ chạy trong 1 NpgsqlTransaction
        var cleanedSql = StripOuterTransactionStatements(rawSql);

        if (csb.CommandTimeout < 300)
        {
            csb.CommandTimeout = 300;
        }

        await using var conn = new NpgsqlConnection(csb.ConnectionString);
        await conn.OpenAsync(cancellationToken);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);

        try
        {
            await using var cmd = new NpgsqlCommand(cleanedSql, conn, tx)
            {
                CommandTimeout = 300
            };
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }

        return new ImportSummary(host, csb.Database ?? string.Empty, fullSqlPath);
    }

    private static void AppendHeader(StringBuilder sb, string sourceHost, string sourceDb, int tableCount)
    {
        sb.AppendLine("-- =====================================================================");
        sb.AppendLine("-- EDUVIET LOCAL POSTGRESQL FULL BACKUP (SCHEMA + DATA)");
        sb.AppendLine($"-- Nguồn xuất : {sourceHost} / {sourceDb} ({tableCount} bảng trong schema public)");
        sb.AppendLine($"-- Thời điểm  : {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine("--");
        sb.AppendLine("-- HƯỚNG DẪN CHẠY LOCAL POSTGRESQL:");
        sb.AppendLine("--   Cách 1 (CLI dự án):");
        sb.AppendLine("--     1. Tạo DB rỗng trên PostgreSQL local: CREATE DATABASE eduviet_local;");
        sb.AppendLine("--     2. Sao chép appsettings.Local.example.json -> appsettings.Local.json và điền mật khẩu local.");
        sb.AppendLine("--     3. Chạy lệnh: dotnet run -- --import-local-db");
        sb.AppendLine("--   Cách 2 (psql trực tiếp):");
        sb.AppendLine("--     psql -U postgres -d eduviet_local -f Database/local_full_backup.sql");
        sb.AppendLine("-- =====================================================================");
        sb.AppendLine();
        sb.AppendLine("BEGIN;");
        sb.AppendLine("SET client_encoding = 'UTF8';");
        sb.AppendLine("SET standard_conforming_strings = on;");
        sb.AppendLine("SET check_function_bodies = false;");
        sb.AppendLine("SET search_path = public, pg_catalog;");
        sb.AppendLine();
    }

    private static async Task<List<string>> LoadPublicTablesAsync(NpgsqlConnection conn, CancellationToken cancellationToken)
    {
        const string sql = @"
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'public'
              AND table_type = 'BASE TABLE'
            ORDER BY table_name;";

        var list = new List<string>();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(reader.GetString(0));
        }
        return list;
    }

    private static async Task<Dictionary<string, List<TableColumnInfo>>> LoadColumnsAsync(
        NpgsqlConnection conn,
        CancellationToken cancellationToken)
    {
        const string sql = @"
            SELECT
                c.table_name,
                c.column_name,
                c.ordinal_position,
                c.data_type,
                c.udt_name,
                c.is_nullable,
                c.column_default,
                c.is_identity,
                c.identity_generation,
                c.is_generated,
                c.generation_expression,
                pg_catalog.format_type(a.atttypid, a.atttypmod) AS formatted_type
            FROM information_schema.columns c
            JOIN pg_catalog.pg_namespace ns
              ON ns.nspname = c.table_schema
            JOIN pg_catalog.pg_class cls
              ON cls.relnamespace = ns.oid
             AND cls.relname = c.table_name
             AND cls.relkind = 'r'
            JOIN pg_catalog.pg_attribute a
              ON a.attrelid = cls.oid
             AND a.attname = c.column_name
             AND a.attnum > 0
             AND NOT a.attisdropped
            WHERE c.table_schema = 'public'
            ORDER BY c.table_name, c.ordinal_position;";

        var result = new Dictionary<string, List<TableColumnInfo>>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var tableName = reader.GetString(0);
            var colName = reader.GetString(1);
            var ordinal = reader.GetInt32(2);
            var dataType = reader.GetString(3);
            var udtName = reader.GetString(4);
            var isNullable = string.Equals(reader.GetString(5), "YES", StringComparison.OrdinalIgnoreCase);
            var columnDefault = reader.IsDBNull(6) ? null : reader.GetString(6);
            var isIdentity = string.Equals(reader.GetString(7), "YES", StringComparison.OrdinalIgnoreCase);
            var identityGen = reader.IsDBNull(8) ? null : reader.GetString(8);
            var isStoredGen = !reader.IsDBNull(9) && string.Equals(reader.GetString(9), "ALWAYS", StringComparison.OrdinalIgnoreCase);
            var genExpr = reader.IsDBNull(10) ? null : reader.GetString(10);
            var formattedType = reader.GetString(11);

            var isNextValSerial = !isIdentity
                && !string.IsNullOrWhiteSpace(columnDefault)
                && columnDefault.TrimStart().StartsWith("nextval(", StringComparison.OrdinalIgnoreCase);

            if (!result.TryGetValue(tableName, out var list))
            {
                list = [];
                result[tableName] = list;
            }

            list.Add(new TableColumnInfo(
                colName,
                ordinal,
                dataType,
                udtName,
                formattedType,
                isNullable,
                columnDefault,
                isIdentity,
                identityGen,
                isNextValSerial,
                isStoredGen,
                genExpr));
        }

        return result;
    }

    private static async Task<Dictionary<string, List<TableConstraintInfo>>> LoadConstraintsAsync(
        NpgsqlConnection conn,
        CancellationToken cancellationToken)
    {
        const string sql = @"
            SELECT
                cls.relname AS table_name,
                con.conname AS constraint_name,
                con.contype::text AS constraint_type,
                pg_catalog.pg_get_constraintdef(con.oid, true) AS constraint_def,
                ref_cls.relname AS referenced_table_name
            FROM pg_catalog.pg_constraint con
            JOIN pg_catalog.pg_class cls ON cls.oid = con.conrelid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = cls.relnamespace
            LEFT JOIN pg_catalog.pg_class ref_cls ON ref_cls.oid = con.confrelid
            LEFT JOIN pg_catalog.pg_namespace ref_ns ON ref_ns.oid = ref_cls.relnamespace
            WHERE ns.nspname = 'public'
              AND cls.relkind = 'r'
              AND con.contype IN ('p', 'u', 'c', 'f')
              AND (con.confrelid = 0 OR ref_ns.nspname = 'public')
            ORDER BY
                cls.relname,
                CASE con.contype
                    WHEN 'p' THEN 1
                    WHEN 'u' THEN 2
                    WHEN 'c' THEN 3
                    WHEN 'f' THEN 4
                    ELSE 5
                END,
                con.conname;";

        var result = new Dictionary<string, List<TableConstraintInfo>>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var tableName = reader.GetString(0);
            var conName = reader.GetString(1);
            var conType = reader.GetString(2);
            var conDef = reader.GetString(3);
            var refTable = reader.IsDBNull(4) ? null : reader.GetString(4);

            if (!result.TryGetValue(tableName, out var list))
            {
                list = [];
                result[tableName] = list;
            }

            list.Add(new TableConstraintInfo(conName, conType, conDef, refTable));
        }

        return result;
    }

    private static async Task<Dictionary<string, List<TableIndexInfo>>> LoadIndexesAsync(
        NpgsqlConnection conn,
        CancellationToken cancellationToken)
    {
        const string sql = @"
            SELECT
                i.tablename,
                i.indexname,
                i.indexdef
            FROM pg_catalog.pg_indexes i
            WHERE i.schemaname = 'public'
              AND NOT EXISTS (
                  SELECT 1
                  FROM pg_catalog.pg_constraint c
                  JOIN pg_catalog.pg_class idx_cls ON idx_cls.oid = c.conindid
                  JOIN pg_catalog.pg_namespace idx_ns ON idx_ns.oid = idx_cls.relnamespace
                  WHERE idx_ns.nspname = 'public'
                    AND idx_cls.relname = i.indexname
              )
            ORDER BY i.tablename, i.indexname;";

        var result = new Dictionary<string, List<TableIndexInfo>>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var tableName = reader.GetString(0);
            var indexName = reader.GetString(1);
            var indexDef = reader.GetString(2);

            if (!result.TryGetValue(tableName, out var list))
            {
                list = [];
                result[tableName] = list;
            }

            list.Add(new TableIndexInfo(indexName, indexDef));
        }

        return result;
    }

    private static List<string> TopologicalSortTables(
        IReadOnlyList<string> tables,
        IReadOnlyDictionary<string, List<TableConstraintInfo>> constraintsByTable)
    {
        var tableSet = new HashSet<string>(tables, StringComparer.OrdinalIgnoreCase);
        var dependents = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in tables)
        {
            dependents[t] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            inDegree[t] = 0;
        }

        foreach (var child in tables)
        {
            if (!constraintsByTable.TryGetValue(child, out var cons))
            {
                continue;
            }

            foreach (var con in cons)
            {
                if (con.ConstraintType != "f" || string.IsNullOrEmpty(con.ReferencedTableName))
                {
                    continue;
                }

                var parent = con.ReferencedTableName;
                if (string.Equals(parent, child, StringComparison.OrdinalIgnoreCase) || !tableSet.Contains(parent))
                {
                    continue;
                }

                if (dependents[parent].Add(child))
                {
                    inDegree[child]++;
                }
            }
        }

        var comparer = Comparer<string>.Create((a, b) =>
        {
            var pa = RootTablePriority.TryGetValue(a, out var va) ? va : 100;
            var pb = RootTablePriority.TryGetValue(b, out var vb) ? vb : 100;
            var cmp = pa.CompareTo(pb);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a, b);
        });

        var ready = new SortedSet<string>(comparer);
        foreach (var t in tables)
        {
            if (inDegree[t] == 0)
            {
                ready.Add(t);
            }
        }

        var sorted = new List<string>(tables.Count);
        while (ready.Count > 0)
        {
            var current = ready.Min!;
            ready.Remove(current);
            sorted.Add(current);

            foreach (var dep in dependents[current])
            {
                inDegree[dep]--;
                if (inDegree[dep] == 0)
                {
                    ready.Add(dep);
                }
            }
        }

        // Phòng hờ trường hợp có chu trình khóa ngoại giữa 2 bảng
        if (sorted.Count < tables.Count)
        {
            var remaining = tables
                .Where(t => !sorted.Contains(t, StringComparer.OrdinalIgnoreCase))
                .OrderBy(t => t, comparer);
            sorted.AddRange(remaining);
        }

        return sorted;
    }

    private static string BuildColumnDdl(TableColumnInfo col)
    {
        var parts = new List<string>(4)
        {
            QuoteIdent(col.ColumnName),
            col.FormattedType
        };

        if (col.IsStoredGenerated && !string.IsNullOrWhiteSpace(col.GenerationExpression))
        {
            parts.Add($"GENERATED ALWAYS AS ({col.GenerationExpression}) STORED");
        }
        else if (col.IsIdentity || col.IsNextValSerial)
        {
            parts.Add("GENERATED ALWAYS AS IDENTITY");
        }
        else if (!string.IsNullOrWhiteSpace(col.ColumnDefault))
        {
            parts.Add($"DEFAULT {col.ColumnDefault}");
        }

        if (!col.IsNullable || col.IsIdentity || col.IsNextValSerial)
        {
            parts.Add("NOT NULL");
        }

        return string.Join(" ", parts);
    }

    private static string EnsureCreateIndexIfNotExists(string indexDef)
    {
        var trimmed = indexDef.Trim().TrimEnd(';');
        if (trimmed.StartsWith("CREATE UNIQUE INDEX IF NOT EXISTS ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("CREATE INDEX IF NOT EXISTS ", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        if (trimmed.StartsWith("CREATE UNIQUE INDEX ", StringComparison.OrdinalIgnoreCase))
        {
            return "CREATE UNIQUE INDEX IF NOT EXISTS " + trimmed["CREATE UNIQUE INDEX ".Length..];
        }

        if (trimmed.StartsWith("CREATE INDEX ", StringComparison.OrdinalIgnoreCase))
        {
            return "CREATE INDEX IF NOT EXISTS " + trimmed["CREATE INDEX ".Length..];
        }

        return trimmed;
    }

    private static async Task<long> AppendTableInsertsAsync(
        NpgsqlConnection conn,
        StringBuilder sb,
        string tableName,
        IReadOnlyList<TableColumnInfo> columns,
        CancellationToken cancellationToken)
    {
        var quotedCols = string.Join(", ", columns.Select(c => QuoteIdent(c.ColumnName)));
        var idIndex = columns
            .Select((c, idx) => (c, idx))
            .FirstOrDefault(x => string.Equals(x.c.ColumnName, "id", StringComparison.OrdinalIgnoreCase));
        var orderClause = idIndex.c is not null
            ? $"ORDER BY {QuoteIdent(idIndex.c.ColumnName)} ASC"
            : $"ORDER BY {QuoteIdent(columns[0].ColumnName)} ASC";

        var selectSql = $"SELECT {quotedCols} FROM public.{QuoteIdent(tableName)} {orderClause};";
        await using var cmd = new NpgsqlCommand(selectSql, conn)
        {
            CommandTimeout = 180
        };
        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);

        long count = 0;
        var rowValues = new string[columns.Count];

        sb.AppendLine($"-- Bảng: public.{tableName}");
        while (await reader.ReadAsync(cancellationToken))
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (await reader.IsDBNullAsync(i, cancellationToken))
                {
                    rowValues[i] = "NULL";
                }
                else
                {
                    var val = reader.GetValue(i);
                    rowValues[i] = FormatSqlLiteral(val, columns[i]);
                }
            }

            sb.Append("INSERT INTO public.")
              .Append(QuoteIdent(tableName))
              .Append(" (")
              .Append(quotedCols)
              .Append(") OVERRIDING SYSTEM VALUE VALUES (")
              .Append(string.Join(", ", rowValues))
              .AppendLine(");");

            count++;
        }

        if (count == 0)
        {
            sb.AppendLine($"-- (0 dòng)");
        }
        sb.AppendLine();

        return count;
    }

    private static string FormatSqlLiteral(object value, TableColumnInfo column)
    {
        switch (value)
        {
            case DBNull:
                return "NULL";

            case bool b:
                return b ? "TRUE" : "FALSE";

            case sbyte or byte or short or ushort or int or uint or long or ulong or BigInteger:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";

            case decimal dec:
                return dec.ToString(CultureInfo.InvariantCulture);

            case float f:
                return float.IsNaN(f) || float.IsInfinity(f)
                    ? $"'{f.ToString(CultureInfo.InvariantCulture)}'"
                    : f.ToString("R", CultureInfo.InvariantCulture);

            case double d:
                return double.IsNaN(d) || double.IsInfinity(d)
                    ? $"'{d.ToString(CultureInfo.InvariantCulture)}'"
                    : d.ToString("R", CultureInfo.InvariantCulture);

            case DateOnly dateOnly:
                return $"'{dateOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}'";

            case TimeOnly timeOnly:
                return $"'{timeOnly.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture)}'";

            case DateTimeOffset dto:
                return $"'{dto.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture)}'";

            case DateTime dt:
                if (string.Equals(column.DataType, "date", StringComparison.OrdinalIgnoreCase))
                {
                    return $"'{dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}'";
                }
                if (column.FormattedType.Contains("with time zone", StringComparison.OrdinalIgnoreCase))
                {
                    var utcDt = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt;
                    return $"'{utcDt.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture)}'";
                }
                return $"'{dt.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture)}'";

            case TimeSpan ts:
                if (column.DataType.Contains("time", StringComparison.OrdinalIgnoreCase)
                    && !column.DataType.Contains("interval", StringComparison.OrdinalIgnoreCase))
                {
                    var totalHours = (int)Math.Floor(ts.TotalHours);
                    var subTicks = ts.Ticks % TimeSpan.TicksPerSecond;
                    var micro = subTicks / 10;
                    return micro > 0
                        ? $"'{totalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}.{micro:D6}'"
                        : $"'{totalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}'";
                }
                return $"'{EscapeSqlString(ts.ToString("c", CultureInfo.InvariantCulture))}'";

            case Guid guid:
                return $"'{guid:D}'";

            case byte[] bytes:
                return $"decode('{Convert.ToHexString(bytes)}', 'hex')";

            case string str:
                return $"'{EscapeSqlString(str)}'";

            case Array arr:
                return FormatArrayLiteral(arr, column);

            case IEnumerable enumerable when value is not string:
                var items = new List<string>();
                foreach (var item in enumerable)
                {
                    items.Add(item is null ? "NULL" : FormatSqlLiteral(item, column));
                }
                return items.Count == 0
                    ? $"'{{}}'::{column.FormattedType}"
                    : $"ARRAY[{string.Join(", ", items)}]";

            default:
                var raw = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                return $"'{EscapeSqlString(raw)}'";
        }
    }

    private static string FormatArrayLiteral(Array arr, TableColumnInfo column)
    {
        if (arr.Length == 0)
        {
            return $"'{{}}'::{column.FormattedType}";
        }

        var parts = new List<string>(arr.Length);
        foreach (var item in arr)
        {
            parts.Add(item is null ? "NULL" : FormatSqlLiteral(item, column));
        }

        return $"ARRAY[{string.Join(", ", parts)}]";
    }

    private static string EscapeSqlString(string value)
    {
        return value
            .Replace("\0", string.Empty, StringComparison.Ordinal)
            .Replace("'", "''", StringComparison.Ordinal);
    }

    private static string QuoteIdent(string identifier)
    {
        if (Regex.IsMatch(identifier, "^[a-z_][a-z0-9_]*$") && !PostgresReservedKeywords.Contains(identifier))
        {
            return identifier;
        }

        return "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string NormalizeToCrLf(string content)
    {
        return content
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\n", "\r\n", StringComparison.Ordinal);
    }

    private static string StripOuterTransactionStatements(string sql)
    {
        return Regex.Replace(
            sql,
            @"^\s*(BEGIN|COMMIT)\s*;\s*$",
            string.Empty,
            RegexOptions.Multiline | RegexOptions.IgnoreCase);
    }

    private sealed record TableColumnInfo(
        string ColumnName,
        int OrdinalPosition,
        string DataType,
        string UdtName,
        string FormattedType,
        bool IsNullable,
        string? ColumnDefault,
        bool IsIdentity,
        string? IdentityGeneration,
        bool IsNextValSerial,
        bool IsStoredGenerated,
        string? GenerationExpression)
    {
        public bool IsIdentityOrSerial => IsIdentity || IsNextValSerial;
    }

    private sealed record TableConstraintInfo(
        string ConstraintName,
        string ConstraintType,
        string ConstraintDefinition,
        string? ReferencedTableName);

    private sealed record TableIndexInfo(
        string IndexName,
        string IndexDef);
}
