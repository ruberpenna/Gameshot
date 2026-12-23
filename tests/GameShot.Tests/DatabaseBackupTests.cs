using System.IO.Compression;
using GameShot.Web.Data;
using GameShot.Web.Models;
using GameShot.Web.Models.Catalog;
using GameShot.Web.Models.Ordering;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GameShot.Tests;

public sealed class DatabaseBackupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gameshot-backup-test-").FullName;
    private readonly List<SqliteConnection> _connections = [];
    private string BackupFile => Path.Combine(_dir, "backup.zip");

    public void Dispose()
    {
        _connections.ForEach(c => c.Dispose());
        Directory.Delete(_dir, recursive: true);
    }

    private ApplicationDbContext EmptyDb()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        _connections.Add(connection);
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task SeedAsync(ApplicationDbContext db)
    {
        var product = new Product { Title = "한글 \"따옴표\"\n줄바꿈 🎮", Slug = "game", ThumbnailPath = null, ReleaseDate = new DateOnly(2026, 11, 5) };
        product.Variants.Add(new ProductVariant
        {
            Id = 700, Platform = new Platform { Code = "ps5", Name = "PS5" }, Sku = "S1", ListPrice = 45000, SalePrice = 40000, Stock = 5, IsActive = false,
        });
        db.Products.Add(product);
        db.Users.Add(new ApplicationUser { Id = "u1", UserName = "u1", LockoutEnd = new DateTimeOffset(2026, 12, 23, 1, 2, 3, TimeSpan.Zero) });
        db.Orders.Add(new Order
        {
            OrderNumber = "A-1", UserId = "u1", Total = 40000, Status = OrderStatus.Paid,
            CreatedAt = new DateTime(2026, 12, 23, 1, 2, 3).AddTicks(1234567),
            Shipping = new ShippingInfo { RecipientName = "홍길동", Phone = "010", PostalCode = "06236", Address1 = "서울" },
            Items = { new OrderItem { ProductVariantId = 700, ProductTitle = "게임", ProductSlug = "game", PlatformName = "PS5", Edition = "", Language = "", Quantity = 1 } },
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task 백업한_내용이_그대로_되살아난다()
    {
        await using var source = EmptyDb();
        await SeedAsync(source);
        var manifest = await DatabaseBackup.BackupAsync(source, BackupFile);

        await using var target = EmptyDb();
        await DatabaseBackup.RestoreAsync(target, BackupFile);

        var variant = await target.ProductVariants.Include(v => v.Product).SingleAsync();
        Assert.Equal(700, variant.Id);
        Assert.False(variant.IsActive);
        Assert.Equal("한글 \"따옴표\"\n줄바꿈 🎮", variant.Product.Title);
        Assert.Null(variant.Product.ThumbnailPath);
        Assert.Equal(new DateOnly(2026, 11, 5), variant.Product.ReleaseDate);
        var order = await target.Orders.Include(o => o.Items).Include(o => o.User).SingleAsync();
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal(new DateTime(2026, 12, 23, 1, 2, 3).AddTicks(1234567), order.CreatedAt);
        Assert.Equal("홍길동", order.Shipping.RecipientName);
        Assert.Equal(700, Assert.Single(order.Items).ProductVariantId);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 1, 2, 3, TimeSpan.Zero), order.User.LockoutEnd);

        // 모든 표를 다시 백업해도 행 수가 같다
        var again = await DatabaseBackup.BackupAsync(target, Path.Combine(_dir, "again.zip"));
        Assert.Equal(manifest.Rows, again.Rows);
    }

    [Fact]
    public async Task 이미_자료가_있는_DB에는_아무것도_복원되지_않는다()
    {
        await using var db = EmptyDb();
        await SeedAsync(db);
        await DatabaseBackup.BackupAsync(db, BackupFile);

        await Assert.ThrowsAnyAsync<Exception>(() => DatabaseBackup.RestoreAsync(db, BackupFile));
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Orders.CountAsync());
    }

    [Fact]
    public async Task 행이_빠진_백업_파일은_거부한다()
    {
        await using var source = EmptyDb();
        await SeedAsync(source);
        await DatabaseBackup.BackupAsync(source, BackupFile);
        using (var zip = ZipFile.Open(BackupFile, ZipArchiveMode.Update))
        {
            zip.GetEntry("Orders.jsonl")!.Delete();
        }

        await using var target = EmptyDb();
        await Assert.ThrowsAsync<InvalidDataException>(() => DatabaseBackup.RestoreAsync(target, BackupFile));
        Assert.Equal(0, await target.Users.CountAsync());
    }

    [Fact]
    public async Task 실패한_백업은_파일을_남기지_않는다()
    {
        await using var db = EmptyDb();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE Reviews");

        await Assert.ThrowsAnyAsync<Exception>(() => DatabaseBackup.BackupAsync(db, BackupFile));
        Assert.Empty(Directory.GetFiles(_dir));
    }
}
