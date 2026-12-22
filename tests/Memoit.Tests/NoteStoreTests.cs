using Memoit.Models;
using Memoit.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Memoit.Tests;

public sealed class NoteStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "MemoitTests", Guid.NewGuid().ToString("N"));
    private string Database => Path.Combine(directory, "notes.db");
    public NoteStoreTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public async Task SavesAndReloadsUnicodeAndWindowState()
    {
        var note = new Note { Body = "\n 한글 받침 테스트\n두 번째 줄 😀", Left = -500, IsPinned = true, IsDeleteLocked = true, Color = "#FFCCDD", FontSize = 24 };
        using (var store = new NoteStore(Database)) { await store.InitializeAsync(); await store.SaveAsync(note); }
        using var reopened = new NoteStore(Database);
        await reopened.InitializeAsync();
        Assert.Equal(note, Assert.Single(await reopened.LoadAsync()));
        Assert.Equal("한글 받침 테스트", note.Title);
    }

    [Fact]
    public async Task OrderedSavesKeepLastContent()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note();
        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => store.SaveAsync(note with { Body = i.ToString() })));
        Assert.Equal("99", Assert.Single(await store.LoadAsync()).Body);
    }

    [Fact]
    public async Task BackupInDeepDirectoryWithLongNameRemainsReadable()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note { Body = "긴 백업 경로 검증" };
        await store.SaveAsync(note);
        var target = Path.Combine(directory, new string('x', 233 - directory.Length) + ".db");
        await store.BackupAsync(target);
        using var copy = new NoteStore(target);
        Assert.Equal(note, Assert.Single(await copy.LoadAsync()));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task MissingLiveDatabaseIsNotRecreatedBySaveOrDelete()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note { Body = "원본" };
        await store.SaveAsync(note);
        string moved = Path.Combine(directory, "moved.db");
        File.Move(Database, moved);

        await Assert.ThrowsAsync<SqliteException>(() => store.SaveAsync(note with { Body = "새 내용" }));
        Assert.False(File.Exists(Database));
        await Assert.ThrowsAsync<SqliteException>(() => store.DeletePermanentlyAsync(note.Id));
        Assert.False(File.Exists(Database));

        File.Move(moved, Database);
        Assert.Equal(note, Assert.Single(await store.LoadAsync()));
        var edited = note with { Body = "재시도" };
        await store.SaveAsync(edited);
        Assert.Equal(edited, Assert.Single(await store.LoadAsync()));
    }

    [Theory]
    [InlineData("Pretendard")]
    [InlineData("NanumGothic")]
    [InlineData("NanumMyeongjo")]
    [InlineData("Nanum Pen")]
    public async Task BundledFontNamesSurviveReload(string family)
    {
        using (var store = new NoteStore(Database))
        {
            await store.InitializeAsync();
            await store.SaveAsync(new Note { FontFamily = family });
        }
        using var reopened = new NoteStore(Database);
        await reopened.InitializeAsync();
        Assert.Equal(family, Assert.Single(await reopened.LoadAsync()).FontFamily);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(36)]
    [InlineData(71)]
    [InlineData(72)]
    public async Task FineFontSizesSurviveReload(double size)
    {
        var note = new Note { FontSize = size };
        using (var store = new NoteStore(Database))
        {
            await store.InitializeAsync(); await store.SaveAsync(note);
        }
        using var reopened = new NoteStore(Database);
        await reopened.InitializeAsync();
        Assert.Equal(size, Assert.Single(await reopened.LoadAsync()).FontSize);
    }

    [Fact]
    public async Task OnlyTrashCanBePermanentlyDeleted()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note();
        await store.SaveAsync(note);
        await store.DeletePermanentlyAsync(note.Id);
        Assert.Single(await store.LoadAsync());
        await store.SaveAsync(note with { DeletedAt = DateTimeOffset.UtcNow });
        await store.DeletePermanentlyAsync(note.Id);
        Assert.Empty(await store.LoadAsync());
    }

    [Fact]
    public async Task BackupRestoreReplacesAllDataAndKeepsSafetyCopy()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var original = new Note { Body = "백업 원본", IsDeleteLocked = true };
        await store.SaveAsync(original);
        var backup = Path.Combine(directory, "copy.db");
        await store.BackupAsync(backup);
        await store.SaveAsync(original with { Body = "새 내용", IsDeleteLocked = false });
        await store.SaveAsync(new Note());
        await store.RestoreAsync(backup);
        Assert.Equal(original, Assert.Single(await store.LoadAsync()));
        var safety = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-restore-*.db"));
        using var previous = new NoteStore(safety);
        Assert.Equal(2, (await previous.LoadAsync()).Count);
    }

    [Fact]
    public async Task InvalidRestoreAndSavePreserveExistingData()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note { Body = "보존" };
        await store.SaveAsync(note);
        var corrupt = Path.Combine(directory, "broken.db");
        await File.WriteAllTextAsync(corrupt, "not a database");
        await Assert.ThrowsAnyAsync<Exception>(() => store.RestoreAsync(corrupt));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(note with { Left = double.NaN }));
        Assert.Equal(note, Assert.Single(await store.LoadAsync()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.BackupAsync(Database));
    }

    [Fact]
    public async Task FutureVersionIsRejectedWithoutChangingIt()
    {
        using (var store = new NoteStore(Database)) await store.InitializeAsync();
        using (var db = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "PRAGMA user_version=99"; cmd.ExecuteNonQuery();
        }
        using var future = new NoteStore(Database);
        await Assert.ThrowsAsync<InvalidDataException>(() => future.InitializeAsync());
        using var verify = new SqliteConnection($"Data Source={Database};Pooling=False");
        verify.Open(); using var check = verify.CreateCommand(); check.CommandText = "PRAGMA user_version";
        Assert.Equal(99L, check.ExecuteScalar());
    }

    [Fact]
    public async Task DailyBackupKeepsSevenAndDoesNotOverwriteToday()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var backups = Path.Combine(directory, "daily");
        Directory.CreateDirectory(backups);
        for (int day = 1; day <= 9; day++) await File.WriteAllTextAsync(Path.Combine(backups, $"memoit-{DateTime.Now.AddDays(-day):yyyy-MM-dd}.db"), "old");
        Assert.NotNull(await store.CreateDailyBackupAsync(backups));
        Assert.Equal(7, Directory.GetFiles(backups).Length);
        Assert.Null(await store.CreateDailyBackupAsync(backups));
    }

    [Fact]
    public async Task InvalidNoteInBackupDoesNotReplaceLiveData()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note { Body = "live" };
        await store.SaveAsync(note);
        string backup = Path.Combine(directory, "invalid.db");
        await store.BackupAsync(backup);
        using (var db = new SqliteConnection($"Data Source={backup};Pooling=False"))
        {
            db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "UPDATE notes SET width=-1"; cmd.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => store.RestoreAsync(backup));
        Assert.Equal(note, Assert.Single(await store.LoadAsync()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task RestoreRejectsDuplicateLogicalNoteIdsBeforeReplacingData(int version)
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var live = new Note { Body = "보존할 메모" };
        await store.SaveAsync(live);
        string source = Path.Combine(directory, "duplicates.db");
        CreateV1(source, new Note { Body = "첫 번째" });
        using (var db = new SqliteConnection($"Data Source={source};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            // Both keys are distinct SQLite strings, but represent the same Guid.
            command.CommandText = """
                INSERT INTO notes SELECT replace(id,'-',''),'두 번째',color,font_size,
                    left_pos,top_pos,width,height,is_visible,is_pinned,created_at,updated_at,deleted_at FROM notes;
                """;
            command.ExecuteNonQuery();
            if (version >= 2)
            {
                command.CommandText = "ALTER TABLE notes ADD COLUMN font_family TEXT NOT NULL DEFAULT 'Malgun Gothic'; ALTER TABLE notes ADD COLUMN is_collapsed INTEGER NOT NULL DEFAULT 0; PRAGMA user_version=2";
                command.ExecuteNonQuery();
            }
            if (version >= 3)
            {
                command.CommandText = "ALTER TABLE notes ADD COLUMN collapsed_left REAL; ALTER TABLE notes ADD COLUMN collapsed_top REAL; ALTER TABLE notes ADD COLUMN expanded_left REAL; ALTER TABLE notes ADD COLUMN expanded_top REAL; PRAGMA user_version=3";
                command.ExecuteNonQuery();
            }
            if (version == 4)
            {
                command.CommandText = "ALTER TABLE notes ADD COLUMN is_delete_locked INTEGER NOT NULL DEFAULT 0; PRAGMA user_version=4";
                command.ExecuteNonQuery();
            }
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => store.RestoreAsync(source));
        Assert.Equal(live, Assert.Single(await store.LoadAsync()));
        Assert.Equal(2L, ReadScalar(source, "SELECT COUNT(*) FROM notes"));
        Assert.False(Directory.Exists(Path.Combine(directory, "backups")));
    }

    [Fact]
    public async Task MigratesV1WithPreMigrationBackupAndDefaults()
    {
        CreateV1(Database, new Note { Body = "구버전" });
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = Assert.Single(await store.LoadAsync());
        Assert.Equal("Malgun Gothic", note.FontFamily);
        Assert.False(note.IsCollapsed);
        string safety = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        Assert.Equal(1L, ReadScalar(safety, "PRAGMA user_version"));
        Assert.Equal("ok", ReadScalar(safety, "PRAGMA integrity_check"));
        Assert.Equal("구버전", ReadScalar(safety, "SELECT body FROM notes"));
    }

    [Fact]
    public async Task RestoresV1BackupWithoutMutatingSource()
    {
        string source = Path.Combine(directory, "old.db");
        CreateV1(source, new Note { Body = "old backup" });
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        await store.RestoreAsync(source);
        Assert.Equal("old backup", Assert.Single(await store.LoadAsync()).Body);
        using var check = new SqliteConnection($"Data Source={source};Pooling=False"); check.Open();
        using var cmd = check.CreateCommand(); cmd.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [Fact]
    public async Task V2MigrationKeepsOnlyActivePositionAndSafetyBackup()
    {
        CreateV1(Database, new Note { Left = -500, Top = 75 });
        using (var db = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open(); using var cmd = db.CreateCommand();
            cmd.CommandText = "ALTER TABLE notes ADD COLUMN font_family TEXT NOT NULL DEFAULT 'Malgun Gothic'; ALTER TABLE notes ADD COLUMN is_collapsed INTEGER NOT NULL DEFAULT 1; PRAGMA user_version=2";
            cmd.ExecuteNonQuery();
        }
        using var store = new NoteStore(Database); await store.InitializeAsync();
        var note = Assert.Single(await store.LoadAsync());
        Assert.Equal(-500, note.CollapsedLeft); Assert.Equal(75, note.CollapsedTop); Assert.Null(note.ExpandedLeft);
        Assert.Equal(4L, ReadScalar(Database, "PRAGMA user_version"));
        string safety = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        Assert.Equal(2L, ReadScalar(safety, "PRAGMA user_version"));
        await store.RestoreAsync(safety);
        Assert.Equal(note, Assert.Single(await store.LoadAsync()));
    }

    [Fact]
    public async Task V3MigrationAndRestoreKeepBothPositionsAndDefaultToUnlocked()
    {
        var original = new Note { Body = "기존 메모", IsPinned = true, IsCollapsed = true,
            CollapsedLeft = -20, CollapsedTop = 45, ExpandedLeft = 320, ExpandedTop = 180 };
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        await store.SaveAsync(original);
        using (var db = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "ALTER TABLE notes DROP COLUMN is_delete_locked; PRAGMA user_version=3";
            cmd.ExecuteNonQuery();
        }
        await store.InitializeAsync();
        Assert.Equal(4L, ReadScalar(Database, "PRAGMA user_version"));
        Assert.Equal(original, Assert.Single(await store.LoadAsync()));
        string safety = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        await store.SaveAsync(original with { IsDeleteLocked = true });
        await store.RestoreAsync(safety);
        Assert.Equal(original, Assert.Single(await store.LoadAsync()));
        Assert.Equal(3L, ReadScalar(safety, "PRAGMA user_version"));
    }

    [Fact]
    public async Task LockedNoteCannotBeStoredInTrash()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note { IsDeleteLocked = true };
        await store.SaveAsync(note);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(note with { DeletedAt = DateTimeOffset.UtcNow }));
        await store.DeletePermanentlyAsync(note.Id);
        Assert.Equal(note, Assert.Single(await store.LoadAsync()));
    }

    [Fact]
    public async Task IndependentPositionsRoundTripAndInvalidBatchIsAtomic()
    {
        using var store = new NoteStore(Database); await store.InitializeAsync();
        var note = new Note { CollapsedLeft = -200, CollapsedTop = 20, ExpandedLeft = 500, ExpandedTop = 300 };
        await store.SaveManyAsync([note]);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveManyAsync([note with { Body = "changed" }, new Note { ExpandedLeft = 1 }]));
        Assert.Equal(note, Assert.Single(await store.LoadAsync()));
        string backup = Path.Combine(directory, "positions.db"); await store.BackupAsync(backup);
        await store.SaveAsync(note with { ExpandedLeft = 100 }); await store.RestoreAsync(backup);
        Assert.Equal(note, Assert.Single(await store.LoadAsync()));
    }

    [Fact]
    public async Task BatchWriteFailureRollsBackEarlierRows()
    {
        using var store = new NoteStore(Database); await store.InitializeAsync();
        var first = new Note { Body = "original" }; await store.SaveAsync(first);
        using (var db = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_note BEFORE INSERT ON notes WHEN NEW.body='reject' BEGIN SELECT RAISE(ABORT, 'injected failure'); END";
            command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<SqliteException>(() => store.SaveManyAsync([first with { Body = "changed" }, new Note { Body = "reject" }]));
        Assert.Equal(first, Assert.Single(await store.LoadAsync()));
    }

    private static void CreateV1(string path, Note note)
    {
        using var db = new SqliteConnection($"Data Source={path};Pooling=False"); db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA application_id=1296387401; PRAGMA user_version=1; CREATE TABLE notes (id TEXT PRIMARY KEY, body TEXT NOT NULL, color TEXT NOT NULL, font_size REAL NOT NULL, left_pos REAL NOT NULL, top_pos REAL NOT NULL, width REAL NOT NULL, height REAL NOT NULL, is_visible INTEGER NOT NULL, is_pinned INTEGER NOT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL, deleted_at TEXT); INSERT INTO notes VALUES ($id,$body,$color,$font,$left,$top,$width,$height,$visible,$pinned,$created,$updated,$deleted)";
        cmd.Parameters.AddWithValue("$id", note.Id.ToString()); cmd.Parameters.AddWithValue("$body", note.Body); cmd.Parameters.AddWithValue("$color", note.Color); cmd.Parameters.AddWithValue("$font", note.FontSize); cmd.Parameters.AddWithValue("$left", note.Left); cmd.Parameters.AddWithValue("$top", note.Top); cmd.Parameters.AddWithValue("$width", note.Width); cmd.Parameters.AddWithValue("$height", note.Height); cmd.Parameters.AddWithValue("$visible", note.IsVisible); cmd.Parameters.AddWithValue("$pinned", note.IsPinned); cmd.Parameters.AddWithValue("$created", note.CreatedAt.ToString("O")); cmd.Parameters.AddWithValue("$updated", note.UpdatedAt.ToString("O")); cmd.Parameters.AddWithValue("$deleted", DBNull.Value); cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task V2FontAndCollapsedStatePreserveExpandedDimensions()
    {
        var note = new Note { FontFamily = "Consolas", IsCollapsed = true, Width = 450, Height = 560 };
        using (var store = new NoteStore(Database))
        {
            await store.InitializeAsync();
            await store.SaveAsync(note);
            await store.BackupAsync(Path.Combine(directory, "v2.db"));
            await store.SaveAsync(note with { FontFamily = "Arial", IsCollapsed = false });
            await store.RestoreAsync(Path.Combine(directory, "v2.db"));
        }
        using var reopened = new NoteStore(Database);
        await reopened.InitializeAsync();
        Assert.Equal(note, Assert.Single(await reopened.LoadAsync()));
    }

    [Theory]
    [InlineData("UPDATE notes SET width=-1")]
    [InlineData("PRAGMA application_id=42")]
    public async Task RejectedV1MigrationLeavesOriginalUnchanged(string damage)
    {
        CreateV1(Database, new Note { Body = "보존" });
        using (var db = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = damage; cmd.ExecuteNonQuery();
        }
        byte[] original = await File.ReadAllBytesAsync(Database);
        using var store = new NoteStore(Database);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.InitializeAsync());
        Assert.Equal(original, await File.ReadAllBytesAsync(Database));
        Assert.Equal(1L, ReadScalar(Database, "PRAGMA user_version"));
        Assert.Equal(0L, ReadScalar(Database, "SELECT COUNT(*) FROM pragma_table_info('notes') WHERE name='font_family'"));
    }

    private static object? ReadScalar(string path, string sql)
    {
        using var db = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = sql; return cmd.ExecuteScalar();
    }

    [Fact]
    public async Task FailedReplacementRollsBackDeletion()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note { Body = "original" };
        await store.SaveAsync(note);
        string backup = Path.Combine(directory, "rollback.db");
        await store.BackupAsync(backup);
        await store.SaveAsync(note with { Body = "must survive" });
        using (var db = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            db.Open(); using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER fail_insert BEFORE INSERT ON notes BEGIN SELECT RAISE(ABORT, 'simulated write failure'); END";
            cmd.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<SqliteException>(() => store.RestoreAsync(backup));
        Assert.Equal("must survive", Assert.Single(await store.LoadAsync()).Body);
    }

    [Fact]
    public async Task WriteFailureRejectsSaveAndRetainsPreviousContent()
    {
        using var store = new NoteStore(Database);
        await store.InitializeAsync();
        var note = new Note { Body = "saved" };
        await store.SaveAsync(note);
        using var db = new SqliteConnection($"Data Source={Database};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail_update BEFORE INSERT ON notes BEGIN SELECT RAISE(ABORT, 'simulated unavailable storage'); END";
        command.ExecuteNonQuery();
        await Assert.ThrowsAsync<SqliteException>(() => store.SaveAsync(note with { Body = "unsaved" }));
        Assert.Equal("saved", Assert.Single(await store.LoadAsync()).Body);
    }
}

