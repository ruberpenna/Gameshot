using System.Data.Common;
using GameShot.Web.Data;
using GameShot.Web.Models.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace GameShot.Tests;

public sealed class RetryableTransactionTests : IDisposable
{
    private sealed class TransientException : Exception;

    private sealed class TestRetryStrategy(ExecutionStrategyDependencies d) : ExecutionStrategy(d, 3, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TransientException;
    }

    private sealed class FailingCommit : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken ct = default) =>
            throw new TransientException();
    }

    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public RetryableTransactionTests()
    {
        _connection.Open();
        using var db = Db();
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private ApplicationDbContext Db(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection, o => o.ExecutionStrategy(d => new TestRetryStrategy(d)))
            .AddInterceptors(interceptors)
            .Options);

    private static EmailMessage Mail() => new()
    {
        ToAddress = "a@example.test", Kind = "test", Subject = "s", HtmlBody = "h", TextBody = "t",
        CreatedAt = DateTime.UtcNow, NextAttemptAt = DateTime.UtcNow,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 도중에_끊겨_다시_실행해도_한_번만_저장된다(bool savedBeforeFailure)
    {
        await using var db = Db();
        var attempts = 0;
        await db.InTransactionAsync(async tx =>
        {
            db.EmailMessages.Add(Mail());
            if (savedBeforeFailure)
            {
                await db.SaveChangesAsync();
            }
            if (++attempts == 1)
            {
                throw new TransientException();
            }
            await db.SaveChangesAsync();
            await tx.CommitOnceAsync();
            return true;
        });

        Assert.Equal(2, attempts);
        Assert.Equal(1, await db.EmailMessages.CountAsync());
    }

    [Fact]
    public async Task 커밋하다_끊기면_다시_실행하지_않는다()
    {
        await using var db = Db(new FailingCommit());
        var attempts = 0;
        await Assert.ThrowsAsync<CommitUnknownException>(() => db.InTransactionAsync(async tx =>
        {
            attempts++;
            await tx.CommitOnceAsync();
            return true;
        }));

        Assert.Equal(1, attempts);
    }
}
