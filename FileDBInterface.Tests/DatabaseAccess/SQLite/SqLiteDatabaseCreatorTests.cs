using FileDBInterface.Model;
using System;
using System.Data.SQLite;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using FakeItEasy;
using System.IO;
using Xunit;
using FileDBInterface.DatabaseAccess.SQLite;

namespace FileDBInterface.Tests.DatabaseAccess.SQLite;

public class SqLiteDatabaseCreatorTests
{
    [Theory]
    [InlineData("read", false)]
    [InlineData("read", true)]
    [InlineData("write", false)]
    [InlineData("write", true)]
    [InlineData("version", false)]
    [InlineData("version", true)]
    public void FileAccess_ConvertsWalToDeleteAndReleasesHandle(string operation, bool useConnectionString)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
        try
        {
            CreateWalDatabase(databasePath);
            var database = useConnectionString
                ? $"Data Source={databasePath};foreign keys=true;Pooling=True;Journal Mode=Wal"
                : databasePath;
            var access = new SqLiteDatabaseAccess(database, NullLoggerFactory.Instance);

            switch (operation)
            {
                case "read":
                    Assert.Equal(1, access.GetTagCount());
                    break;
                case "write":
                    access.InsertTag(new TagModel { Id = default, Name = "Added" });
                    break;
                case "version":
                    Assert.Equal(SqLiteDatabaseMigrator.SupportedVersion, access.CurrentVersion);
                    break;
            }

            using (var verify = new SQLiteConnection($"Data Source={databasePath};Pooling=False"))
            {
                verify.Open();
                Assert.Equal("delete", verify.ExecuteScalar<string>("PRAGMA journal_mode;"));
                Assert.Equal("Original", verify.ExecuteScalar<string>("SELECT Name FROM tags WHERE Id = 1;"));
                Assert.Equal(operation == "write" ? 2 : 1, verify.ExecuteScalar<int>("SELECT COUNT(*) FROM tags;"));
            }
            Assert.False(File.Exists(databasePath + "-wal"));
            Assert.False(File.Exists(databasePath + "-shm"));
            using var exclusive = new FileStream(databasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Fact]
    public void FileAccess_WhenWalConversionIsLocked_ThrowsAndReleasesFailedConnection()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
        try
        {
            CreateWalDatabase(databasePath);
            using (var blocker = new SQLiteConnection($"Data Source={databasePath};Pooling=False"))
            {
                blocker.Open();
                using var transaction = blocker.BeginTransaction(System.Data.IsolationLevel.ReadCommitted);
                blocker.ExecuteScalar<int>("SELECT COUNT(*) FROM tags;", transaction: transaction);
                var access = new SqLiteDatabaseAccess(
                    $"Data Source={databasePath};Pooling=True;Default Timeout=0", NullLoggerFactory.Instance);

                Assert.Throws<SQLiteException>(() => access.GetTagCount());
            }

            var recovered = new SqLiteDatabaseAccess(databasePath, NullLoggerFactory.Instance);
            Assert.Equal(1, recovered.GetTagCount());
            using var exclusive = new FileStream(databasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Fact]
    public void FileAccess_ReadOnlyWalDatabase_DoesNotSilentlyContinueInWalMode()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
        try
        {
            CreateWalDatabase(databasePath);
            var access = new SqLiteDatabaseAccess(
                $"Data Source={databasePath};Read Only=True;Pooling=False", NullLoggerFactory.Instance);

            Assert.Throws<SQLiteException>(() => access.GetTagCount());
            using var exclusive = new FileStream(databasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    private static void CreateWalDatabase(string databasePath)
    {
        new SqLiteDatabaseCreator(NullLoggerFactory.Instance).CreateDatabase(databasePath);
        using var setup = new SQLiteConnection($"Data Source={databasePath};Pooling=False");
        setup.Open();
        Assert.Equal("delete", setup.ExecuteScalar<string>("PRAGMA journal_mode;"));
        Assert.Equal("wal", setup.ExecuteScalar<string>("PRAGMA journal_mode = WAL;"));
        setup.Execute("INSERT INTO tags (Name) VALUES ('Original');");
    }

    [Fact]
    public void CreateDatabase_LogsCreatedDatabaseAndCurrentVersion()
    {
        var loggerFactory = A.Fake<ILoggerFactory>();
        var logger = A.Fake<ILogger>();
        A.CallTo(() => loggerFactory.CreateLogger(typeof(SqLiteDatabaseCreator).FullName!)).Returns(logger);
        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");

        try
        {
            new SqLiteDatabaseCreator(loggerFactory).CreateDatabase(databasePath);

            A.CallTo(logger)
                .Where(call => call.Method.Name == nameof(ILogger.Log)
                    && call.GetArgument<LogLevel>(0) == LogLevel.Information
                    && call.GetArgument<object>(2)!.ToString()!.Contains("Database created")
                    && call.GetArgument<object>(2)!.ToString()!.Contains("version: 2"))
                .MustHaveHappenedOnceExactly();
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Fact]
    public void CreateInMemory_ReturnsValidConnection()
    {
        using var connection = new SqLiteDatabaseCreator(NullLoggerFactory.Instance).CreateInMemory();

        Assert.NotNull(connection);
        Assert.Equal(System.Data.ConnectionState.Open, connection.State);
        Assert.False(new SQLiteConnectionStringBuilder(connection.ConnectionString).Pooling);
        Assert.Equal("memory", connection.ExecuteScalar<string>("PRAGMA journal_mode;"));
        Assert.Equal(1, connection.ExecuteScalar<int>("PRAGMA foreign_keys;"));

        var version = connection.ExecuteScalar<int>("pragma user_version;");
        Assert.Equal(2, version);

        connection.Execute("SELECT 1 FROM files");
    }

    [Fact]
    public void CreateInMemory_IncludesBBoxColumnsInSchema()
    {
        using var connection = new SqLiteDatabaseCreator(NullLoggerFactory.Instance).CreateInMemory();

        try
        {
            connection.Execute("INSERT INTO files (Path) VALUES ('test.jpg')");
            connection.Execute("INSERT INTO persons (ShortName, FullName, Sex) VALUES ('John', 'John Doe', 1)");
            
            var bbox = new PersonBoundingBox(0.1, 0.2, 0.3, 0.4);
            connection.Execute(
                "INSERT INTO filepersons (FileId, PersonId, BBoxX, BBoxY, BBoxWidth, BBoxHeight) VALUES (1, 1, @X, @Y, @Width, @Height)",
                new { bbox.X, bbox.Y, bbox.Width, bbox.Height }
            );
            
            Assert.True(true);
        }
        catch (Exception ex)
        {
            Assert.Fail($"Failed to insert bbox: {ex.Message}");
        }
    }

    [Fact]
    public void CreateInMemory_CanInsertAndRetrieveBoundingBox()
    {
        using var connection = new SqLiteDatabaseCreator(NullLoggerFactory.Instance).CreateInMemory();

        connection.Execute("INSERT INTO files (Path) VALUES ('test.jpg')");
        connection.Execute("INSERT INTO persons (ShortName, FullName, Sex) VALUES ('John', 'John Doe', 1)");
        
        var bbox = new PersonBoundingBox(0.1, 0.2, 0.3, 0.4);
        connection.Execute(
            "INSERT INTO filepersons (FileId, PersonId, BBoxX, BBoxY, BBoxWidth, BBoxHeight) VALUES (1, 1, @X, @Y, @Width, @Height)",
            new { bbox.X, bbox.Y, bbox.Width, bbox.Height }
        );

        var result = connection.QuerySingle<dynamic>(
            "SELECT BBoxX, BBoxY, BBoxWidth, BBoxHeight FROM filepersons WHERE FileId = 1 AND PersonId = 1"
        );

        Assert.Equal(0.1, (double)result.BBoxX);
        Assert.Equal(0.2, (double)result.BBoxY);
        Assert.Equal(0.3, (double)result.BBoxWidth);
        Assert.Equal(0.4, (double)result.BBoxHeight);
    }
}
