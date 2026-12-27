#:project ../../src/GameFactory.Repositories/GameFactory.Repositories.csproj
#:property PublishAot=false

using GameFactory.Repositories;
using GameFactory.Storage;
using Microsoft.Data.Sqlite;

// Use the runtime entry points from a different working directory, with GitHub disabled.
var original = Environment.CurrentDirectory;
var work = Directory.CreateTempSubdirectory("desav schema ");
try
{
    Environment.CurrentDirectory = work.FullName;
    var path = Path.Combine(work.FullName, "fresh.db");
    var library = new SqliteGameLibrary(path);
    await library.ReadAsync();
    GameRepositoryService Open(string database) => new(work.FullName, database, enabled: false);
    SqliteConnection Inspect(string database) => new(new SqliteConnectionStringBuilder
    {
        DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true
    }.ToString());

    using (var db = Inspect(path))
    {
        db.Open();
        using var command = db.CreateCommand();
        long Count(string sql)
        {
            command.CommandText = sql;
            return (long)command.ExecuteScalar()!;
        }

        const string mappings = "SELECT count(*) FROM sqlite_schema WHERE name IN ('GameRepositories','GameRepositoryCommits')";
        if (Count(mappings) != 0 || Count("SELECT count(*) FROM pragma_index_list('Versions') WHERE name='IX_Versions_Created'") != 1)
            throw new Exception("Library initialization should create the EF index and defer repository mappings.");
        if (await Open(path).StatusAsync("demo") is not null || Count(mappings) != 2)
            throw new Exception("First status check should initialize empty mappings.");
        command.CommandText = """
            INSERT INTO GameRepositories(GameId,Marker,Owner,Name,RepositoryId,State,Failures)
            VALUES('demo','test','local','demo',1,'Pending',0);
            INSERT INTO GameRepositoryCommits VALUES('demo','version','commit');
            """;
        command.ExecuteNonQuery();
    }

    var backup = Path.Combine(work.FullName, "backup.db");
    await library.BackupAsync(backup);
    var restored = Path.Combine(work.FullName, "another machine.db");
    await SqliteGameLibrary.RestoreAsync(backup, restored);
    if (await Open(restored).StatusAsync("demo") is not { RepositoryId: 1, Branch: "main" })
        throw new Exception("Restored mappings changed on first use.");
    using (var db = Inspect(restored))
    {
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT CommitSha FROM GameRepositoryCommits WHERE GameId='demo' AND VersionId='version'";
        if (command.ExecuteScalar() is not "commit")
            throw new Exception("Missing commit receipt after restore.");
    }
    Console.WriteLine("PORTABLE_SCHEMA_PASS");
}
finally
{
    Environment.CurrentDirectory = original;
    work.Delete(recursive: true);
}
