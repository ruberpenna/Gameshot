using System.Data;
using System.Data.Common;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace GameShot.Web.Data;

/// <summary>
/// DB 내용을 zip 파일 하나로 저장하고 되살린다. (SQL Server의 BACKUP은 DB 서버 디스크에만 쓸 수 있어서 앱이 직접 읽는다)
/// zip 안: manifest.json(마이그레이션 버전·표별 행 수) + 표마다 한 줄에 한 행인 JSON 배열.
/// 표 구조는 저장하지 않고, 복원할 때 같은 버전까지 마이그레이션을 적용해 만든다.
///   GameShot.Web.exe backup-db  파일.zip
///   GameShot.Web.exe restore-db 파일.zip   (빈 DB에만)
/// </summary>
public static class DatabaseBackup
{
    public record Manifest(int Format, DateTime CreatedAtUtc, string? Migration, Dictionary<string, long> Rows);

    private const int CurrentFormat = 1;
    private const string ManifestName = "manifest.json";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>명령줄이 백업·복원 명령이면 실행하고 종료 코드를 돌려준다. 아니면 null (평소처럼 웹 서버로 뜬다).</summary>
    public static async Task<int?> TryRunCommandAsync(string[] args, IServiceProvider services)
    {
        if (args is not [("backup-db" or "restore-db") and var command, ..])
        {
            return null;
        }
        if (args.Length != 2)
        {
            Console.Error.WriteLine($"사용법: GameShot.Web.exe {command} 파일.zip");
            return 2;
        }
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // 표 전체를 읽고 쓰는 작업이라 기본 30초보다 넉넉히
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
            var manifest = command == "backup-db" ? await BackupAsync(db, args[1]) : await RestoreAsync(db, args[1]);
            Console.WriteLine($"{(command == "backup-db" ? "백업" : "복원")} 완료: 표 {manifest.Rows.Count}개, {manifest.Rows.Values.Sum()}행, 버전 {manifest.Migration}");
            return 0;
        }
        catch (Exception ex)
        {
            // backup.ps1이 이유를 로그에 남길 수 있게 표준 출력으로 쓴다
            Console.WriteLine($"{command} 실패: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    public static async Task<Manifest> BackupAsync(ApplicationDbContext db, string path, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path);
        var temp = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var written = await db.Database.CreateExecutionStrategy().ExecuteAsync(() => WriteAsync(db, temp, ct));
            await VerifyAsync(temp, written, ct);
            // 다 쓰고 검사까지 끝난 것만 정식 이름을 갖는다
            File.Move(temp, path, overwrite: false);
            return written;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static async Task<Manifest> WriteAsync(ApplicationDbContext db, string file, CancellationToken ct)
    {
        // 읽는 동안 다른 주문이 끼어들어 표끼리 어긋나지 않게 직렬화 트랜잭션으로 읽는다
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var migration = (await db.Database.GetAppliedMigrationsAsync(ct)).LastOrDefault();
        var rows = new Dictionary<string, long>();

        await using (var stream = File.Create(file))
        await using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var table in Tables(db))
            {
                await using var entry = await zip.CreateEntry(EntryName(table)).OpenAsync(ct);
                await using var writer = new StreamWriter(entry);
                rows[table.Name] = await WriteTableAsync(db, tx.GetDbTransaction(), table, writer, ct);
            }
            var manifest = new Manifest(CurrentFormat, DateTime.UtcNow, migration, rows);
            await using var last = await zip.CreateEntry(ManifestName).OpenAsync(ct);
            await JsonSerializer.SerializeAsync(last, manifest, Json, ct);
            return manifest;
        }
    }

    private static async Task<long> WriteTableAsync(ApplicationDbContext db, DbTransaction tx, ITable table,
        StreamWriter writer, CancellationToken ct)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var columns = table.Columns.ToList();
        await using var command = Command(db, tx,
            $"SELECT {string.Join(", ", columns.Select(c => sql.DelimitIdentifier(c.Name)))} FROM {sql.DelimitIdentifier(table.Name, table.Schema)}");
        await using var reader = await command.ExecuteReaderAsync(ct);

        await writer.WriteLineAsync(JsonSerializer.Serialize(columns.Select(c => c.Name), Json).AsMemory(), ct);
        long count = 0;
        while (await reader.ReadAsync(ct))
        {
            var row = new object?[columns.Count];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : Read(reader, i, StoredType(columns[i]));
            }
            await writer.WriteLineAsync(JsonSerializer.Serialize(row, Json).AsMemory(), ct);
            count++;
        }
        return count;
    }

    /// <summary>파일을 다시 열어 끝까지 읽히는지, 행 수가 맞는지 확인한다</summary>
    private static async Task VerifyAsync(string file, Manifest expected, CancellationToken ct)
    {
        await using var zip = await ZipFile.OpenReadAsync(file, ct);
        var manifest = await ReadManifestAsync(zip, ct);
        foreach (var (table, count) in expected.Rows)
        {
            long lines = 0;
            await foreach (var row in ReadRowsAsync(zip, table, ct))
            {
                lines++;
            }
            if (lines != count || manifest.Rows[table] != count)
            {
                throw new InvalidDataException($"백업 파일 검사 실패: {table} 표가 {count}행이어야 하는데 {lines}행입니다.");
            }
        }
    }

    /// <summary>빈 DB에 백업을 되살린다. 이미 쓰고 있는 DB면 아무것도 바꾸지 않고 거부한다.</summary>
    public static async Task<Manifest> RestoreAsync(ApplicationDbContext db, string path, CancellationToken ct = default)
    {
        await using var zip = await ZipFile.OpenReadAsync(path, ct);
        var manifest = await ReadManifestAsync(zip, ct);

        if (db.Database.IsSqlServer())
        {
            if ((await db.Database.GetAppliedMigrationsAsync(ct)).Any())
            {
                throw new InvalidOperationException("이미 쓰고 있는 DB입니다. 새로 만든 빈 DB에만 복원할 수 있습니다.");
            }
            await db.Database.MigrateAsync(manifest.Migration
                ?? throw new InvalidDataException("백업에 마이그레이션 버전이 없습니다."), ct);
        }

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await InsertAllAsync(db, tx.GetDbTransaction(), zip, manifest, ct);
            await tx.CommitOnceAsync(ct);
        });
        return manifest;
    }

    private static async Task InsertAllAsync(ApplicationDbContext db, DbTransaction tx, ZipArchive zip, Manifest manifest, CancellationToken ct)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var sqlServer = db.Database.IsSqlServer();
        // 예전 버전의 백업에는 그 뒤에 생긴 표가 없다
        var tables = Tables(db).Where(t => manifest.Rows.ContainsKey(t.Name)).ToList();
        if (tables.Count != manifest.Rows.Count)
        {
            throw new InvalidDataException("백업에 이 앱이 모르는 표가 있습니다. 백업할 때와 같은 버전의 앱으로 복원하세요.");
        }

        // 표 순서와 상관없이 넣을 수 있게 외래 키 검사를 미뤘다가 끝에 한꺼번에 검사한다
        if (sqlServer)
        {
            foreach (var t in tables)
            {
                await ExecuteAsync(db, tx, $"ALTER TABLE {Name(t)} NOCHECK CONSTRAINT ALL", ct);
            }
        }
        else
        {
            await ExecuteAsync(db, tx, "PRAGMA defer_foreign_keys = ON", ct);
        }

        foreach (var table in tables)
        {
            var identity = sqlServer && table.Columns.Any(c => c.PropertyMappings.Any(m =>
                m.Property.GetValueGenerationStrategy() == SqlServerValueGenerationStrategy.IdentityColumn));
            if (identity)
            {
                await ExecuteAsync(db, tx, $"SET IDENTITY_INSERT {Name(table)} ON", ct);
            }

            List<IColumn>? columns = null;
            long count = 0;
            await foreach (var row in ReadRowsAsync(zip, table.Name, ct, header => columns = header
                .Select(n => table.FindColumn(n) ?? throw new InvalidDataException($"{table.Name}.{n} 열이 없습니다.")).ToList()))
            {
                await using var command = Command(db, tx, "");
                var values = new List<string>();
                for (var i = 0; i < columns!.Count; i++)
                {
                    if (row[i].ValueKind == JsonValueKind.Null)
                    {
                        values.Add("NULL");
                        continue;
                    }
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = $"@p{i}";
                    parameter.Value = row[i].Deserialize(StoredType(columns[i]), Json);
                    if (sqlServer && parameter.Value is DateTime)
                    {
                        parameter.DbType = DbType.DateTime2; // 기본값 datetime은 소수 초가 잘린다
                    }
                    command.Parameters.Add(parameter);
                    values.Add(parameter.ParameterName);
                }
                command.CommandText = $"INSERT INTO {Name(table)} ({string.Join(", ", columns.Select(c => sql.DelimitIdentifier(c.Name)))}) VALUES ({string.Join(", ", values)})";
                await command.ExecuteNonQueryAsync(ct);
                count++;
            }
            if (count != manifest.Rows[table.Name])
            {
                throw new InvalidDataException($"{table.Name} 표의 행 수가 백업 기록과 다릅니다.");
            }
            if (identity)
            {
                await ExecuteAsync(db, tx, $"SET IDENTITY_INSERT {Name(table)} OFF", ct);
            }
        }

        if (sqlServer)
        {
            foreach (var t in tables)
            {
                await ExecuteAsync(db, tx, $"ALTER TABLE {Name(t)} WITH CHECK CHECK CONSTRAINT ALL", ct);
            }
        }

        string Name(ITable t) => sql.DelimitIdentifier(t.Name, t.Schema);
    }

    private static List<ITable> Tables(ApplicationDbContext db) =>
        db.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();

    private static string EntryName(ITable table) => $"{table.Name}.jsonl";

    /// <summary>DB에 실제로 저장되는 형식 (enum이면 숫자나 문자열)</summary>
    private static Type StoredType(IColumn column)
    {
        var mapping = column.PropertyMappings[0].TypeMapping;
        var type = mapping.Converter?.ProviderClrType ?? mapping.ClrType;
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum ? Enum.GetUnderlyingType(type) : type;
    }

    /// <summary>복원할 때 되돌릴 수 있는 형식으로 읽는다. 모르는 형식이면 복원 때가 아니라 지금 실패한다.</summary>
    private static object Read(DbDataReader reader, int i, Type type)
    {
        object value = type == typeof(bool) ? reader.GetBoolean(i)
            : type == typeof(DateTime) ? reader.GetDateTime(i)
            : type == typeof(DateOnly) ? reader.GetFieldValue<DateOnly>(i)
            : type == typeof(TimeOnly) ? reader.GetFieldValue<TimeOnly>(i)
            : type == typeof(DateTimeOffset) ? reader.GetFieldValue<DateTimeOffset>(i)
            : type == typeof(decimal) ? reader.GetDecimal(i)
            : type == typeof(Guid) ? reader.GetGuid(i)
            : reader.GetValue(i);
        if (type.IsPrimitive && value.GetType() != type)
        {
            value = Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture); // SQLite는 정수를 모두 long으로 준다
        }
        return value.GetType() == type ? value
            : throw new NotSupportedException($"{reader.GetName(i)} 열의 형식({value.GetType().Name} → {type.Name})은 백업할 수 없습니다.");
    }

    private static async Task<Manifest> ReadManifestAsync(ZipArchive zip, CancellationToken ct)
    {
        var entry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("GameShot 백업 파일이 아닙니다.");
        await using var stream = await entry.OpenAsync(ct);
        var manifest = await JsonSerializer.DeserializeAsync<Manifest>(stream, Json, ct);
        return manifest is { Format: CurrentFormat } ? manifest : throw new InvalidDataException("읽을 수 없는 백업 형식입니다.");
    }

    private static async IAsyncEnumerable<JsonElement[]> ReadRowsAsync(ZipArchive zip, string table,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, Action<string[]>? onHeader = null)
    {
        var entry = zip.GetEntry($"{table}.jsonl") ?? throw new InvalidDataException($"백업에 {table} 표가 없습니다.");
        await using var stream = await entry.OpenAsync(ct);
        using var reader = new StreamReader(stream);
        var header = JsonSerializer.Deserialize<string[]>(await reader.ReadLineAsync(ct) ?? "null", Json)
            ?? throw new InvalidDataException($"{table} 표의 머리글이 없습니다.");
        onHeader?.Invoke(header);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var row = JsonSerializer.Deserialize<JsonElement[]>(line, Json)!;
            yield return row.Length == header.Length ? row : throw new InvalidDataException($"{table} 표에 깨진 행이 있습니다.");
        }
    }

    private static DbCommand Command(ApplicationDbContext db, DbTransaction tx, string text)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = tx;
        command.CommandText = text;
        command.CommandTimeout = db.Database.GetCommandTimeout() ?? 30;
        return command;
    }

    private static async Task ExecuteAsync(ApplicationDbContext db, DbTransaction tx, string text, CancellationToken ct)
    {
        await using var command = Command(db, tx, text);
        await command.ExecuteNonQueryAsync(ct);
    }
}
