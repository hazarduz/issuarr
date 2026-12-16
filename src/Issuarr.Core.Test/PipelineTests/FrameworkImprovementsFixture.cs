using System.IO.Compression;
using System.Net;
using Dapper;
using Issuarr.Core.Configuration;
using Issuarr.Core.Diagnostics;
using Issuarr.Core.Issues;
using Issuarr.Core.MediaFiles;
using Issuarr.Core.Reading;
using Issuarr.Core.Test.TitleTests;
using Issuarr.Core.Titles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Issuarr.Core.Test.PipelineTests;

[TestFixture]
public class FrameworkImprovementsFixture
{
    private TempDb _db = null!;
    private string _dir = "";

    [SetUp]
    public void SetUp()
    {
        _db = new TempDb();
        _dir = Directory.CreateTempSubdirectory("issuarr-fw-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        _db.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Test]
    public void database_enables_wal_mode_and_busy_timeout()
    {
        using var conn = _db.Db.Open();
        var mode = conn.ExecuteScalar<string>("PRAGMA journal_mode;");
        var timeout = conn.ExecuteScalar<int>("PRAGMA busy_timeout;");

        Assert.That(mode, Is.EqualTo("wal").IgnoreCase);
        Assert.That(timeout, Is.GreaterThanOrEqualTo(5000));
    }

    [Test]
    public void count_ignored_by_title_batches_counts()
    {
        var clock = new FixedClock(new DateOnly(2026, 12, 16));
        var titles = new TitleService(new TitleRepository(_db.Db), new IssueRepository(_db.Db), clock);
        var issues = new IssueRepository(_db.Db);

        var t1 = titles.Add(new Title { Name = "Series One", Path = Path.Combine(_dir, "s1") }, _dir);
        var t2 = titles.Add(new Title { Name = "Series Two", Path = Path.Combine(_dir, "s2") }, _dir);

        issues.InsertMany([
            new Issue { TitleId = t1.Id, Number = "#1", SortKey = 1, ReleaseDate = "2026-01-01", Ignored = true },
            new Issue { TitleId = t1.Id, Number = "#2", SortKey = 2, ReleaseDate = "2026-02-01", Ignored = true },
            new Issue { TitleId = t1.Id, Number = "#3", SortKey = 3, ReleaseDate = "2026-03-01", Ignored = false },
            new Issue { TitleId = t2.Id, Number = "#1", SortKey = 1, ReleaseDate = "2026-01-01", Ignored = false },
        ]);

        var counts = issues.CountIgnoredByTitle();
        Assert.That(counts[t1.Id], Is.EqualTo(2));
        Assert.That(counts.ContainsKey(t2.Id), Is.False);
    }

    [Test]
    public void path_safety_blocks_traversal_and_allows_nested_files()
    {
        var root = Path.Combine(_dir, "library");
        Directory.CreateDirectory(root);

        var ok = PathSafety.ResolveUnder(root, Path.Combine("vol1", "issue01.cbz"));
        Assert.That(ok, Is.Not.Null);
        Assert.That(ok, Does.StartWith(Path.GetFullPath(root)));

        Assert.That(PathSafety.ResolveUnder(root, "../secret.txt"), Is.Null);
        Assert.That(PathSafety.ResolveUnder(root, "sub/../../secret.txt"), Is.Null);
        Assert.That(PathSafety.ResolveUnder(root, "/etc/passwd"), Is.Null);
        Assert.That(PathSafety.ResolveUnder(root, ""), Is.Null);
    }

    [Test]
    public void comic_archive_fast_path_reads_cbz_pages_in_natural_order()
    {
        var cbz = Path.Combine(_dir, "sample.cbz");
        var page1 = new byte[] { 0xFF, 0xD8, 0xFF, 0x01 };
        var page2 = new byte[] { 0xFF, 0xD8, 0xFF, 0x02 };
        var page10 = new byte[] { 0xFF, 0xD8, 0xFF, 0x0A };
        using (var zip = ZipFile.Open(cbz, ZipArchiveMode.Create))
        {
            void Add(string name, byte[] data)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }

            Add("page10.jpg", page10);
            Add("page2.jpg", page2);
            Add("page1.jpg", page1);
            Add("__MACOSX/._page1.jpg", [1, 2, 3]);
            Add("ComicInfo.xml", "<ComicInfo />"u8.ToArray());
        }

        var pages = ComicArchive.Pages(cbz);
        Assert.That(pages, Is.EqualTo(new[] { "page1.jpg", "page2.jpg", "page10.jpg" }));

        var first = ComicArchive.Page(cbz, 0);
        var third = ComicArchive.Page(cbz, 2);
        Assert.That(first?.Data, Is.EqualTo(page1));
        Assert.That(third?.Data, Is.EqualTo(page10));
        Assert.That(ComicArchive.Page(cbz, 99), Is.Null);
    }

    [Test]
    public void cover_download_enforces_max_bytes_without_content_length()
    {
        var oversized = new byte[16 * 1024 * 1024];
        var http = new FakeHttp
        {
            Respond = (_, _) =>
            {
                var content = new StreamContent(new MemoryStream(oversized));
                // Deliberately omit Content-Length to test streaming enforcement.
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            },
        };
        var clock = new FixedClock(new DateOnly(2026, 12, 16));
        var titles = new TitleRepository(_db.Db);
        var issues = new IssueRepository(_db.Db);
        var files = new IssueFileRepository(_db.Db);
        var titleService = new TitleService(titles, issues, clock);
        var t = titleService.Add(new Title { Name = "Big Cover", Path = _dir }, _dir);
        var covers = new CoverService(new AppFolders(Path.Combine(_dir, "cfg")), titles, issues, files, new FakeHttpFactory(http));

        Assert.ThrowsAsync<ArgumentException>(() => covers.SetFromUrl(t.Id, "https://example.com/huge.png", CancellationToken.None));
    }

    [Test]
    public void log_buffer_respects_capacity_and_filters()
    {
        var buffer = new LogBuffer(capacity: 50);
        var logger = buffer.CreateLogger("Issuarr.Core.SearchService");

        for (var i = 0; i < 60; i++)
        {
            logger.LogInformation("Info event {Index}", i);
        }

        logger.LogWarning("Slow indexer response");
        logger.LogError(new InvalidOperationException("Boom"), "Download failed");

        Assert.That(buffer.Recent(limit: 200).Count, Is.EqualTo(50));

        var errors = buffer.Recent(level: "error");
        Assert.That(errors.Count, Is.EqualTo(1));
        Assert.That(errors[0].Category, Is.EqualTo("SearchService"));
        Assert.That(errors[0].Exception, Does.Contain("Boom"));

        var warnings = buffer.Recent(level: "warning");
        Assert.That(warnings.Count, Is.EqualTo(2));

        var search = buffer.Recent(search: "indexer");
        Assert.That(search.Count, Is.EqualTo(1));

        buffer.Clear();
        Assert.That(buffer.Recent(), Is.Empty);
    }

    [Test]
    public void backup_service_produces_valid_zip_with_consistent_sqlite_db_and_config()
    {
        var appData = Path.Combine(_dir, "appdata");
        var folders = new AppFolders(appData);
        var cfg = new ConfigFile(folders);
        Assert.That(File.Exists(folders.ConfigFile), Is.True);

        var clock = new FixedClock(new DateOnly(2026, 12, 16));
        var titles = new TitleService(new TitleRepository(_db.Db), new IssueRepository(_db.Db), clock);
        titles.Add(new Title { Name = "Backup Test Comic", Path = Path.Combine(_dir, "comic") }, _dir);

        var backups = new BackupService(folders, _db.Db, clock);
        var archive = backups.CreateBackup();

        Assert.That(archive.FileName, Does.StartWith("issuarr-backup-").And.EndWith(".zip"));

        using var ms = new MemoryStream(archive.Data);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.That(zip.GetEntry("issuarr.db"), Is.Not.Null);
        Assert.That(zip.GetEntry("config.xml"), Is.Not.Null);

        var restoredDb = Path.Combine(_dir, "restored.db");
        zip.GetEntry("issuarr.db")!.ExtractToFile(restoredDb);
        using var conn = new SqliteConnection($"Data Source={restoredDb};Pooling=False");
        conn.Open();
        var count = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM Titles WHERE Name = 'Backup Test Comic'");
        Assert.That(count, Is.EqualTo(1));
    }
}
