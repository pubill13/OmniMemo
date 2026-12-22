using System.Globalization;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Memoit.Models;

namespace Memoit.Services;

public sealed class NoteStore(string databasePath) : IDisposable
{
    private const int ApplicationId = 0x4D454D49;
    private const int SchemaVersion = 4;
    private readonly string path = Path.GetFullPath(databasePath);
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool disposed;
    internal Action<string, double, double>? MeasureOperation { get; set; }
    internal ResponsivenessLog? Responsiveness { get; init; }
    private const string V2Columns = "id, body, color, font_size, font_family, is_collapsed, left_pos, top_pos, width, height, is_visible, is_pinned, created_at, updated_at, deleted_at";
    private const string V3Columns = V2Columns + ", collapsed_left, collapsed_top, expanded_left, expanded_top";
    private const string Columns = V3Columns + ", is_delete_locked";
    private const string DeleteLockColumn = "is_delete_locked INTEGER NOT NULL DEFAULT 0";

    public Task InitializeAsync() => Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var db = Open(path, SqliteOpenMode.ReadWriteCreate);
        var version = Scalar(db, "PRAGMA user_version");
        if (version == 0 && Scalar(db, "SELECT COUNT(*) FROM sqlite_master WHERE type='table'") == 0
            && Scalar(db, "PRAGMA application_id") == 0)
        {
            using var tx = db.BeginTransaction();
            Execute(db, $"CREATE TABLE notes (id TEXT PRIMARY KEY, body TEXT NOT NULL, color TEXT NOT NULL, font_size REAL NOT NULL, font_family TEXT NOT NULL DEFAULT 'Malgun Gothic', is_collapsed INTEGER NOT NULL DEFAULT 0, left_pos REAL NOT NULL, top_pos REAL NOT NULL, width REAL NOT NULL, height REAL NOT NULL, is_visible INTEGER NOT NULL, is_pinned INTEGER NOT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL, deleted_at TEXT, collapsed_left REAL, collapsed_top REAL, expanded_left REAL, expanded_top REAL, {DeleteLockColumn})", tx);
            Execute(db, $"PRAGMA application_id={ApplicationId}; PRAGMA user_version={SchemaVersion}", tx);
            tx.Commit();
        }
        if (version > SchemaVersion) throw new InvalidDataException("지원하지 않는 데이터베이스 버전입니다. 파일을 변경하지 않았습니다.");
        if (version is 1 or 2 or 3)
        {
            ReadValidatedDatabase(db, allowLegacy: true);
            BackupRaw(db, Path.Combine(Path.GetDirectoryName(path)!, "backups", $"before-migration-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db"));
            using var tx = db.BeginTransaction();
            if (version == 1)
            {
                Execute(db, "ALTER TABLE notes ADD COLUMN font_family TEXT NOT NULL DEFAULT 'Malgun Gothic'", tx);
                Execute(db, "ALTER TABLE notes ADD COLUMN is_collapsed INTEGER NOT NULL DEFAULT 0", tx);
            }
            if (version < 3)
            {
                Execute(db, "ALTER TABLE notes ADD COLUMN collapsed_left REAL; ALTER TABLE notes ADD COLUMN collapsed_top REAL; ALTER TABLE notes ADD COLUMN expanded_left REAL; ALTER TABLE notes ADD COLUMN expanded_top REAL", tx);
                Execute(db, "UPDATE notes SET collapsed_left=CASE WHEN is_collapsed=1 THEN left_pos END, collapsed_top=CASE WHEN is_collapsed=1 THEN top_pos END, expanded_left=CASE WHEN is_collapsed=0 THEN left_pos END, expanded_top=CASE WHEN is_collapsed=0 THEN top_pos END", tx);
            }
            Execute(db, $"ALTER TABLE notes ADD COLUMN {DeleteLockColumn}", tx);
            Execute(db, $"PRAGMA user_version={SchemaVersion}", tx);
            tx.Commit();
        }
        ReadValidatedDatabase(db);
    });

    public Task<IReadOnlyList<Note>> LoadAsync() => Run<IReadOnlyList<Note>>(() =>
    {
        using var db = Open(path, SqliteOpenMode.ReadOnly);
        return ReadValidatedDatabase(db);
    });

    public Task SaveAsync(Note note) => SaveManyAsync([note]);

    public Task SaveManyAsync(IReadOnlyList<Note> notes)
    {
        var snapshots = notes.ToArray();
        return Run(() =>
        {
            foreach (var note in snapshots) ValidateNote(note);
            using var db = Open(path);
            ValidateHeader(db);
            using var tx = db.BeginTransaction();
            foreach (var note in snapshots) WriteNote(db, tx, note);
            tx.Commit();
        });
    }

    public Task DeletePermanentlyAsync(Guid id) => Run(() =>
    {
        using var db = Open(path);
        ValidateHeader(db);
        using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM notes WHERE id=$id AND deleted_at IS NOT NULL AND is_delete_locked=0";
        command.Parameters.AddWithValue("$id", id.ToString());
        command.ExecuteNonQuery();
    });

    public Task BackupAsync(string destination) => Run(() => BackupCore(destination));

    public Task<string?> CreateDailyBackupAsync(string directory) => Run<string?>(() =>
    {
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, $"memoit-{DateTime.Now:yyyy-MM-dd}.db");
        if (File.Exists(target)) return null;
        BackupCore(target);
        foreach (var old in Directory.GetFiles(directory, "memoit-????-??-??.db")
            .Where(p => DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(p)[7..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .OrderByDescending(Path.GetFileName).Skip(7)) File.Delete(old);
        return target;
    });

    public Task RestoreAsync(string source) => Run(() =>
    {
        if (SamePath(source, path)) throw new InvalidOperationException("현재 데이터 파일을 복원 원본으로 사용할 수 없습니다.");
        List<Note> notes;
        using (var incoming = Open(source, SqliteOpenMode.ReadOnly))
            notes = ReadValidatedDatabase(incoming, allowLegacy: true);
        BackupCore(Path.Combine(Path.GetDirectoryName(path)!, "backups", $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db"));
        using var db = Open(path);
        ValidateHeader(db);
        using var tx = db.BeginTransaction();
        Execute(db, "DELETE FROM notes", tx);
        foreach (var note in notes) WriteNote(db, tx, note);
        tx.Commit();
    });

    private void BackupCore(string destination)
    {
        destination = Path.GetFullPath(destination);
        if (SamePath(destination, path)) throw new InvalidOperationException("현재 데이터 파일을 백업 대상으로 사용할 수 없습니다.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = TemporaryBackupPath(destination);
        try
        {
            using (var original = Open(path, SqliteOpenMode.ReadOnly))
            using (var backup = Open(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                ValidateHeader(original);
                original.BackupDatabase(backup);
                ReadValidatedDatabase(backup);
            }
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void BackupRaw(SqliteConnection original, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = TemporaryBackupPath(destination);
        try
        {
            using (var backup = Open(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                original.BackupDatabase(backup);
                ReadValidatedDatabase(backup, allowLegacy: true);
            }
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    // SQLite also needs room for the journal suffix on long Windows paths.
    private static string TemporaryBackupPath(string destination) =>
        Path.Combine(Path.GetDirectoryName(destination)!, $"{Guid.NewGuid():N}.tmp");

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    // A missing live database must fail the write instead of leaving an empty file behind.
    private static SqliteConnection Open(string file, SqliteOpenMode mode = SqliteOpenMode.ReadWrite)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = mode, Pooling = false }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    private static long ValidateHeader(SqliteConnection db, bool allowLegacy = false)
    {
        long version = Scalar(db, "PRAGMA user_version");
        if (version != SchemaVersion && !(allowLegacy && version is 1 or 2 or 3))
            throw new InvalidDataException("지원하지 않는 데이터베이스 버전입니다. 파일을 변경하지 않았습니다.");
        ValidateApplicationId(db);
        return version;
    }
    private static void ValidateApplicationId(SqliteConnection db) { if (Scalar(db, "PRAGMA application_id") != ApplicationId) throw new InvalidDataException("OmniMemo 데이터베이스가 아닙니다."); }
    private static void ValidateQuickCheck(SqliteConnection db) { using var c = db.CreateCommand(); c.CommandText = "PRAGMA quick_check"; if (!string.Equals(c.ExecuteScalar()?.ToString(), "ok", StringComparison.Ordinal)) throw new InvalidDataException("데이터베이스가 손상되었습니다."); }

    private static List<Note> ReadValidatedDatabase(SqliteConnection db, bool allowLegacy = false)
    {
        long version = ValidateHeader(db, allowLegacy);
        ValidateQuickCheck(db);
        return version == 1 ? ReadNotesV1(db) : ReadNotes(db, version);
    }

    private static List<Note> ReadNotesV1(SqliteConnection db)
    {
        using var command = db.CreateCommand(); command.CommandText = "SELECT id,body,color,font_size,left_pos,top_pos,width,height,is_visible,is_pinned,created_at,updated_at,deleted_at FROM notes ORDER BY updated_at DESC";
        using var reader = command.ExecuteReader(); var notes = new List<Note>();
        while (reader.Read())
        {
            if (reader.GetInt32(8) is not (0 or 1) || reader.GetInt32(9) is not (0 or 1)) throw new InvalidDataException("메모 표시 상태가 올바르지 않습니다.");
            var n = new Note { Id=Guid.Parse(reader.GetString(0)), Body=reader.GetString(1), Color=reader.GetString(2), FontSize=reader.GetDouble(3), Left=reader.GetDouble(4), Top=reader.GetDouble(5), Width=reader.GetDouble(6), Height=reader.GetDouble(7), IsVisible=reader.GetBoolean(8), IsPinned=reader.GetBoolean(9), CreatedAt=ParseTime(reader.GetString(10)), UpdatedAt=ParseTime(reader.GetString(11)), DeletedAt=reader.IsDBNull(12)?null:ParseTime(reader.GetString(12)) };
            n = n with { ExpandedLeft = n.Left, ExpandedTop = n.Top };
            ValidateNote(n); notes.Add(n);
        }
        return ValidateAndSortNotes(notes);
    }

    private static List<Note> ReadNotes(SqliteConnection db, long version)
    {
        using var command = db.CreateCommand();
        var columns = version switch { 2 => V2Columns, 3 => V3Columns, _ => Columns };
        command.CommandText = $"SELECT {columns} FROM notes ORDER BY updated_at DESC";
        using var reader = command.ExecuteReader();
        var notes = new List<Note>();
        while (reader.Read())
        {
            if (reader.GetInt32(5) is not (0 or 1) || reader.GetInt32(10) is not (0 or 1) || reader.GetInt32(11) is not (0 or 1)) throw new InvalidDataException("메모 표시 상태가 올바르지 않습니다.");
            if (version >= 4 && reader.GetValue(19) is not (0L or 1L)) throw new InvalidDataException("메모 삭제 잠금 상태가 올바르지 않습니다.");
            var note = new Note
            {
                IsDeleteLocked = version >= 4 && reader.GetBoolean(19),
                Id = Guid.Parse(reader.GetString(0)), Body = reader.GetString(1), Color = reader.GetString(2), FontSize = reader.GetDouble(3), FontFamily = reader.GetString(4), IsCollapsed = reader.GetBoolean(5),
                Left = reader.GetDouble(6), Top = reader.GetDouble(7), Width = reader.GetDouble(8), Height = reader.GetDouble(9),
                IsVisible = reader.GetBoolean(10), IsPinned = reader.GetBoolean(11), CreatedAt = ParseTime(reader.GetString(12)),
                UpdatedAt = ParseTime(reader.GetString(13)), DeletedAt = reader.IsDBNull(14) ? null : ParseTime(reader.GetString(14))
            };
            note = version == 2
                ? note.IsCollapsed ? note with { CollapsedLeft = note.Left, CollapsedTop = note.Top } : note with { ExpandedLeft = note.Left, ExpandedTop = note.Top }
                : note with { CollapsedLeft = reader.IsDBNull(15) ? null : reader.GetDouble(15), CollapsedTop = reader.IsDBNull(16) ? null : reader.GetDouble(16), ExpandedLeft = reader.IsDBNull(17) ? null : reader.GetDouble(17), ExpandedTop = reader.IsDBNull(18) ? null : reader.GetDouble(18) };
            ValidateNote(note);
            notes.Add(note);
        }
        return ValidateAndSortNotes(notes);
    }

    private static List<Note> ValidateAndSortNotes(List<Note> notes)
    {
        // Distinct SQLite text keys can parse to one Guid and overwrite each other on restore.
        var ids = new HashSet<Guid>();
        foreach (var note in notes)
            if (!ids.Add(note.Id))
                throw new InvalidDataException("같은 식별자를 가진 메모가 여러 개 있어 데이터를 불러올 수 없습니다.");
        return notes.OrderByDescending(n => n.UpdatedAt).ToList();
    }

    private static DateTimeOffset ParseTime(string value) => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture);
    private static void ValidateNote(Note note)
    {
        if (note.IsDeleteLocked && note.DeletedAt is not null)
            throw new InvalidDataException("잠긴 메모는 휴지통으로 이동할 수 없습니다.");
        if (note.Id == Guid.Empty || note.Body is null || note.Color is null || !Regex.IsMatch(note.Color, "^#[0-9a-fA-F]{6}$")
            || !double.IsFinite(note.Left) || !double.IsFinite(note.Top) || !double.IsFinite(note.Width) || !double.IsFinite(note.Height)
            || !double.IsFinite(note.FontSize) || note.Width < 36 || note.Height < 36 || note.FontSize < Note.MinFontSize || note.FontSize > Note.MaxFontSize
            || !ValidPosition(note.CollapsedLeft, note.CollapsedTop) || !ValidPosition(note.ExpandedLeft, note.ExpandedTop)
            || string.IsNullOrWhiteSpace(note.FontFamily) || note.FontFamily.Length > 100)
            throw new InvalidDataException("메모의 내용 또는 창 설정이 올바르지 않습니다.");
    }

    private static bool ValidPosition(double? x, double? y) => x.HasValue == y.HasValue && (!x.HasValue || (double.IsFinite(x.Value) && double.IsFinite(y!.Value)));

    private static void WriteNote(SqliteConnection db, SqliteTransaction tx, Note note)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"INSERT OR REPLACE INTO notes ({Columns}) VALUES ($id,$body,$color,$font,$family,$collapsed,$left,$top,$width,$height,$visible,$pinned,$created,$updated,$deleted,$cl,$ct,$el,$et,$locked)";
        cmd.Parameters.AddWithValue("$locked", note.IsDeleteLocked);
        object[] values = [note.Id.ToString(), note.Body, note.Color, note.FontSize, note.FontFamily, note.IsCollapsed, note.Left, note.Top, note.Width, note.Height, note.IsVisible, note.IsPinned, note.CreatedAt.ToString("O"), note.UpdatedAt.ToString("O"), (object?)note.DeletedAt?.ToString("O") ?? DBNull.Value, (object?)note.CollapsedLeft ?? DBNull.Value, (object?)note.CollapsedTop ?? DBNull.Value, (object?)note.ExpandedLeft ?? DBNull.Value, (object?)note.ExpandedTop ?? DBNull.Value];
        string[] names = ["id", "body", "color", "font", "family", "collapsed", "left", "top", "width", "height", "visible", "pinned", "created", "updated", "deleted", "cl", "ct", "el", "et"];
        for (int i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("$" + names[i], values[i]);
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand(); command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar());
    }
    private static void Execute(SqliteConnection db, string sql, SqliteTransaction? tx = null)
    {
        using var command = db.CreateCommand(); command.CommandText = sql; command.Transaction = tx; command.ExecuteNonQuery();
    }
    private Task Run(Action action, [CallerMemberName] string operation = "") => Run(() => { action(); return true; }, operation);
    private async Task<T> Run<T>(Func<T> action, [CallerMemberName] string operation = "")
    {
        var measure = MeasureOperation;
        long started = measure is null ? 0 : Stopwatch.GetTimestamp();
        using (Responsiveness?.Track($"SQLite.{operation}.WaitForGate"))
            await gate.WaitAsync().ConfigureAwait(false);
        double waitMs = measure is null ? 0 : Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long acquired = measure is null ? 0 : Stopwatch.GetTimestamp();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            using var scheduled = Responsiveness?.Track($"SQLite.{operation}");
            return await Task.Run(() =>
            {
                using var executing = Responsiveness?.Track($"SQLite.{operation}.Execute");
                return action();
            }).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
            measure?.Invoke(operation, waitMs, Stopwatch.GetElapsedTime(acquired).TotalMilliseconds);
        }
    }
    public void Dispose()
    {
        using var operation = Responsiveness?.Track("SQLite.Dispose");
        gate.Wait();
        try { disposed = true; }
        finally { gate.Release(); }
    }
}
